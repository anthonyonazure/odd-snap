using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// AWS Signature Version 4, which S3 and every S3 compatible service (R2, B2, Wasabi, MinIO,
/// Google Cloud Storage's HMAC keys) use to check requests. Signs request headers, and makes
/// presigned links that let anyone read one object for a limited time.
/// </summary>
public static class AwsSigV4
{
    public const string UnsignedPayload = "UNSIGNED-PAYLOAD";
    public const string EmptyPayloadHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    public sealed record Credentials(string AccessKeyId, string SecretAccessKey, string Region, string Service = "s3");

    /// <summary>Adds the date, payload hash and Authorization headers to <paramref name="request"/>.</summary>
    public static void Sign(HttpRequestMessage request, Credentials credentials, string payloadHash, DateTimeOffset now)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("The request has no address.");
        var amzDate = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = amzDate[..8];
        request.Headers.Remove("x-amz-date");
        request.Headers.Remove("x-amz-content-sha256");
        request.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);

        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = HostHeader(uri),
        };
        foreach (var header in request.Headers.Where(h => h.Key.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase)))
            headers[header.Key.ToLowerInvariant()] = string.Join(",", header.Value.Select(v => v.Trim()));
        var signedHeaders = string.Join(";", headers.Keys);
        var canonicalHeaders = string.Concat(headers.Select(h => $"{h.Key}:{h.Value}\n"));
        var canonicalRequest = $"{request.Method.Method}\n{CanonicalPath(uri)}\n{CanonicalQuery(uri.Query)}\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
        var scope = $"{dateStamp}/{credentials.Region}/{credentials.Service}/aws4_request";
        var signature = Signature(credentials, dateStamp, $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)))}");
        request.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={credentials.AccessKeyId}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
    }

    /// <summary>A link that lets anyone GET <paramref name="objectUri"/> for <paramref name="expires"/> (S3 allows at most 7 days).</summary>
    public static string Presign(Uri objectUri, Credentials credentials, TimeSpan expires, DateTimeOffset now)
    {
        var seconds = (int)Math.Clamp(expires.TotalSeconds, 1, MaxPresignSeconds);
        var amzDate = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = amzDate[..8];
        var scope = $"{dateStamp}/{credentials.Region}/{credentials.Service}/aws4_request";
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = $"{credentials.AccessKeyId}/{scope}",
            ["X-Amz-Date"] = amzDate,
            ["X-Amz-Expires"] = seconds.ToString(CultureInfo.InvariantCulture),
            ["X-Amz-SignedHeaders"] = "host",
        };
        var canonicalQuery = string.Join("&", query.Select(kv => $"{Encode(kv.Key)}={Encode(kv.Value)}"));
        var canonicalRequest = $"GET\n{CanonicalPath(objectUri)}\n{canonicalQuery}\nhost:{HostHeader(objectUri)}\n\nhost\n{UnsignedPayload}";
        var signature = Signature(credentials, dateStamp, $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)))}");
        var builder = new UriBuilder(objectUri) { Query = canonicalQuery + "&X-Amz-Signature=" + signature };
        return builder.Uri.AbsoluteUri;
    }

    public const int MaxPresignSeconds = 7 * 24 * 3600;

    public static string HostHeader(Uri uri) => uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";

    /// <summary>The path as sent: S3 signs it exactly as it appears, each part already escaped once.</summary>
    private static string CanonicalPath(Uri uri)
    {
        var path = uri.AbsolutePath;
        return path.Length == 0 ? "/" : path;
    }

    private static string CanonicalQuery(string query)
    {
        if (string.IsNullOrEmpty(query) || query == "?")
            return "";
        var pairs = query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part =>
            {
                var equals = part.IndexOf('=');
                var key = Uri.UnescapeDataString(equals >= 0 ? part[..equals] : part);
                var value = equals >= 0 ? Uri.UnescapeDataString(part[(equals + 1)..]) : "";
                return (Key: Encode(key), Value: Encode(value));
            })
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ThenBy(p => p.Value, StringComparer.Ordinal);
        return string.Join("&", pairs.Select(p => $"{p.Key}={p.Value}"));
    }

    /// <summary>RFC 3986 escaping, as SigV4 wants it: everything but A-Z a-z 0-9 - _ . ~.</summary>
    public static string Encode(string value) => Uri.EscapeDataString(value);

    private static string Signature(Credentials credentials, string dateStamp, string stringToSign)
    {
        var key = Hmac(Encoding.UTF8.GetBytes("AWS4" + credentials.SecretAccessKey), dateStamp);
        key = Hmac(key, credentials.Region);
        key = Hmac(key, credentials.Service);
        key = Hmac(key, "aws4_request");
        return Hex(Hmac(key, stringToSign));
    }

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    public static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>SHA-256 of a slice of a file, as hex, read without locking it.</summary>
    public static async Task<string> HashFileAsync(string path, long offset, long length, CancellationToken cancellation)
    {
        await using var stream = DestinationHttp.OpenRead(path);
        stream.Seek(offset, System.IO.SeekOrigin.Begin);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[256 * 1024];
        var left = length;
        while (left > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellation).ConfigureAwait(false);
            if (read <= 0)
                throw new System.IO.IOException("The file got shorter while it was being read.");
            hash.AppendData(buffer, 0, read);
            left -= read;
        }

        return Hex(hash.GetHashAndReset());
    }
}
