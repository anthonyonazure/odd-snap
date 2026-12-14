using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security;
using System.Text;
using System.Xml.Linq;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// Amazon S3 and the services that speak its language: Cloudflare R2, Backblaze B2, Wasabi,
/// MinIO, Google Cloud Storage with HMAC keys, or any custom address. Small files go up in one
/// request; large recordings go in 16 MB parts (multipart upload), so a dropped connection
/// costs one part, not the whole file.
/// </summary>
public sealed class S3Adapter : IDestinationAdapter
{
    internal const long SinglePutLimit = 32L * 1024 * 1024;
    internal const long MinimumPartSize = 16L * 1024 * 1024;

    internal sealed record Target(Uri Endpoint, string Bucket, bool PathStyle, AwsSigV4.Credentials Credentials, string Service)
    {
        public Uri ObjectUri(string key)
        {
            var escaped = DestinationHttp.EscapePath(key);
            var builder = new UriBuilder(Endpoint);
            var basePath = builder.Path.TrimEnd('/');
            if (PathStyle)
            {
                builder.Path = $"{basePath}/{Uri.EscapeDataString(Bucket)}/{escaped}";
            }
            else
            {
                builder.Host = $"{Bucket}.{Endpoint.Host}";
                builder.Path = $"{basePath}/{escaped}";
            }

            return builder.Uri;
        }
    }

    internal static Target Resolve(DestinationContext context)
    {
        var provider = context.Value("provider") is { Length: > 0 } p ? p.ToLowerInvariant() : "aws";
        var region = context.Value("region");
        var bucket = context.Required("bucket", "Bucket");
        Uri endpoint;
        string service;
        var pathStyleDefault = true;
        switch (provider)
        {
            case "aws":
                region = region.Length > 0 ? region : "us-east-1";
                endpoint = new Uri($"https://s3.{region}.amazonaws.com");
                service = "Amazon S3";
                // Bucket names with dots break the certificate check in host-name style.
                pathStyleDefault = bucket.Contains('.');
                break;
            case "r2":
                endpoint = new Uri($"https://{context.Required("accountId", "Cloudflare account ID")}.r2.cloudflarestorage.com");
                region = "auto";
                service = "Cloudflare R2";
                break;
            case "b2":
                region = region.Length > 0 ? region : throw new DestinationException("Fill in Region for Backblaze B2 (it is in the bucket's endpoint, for example us-west-004).");
                endpoint = new Uri($"https://s3.{region}.backblazeb2.com");
                service = "Backblaze B2";
                break;
            case "wasabi":
                region = region.Length > 0 ? region : "us-east-1";
                endpoint = new Uri($"https://s3.{region}.wasabisys.com");
                service = "Wasabi";
                break;
            case "gcs":
                endpoint = new Uri("https://storage.googleapis.com");
                region = "auto";
                service = "Google Cloud Storage";
                break;
            default:
                endpoint = DestinationHttp.ParseAddress(context.Value("endpoint"), "service address");
                region = region.Length > 0 ? region : "us-east-1";
                service = provider == "minio" ? "MinIO" : endpoint.Host;
                break;
        }

        var pathStyle = context.Value("pathStyle") is { Length: > 0 } toggle ? toggle.Equals("true", StringComparison.OrdinalIgnoreCase) : pathStyleDefault;
        var credentials = new AwsSigV4.Credentials(context.RequiredSecret("accessKeyId", "Access key ID"), context.RequiredSecret("secretAccessKey", "Secret access key"), region);
        return new Target(endpoint, bucket, pathStyle, credentials, service);
    }

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var target = Resolve(context);
        var key = await FreeKeyAsync(context, target, file.RemotePath, cancellation).ConfigureAwait(false);
        var counter = new ByteProgress(file.Length, progress);
        if (file.Length <= SinglePutLimit)
            await PutAsync(context, target, key, file, counter, cancellation).ConfigureAwait(false);
        else
            await MultipartAsync(context, target, key, file, counter, cancellation).ConfigureAwait(false);
        return new DestinationStored(key, key, target.ObjectUri(key).AbsoluteUri);
    }

    /// <summary>S3 overwrites silently, so look first and add "-2", "-3"... to the name when it is taken.</summary>
    private static async Task<string> FreeKeyAsync(DestinationContext context, Target target, string key, CancellationToken cancellation)
    {
        for (var attempt = 1; attempt <= 50; attempt++)
        {
            var candidate = attempt == 1 ? key : DestinationNaming.WithSuffix(key, attempt);
            using var head = new HttpRequestMessage(HttpMethod.Head, target.ObjectUri(candidate));
            AwsSigV4.Sign(head, target.Credentials, AwsSigV4.EmptyPayloadHash, context.Now());
            using var response = await DestinationHttp.SendAsync(head, cancellation, context.Http).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return candidate;
            if (!response.IsSuccessStatusCode)
                throw DestinationHttp.Failure(response.StatusCode, target.Service, "checking the bucket", "");
        }

        return DestinationNaming.WithSuffix(key, Random.Shared.Next(1000, 9999));
    }

    private static async Task PutAsync(DestinationContext context, Target target, string key, DestinationFile file, ByteProgress counter, CancellationToken cancellation)
    {
        var hash = await AwsSigV4.HashFileAsync(file.LocalPath, 0, file.Length, cancellation).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Put, target.ObjectUri(key))
        {
            Content = new FileSliceContent(file.LocalPath, 0, file.Length, file.ContentType, counter.Add),
        };
        AwsSigV4.Sign(request, target.Credentials, hash, context.Now());
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        await DestinationHttp.EnsureSuccessAsync(response, target.Service, "uploading", cancellation).ConfigureAwait(false);
    }

    internal static long PartSize(long length) => Math.Max(MinimumPartSize, (length + 9_999) / 10_000);

    private static async Task MultipartAsync(DestinationContext context, Target target, string key, DestinationFile file, ByteProgress counter, CancellationToken cancellation)
    {
        var objectUri = target.ObjectUri(key);
        string uploadId;
        using (var start = new HttpRequestMessage(HttpMethod.Post, objectUri.AbsoluteUri + "?uploads"))
        {
            start.Content = new ByteArrayContent([]);
            start.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType);
            AwsSigV4.Sign(start, target.Credentials, AwsSigV4.EmptyPayloadHash, context.Now());
            using var response = await DestinationHttp.SendAsync(start, cancellation, context.Http).ConfigureAwait(false);
            var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw DestinationHttp.Failure(response.StatusCode, target.Service, "starting a large upload", body);
            uploadId = XmlValue(body, "UploadId") ?? throw new DestinationException($"{target.Service} didn't start the large upload (no upload ID).", retryable: true);
        }

        try
        {
            var partSize = PartSize(file.Length);
            var etags = new List<string>();
            for (var (offset, number) = (0L, 1); offset < file.Length; offset += partSize, number++)
            {
                var length = Math.Min(partSize, file.Length - offset);
                etags.Add(await PutPartAsync(context, target, objectUri, uploadId, number, file, offset, length, counter, cancellation).ConfigureAwait(false));
            }

            var xml = new StringBuilder("<CompleteMultipartUpload>");
            for (var i = 0; i < etags.Count; i++)
                xml.Append(CultureInfo.InvariantCulture, $"<Part><PartNumber>{i + 1}</PartNumber><ETag>{SecurityElement.Escape(etags[i])}</ETag></Part>");
            xml.Append("</CompleteMultipartUpload>");
            var bytes = Encoding.UTF8.GetBytes(xml.ToString());
            using var complete = new HttpRequestMessage(HttpMethod.Post, $"{objectUri.AbsoluteUri}?uploadId={Uri.EscapeDataString(uploadId)}") { Content = new ByteArrayContent(bytes) };
            complete.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/xml");
            AwsSigV4.Sign(complete, target.Credentials, AwsSigV4.Hex(System.Security.Cryptography.SHA256.HashData(bytes)), context.Now());
            using var response = await DestinationHttp.SendAsync(complete, cancellation, context.Http).ConfigureAwait(false);
            var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
            // S3 can answer 200 and still report an error in the body of a completion.
            if (!response.IsSuccessStatusCode || body.Contains("<Error>", StringComparison.Ordinal))
                throw DestinationHttp.Failure(response.IsSuccessStatusCode ? HttpStatusCode.InternalServerError : response.StatusCode, target.Service, "finishing a large upload", body);
        }
        catch
        {
            await AbortAsync(context, target, objectUri, uploadId).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<string> PutPartAsync(DestinationContext context, Target target, Uri objectUri, string uploadId, int number, DestinationFile file, long offset, long length, ByteProgress counter, CancellationToken cancellation)
    {
        // A part that fails on the way gets two more tries before the whole upload gives up.
        for (var attempt = 1; ; attempt++)
        {
            long sent = 0;
            try
            {
                var hash = await AwsSigV4.HashFileAsync(file.LocalPath, offset, length, cancellation).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Put, $"{objectUri.AbsoluteUri}?partNumber={number}&uploadId={Uri.EscapeDataString(uploadId)}")
                {
                    Content = new FileSliceContent(file.LocalPath, offset, length, "application/octet-stream", n =>
                    {
                        sent += n;
                        counter.Add(n);
                    }),
                };
                AwsSigV4.Sign(request, target.Credentials, hash, context.Now());
                using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
                await DestinationHttp.EnsureSuccessAsync(response, target.Service, $"uploading part {number}", cancellation).ConfigureAwait(false);
                return response.Headers.ETag?.Tag ?? (response.Headers.TryGetValues("ETag", out var values) ? values.First() : throw new DestinationException($"{target.Service} didn't confirm part {number}.", retryable: true));
            }
            catch (DestinationException ex) when (ex.Retryable && attempt < 3 && !cancellation.IsCancellationRequested)
            {
                counter.Rewind(sent);
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellation).ConfigureAwait(false);
            }
        }
    }

    private static async Task AbortAsync(DestinationContext context, Target target, Uri objectUri, string uploadId)
    {
        try
        {
            using var abort = new HttpRequestMessage(HttpMethod.Delete, $"{objectUri.AbsoluteUri}?uploadId={Uri.EscapeDataString(uploadId)}");
            AwsSigV4.Sign(abort, target.Credentials, AwsSigV4.EmptyPayloadHash, context.Now());
            using var cancelAfter = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var _ = await DestinationHttp.SendAsync(abort, cancelAfter.Token, context.Http).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DestinationException or OperationCanceledException)
        {
            AppDiagnostics.LogWarning("destinations.s3", $"Couldn't cancel an unfinished large upload: {ex.Message}");
        }
    }

    public Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        var target = Resolve(context);
        string? link = mode switch
        {
            DestinationLinkMode.Shareable when context.Value("publicBaseUrl") is { Length: > 0 } publicBase =>
                DestinationHttp.ParseAddress(publicBase, "public address").AbsoluteUri.TrimEnd('/') + "/" + DestinationHttp.EscapePath(stored.RemotePath),
            DestinationLinkMode.Shareable => AwsSigV4.Presign(target.ObjectUri(stored.RemotePath), target.Credentials, TimeSpan.FromDays(Math.Min(7, context.Connection.LinkDays)), context.Now()),
            DestinationLinkMode.Private => target.ObjectUri(stored.RemotePath).AbsoluteUri,
            _ => null,
        };
        return Task.FromResult(link);
    }

    public async Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var target = Resolve(context);
        using var request = new HttpRequestMessage(HttpMethod.Delete, target.ObjectUri(stored.RemotePath));
        AwsSigV4.Sign(request, target.Credentials, AwsSigV4.EmptyPayloadHash, context.Now());
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        await DestinationHttp.EnsureSuccessAsync(response, target.Service, "removing the test file", cancellation).ConfigureAwait(false);
    }

    public Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var target = Resolve(context);
        var region = target.Credentials.Region is "auto" or "" ? "" : $" ({target.Credentials.Region})";
        return Task.FromResult($"bucket {target.Bucket} on {target.Service}{region}");
    }

    internal static string? XmlValue(string xml, string element)
    {
        try
        {
            return XDocument.Parse(xml).Descendants().FirstOrDefault(e => e.Name.LocalName == element)?.Value;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }
}
