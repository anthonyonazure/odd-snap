using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace OddSnap.Services.Destinations;

/// <summary>Web plumbing shared by the destination adapters.</summary>
public static class DestinationHttp
{
    private const long MaxReplyBytes = 4L * 1024 * 1024;

    /// <summary>One client for every destination. No overall timeout: large recordings take as long as they take, and each step is cancellable.</summary>
    public static HttpClient Client { get; } = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(20),
            AllowAutoRedirect = false,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OddSnap/1.0");
        return client;
    }

    /// <summary>
    /// Whether an address may be used. HTTPS always; plain HTTP only for this computer (a local
    /// test server such as MinIO or Azurite), so keys and files never cross a network in the clear.
    /// </summary>
    public static bool IsAllowed(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && IsLoopback(uri));

    public static bool IsLoopback(Uri uri) =>
        uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses an address a person typed, adding https:// when they left it off, and refuses plain HTTP to another machine.</summary>
    public static Uri ParseAddress(string? text, string what)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            throw new DestinationException($"Fill in the {what}.");
        if (!value.Contains("://", StringComparison.Ordinal))
            value = "https://" + value;
        // The text is never repeated in the message: some addresses carry their own key (a SAS URL).
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new DestinationException($"The {what} isn't a web address.");
        if (!IsAllowed(uri))
            throw new DestinationException($"The {what} must start with https:// (plain http is only allowed for this computer).");
        return uri;
    }

    /// <summary>Escapes each part of a "/" separated path for a URL, keeping the slashes.</summary>
    public static string EscapePath(string path) =>
        string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    public static async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation, HttpClient? client = null)
    {
        try
        {
            return await (client ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new DestinationException($"Couldn't reach {request.RequestUri?.Host ?? "the service"}: {ex.Message}", retryable: true, ex);
        }
        catch (TaskCanceledException ex) when (!cancellation.IsCancellationRequested)
        {
            throw new DestinationException($"{request.RequestUri?.Host ?? "The service"} took too long to answer.", retryable: true, ex);
        }
    }

    public static async Task<string> ReadTextAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        try
        {
            return await HttpContentReader.ReadLimitedStringAsync(response.Content, MaxReplyBytes, cancellation).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return "";
        }
    }

    public static async Task<JsonNode?> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        var text = await ReadTextAsync(response, cancellation).ConfigureAwait(false);
        return TryParse(text);
    }

    public static JsonNode? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            return JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public static string? Str(JsonNode? node, string name)
    {
        try
        {
            return node?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Throws a <see cref="DestinationException"/> in plain words when <paramref name="response"/>
    /// is not a success. <paramref name="detail"/> picks the service's own message out of its reply.
    /// </summary>
    public static async Task EnsureSuccessAsync(HttpResponseMessage response, string service, string doing, CancellationToken cancellation, Func<string, string?>? detail = null)
    {
        if (response.IsSuccessStatusCode)
            return;
        var body = await ReadTextAsync(response, cancellation).ConfigureAwait(false);
        throw Failure(response.StatusCode, service, doing, body, detail);
    }

    public static DestinationException Failure(HttpStatusCode status, string service, string doing, string body, Func<string, string?>? detail = null)
    {
        var said = (detail ?? DefaultDetail)(body);
        var code = (int)status;
        var suffix = string.IsNullOrWhiteSpace(said) ? "" : $" ({Trim(said)})";
        return code switch
        {
            401 => new DestinationException($"{service} refused the sign-in or keys while {doing}{suffix}. Check the connection in Settings.") { Unauthorized = true },
            403 => new DestinationException($"{service} said this account isn't allowed to do that while {doing}{suffix}."),
            404 => new DestinationException($"{service} couldn't find the place to put it while {doing}{suffix}. Check the folder, bucket or container name."),
            409 => new DestinationException($"{service} reported a conflict while {doing}{suffix}.", retryable: true),
            413 => new DestinationException($"{service} said the file is too large{suffix}."),
            429 => new DestinationException($"{service} is limiting requests right now{suffix}. Try again in a minute.", retryable: true),
            507 => new DestinationException($"{service} is out of space{suffix}."),
            >= 500 => new DestinationException($"{service} had a problem on its side while {doing} (error {code}){suffix}. Try again.", retryable: true),
            _ => new DestinationException($"{service} refused while {doing} (error {code}){suffix}."),
        };
    }

    /// <summary>The common shapes of error replies: {"error":{"message":..}}, {"error_description":..}, {"message":..}, XML &lt;Message&gt;.</summary>
    public static string? DefaultDetail(string body)
    {
        var node = TryParse(body);
        if (node is JsonObject)
        {
            return Str(node["error"], "message") ?? Str(node, "error_description") ?? Str(node, "error_summary")
                ?? Str(node, "message") ?? Str(node, "error") ?? Str(node["ocs"]?["meta"], "message");
        }

        var start = body.IndexOf("<Message>", StringComparison.Ordinal);
        if (start >= 0)
        {
            var end = body.IndexOf("</Message>", start, StringComparison.Ordinal);
            if (end > start)
                return body[(start + 9)..end];
        }

        start = body.IndexOf("<Code>", StringComparison.Ordinal);
        if (start >= 0)
        {
            var end = body.IndexOf("</Code>", start, StringComparison.Ordinal);
            if (end > start)
                return body[(start + 6)..end];
        }

        return body.TrimStart().StartsWith('<') ? null : body;
    }

    private static string Trim(string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length > 200 ? text[..200] + "…" : text;
    }

    /// <summary>Opens a file for reading in a way that never locks it against the app or the person.</summary>
    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
}

/// <summary>Sends part (or all) of a file and reports how many bytes have gone, for the progress bar.</summary>
public sealed class FileSliceContent : HttpContent
{
    private readonly string _path;
    private readonly long _offset;
    private readonly long _length;
    private readonly Action<long>? _sent;

    public FileSliceContent(string path, long offset, long length, string contentType, Action<long>? sent = null)
    {
        _path = path;
        _offset = offset;
        _length = length;
        _sent = sent;
        Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        Headers.ContentLength = length;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        await using var input = DestinationHttp.OpenRead(_path);
        input.Seek(_offset, SeekOrigin.Begin);
        var buffer = new byte[128 * 1024];
        var left = _length;
        while (left > 0)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
                throw new IOException("The file got shorter while it was being uploaded.");
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            left -= read;
            _sent?.Invoke(read);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _length;
        return true;
    }
}

/// <summary>Adds up bytes sent and reports progress from 0 to 1.</summary>
public sealed class ByteProgress(long total, IProgress<double>? progress)
{
    private long _sent;

    public void Add(long bytes)
    {
        var sent = Interlocked.Add(ref _sent, bytes);
        progress?.Report(total <= 0 ? 1 : Math.Clamp((double)sent / total, 0, 1));
    }

    /// <summary>Moves the count back (a chunk that has to be sent again).</summary>
    public void Rewind(long bytes) => Interlocked.Add(ref _sent, -bytes);
}
