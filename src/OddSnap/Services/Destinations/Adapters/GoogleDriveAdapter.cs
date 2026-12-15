using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// Google Drive. OddSnap asks only for drive.file, so it sees just the files and folders it made:
/// the folder path is found or made from the top of My Drive. Small files go up in one request,
/// larger ones as a resumable upload in 8 MB pieces.
/// </summary>
public sealed class GoogleDriveAdapter : IDestinationAdapter
{
    private const string Api = "https://www.googleapis.com/drive/v3";
    private const string Upload = "https://www.googleapis.com/upload/drive/v3";
    private const string FolderType = "application/vnd.google-apps.folder";
    /// <summary>Largest file sent in one request; larger ones go resumable. Smaller in tests.</summary>
    internal long SimpleLimit { get; init; } = 5L * 1024 * 1024;

    /// <summary>Resumable pieces must be multiples of 256 KiB.</summary>
    internal long ChunkSize { get; init; } = 8L * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, string> Folders = new();

    private static async Task<string> FolderIdAsync(DestinationContext context, string folderPath, CancellationToken cancellation)
    {
        var parent = "root";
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

            var query = $"name = '{Quote(segment)}' and mimeType = '{FolderType}' and '{Quote(parent)}' in parents and trashed = false";
            var found = await BearerApi.SendJsonAsync(context,
                await BearerApi.RequestAsync(context, HttpMethod.Get, $"{Api}/files?q={Uri.EscapeDataString(query)}&fields=files(id)&pageSize=1&spaces=drive", null, cancellation).ConfigureAwait(false),
                "Google Drive", "finding the folder", cancellation).ConfigureAwait(false);
            var id = DestinationHttp.Str(found?["files"]?.AsArray().FirstOrDefault(), "id");
            if (id is null)
            {
                var made = await BearerApi.SendJsonAsync(context,
                    await BearerApi.RequestAsync(context, HttpMethod.Post, $"{Api}/files?fields=id",
                        BearerApi.Json(new JsonObject { ["name"] = segment, ["mimeType"] = FolderType, ["parents"] = new JsonArray(parent) }), cancellation).ConfigureAwait(false),
                    "Google Drive", $"making the folder {built}", cancellation).ConfigureAwait(false);
                id = DestinationHttp.Str(made, "id") ?? throw new DestinationException("Google Drive didn't make the folder.", retryable: true);
            }

            Folders[cacheKey] = id;
            parent = id;
        }

        return parent;
    }

    private static string Quote(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var parent = await FolderIdAsync(context, file.FolderPath, cancellation).ConfigureAwait(false);
        var metadata = new JsonObject { ["name"] = file.FileName, ["parents"] = new JsonArray(parent) };
        var counter = new ByteProgress(file.Length, progress);
        JsonNode? result;
        if (file.Length <= SimpleLimit)
        {
            var content = new MultipartContent("related", "oddsnap-" + Guid.NewGuid().ToString("N"))
            {
                new StringContent(metadata.ToJsonString(), Encoding.UTF8, "application/json"),
                new FileSliceContent(file.LocalPath, 0, file.Length, file.ContentType, counter.Add),
            };
            result = await BearerApi.SendJsonAsync(context,
                await BearerApi.RequestAsync(context, HttpMethod.Post, $"{Upload}/files?uploadType=multipart&fields=id,name,webViewLink", content, cancellation).ConfigureAwait(false),
                "Google Drive", "uploading", cancellation).ConfigureAwait(false);
        }
        else
        {
            var start = await BearerApi.RequestAsync(context, HttpMethod.Post, $"{Upload}/files?uploadType=resumable&fields=id,name,webViewLink", BearerApi.Json(metadata), cancellation).ConfigureAwait(false);
            start.Headers.TryAddWithoutValidation("X-Upload-Content-Type", file.ContentType);
            start.Headers.TryAddWithoutValidation("X-Upload-Content-Length", file.Length.ToString(CultureInfo.InvariantCulture));
            Uri session;
            using (start)
            {
                using var response = await DestinationHttp.SendAsync(start, cancellation, context.Http).ConfigureAwait(false);
                await DestinationHttp.EnsureSuccessAsync(response, "Google Drive", "starting a large upload", cancellation).ConfigureAwait(false);
                session = response.Headers.Location ?? throw new DestinationException("Google Drive didn't start the large upload.", retryable: true);
            }

            result = null;
            for (long offset = 0; offset < file.Length;)
            {
                var length = Math.Min(ChunkSize, file.Length - offset);
                using var request = new HttpRequestMessage(HttpMethod.Put, session) { Content = new FileSliceContent(file.LocalPath, offset, length, file.ContentType, counter.Add) };
                request.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, file.Length);
                using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
                if ((int)response.StatusCode == 308)
                {
                    var next = response.Headers.TryGetValues("Range", out var ranges) && ranges.First().Split('-') is { Length: 2 } parts && long.TryParse(parts[1], out var last) ? last + 1 : offset + length;
                    counter.Rewind(offset + length - next);
                    offset = next;
                    continue;
                }

                var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw DestinationHttp.Failure(response.StatusCode, "Google Drive", "uploading", body);
                result = DestinationHttp.TryParse(body);
                offset += length;
            }
        }

        var id = DestinationHttp.Str(result, "id") ?? throw new DestinationException("Google Drive didn't confirm the upload.", retryable: true);
        return new DestinationStored(file.RemotePath, id, DestinationHttp.Str(result, "webViewLink") ?? $"https://drive.google.com/file/d/{id}/view");
    }

    public async Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        if (mode == DestinationLinkMode.Private)
            return stored.WebUrl;
        if (mode != DestinationLinkMode.Shareable)
            return null;
        await BearerApi.SendJsonAsync(context,
            await BearerApi.RequestAsync(context, HttpMethod.Post, $"{Api}/files/{stored.Id}/permissions", BearerApi.Json(new JsonObject { ["role"] = "reader", ["type"] = "anyone" }), cancellation).ConfigureAwait(false),
            "Google Drive", "making a share link", cancellation).ConfigureAwait(false);
        return stored.WebUrl;
    }

    public async Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var id = string.IsNullOrEmpty(stored.Id) ? await IdForPathAsync(context, stored.RemotePath, cancellation).ConfigureAwait(false) : stored.Id;
        await BearerApi.SendJsonAsync(context, await BearerApi.RequestAsync(context, HttpMethod.Delete, $"{Api}/files/{Uri.EscapeDataString(id)}", null, cancellation).ConfigureAwait(false),
            "Google Drive", "removing the file", cancellation).ConfigureAwait(false);
        if (string.IsNullOrEmpty(stored.Id))
            ForgetFolders(context.Connection.Id); // the path may have been a folder OddSnap remembered
    }

    /// <summary>The ID of the file or folder at <paramref name="remotePath"/> (Drive has no paths, so it walks the names), without making anything.</summary>
    private static async Task<string> IdForPathAsync(DestinationContext context, string remotePath, CancellationToken cancellation)
    {
        var segments = remotePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new DestinationException("Google Drive needs the path of the file to remove.");
        var parent = "root";
        for (var i = 0; i < segments.Length; i++)
        {
            var last = i == segments.Length - 1;
            var query = $"name = '{Quote(segments[i])}' and '{Quote(parent)}' in parents and trashed = false" + (last ? "" : $" and mimeType = '{FolderType}'");
            var found = await BearerApi.SendJsonAsync(context,
                await BearerApi.RequestAsync(context, HttpMethod.Get, $"{Api}/files?q={Uri.EscapeDataString(query)}&fields=files(id)&pageSize=1&spaces=drive", null, cancellation).ConfigureAwait(false),
                "Google Drive", "finding the file", cancellation).ConfigureAwait(false);
            parent = DestinationHttp.Str(found?["files"]?.AsArray().FirstOrDefault(), "id")
                ?? throw new DestinationException($"Google Drive has nothing at {remotePath} that OddSnap can see.");
        }

        return parent;
    }

    public async Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var about = await BearerApi.SendJsonAsync(context, await BearerApi.RequestAsync(context, HttpMethod.Get, $"{Api}/about?fields=user(displayName,emailAddress)", null, cancellation).ConfigureAwait(false),
            "Google Drive", "reading the account", cancellation).ConfigureAwait(false);
        var name = DestinationHttp.Str(about?["user"], "displayName");
        var email = DestinationHttp.Str(about?["user"], "emailAddress");
        return email is null ? name ?? "a Google account" : name is null ? email : $"{name} ({email})";
    }

    internal static void ForgetFolders(string connectionId)
    {
        foreach (var key in Folders.Keys.Where(k => k.StartsWith(connectionId + "|", StringComparison.Ordinal)))
            Folders.TryRemove(key, out _);
    }

    internal static bool IsNotFound(HttpStatusCode status) => status == HttpStatusCode.NotFound;
}
