using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// Box. Folders are found or made under All Files. Files up to 50 MB go up in one request; larger
/// ones through Box's chunked upload (Box sets the piece size, and each piece is checked with a
/// SHA-1 digest). A taken name gets "-2". Shareable links fall back to "people in your company"
/// when the company forbids open links.
/// </summary>
public sealed class BoxAdapter : IDestinationAdapter
{
    private const string Api = "https://api.box.com/2.0";
    private const string UploadApi = "https://upload.box.com/api/2.0";
    /// <summary>Largest file sent in one request (Box's limit is 50 MB); smaller in tests.</summary>
    internal long SimpleLimit { get; init; } = 50L * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, string> Folders = new();

    private static async Task<string> FolderIdAsync(DestinationContext context, string folderPath, CancellationToken cancellation)
    {
        var parent = "0";
        var built = "";
        foreach (var segment in folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            built = built.Length == 0 ? segment : built + "/" + segment;
            var cacheKey = context.Connection.Id + "|" + built;
            if (Folders.TryGetValue(cacheKey, out var known))
            {
                parent = known;
                continue;
            }

            using var request = await BearerApi.RequestAsync(context, HttpMethod.Post, Api + "/folders?fields=id",
                BearerApi.Json(new JsonObject { ["name"] = segment, ["parent"] = new JsonObject { ["id"] = parent } }), cancellation).ConfigureAwait(false);
            using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
            var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
            var node = DestinationHttp.TryParse(body);
            string? id;
            if (response.IsSuccessStatusCode)
                id = DestinationHttp.Str(node, "id");
            else if (response.StatusCode == HttpStatusCode.Conflict)
                id = ConflictId(node);
            else
                throw DestinationHttp.Failure(response.StatusCode, "Box", $"making the folder {built}", body);
            parent = id ?? throw new DestinationException($"Box didn't give the folder {built}.", retryable: true);
            Folders[cacheKey] = parent;
        }

        return parent;
    }

    /// <summary>The ID of the item that already has the name, from Box's 409 reply.</summary>
    private static string? ConflictId(JsonNode? node)
    {
        var conflicts = node?["context_info"]?["conflicts"];
        return conflicts is JsonArray array ? DestinationHttp.Str(array.FirstOrDefault(), "id") : DestinationHttp.Str(conflicts, "id");
    }

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var folder = await FolderIdAsync(context, file.FolderPath, cancellation).ConfigureAwait(false);
        var counter = new ByteProgress(file.Length, progress);
        for (var attempt = 1; attempt <= 50; attempt++)
        {
            var name = attempt == 1 ? file.FileName : DestinationNaming.WithSuffix(file.FileName, attempt);
            var result = file.Length <= SimpleLimit
                ? await SimpleAsync(context, folder, name, file, counter, cancellation).ConfigureAwait(false)
                : await ChunkedAsync(context, folder, name, file, counter, cancellation).ConfigureAwait(false);
            if (result is null)
            {
                counter.Rewind(file.Length);
                continue;
            }

            var id = DestinationHttp.Str(result["entries"]?.AsArray().FirstOrDefault() ?? result, "id") ?? throw new DestinationException("Box didn't confirm the upload.", retryable: true);
            var path = file.FolderPath.Length == 0 ? name : file.FolderPath + "/" + name;
            return new DestinationStored(path, id, $"https://app.box.com/file/{id}");
        }

        throw new DestinationException("Box already has files with all the names OddSnap tried.");
    }

    /// <summary>One-request upload; null when the name is taken.</summary>
    private async Task<JsonNode?> SimpleAsync(DestinationContext context, string folder, string name, DestinationFile file, ByteProgress counter, CancellationToken cancellation)
    {
        var content = new MultipartFormDataContent
        {
            { BearerApi.Json(new JsonObject { ["name"] = name, ["parent"] = new JsonObject { ["id"] = folder } }), "attributes" },
            { new FileSliceContent(file.LocalPath, 0, file.Length, file.ContentType, counter.Add), "file", name },
        };
        using var request = await BearerApi.RequestAsync(context, HttpMethod.Post, UploadApi + "/files/content?fields=id,name", content, cancellation).ConfigureAwait(false);
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Conflict)
            return null;
        if (!response.IsSuccessStatusCode)
            throw DestinationHttp.Failure(response.StatusCode, "Box", "uploading", body);
        return DestinationHttp.TryParse(body);
    }

    private async Task<JsonNode?> ChunkedAsync(DestinationContext context, string folder, string name, DestinationFile file, ByteProgress counter, CancellationToken cancellation)
    {
        JsonNode? session;
        using (var start = await BearerApi.RequestAsync(context, HttpMethod.Post, UploadApi + "/files/upload_sessions",
                   BearerApi.Json(new JsonObject { ["folder_id"] = folder, ["file_size"] = file.Length, ["file_name"] = name }), cancellation).ConfigureAwait(false))
        {
            using var response = await DestinationHttp.SendAsync(start, cancellation, context.Http).ConfigureAwait(false);
            var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Conflict)
                return null;
            if (!response.IsSuccessStatusCode)
                throw DestinationHttp.Failure(response.StatusCode, "Box", "starting a large upload", body);
            session = DestinationHttp.TryParse(body);
        }

        var sessionId = DestinationHttp.Str(session, "id") ?? throw new DestinationException("Box didn't start the large upload.", retryable: true);
        var partSize = session?["part_size"] is JsonValue value && value.TryGetValue<long>(out var size) && size > 0 ? size : 8L * 1024 * 1024;
        var parts = new JsonArray();
        using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        for (long offset = 0; offset < file.Length; offset += partSize)
        {
            var length = Math.Min(partSize, file.Length - offset);
            var digest = await Sha1Async(file.LocalPath, offset, length, whole, cancellation).ConfigureAwait(false);
            using var request = await BearerApi.RequestAsync(context, HttpMethod.Put, $"{UploadApi}/files/upload_sessions/{sessionId}",
                new FileSliceContent(file.LocalPath, offset, length, "application/octet-stream", counter.Add), cancellation).ConfigureAwait(false);
            request.Content!.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, file.Length);
            request.Headers.TryAddWithoutValidation("Digest", "sha=" + digest);
            var part = await BearerApi.SendJsonAsync(context, request, "Box", "uploading", cancellation).ConfigureAwait(false);
            parts.Add(part?["part"]?.DeepClone());
        }

        using var commit = await BearerApi.RequestAsync(context, HttpMethod.Post, $"{UploadApi}/files/upload_sessions/{sessionId}/commit",
            BearerApi.Json(new JsonObject { ["parts"] = parts }), cancellation).ConfigureAwait(false);
        commit.Headers.TryAddWithoutValidation("Digest", "sha=" + Convert.ToBase64String(whole.GetHashAndReset()));
        for (var wait = 0; ; wait++)
        {
            using var copy = await CloneAsync(commit).ConfigureAwait(false);
            using var response = await DestinationHttp.SendAsync(copy, cancellation, context.Http).ConfigureAwait(false);
            var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
            // 202: Box is still putting the pieces together; it says how long to wait.
            if (response.StatusCode == HttpStatusCode.Accepted && wait < 30)
            {
                var seconds = response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 2;
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 10)), cancellation).ConfigureAwait(false);
                continue;
            }

            if (!response.IsSuccessStatusCode)
                throw DestinationHttp.Failure(response.StatusCode, "Box", "finishing a large upload", body);
            return DestinationHttp.TryParse(body);
        }
    }

    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage request)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri);
        foreach (var header in request.Headers)
            copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        if (request.Content is not null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            copy.Content = new ByteArrayContent(bytes);
            foreach (var header in request.Content.Headers)
                copy.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return copy;
    }

    private static async Task<string> Sha1Async(string path, long offset, long length, IncrementalHash whole, CancellationToken cancellation)
    {
        await using var stream = DestinationHttp.OpenRead(path);
        stream.Seek(offset, System.IO.SeekOrigin.Begin);
        using var part = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var buffer = new byte[256 * 1024];
        var left = length;
        while (left > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellation).ConfigureAwait(false);
            if (read <= 0)
                throw new System.IO.IOException("The file got shorter while it was being read.");
            part.AppendData(buffer, 0, read);
            whole.AppendData(buffer, 0, read);
            left -= read;
        }

        return Convert.ToBase64String(part.GetHashAndReset());
    }

    public async Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        if (mode == DestinationLinkMode.Private)
            return stored.WebUrl;
        if (mode != DestinationLinkMode.Shareable)
            return null;
        foreach (var access in new[] { "open", "company" })
        {
            using var request = await BearerApi.RequestAsync(context, HttpMethod.Put, $"{Api}/files/{stored.Id}?fields=shared_link",
                BearerApi.Json(new JsonObject { ["shared_link"] = new JsonObject { ["access"] = access } }), cancellation).ConfigureAwait(false);
            using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
            var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                if (access == "company")
                    context.Notes.Add("Your Box company doesn't allow open links, so the link works for people in your company.");
                return DestinationHttp.Str(DestinationHttp.TryParse(body)?["shared_link"], "url");
            }

            if (access == "open" && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden)
                continue;
            throw DestinationHttp.Failure(response.StatusCode, "Box", "making a share link", body);
        }

        return null;
    }

    public async Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation) =>
        await BearerApi.SendJsonAsync(context, await BearerApi.RequestAsync(context, HttpMethod.Delete, $"{Api}/files/{stored.Id}", null, cancellation).ConfigureAwait(false),
            "Box", "removing the test file", cancellation).ConfigureAwait(false);

    public async Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var me = await BearerApi.SendJsonAsync(context, await BearerApi.RequestAsync(context, HttpMethod.Get, Api + "/users/me?fields=name,login", null, cancellation).ConfigureAwait(false),
            "Box", "reading the account", cancellation).ConfigureAwait(false);
        var name = DestinationHttp.Str(me, "name");
        var login = DestinationHttp.Str(me, "login");
        return login is null ? name ?? "a Box account" : name is null ? login : $"{name} ({login})";
    }

    internal static string Size(long bytes) => bytes.ToString(CultureInfo.InvariantCulture);
}
