using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// WebDAV servers, including Nextcloud and ownCloud. Folders are made as needed, a taken name
/// gets "-2", and on Nextcloud or ownCloud a shareable link is a public share made through the
/// server's sharing API (a private link is the file's own page for people signed in).
/// </summary>
public sealed class WebDavAdapter : IDestinationAdapter
{
    private const string Service = "The WebDAV server";

    internal sealed record Target(Uri BaseUri, string User, string Password, bool Nextcloud)
    {
        public Uri FileUri(string path) => new(BaseUri, DestinationHttp.EscapePath(path));

        public Uri FolderUri(string path) => new(BaseUri, DestinationHttp.EscapePath(path) + "/");
    }

    internal static Target Resolve(DestinationContext context)
    {
        var uri = DestinationHttp.ParseAddress(context.Value("url"), "WebDAV address");
        if (!uri.AbsoluteUri.EndsWith('/'))
            uri = new Uri(uri.AbsoluteUri + "/");
        var nextcloud = !context.Value("nextcloud").Equals("false", StringComparison.OrdinalIgnoreCase);
        return new Target(uri, context.Required("username", "User name"), context.RequiredSecret("password", "Password"), nextcloud);
    }

    private static HttpRequestMessage Request(Target target, HttpMethod method, Uri uri, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{target.User}:{target.Password}")));
        return request;
    }

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var target = Resolve(context);
        await EnsureFoldersAsync(context, target, file.FolderPath, cancellation).ConfigureAwait(false);
        var path = file.RemotePath;
        for (var attempt = 2; attempt <= 51; attempt++)
        {
            using var head = Request(target, HttpMethod.Head, target.FileUri(path));
            using var response = await DestinationHttp.SendAsync(head, cancellation, context.Http).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                break;
            if (!response.IsSuccessStatusCode)
                throw DestinationHttp.Failure(response.StatusCode, Service, "checking the folder", "");
            path = DestinationNaming.WithSuffix(file.RemotePath, attempt);
        }

        var counter = new ByteProgress(file.Length, progress);
        using (var put = Request(target, HttpMethod.Put, target.FileUri(path), new FileSliceContent(file.LocalPath, 0, file.Length, file.ContentType, counter.Add)))
        {
            using var response = await DestinationHttp.SendAsync(put, cancellation, context.Http).ConfigureAwait(false);
            await DestinationHttp.EnsureSuccessAsync(response, Service, "uploading", cancellation).ConfigureAwait(false);
        }

        return new DestinationStored(path, null, target.FileUri(path).AbsoluteUri);
    }

    private static async Task EnsureFoldersAsync(DestinationContext context, Target target, string folder, CancellationToken cancellation)
    {
        var built = "";
        foreach (var segment in folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            built = built.Length == 0 ? segment : built + "/" + segment;
            using var request = Request(target, new HttpMethod("MKCOL"), target.FolderUri(built));
            using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
            // 201 made it; 405 means it is already there.
            if (response.StatusCode is HttpStatusCode.Created or HttpStatusCode.MethodNotAllowed || response.IsSuccessStatusCode || (int)response.StatusCode is >= 300 and < 400)
                continue;
            await DestinationHttp.EnsureSuccessAsync(response, Service, $"making the folder {built}", cancellation).ConfigureAwait(false);
        }
    }

    public async Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        var target = Resolve(context);
        if (mode == DestinationLinkMode.Shareable && context.Value("publicBaseUrl") is { Length: > 0 } publicBase)
            return DestinationHttp.ParseAddress(publicBase, "public address").AbsoluteUri.TrimEnd('/') + "/" + DestinationHttp.EscapePath(RelativeToFolder(context.Connection.Folder, stored.RemotePath));
        if (mode == DestinationLinkMode.Shareable)
            return target.Nextcloud ? await ShareAsync(context, target, stored.RemotePath, cancellation).ConfigureAwait(false) : null;
        if (mode == DestinationLinkMode.Private)
            return target.Nextcloud ? await PrivateLinkAsync(context, target, stored.RemotePath, cancellation).ConfigureAwait(false) ?? stored.WebUrl : stored.WebUrl;
        return null;
    }

    internal static string RelativeToFolder(string folder, string path)
    {
        var prefix = DestinationNaming.Join(folder);
        return prefix.Length > 0 && path.StartsWith(prefix + "/", StringComparison.Ordinal) ? path[(prefix.Length + 1)..] : path;
    }

    /// <summary>The server's root and the file's path as Nextcloud's sharing API names it, from a .../remote.php/dav/files/USER/ or .../remote.php/webdav/ address.</summary>
    internal static (Uri Root, string SharePath)? NextcloudPaths(Target target, string path)
    {
        var basePath = target.BaseUri.AbsolutePath;
        var remote = basePath.IndexOf("/remote.php/", StringComparison.Ordinal);
        if (remote < 0)
            return null;
        var root = new UriBuilder(target.BaseUri) { Path = basePath[..remote] + "/", Query = "" }.Uri;
        var after = Uri.UnescapeDataString(basePath[(remote + "/remote.php/".Length)..]);
        string inside;
        if (after.StartsWith("dav/files/", StringComparison.Ordinal))
        {
            var rest = after["dav/files/".Length..];
            var slash = rest.IndexOf('/');
            inside = slash >= 0 ? rest[(slash + 1)..] : "";
        }
        else if (after.StartsWith("webdav", StringComparison.Ordinal))
        {
            inside = after["webdav".Length..];
        }
        else
        {
            return null;
        }

        return (root, "/" + DestinationNaming.Join(inside, path));
    }

    private static async Task<string?> ShareAsync(DestinationContext context, Target target, string path, CancellationToken cancellation)
    {
        if (NextcloudPaths(target, path) is not { } paths)
            throw new DestinationException("This doesn't look like a Nextcloud or ownCloud address (no /remote.php/ in it). Turn off share links, or set a public address.");
        var api = new Uri(paths.Root, "ocs/v2.php/apps/files_sharing/api/v1/shares?format=json");
        using var request = Request(target, HttpMethod.Post, api, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["path"] = paths.SharePath,
            ["shareType"] = "3",
            ["permissions"] = "1",
        }));
        request.Headers.TryAddWithoutValidation("OCS-APIRequest", "true");
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw DestinationHttp.Failure(response.StatusCode, "Nextcloud", "making a share link", body);
        var node = DestinationHttp.TryParse(body);
        return DestinationHttp.Str(node?["ocs"]?["data"], "url") ?? throw new DestinationException("Nextcloud didn't return a share link. " + (DestinationHttp.Str(node?["ocs"]?["meta"], "message") ?? ""));
    }

    /// <summary>Nextcloud's own link to a file (…/f/ID), which opens it for people signed in.</summary>
    private static async Task<string?> PrivateLinkAsync(DestinationContext context, Target target, string path, CancellationToken cancellation)
    {
        if (NextcloudPaths(target, path) is not { } paths)
            return null;
        const string query = "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\" xmlns:oc=\"http://owncloud.org/ns\"><d:prop><oc:fileid/></d:prop></d:propfind>";
        using var request = Request(target, new HttpMethod("PROPFIND"), target.FileUri(path), new StringContent(query, Encoding.UTF8, "application/xml"));
        request.Headers.TryAddWithoutValidation("Depth", "0");
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;
        var body = await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false);
        try
        {
            var id = XDocument.Parse(body).Descendants().FirstOrDefault(e => e.Name.LocalName == "fileid")?.Value;
            return string.IsNullOrWhiteSpace(id) ? null : new Uri(paths.Root, "f/" + id.Trim()).AbsoluteUri;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    public async Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var target = Resolve(context);
        using var request = Request(target, HttpMethod.Delete, target.FileUri(stored.RemotePath));
        using var response = await DestinationHttp.SendAsync(request, cancellation, context.Http).ConfigureAwait(false);
        await DestinationHttp.EnsureSuccessAsync(response, Service, "removing the test file", cancellation).ConfigureAwait(false);
    }

    public Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var target = Resolve(context);
        return Task.FromResult($"{target.User} on {target.BaseUri.Host}");
    }
}
