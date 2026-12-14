using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// OneDrive (personal and for Business) and SharePoint document libraries, which all go through
/// Microsoft Graph's drive API. Up to 4 MB goes up in one request; anything larger uses an
/// upload session in 3.2 MB pieces, which is what keeps long recordings working. A taken name is
/// renamed by OneDrive itself. Shareable links fall back to "people in your organisation" when
/// the organisation forbids anyone-with-the-link sharing.
/// </summary>
public sealed class GraphDriveAdapter : IDestinationAdapter
{
    private const string Graph = "https://graph.microsoft.com/v1.0";
    internal const long DefaultSessionChunk = 10 * 320 * 1024;

    /// <summary>Largest file sent in one request (Microsoft suggests 4 MB); smaller in tests.</summary>
    internal long SimpleLimit { get; init; } = 4L * 1024 * 1024;

    /// <summary>Upload session pieces must be multiples of 320 KiB; ten of them is Microsoft's suggested size.</summary>
    internal long SessionChunk { get; init; } = DefaultSessionChunk;

    private static readonly ConcurrentDictionary<string, string> SharePointDrives = new();

    private static string ServiceName(DestinationConnection connection) =>
        connection.Kind == DestinationKind.SharePoint ? "SharePoint" : "OneDrive";

    /// <summary>The drive's base address: the signed-in person's own drive, or a SharePoint library.</summary>
    private static async Task<string> DriveAsync(DestinationContext context, CancellationToken cancellation)
    {
        if (context.Connection.Kind != DestinationKind.SharePoint)
            return Graph + "/me/drive";

        var site = DestinationHttp.ParseAddress(context.Value("siteUrl"), "site address");
        var library = context.Value("library");
        var cacheKey = $"{context.Connection.Id}|{site.AbsoluteUri}|{library}";
        if (SharePointDrives.TryGetValue(cacheKey, out var cached))
            return cached;

        var sitePath = site.AbsolutePath.TrimEnd('/');
        var siteUrl = sitePath.Length == 0 ? $"{Graph}/sites/{site.Host}" : $"{Graph}/sites/{site.Host}:{sitePath}";
        var siteNode = await BearerApi.SendJsonAsync(context, await BearerApi.RequestAsync(context, HttpMethod.Get, siteUrl + "?$select=id,displayName", null, cancellation).ConfigureAwait(false),
            "SharePoint", "finding the site", cancellation).ConfigureAwait(false);
        var siteId = DestinationHttp.Str(siteNode, "id") ?? throw new DestinationException("SharePoint didn't return the site.");
        var drives = await BearerApi.SendJsonAsync(context, await BearerApi.RequestAsync(context, HttpMethod.Get, $"{Graph}/sites/{siteId}/drives?$select=id,name,webUrl", null, cancellation).ConfigureAwait(false),
            "SharePoint", "listing the site's libraries", cancellation).ConfigureAwait(false);
        var all = drives?["value"]?.AsArray().Where(d => d is not null).ToList() ?? [];
        var match = library.Length == 0
            ? all.FirstOrDefault()
            : all.FirstOrDefault(d => string.Equals(DestinationHttp.Str(d, "name"), library, StringComparison.OrdinalIgnoreCase))
              ?? all.FirstOrDefault(d => (DestinationHttp.Str(d, "webUrl") ?? "").TrimEnd('/').EndsWith("/" + Uri.EscapeDataString(library), StringComparison.OrdinalIgnoreCase));
        var driveId = DestinationHttp.Str(match, "id") ?? throw new DestinationException(
            $"The site has no library called {library}. It has: {string.Join(", ", all.Select(d => DestinationHttp.Str(d, "name")).Where(n => n is not null))}.");
        var drive = $"{Graph}/drives/{driveId}";
        SharePointDrives[cacheKey] = drive;
        return drive;
    }

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var service = ServiceName(context.Connection);
        var drive = await DriveAsync(context, cancellation).ConfigureAwait(false);
        var item = $"{drive}/root:/{DestinationHttp.EscapePath(file.RemotePath)}:";
        var counter = new ByteProgress(file.Length, progress);
        JsonNode? result;
        if (file.Length <= SimpleLimit)
        {
            var request = await BearerApi.RequestAsync(context, HttpMethod.Put, item + "/content?@microsoft.graph.conflictBehavior=rename",
                new FileSliceContent(file.LocalPath, 0, file.Length, file.ContentType, counter.Add), cancellation).ConfigureAwait(false);
            result = await BearerApi.SendJsonAsync(context, request, service, "uploading", cancellation).ConfigureAwait(false);
        }
        else
        {
            result = await SessionAsync(context, service, item, file, counter, cancellation).ConfigureAwait(false);
        }

        var id = DestinationHttp.Str(result, "id") ?? throw new DestinationException($"{service} didn't confirm the upload.", retryable: true);
        var driveId = DestinationHttp.Str(result?["parentReference"], "driveId");
        var name = DestinationHttp.Str(result, "name") ?? file.FileName;
        var path = file.FolderPath.Length == 0 ? name : file.FolderPath + "/" + name;
        return new DestinationStored(path, id, DestinationHttp.Str(result, "webUrl")) { Extra = driveId };
    }

    private async Task<JsonNode?> SessionAsync(DestinationContext context, string service, string item, DestinationFile file, ByteProgress counter, CancellationToken cancellation)
    {
        var start = await BearerApi.RequestAsync(context, HttpMethod.Post, item + "/createUploadSession",
            BearerApi.Json(new JsonObject { ["item"] = new JsonObject { ["@microsoft.graph.conflictBehavior"] = "rename" } }), cancellation).ConfigureAwait(false);
        var session = await BearerApi.SendJsonAsync(context, start, service, "starting a large upload", cancellation).ConfigureAwait(false);
        var uploadUrl = DestinationHttp.Str(session, "uploadUrl") ?? throw new DestinationException($"{service} didn't start the large upload.", retryable: true);
        try
        {
            for (long offset = 0; offset < file.Length;)
            {
                var length = Math.Min(SessionChunk, file.Length - offset);
                JsonNode? reply = null;
                for (var attempt = 1; ; attempt++)
                {
                    long sent = 0;
                    try
                    {
                        // The upload address carries its own permission; Microsoft asks that no Authorization header be sent to it.
                        using var request = new HttpRequestMessage(HttpMethod.Put, uploadUrl)
                        {
                            Content = new FileSliceContent(file.LocalPath, offset, length, "application/octet-stream", n =>
                            {
                                sent += n;
                                counter.Add(n);
                            }),
                        };
                        request.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, file.Length);
                        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
                        var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                            throw DestinationHttp.Failure(response.StatusCode, service, "uploading", body);
                        reply = DestinationHttp.TryParse(body);
                        break;
                    }
                    catch (DestinationException ex) when (ex.Retryable && attempt < 3 && !cancellation.IsCancellationRequested)
                    {
                        counter.Rewind(sent);
                        await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellation).ConfigureAwait(false);
                    }
                }

                if (DestinationHttp.Str(reply, "id") is not null)
                    return reply;
                offset += length;
            }

            throw new DestinationException($"{service} took every piece but didn't confirm the file.", retryable: true);
        }
        catch
        {
            try
            {
                using var cancel = new HttpRequestMessage(HttpMethod.Delete, uploadUrl);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var _ = await context.Http.SendAsync(cancel, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
            }

            throw;
        }
    }

    private static string ItemUrl(DestinationStored stored) =>
        stored.Extra is { Length: > 0 } driveId ? $"{Graph}/drives/{driveId}/items/{stored.Id}" : $"{Graph}/me/drive/items/{stored.Id}";

    /// <summary>The item's address: by ID when known, otherwise by its path in the drive.</summary>
    private static async Task<string> ItemUrlAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation) =>
        stored.Id is { Length: > 0 } ? ItemUrl(stored) : $"{await DriveAsync(context, cancellation).ConfigureAwait(false)}/root:/{DestinationHttp.EscapePath(stored.RemotePath)}";

    public async Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        if (mode == DestinationLinkMode.Private)
            return stored.WebUrl;
        if (mode != DestinationLinkMode.Shareable)
            return null;

        var service = ServiceName(context.Connection);
        foreach (var scope in context.Connection.Kind == DestinationKind.OneDrivePersonal ? ["anonymous"] : new[] { "anonymous", "organization" })
        {
            var request = await BearerApi.RequestAsync(context, HttpMethod.Post, ItemUrl(stored) + "/createLink",
                BearerApi.Json(new JsonObject { ["type"] = "view", ["scope"] = scope }), cancellation).ConfigureAwait(false);
            using (request)
            {
                using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
                var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    if (scope == "organization")
                        context.Notes.Add("Your organisation doesn't allow anyone-with-the-link sharing, so the link works for people in your organisation.");
                    return DestinationHttp.Str(DestinationHttp.TryParse(body)?["link"], "webUrl") ?? throw new DestinationException($"{service} made a link but didn't return it.");
                }
                // An organisation that forbids anyone links answers 403 (or 400 invalidRequest); try a link for its own people.
                if (scope == "anonymous" && response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.NotFound && context.Connection.Kind != DestinationKind.OneDrivePersonal)
                {
                    AppDiagnostics.LogInfo("destinations.graph", "Anyone links are not allowed here; making a link for people in the organisation.");
                    continue;
                }

                throw DestinationHttp.Failure(response.StatusCode, service, "making a share link", body);
            }
        }

        return null;
    }

    public async Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var request = await BearerApi.RequestAsync(context, HttpMethod.Delete, await ItemUrlAsync(context, stored, cancellation).ConfigureAwait(false), null, cancellation).ConfigureAwait(false);
        await BearerApi.SendJsonAsync(context, request, ServiceName(context.Connection), "removing the test file", cancellation).ConfigureAwait(false);
    }

    public async Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var me = await BearerApi.SendJsonAsync(context, await BearerApi.RequestAsync(context, HttpMethod.Get, Graph + "/me?$select=displayName,userPrincipalName,mail", null, cancellation).ConfigureAwait(false),
            "Microsoft", "reading the account", cancellation).ConfigureAwait(false);
        var name = DestinationHttp.Str(me, "displayName");
        var email = DestinationHttp.Str(me, "mail") ?? DestinationHttp.Str(me, "userPrincipalName");
        var who = (name, email) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"{name} ({email})",
            ({ Length: > 0 }, _) => name,
            (_, { Length: > 0 }) => email,
            _ => "a Microsoft account",
        };
        if (context.Connection.Kind == DestinationKind.SharePoint)
        {
            await DriveAsync(context, cancellation).ConfigureAwait(false);
            return $"{who}, library {(context.Value("library") is { Length: > 0 } l ? l : "Documents")} on {context.Value("siteUrl")}";
        }

        return who;
    }
}
