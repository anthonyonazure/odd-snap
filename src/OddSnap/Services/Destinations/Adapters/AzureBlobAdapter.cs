using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// Azure Blob Storage, with a connection string, an account name and key, or a container SAS
/// URL. Files up to 64 MB go up in one request; larger ones in 8 MB blocks. Shareable links are
/// read-only SAS links signed with the account key (or a public address); the connection's own
/// SAS is never handed out, because it can write.
/// </summary>
public sealed class AzureBlobAdapter : IDestinationAdapter
{
    internal const string ApiVersion = "2021-08-06";
    internal const long SinglePutLimit = 64L * 1024 * 1024;
    internal const long BlockSize = 8L * 1024 * 1024;

    internal sealed record Target(Uri ContainerUri, string Account, string Container, byte[]? Key, string? SasQuery)
    {
        public Uri BlobUri(string path, bool withSas = true)
        {
            var builder = new UriBuilder(ContainerUri) { Query = "" };
            builder.Path = builder.Path.TrimEnd('/') + "/" + DestinationHttp.EscapePath(path);
            if (withSas && SasQuery is { Length: > 0 })
                builder.Query = SasQuery;
            return builder.Uri;
        }
    }

    internal static Target Resolve(DestinationContext context)
    {
        var auth = context.Value("auth") is { Length: > 0 } a ? a : "connectionString";
        var container = context.Value("container").Trim('/');
        if (auth == "sas")
        {
            var sas = DestinationHttp.ParseAddress(context.RequiredSecret("sasUrl", "Container SAS URL"), "SAS URL");
            if (sas.Query.Length <= 1)
                throw new DestinationException("The SAS URL has no signature (the part after \"?\"). Copy the whole Blob SAS URL from the Azure portal.");
            var path = sas.AbsolutePath.Trim('/');
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            // An Azurite address carries the account in the path: /devstoreaccount1/container.
            var accountInPath = DestinationHttp.IsLoopback(sas) && segments.Count > 0 ? segments[0] : null;
            if (accountInPath is not null)
                segments.RemoveAt(0);
            if (segments.Count == 0 && container.Length == 0)
                throw new DestinationException("Fill in Container: the SAS URL doesn't name one.");
            var baseBuilder = new UriBuilder(sas) { Query = "" };
            var basePath = accountInPath is null ? "" : "/" + accountInPath;
            if (segments.Count == 0)
            {
                baseBuilder.Path = $"{basePath}/{Uri.EscapeDataString(container)}";
            }
            else
            {
                container = Uri.UnescapeDataString(segments[0]);
                baseBuilder.Path = $"{basePath}/{segments[0]}";
            }

            var account = accountInPath ?? sas.Host.Split('.')[0];
            return new Target(baseBuilder.Uri, account, container, null, sas.Query.TrimStart('?'));
        }

        string accountName;
        byte[] key;
        Uri endpoint;
        if (auth == "accountKey")
        {
            accountName = context.Required("accountName", "Storage account name");
            key = DecodeKey(context.RequiredSecret("accountKey", "Account key"));
            endpoint = context.Value("endpoint") is { Length: > 0 } custom
                ? DestinationHttp.ParseAddress(custom, "blob service address")
                : new Uri($"https://{accountName}.blob.core.windows.net");
        }
        else
        {
            var parts = ParseConnectionString(context.RequiredSecret("connectionString", "Connection string"));
            if (parts.ContainsKey("UseDevelopmentStorage"))
                throw new DestinationException("UseDevelopmentStorage isn't supported. For a local emulator, use its full connection string with AccountName, AccountKey and BlobEndpoint.");
            accountName = parts.GetValueOrDefault("AccountName") ?? throw new DestinationException("The connection string has no AccountName.");
            key = DecodeKey(parts.GetValueOrDefault("AccountKey") ?? throw new DestinationException("The connection string has no AccountKey. Use one with a key, or choose Container SAS URL."));
            if (parts.TryGetValue("BlobEndpoint", out var blobEndpoint))
            {
                endpoint = DestinationHttp.ParseAddress(blobEndpoint, "BlobEndpoint");
            }
            else
            {
                var protocol = parts.GetValueOrDefault("DefaultEndpointsProtocol") ?? "https";
                if (!protocol.Equals("https", StringComparison.OrdinalIgnoreCase))
                    throw new DestinationException("The connection string asks for plain http. Use DefaultEndpointsProtocol=https.");
                endpoint = new Uri($"https://{accountName}.blob.{parts.GetValueOrDefault("EndpointSuffix") ?? "core.windows.net"}");
            }

            if (context.Value("endpoint") is { Length: > 0 } custom)
                endpoint = DestinationHttp.ParseAddress(custom, "blob service address");
        }

        if (container.Length == 0)
            throw new DestinationException("Fill in Container.");
        var builder = new UriBuilder(endpoint) { Query = "" };
        builder.Path = builder.Path.TrimEnd('/') + "/" + Uri.EscapeDataString(container);
        return new Target(builder.Uri, accountName, container, key, null);
    }

    private static byte[] DecodeKey(string key)
    {
        try
        {
            return Convert.FromBase64String(key.Trim());
        }
        catch (FormatException)
        {
            throw new DestinationException("The account key isn't valid: copy key1 or key2 from the storage account's Access keys page.");
        }
    }

    internal static Dictionary<string, string> ParseConnectionString(string text)
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = piece.IndexOf('=');
            if (equals > 0)
                parts[piece[..equals].Trim()] = piece[(equals + 1)..].Trim();
        }

        return parts;
    }

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var target = Resolve(context);
        var path = await FreePathAsync(context, target, file.RemotePath, cancellation).ConfigureAwait(false);
        var counter = new ByteProgress(file.Length, progress);
        if (file.Length <= SinglePutLimit)
        {
            using var request = Request(context, target, HttpMethod.Put, target.BlobUri(path), new FileSliceContent(file.LocalPath, 0, file.Length, file.ContentType, counter.Add),
                ("x-ms-blob-type", "BlockBlob"), ("x-ms-blob-content-type", file.ContentType));
            using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
            await DestinationHttp.EnsureSuccessAsync(response, "Azure Blob Storage", "uploading", cancellation).ConfigureAwait(false);
        }
        else
        {
            var ids = new List<string>();
            for (long offset = 0, index = 0; offset < file.Length; offset += BlockSize, index++)
            {
                var id = Convert.ToBase64String(Encoding.ASCII.GetBytes(index.ToString("d6", CultureInfo.InvariantCulture)));
                var length = Math.Min(BlockSize, file.Length - offset);
                await PutBlockAsync(context, target, path, id, file, offset, length, counter, cancellation).ConfigureAwait(false);
                ids.Add(id);
            }

            var list = "<?xml version=\"1.0\" encoding=\"utf-8\"?><BlockList>" + string.Concat(ids.Select(id => $"<Latest>{id}</Latest>")) + "</BlockList>";
            var uri = AddQuery(target.BlobUri(path), "comp=blocklist");
            using var commit = Request(context, target, HttpMethod.Put, uri, new StringContent(list, Encoding.UTF8, "application/xml"), ("x-ms-blob-content-type", file.ContentType));
            using var response = await DestinationHttp.SendAsync(commit, cancellation, context.Http).ConfigureAwait(false);
            await DestinationHttp.EnsureSuccessAsync(response, "Azure Blob Storage", "finishing a large upload", cancellation).ConfigureAwait(false);
        }

        return new DestinationStored(path, path, target.BlobUri(path, withSas: false).AbsoluteUri);
    }

    private static async Task PutBlockAsync(DestinationContext context, Target target, string path, string id, DestinationFile file, long offset, long length, ByteProgress counter, CancellationToken cancellation)
    {
        for (var attempt = 1; ; attempt++)
        {
            long sent = 0;
            try
            {
                var uri = AddQuery(target.BlobUri(path), $"comp=block&blockid={Uri.EscapeDataString(id)}");
                using var request = Request(context, target, HttpMethod.Put, uri, new FileSliceContent(file.LocalPath, offset, length, "application/octet-stream", n =>
                {
                    sent += n;
                    counter.Add(n);
                }));
                using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
                await DestinationHttp.EnsureSuccessAsync(response, "Azure Blob Storage", "uploading a block", cancellation).ConfigureAwait(false);
                return;
            }
            catch (DestinationException ex) when (ex.Retryable && attempt < 3 && !cancellation.IsCancellationRequested)
            {
                counter.Rewind(sent);
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellation).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string> FreePathAsync(DestinationContext context, Target target, string path, CancellationToken cancellation)
    {
        for (var attempt = 1; attempt <= 50; attempt++)
        {
            var candidate = attempt == 1 ? path : DestinationNaming.WithSuffix(path, attempt);
            using var head = Request(context, target, HttpMethod.Head, target.BlobUri(candidate), null);
            using var response = await DestinationHttp.SendAsync(head, cancellation, context.Http).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return candidate;
            if (!response.IsSuccessStatusCode)
                throw DestinationHttp.Failure(response.StatusCode, "Azure Blob Storage", "checking the container", "");
        }

        return DestinationNaming.WithSuffix(path, Random.Shared.Next(1000, 9999));
    }

    private static Uri AddQuery(Uri uri, string extra)
    {
        var builder = new UriBuilder(uri);
        builder.Query = builder.Query.Length > 1 ? builder.Query.TrimStart('?') + "&" + extra : extra;
        return builder.Uri;
    }

    private static HttpRequestMessage Request(DestinationContext context, Target target, HttpMethod method, Uri uri, HttpContent? content, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.TryAddWithoutValidation("x-ms-version", ApiVersion);
        request.Headers.TryAddWithoutValidation("x-ms-date", context.Now().UtcDateTime.ToString("R", CultureInfo.InvariantCulture));
        foreach (var (name, value) in headers)
            request.Headers.TryAddWithoutValidation(name, value);
        if (target.Key is not null)
            request.Headers.TryAddWithoutValidation("Authorization", $"SharedKey {target.Account}:{SharedKeySignature(request, target.Account, target.Key)}");
        return request;
    }

    /// <summary>The Shared Key signature over the request, as Azure Storage defines it (version 2009-09-19 and later).</summary>
    internal static string SharedKeySignature(HttpRequestMessage request, string account, byte[] key)
    {
        var uri = request.RequestUri!;
        var length = request.Content?.Headers.ContentLength is long l && l > 0 ? l.ToString(CultureInfo.InvariantCulture) : "";
        var contentType = request.Content?.Headers.ContentType?.ToString() ?? "";
        var msHeaders = request.Headers.Where(h => h.Key.StartsWith("x-ms-", StringComparison.OrdinalIgnoreCase))
            .Select(h => (Name: h.Key.ToLowerInvariant(), Value: string.Join(",", h.Value.Select(v => v.Trim()))))
            .OrderBy(h => h.Name, StringComparer.Ordinal);
        var builder = new StringBuilder();
        builder.Append(request.Method.Method).Append('\n');
        builder.Append('\n'); // Content-Encoding
        builder.Append('\n'); // Content-Language
        builder.Append(length).Append('\n');
        builder.Append('\n'); // Content-MD5
        builder.Append(contentType).Append('\n');
        builder.Append('\n'); // Date (x-ms-date is used instead)
        builder.Append("\n\n\n\n"); // If-Modified-Since, If-Match, If-None-Match, If-Unmodified-Since
        builder.Append('\n'); // Range
        foreach (var (name, value) in msHeaders)
            builder.Append(name).Append(':').Append(value).Append('\n');
        builder.Append('/').Append(account).Append(uri.AbsolutePath);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        foreach (var name in query.AllKeys.Where(k => k is not null).Select(k => k!).OrderBy(k => k.ToLowerInvariant(), StringComparer.Ordinal))
        {
            var values = (query.GetValues(name) ?? []).OrderBy(v => v, StringComparer.Ordinal);
            builder.Append('\n').Append(name.ToLowerInvariant()).Append(':').Append(string.Join(",", values));
        }

        return Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(builder.ToString())));
    }

    public Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        var target = Resolve(context);
        string? link = mode switch
        {
            DestinationLinkMode.Shareable when context.Value("publicBaseUrl") is { Length: > 0 } publicBase =>
                DestinationHttp.ParseAddress(publicBase, "public address").AbsoluteUri.TrimEnd('/') + "/" + DestinationHttp.EscapePath(stored.RemotePath),
            DestinationLinkMode.Shareable when target.Key is not null => ReadOnlySas(target, stored.RemotePath, context.Now().AddDays(DestinationUploader.SignedLinkDays(context.Connection))),
            DestinationLinkMode.Shareable => null,
            DestinationLinkMode.Private => target.BlobUri(stored.RemotePath, withSas: false).AbsoluteUri,
            _ => null,
        };
        return Task.FromResult(link);
    }

    /// <summary>A read-only service SAS for one blob (version 2020-12-06 and later string-to-sign).</summary>
    internal static string ReadOnlySas(Target target, string path, DateTimeOffset expires)
    {
        var expiry = expires.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var protocol = target.ContainerUri.Scheme == Uri.UriSchemeHttps ? "https" : "https,http";
        var resource = $"/blob/{target.Account}/{target.Container}/{path}";
        var toSign = string.Join("\n", "r", "", expiry, resource, "", "", protocol, ApiVersion, "b", "", "", "", "", "", "", "");
        var signature = Convert.ToBase64String(HMACSHA256.HashData(target.Key!, Encoding.UTF8.GetBytes(toSign)));
        var query = $"sv={ApiVersion}&spr={Uri.EscapeDataString(protocol)}&se={Uri.EscapeDataString(expiry)}&sr=b&sp=r&sig={Uri.EscapeDataString(signature)}";
        var builder = new UriBuilder(target.BlobUri(path, withSas: false)) { Query = query };
        return builder.Uri.AbsoluteUri;
    }

    public async Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var target = Resolve(context);
        using var request = Request(context, target, HttpMethod.Delete, target.BlobUri(stored.RemotePath), null);
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        await DestinationHttp.EnsureSuccessAsync(response, "Azure Blob Storage", "removing the test file", cancellation).ConfigureAwait(false);
    }

    public Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var target = Resolve(context);
        return Task.FromResult($"container {target.Container} in storage account {target.Account}");
    }
}
