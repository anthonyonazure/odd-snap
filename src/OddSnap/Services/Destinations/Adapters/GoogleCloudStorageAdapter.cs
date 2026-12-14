using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// Google Cloud Storage with a service account key: OddSnap signs a short token request with the
/// key (no browser), uploads with the JSON API, and makes shareable links as V4 signed URLs
/// (read-only, up to 7 days). It never overwrites: an upload that finds the name taken is
/// refused by Google and retried under a new name.
/// </summary>
public sealed class GoogleCloudStorageAdapter : IDestinationAdapter
{
    internal const long SingleRequestLimit = 16L * 1024 * 1024;
    internal const long ChunkSize = 16L * 1024 * 1024;
    private const string Scope = "https://www.googleapis.com/auth/devstorage.read_write";
    private static readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> Tokens = new();

    internal sealed record ServiceAccount(string Email, string PrivateKeyPem, string TokenUri);

    internal sealed record Target(Uri Endpoint, string Bucket, ServiceAccount Account);

    internal static ServiceAccount ParseKey(string json)
    {
        var node = DestinationHttp.TryParse(json) ?? throw new DestinationException("The service account key isn't valid JSON. Paste the whole key file.");
        if (DestinationHttp.Str(node, "type") is { } type && type != "service_account")
            throw new DestinationException($"That key is a {type}, not a service account key.");
        var email = DestinationHttp.Str(node, "client_email") ?? throw new DestinationException("The service account key has no client_email.");
        var key = DestinationHttp.Str(node, "private_key") ?? throw new DestinationException("The service account key has no private_key.");
        var tokenUri = DestinationHttp.Str(node, "token_uri") ?? "https://oauth2.googleapis.com/token";
        if (!Uri.TryCreate(tokenUri, UriKind.Absolute, out var parsed) || !DestinationHttp.IsAllowed(parsed))
            throw new DestinationException("The service account key's token_uri must be an https address.");
        return new ServiceAccount(email, key, tokenUri);
    }

    internal static Target Resolve(DestinationContext context)
    {
        var endpoint = context.Value("endpoint") is { Length: > 0 } custom
            ? DestinationHttp.ParseAddress(custom, "storage address")
            : new Uri("https://storage.googleapis.com");
        return new Target(endpoint, context.Required("bucket", "Bucket"), ParseKey(context.RequiredSecret("serviceAccountJson", "Service account key")));
    }

    /// <summary>The signed request (a JWT) a service account sends to get an access token.</summary>
    internal static string Assertion(ServiceAccount account, DateTimeOffset now)
    {
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        var claims = new JsonObject
        {
            ["iss"] = account.Email,
            ["scope"] = Scope,
            ["aud"] = account.TokenUri,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddHours(1).ToUnixTimeSeconds(),
        };
        var unsigned = header + "." + Base64Url(Encoding.UTF8.GetBytes(claims.ToJsonString()));
        using var rsa = LoadKey(account);
        return unsigned + "." + Base64Url(rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    private static RSA LoadKey(ServiceAccount account)
    {
        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(account.PrivateKeyPem);
            return rsa;
        }
        catch (ArgumentException ex)
        {
            rsa.Dispose();
            throw new DestinationException("The service account key's private_key couldn't be read.", inner: ex);
        }
    }

    private static async Task<string> TokenAsync(DestinationContext context, Target target, CancellationToken cancellation)
    {
        var cacheKey = target.Account.Email + "|" + target.Account.TokenUri + "|" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.Account.PrivateKeyPem)))[..16];
        if (Tokens.TryGetValue(cacheKey, out var cached) && cached.Expires > context.Now().AddMinutes(2))
            return cached.Token;
        using var request = new HttpRequestMessage(HttpMethod.Post, target.Account.TokenUri)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = Assertion(target.Account, context.Now()),
            }),
        };
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw DestinationHttp.Failure(response.StatusCode == HttpStatusCode.BadRequest ? HttpStatusCode.Unauthorized : response.StatusCode, "Google Cloud", "signing in with the service account", body);
        var node = DestinationHttp.TryParse(body);
        var token = DestinationHttp.Str(node, "access_token") ?? throw new DestinationException("Google didn't give the service account an access token.", retryable: true);
        var seconds = node?["expires_in"] is JsonValue value && value.TryGetValue<int>(out var s) ? s : 3600;
        Tokens[cacheKey] = (token, context.Now().AddSeconds(seconds));
        return token;
    }

    private static Uri ObjectApi(Target target, string path) =>
        new($"{target.Endpoint.AbsoluteUri.TrimEnd('/')}/storage/v1/b/{Uri.EscapeDataString(target.Bucket)}/o/{Uri.EscapeDataString(path)}");

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var target = Resolve(context);
        var counter = new ByteProgress(file.Length, progress);
        for (var attempt = 1; attempt <= 50; attempt++)
        {
            var path = attempt == 1 ? file.RemotePath : DestinationNaming.WithSuffix(file.RemotePath, attempt);
            var token = await TokenAsync(context, target, cancellation).ConfigureAwait(false);
            var stored = file.Length <= SingleRequestLimit
                ? await SimpleAsync(context, target, token, path, file, counter, cancellation).ConfigureAwait(false)
                : await ResumableAsync(context, target, token, path, file, counter, cancellation).ConfigureAwait(false);
            if (stored is not null)
                return stored;
            counter.Rewind(file.Length);
        }

        throw new DestinationException("Google Cloud Storage already has files with all the names OddSnap tried.");
    }

    /// <summary>Uploads in one request; null when the name is taken (the "only if new" condition failed).</summary>
    private static async Task<DestinationStored?> SimpleAsync(DestinationContext context, Target target, string token, string path, DestinationFile file, ByteProgress counter, CancellationToken cancellation)
    {
        var uri = $"{target.Endpoint.AbsoluteUri.TrimEnd('/')}/upload/storage/v1/b/{Uri.EscapeDataString(target.Bucket)}/o?uploadType=media&ifGenerationMatch=0&name={Uri.EscapeDataString(path)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new FileSliceContent(file.LocalPath, 0, file.Length, file.ContentType, counter.Add) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.PreconditionFailed)
            return null;
        await DestinationHttp.EnsureSuccessAsync(response, "Google Cloud Storage", "uploading", cancellation).ConfigureAwait(false);
        return new DestinationStored(path, path);
    }

    private static async Task<DestinationStored?> ResumableAsync(DestinationContext context, Target target, string token, string path, DestinationFile file, ByteProgress counter, CancellationToken cancellation)
    {
        var start = $"{target.Endpoint.AbsoluteUri.TrimEnd('/')}/upload/storage/v1/b/{Uri.EscapeDataString(target.Bucket)}/o?uploadType=resumable&ifGenerationMatch=0&name={Uri.EscapeDataString(path)}";
        Uri session;
        using (var request = new HttpRequestMessage(HttpMethod.Post, start) { Content = new StringContent("{}", Encoding.UTF8, "application/json") })
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.TryAddWithoutValidation("X-Upload-Content-Type", file.ContentType);
            request.Headers.TryAddWithoutValidation("X-Upload-Content-Length", file.Length.ToString(CultureInfo.InvariantCulture));
            using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.PreconditionFailed)
                return null;
            await DestinationHttp.EnsureSuccessAsync(response, "Google Cloud Storage", "starting a large upload", cancellation).ConfigureAwait(false);
            session = response.Headers.Location ?? throw new DestinationException("Google Cloud Storage didn't start the large upload.", retryable: true);
        }

        for (long offset = 0; offset < file.Length;)
        {
            var length = Math.Min(ChunkSize, file.Length - offset);
            using var request = new HttpRequestMessage(HttpMethod.Put, session) { Content = new FileSliceContent(file.LocalPath, offset, length, file.ContentType, counter.Add) };
            request.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, file.Length);
            using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.PreconditionFailed)
                return null;
            if ((int)response.StatusCode == 308)
            {
                // "Resume Incomplete": the Range header says how much Google has.
                var next = response.Headers.TryGetValues("Range", out var ranges) && ranges.First().Split('-') is { Length: 2 } parts && long.TryParse(parts[1], out var last) ? last + 1 : offset + length;
                counter.Rewind(offset + length - next);
                offset = next;
                continue;
            }

            await DestinationHttp.EnsureSuccessAsync(response, "Google Cloud Storage", "uploading", cancellation).ConfigureAwait(false);
            offset += length;
        }

        return new DestinationStored(path, path);
    }

    public Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        var target = Resolve(context);
        string? link = mode switch
        {
            DestinationLinkMode.Shareable when context.Value("publicBaseUrl") is { Length: > 0 } publicBase =>
                DestinationHttp.ParseAddress(publicBase, "public address").AbsoluteUri.TrimEnd('/') + "/" + DestinationHttp.EscapePath(stored.RemotePath),
            DestinationLinkMode.Shareable => SignedUrl(target, stored.RemotePath, TimeSpan.FromDays(DestinationUploader.SignedLinkDays(context.Connection)), context.Now()),
            DestinationLinkMode.Private when target.Endpoint.Host == "storage.googleapis.com" =>
                $"https://storage.cloud.google.com/{Uri.EscapeDataString(target.Bucket)}/{DestinationHttp.EscapePath(stored.RemotePath)}",
            DestinationLinkMode.Private => $"{target.Endpoint.AbsoluteUri.TrimEnd('/')}/{Uri.EscapeDataString(target.Bucket)}/{DestinationHttp.EscapePath(stored.RemotePath)}",
            _ => null,
        };
        return Task.FromResult(link);
    }

    /// <summary>A V4 signed URL that lets anyone read the object until it expires (at most 7 days).</summary>
    internal static string SignedUrl(Target target, string path, TimeSpan expires, DateTimeOffset now)
    {
        var seconds = (int)Math.Clamp(expires.TotalSeconds, 1, 604800);
        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var scope = $"{stamp[..8]}/auto/storage/goog4_request";
        var host = AwsSigV4.HostHeader(target.Endpoint);
        var resource = $"/{Uri.EscapeDataString(target.Bucket)}/{DestinationHttp.EscapePath(path)}";
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-Goog-Algorithm"] = "GOOG4-RSA-SHA256",
            ["X-Goog-Credential"] = $"{target.Account.Email}/{scope}",
            ["X-Goog-Date"] = stamp,
            ["X-Goog-Expires"] = seconds.ToString(CultureInfo.InvariantCulture),
            ["X-Goog-SignedHeaders"] = "host",
        };
        var canonicalQuery = string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        var canonicalRequest = $"GET\n{resource}\n{canonicalQuery}\nhost:{host}\n\nhost\nUNSIGNED-PAYLOAD";
        var toSign = $"GOOG4-RSA-SHA256\n{stamp}\n{scope}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)))}";
        using var rsa = LoadKey(target.Account);
        var signature = Convert.ToHexStringLower(rsa.SignData(Encoding.UTF8.GetBytes(toSign), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return $"{target.Endpoint.Scheme}://{host}{resource}?{canonicalQuery}&X-Goog-Signature={signature}";
    }

    public async Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var target = Resolve(context);
        using var request = new HttpRequestMessage(HttpMethod.Delete, ObjectApi(target, stored.RemotePath));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(context, target, cancellation).ConfigureAwait(false));
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        await DestinationHttp.EnsureSuccessAsync(response, "Google Cloud Storage", "removing the test file", cancellation).ConfigureAwait(false);
    }

    public Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var target = Resolve(context);
        return Task.FromResult($"bucket {target.Bucket} as {target.Account.Email}");
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
