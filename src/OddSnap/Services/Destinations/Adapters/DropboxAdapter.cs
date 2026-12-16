using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// Dropbox. Files up to 150 MB go up in one request; larger ones in an upload session of 16 MB
/// pieces. Dropbox renames a taken name itself. Shareable links are Dropbox shared links.
/// </summary>
public sealed class DropboxAdapter : IDestinationAdapter
{
    private const string Content = "https://content.dropboxapi.com/2";
    private const string Api = "https://api.dropboxapi.com/2";
    /// <summary>Largest file sent in one request (Dropbox allows 150 MB); smaller in tests.</summary>
    internal long SimpleLimit { get; init; } = 150L * 1024 * 1024;

    internal long ChunkSize { get; init; } = 16L * 1024 * 1024;

    /// <summary>The Dropbox-API-Arg header; JSON with every non-ASCII character escaped, as Dropbox requires.</summary>
    internal static string Arg(JsonNode node) => node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default });

    private static async Task<HttpRequestMessage> ContentRequestAsync(DestinationContext context, string endpoint, JsonNode arg, HttpContent content, CancellationToken cancellation)
    {
        var request = await BearerApi.RequestAsync(context, HttpMethod.Post, Content + endpoint, content, cancellation).ConfigureAwait(false);
        request.Headers.TryAddWithoutValidation("Dropbox-API-Arg", Arg(arg));
        return request;
    }

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var path = "/" + file.RemotePath;
        var counter = new ByteProgress(file.Length, progress);
        var commit = new JsonObject { ["path"] = path, ["mode"] = "add", ["autorename"] = true, ["mute"] = true };
        JsonNode? result;
        if (file.Length <= SimpleLimit)
        {
            result = await BearerApi.SendJsonAsync(context,
                await ContentRequestAsync(context, "/files/upload", commit, new FileSliceContent(file.LocalPath, 0, file.Length, "application/octet-stream", counter.Add), cancellation).ConfigureAwait(false),
                "Dropbox", "uploading", cancellation).ConfigureAwait(false);
        }
        else
        {
            var first = Math.Min(ChunkSize, file.Length);
            var started = await BearerApi.SendJsonAsync(context,
                await ContentRequestAsync(context, "/files/upload_session/start", new JsonObject { ["close"] = false },
                    new FileSliceContent(file.LocalPath, 0, first, "application/octet-stream", counter.Add), cancellation).ConfigureAwait(false),
                "Dropbox", "starting a large upload", cancellation).ConfigureAwait(false);
            var session = DestinationHttp.Str(started, "session_id") ?? throw new DestinationException("Dropbox didn't start the large upload.", retryable: true);
            var offset = first;
            while (file.Length - offset > ChunkSize)
            {
                await BearerApi.SendJsonAsync(context,
                    await ContentRequestAsync(context, "/files/upload_session/append_v2", new JsonObject { ["cursor"] = Cursor(session, offset), ["close"] = false },
                        new FileSliceContent(file.LocalPath, offset, ChunkSize, "application/octet-stream", counter.Add), cancellation).ConfigureAwait(false),
                    "Dropbox", "uploading", cancellation).ConfigureAwait(false);
                offset += ChunkSize;
            }

            result = await BearerApi.SendJsonAsync(context,
                await ContentRequestAsync(context, "/files/upload_session/finish", new JsonObject { ["cursor"] = Cursor(session, offset), ["commit"] = commit },
                    new FileSliceContent(file.LocalPath, offset, file.Length - offset, "application/octet-stream", counter.Add), cancellation).ConfigureAwait(false),
                "Dropbox", "finishing a large upload", cancellation).ConfigureAwait(false);
        }

        var stored = DestinationHttp.Str(result, "path_display") ?? path;
        return new DestinationStored(stored.TrimStart('/'), DestinationHttp.Str(result, "id"), WebUrl(stored));
    }

    private static JsonObject Cursor(string session, long offset) => new() { ["session_id"] = session, ["offset"] = offset };

    /// <summary>The file's page on dropbox.com, which opens for the owner.</summary>
    internal static string WebUrl(string pathDisplay)
    {
        var slash = pathDisplay.LastIndexOf('/');
        var folder = slash > 0 ? pathDisplay[..slash] : "";
        return $"https://www.dropbox.com/home{DestinationHttp.EscapePath(folder)}?preview={Uri.EscapeDataString(pathDisplay[(slash + 1)..])}";
    }

    public async Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        if (mode == DestinationLinkMode.Private)
            return stored.WebUrl;
        if (mode != DestinationLinkMode.Shareable)
            return null;
        var path = "/" + stored.RemotePath;
        using var request = await BearerApi.RequestAsync(context, HttpMethod.Post, Api + "/sharing/create_shared_link_with_settings",
            BearerApi.Json(new JsonObject { ["path"] = path }), cancellation).ConfigureAwait(false);
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return DestinationHttp.Str(DestinationHttp.TryParse(body), "url");
        if (response.StatusCode == HttpStatusCode.Conflict && body.Contains("shared_link_already_exists", StringComparison.Ordinal))
        {
            var existing = await BearerApi.SendJsonAsync(context,
                await BearerApi.RequestAsync(context, HttpMethod.Post, Api + "/sharing/list_shared_links", BearerApi.Json(new JsonObject { ["path"] = path, ["direct_only"] = true }), cancellation).ConfigureAwait(false),
                "Dropbox", "finding the share link", cancellation).ConfigureAwait(false);
            return DestinationHttp.Str(existing?["links"]?.AsArray().FirstOrDefault(), "url");
        }

        throw DestinationHttp.Failure(response.StatusCode, "Dropbox", "making a share link", body);
    }

    public async Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation) =>
        await BearerApi.SendJsonAsync(context,
            await BearerApi.RequestAsync(context, HttpMethod.Post, Api + "/files/delete_v2", BearerApi.Json(new JsonObject { ["path"] = "/" + stored.RemotePath }), cancellation).ConfigureAwait(false),
            "Dropbox", "removing the test file", cancellation).ConfigureAwait(false);

    public async Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var account = await BearerApi.SendJsonAsync(context,
            await BearerApi.RequestAsync(context, HttpMethod.Post, Api + "/users/get_current_account", null, cancellation).ConfigureAwait(false),
            "Dropbox", "reading the account", cancellation).ConfigureAwait(false);
        var name = DestinationHttp.Str(account?["name"], "display_name");
        var email = DestinationHttp.Str(account, "email");
        return email is null ? name ?? "a Dropbox account" : name is null ? email : $"{name} ({email})";
    }
}
