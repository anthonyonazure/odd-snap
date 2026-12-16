using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OddSnap.Services.Destinations;
using OddSnap.Services.Destinations.Adapters;
using OddSnap.Services.Destinations.OAuth;
using Xunit;

namespace OddSnap.Mac.Tests;

/// <summary>
/// Simulated services for the destinations that need an app registration before a real upload
/// (OneDrive for Business, SharePoint, Google Drive, Dropbox, Box) and for Nextcloud's share
/// links. A fake web answers the way each service's documentation says it does, so these prove
/// the requests and the handling of the answers, not that the real service accepts them.
/// </summary>
public sealed class DestinationAdapterTests
{
    private sealed record Seen(HttpMethod Method, Uri Uri, string Body, HttpRequestMessage Request);

    private sealed class FakeService : HttpMessageHandler
    {
        private readonly List<(Func<Seen, bool> Match, Func<Seen, HttpResponseMessage> Reply)> _routes = [];

        public List<Seen> Seen { get; } = [];

        public FakeService On(Func<Seen, bool> match, Func<Seen, HttpResponseMessage> reply)
        {
            _routes.Add((match, reply));
            return this;
        }

        public FakeService On(Func<Seen, bool> match, HttpStatusCode status, string json = "") =>
            On(match, _ => Json(status, json));

        public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body;
            if (request.Content is FileSliceContent or MultipartContent)
            {
                var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                body = request.Content is FileSliceContent ? $"<{bytes.Length} bytes>" : Encoding.UTF8.GetString(bytes);
            }
            else
            {
                body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            }

            var seen = new Seen(request.Method, request.RequestUri!, body, request);
            Seen.Add(seen);
            foreach (var (match, reply) in _routes)
            {
                if (match(seen))
                    return reply(seen);
            }

            return Json(HttpStatusCode.NotFound, """{"error":{"message":"no fake route"}}""");
        }
    }

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static string TempFile(long size)
    {
        var path = Path.Combine(Path.GetTempPath(), $"oddsnap-sim-{Guid.NewGuid():N}.png");
        var bytes = new byte[size];
        RandomNumberGenerator.Fill(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static DestinationContext Context(DestinationConnection connection, FakeService web) => new()
    {
        Connection = connection,
        Secret = _ => "",
        AccessToken = _ => Task.FromResult("token-1"),
        Http = new HttpClient(web),
    };

    private static DestinationFile FileFor(string path, string remote) => new(path, remote, "image/png", new FileInfo(path).Length);

    // ── Dropbox ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DropboxSmallUploadRenamesAndReusesAnExistingShareLink()
    {
        var web = new FakeService()
            .On(s => s.Uri.AbsolutePath == "/2/files/upload", HttpStatusCode.OK, """{"id":"id:abc","path_display":"/Shots/a (1).png"}""")
            .On(s => s.Uri.AbsolutePath == "/2/sharing/create_shared_link_with_settings", HttpStatusCode.Conflict, """{"error_summary":"shared_link_already_exists/.."}""")
            .On(s => s.Uri.AbsolutePath == "/2/sharing/list_shared_links", HttpStatusCode.OK, """{"links":[{"url":"https://www.dropbox.com/scl/fi/xyz/a.png?dl=0"}]}""")
            .On(s => s.Uri.AbsolutePath == "/2/files/delete_v2", HttpStatusCode.OK, "{}");
        var context = Context(DestinationCatalog.NewConnection(DestinationKind.Dropbox), web);
        var path = TempFile(2000);
        try
        {
            var adapter = new DropboxAdapter();
            var stored = await adapter.UploadAsync(context, FileFor(path, "Shots/a.png"), null, Ct);
            Assert.Equal("Shots/a (1).png", stored.RemotePath);
            var arg = JsonNode.Parse(string.Join("", web.Seen[0].Request.Headers.GetValues("Dropbox-API-Arg")))!;
            Assert.Equal("/Shots/a.png", (string?)arg["path"]);
            Assert.Equal("add", (string?)arg["mode"]);
            Assert.True((bool)arg["autorename"]!);
            Assert.Equal("Bearer token-1", web.Seen[0].Request.Headers.Authorization!.ToString());
            Assert.Equal("https://www.dropbox.com/scl/fi/xyz/a.png?dl=0", await adapter.LinkAsync(context, stored, DestinationLinkMode.Shareable, Ct));
            Assert.StartsWith("https://www.dropbox.com/home/Shots?preview=", await adapter.LinkAsync(context, stored, DestinationLinkMode.Private, Ct));
            await adapter.DeleteAsync(context, stored, Ct);
            Assert.Contains("\"path\":\"/Shots/a (1).png\"", web.Seen[^1].Body);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DropboxLargeUploadUsesASessionWithMatchingOffsets()
    {
        var web = new FakeService()
            .On(s => s.Uri.AbsolutePath == "/2/files/upload_session/start", HttpStatusCode.OK, """{"session_id":"s1"}""")
            .On(s => s.Uri.AbsolutePath == "/2/files/upload_session/append_v2", HttpStatusCode.OK, "null")
            .On(s => s.Uri.AbsolutePath == "/2/files/upload_session/finish", HttpStatusCode.OK, """{"id":"id:big","path_display":"/Shots/big.png"}""");
        var context = Context(DestinationCatalog.NewConnection(DestinationKind.Dropbox), web);
        var path = TempFile(2500);
        try
        {
            var stored = await new DropboxAdapter { SimpleLimit = 1000, ChunkSize = 1000 }.UploadAsync(context, FileFor(path, "Shots/big.png"), null, Ct);
            Assert.Equal("Shots/big.png", stored.RemotePath);
            Assert.Equal(["/2/files/upload_session/start", "/2/files/upload_session/append_v2", "/2/files/upload_session/finish"], web.Seen.Select(s => s.Uri.AbsolutePath));
            Assert.Equal(["<1000 bytes>", "<1000 bytes>", "<500 bytes>"], web.Seen.Select(s => s.Body));
            var finish = JsonNode.Parse(string.Join("", web.Seen[2].Request.Headers.GetValues("Dropbox-API-Arg")))!;
            Assert.Equal(2000, (long)finish["cursor"]!["offset"]!);
            Assert.Equal("/Shots/big.png", (string?)finish["commit"]!["path"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── Box ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task BoxReusesAFolderThatExistsAndRetriesATakenName()
    {
        var uploads = 0;
        var web = new FakeService()
            .On(s => s.Uri.AbsolutePath == "/2.0/folders" && s.Body.Contains("\"Shots\""), HttpStatusCode.Conflict,
                """{"code":"item_name_in_use","context_info":{"conflicts":[{"type":"folder","id":"777","name":"Shots"}]}}""")
            .On(s => s.Uri.Host == "upload.box.com" && s.Uri.AbsolutePath == "/api/2.0/files/content", s => ++uploads == 1
                ? FakeService.Json(HttpStatusCode.Conflict, """{"code":"item_name_in_use"}""")
                : FakeService.Json(HttpStatusCode.Created, """{"entries":[{"type":"file","id":"9001","name":"a-2.png"}]}"""))
            .On(s => s.Method == HttpMethod.Put && s.Uri.AbsolutePath == "/2.0/files/9001" && s.Body.Contains("\"open\""), HttpStatusCode.Forbidden, """{"code":"access_denied_insufficient_permissions"}""")
            .On(s => s.Method == HttpMethod.Put && s.Uri.AbsolutePath == "/2.0/files/9001", HttpStatusCode.OK, """{"shared_link":{"url":"https://app.box.com/s/company-link"}}""");
        var context = Context(DestinationCatalog.NewConnection(DestinationKind.Box), web);
        var path = TempFile(3000);
        try
        {
            var adapter = new BoxAdapter();
            var stored = await adapter.UploadAsync(context, FileFor(path, "Shots/a.png"), null, Ct);
            Assert.Equal("Shots/a-2.png", stored.RemotePath);
            Assert.Equal("9001", stored.Id);
            var lastUpload = web.Seen.Last(s => s.Uri.Host == "upload.box.com");
            Assert.Contains("\"name\":\"a-2.png\"", lastUpload.Body);
            Assert.Contains("\"id\":\"777\"", lastUpload.Body);
            Assert.Equal("https://app.box.com/s/company-link", await adapter.LinkAsync(context, stored, DestinationLinkMode.Shareable, Ct));
            Assert.Contains(context.Notes, n => n.Contains("company", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task BoxChunkedUploadSendsDigestsAndWaitsForTheCommit()
    {
        var commits = 0;
        var web = new FakeService()
            .On(s => s.Uri.AbsolutePath == "/api/2.0/files/upload_sessions" && s.Method == HttpMethod.Post, HttpStatusCode.Created, """{"id":"sess","part_size":1000,"total_parts":3}""")
            .On(s => s.Uri.AbsolutePath == "/api/2.0/files/upload_sessions/sess" && s.Method == HttpMethod.Put, s =>
                FakeService.Json(HttpStatusCode.OK, new JsonObject { ["part"] = new JsonObject { ["part_id"] = "p" + s.Request.Content!.Headers.ContentRange!.From, ["offset"] = s.Request.Content.Headers.ContentRange.From } }.ToJsonString()))
            .On(s => s.Uri.AbsolutePath == "/api/2.0/files/upload_sessions/sess/commit", s =>
            {
                var response = FakeService.Json(++commits == 1 ? HttpStatusCode.Accepted : HttpStatusCode.Created,
                    commits == 1 ? "" : """{"entries":[{"type":"file","id":"55","name":"big.png"}]}""");
                if (commits == 1)
                    response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return response;
            });
        var connection = DestinationCatalog.NewConnection(DestinationKind.Box);
        connection.Folder = "";
        var context = Context(connection, web);
        var path = TempFile(2600);
        try
        {
            var stored = await new BoxAdapter { SimpleLimit = 100 }.UploadAsync(context, FileFor(path, "big.png"), null, Ct);
            Assert.Equal("55", stored.Id);
            var parts = web.Seen.Where(s => s.Method == HttpMethod.Put).ToList();
            Assert.Equal(3, parts.Count);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal("sha=" + Convert.ToBase64String(SHA1.HashData(bytes.AsSpan(0, 1000))), string.Join("", parts[0].Request.Headers.GetValues("Digest")));
            var commit = web.Seen.Last();
            Assert.Equal("sha=" + Convert.ToBase64String(SHA1.HashData(bytes)), string.Join("", commit.Request.Headers.GetValues("Digest")));
            Assert.Equal(3, JsonNode.Parse(commit.Body)!["parts"]!.AsArray().Count);
            Assert.Equal(2, commits);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── Google Drive ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task GoogleDriveMakesTheFolderThenSharesTheFile()
    {
        var web = new FakeService()
            .On(s => s.Method == HttpMethod.Get && s.Uri.AbsolutePath == "/drive/v3/files", HttpStatusCode.OK, """{"files":[]}""")
            .On(s => s.Method == HttpMethod.Post && s.Uri.AbsolutePath == "/drive/v3/files", HttpStatusCode.OK, """{"id":"folder-1"}""")
            .On(s => s.Uri.AbsolutePath == "/upload/drive/v3/files", HttpStatusCode.OK, """{"id":"file-1","name":"a.png","webViewLink":"https://drive.google.com/file/d/file-1/view"}""")
            .On(s => s.Uri.AbsolutePath == "/drive/v3/files/file-1/permissions", HttpStatusCode.OK, """{"id":"anyoneWithLink"}""");
        var connection = DestinationCatalog.NewConnection(DestinationKind.GoogleDrive);
        var context = Context(connection, web);
        var path = TempFile(1500);
        try
        {
            var adapter = new GoogleDriveAdapter();
            var stored = await adapter.UploadAsync(context, FileFor(path, "Team's/a.png"), null, Ct);
            Assert.Equal("file-1", stored.Id);
            Assert.Contains("name = 'Team\\'s'", Uri.UnescapeDataString(web.Seen[0].Uri.Query));
            Assert.Contains("\"parents\":[\"root\"]", web.Seen[1].Body);
            Assert.Contains("\"parents\":[\"folder-1\"]", web.Seen[2].Body);
            Assert.Contains("uploadType=multipart", web.Seen[2].Uri.Query);
            Assert.Equal("https://drive.google.com/file/d/file-1/view", await adapter.LinkAsync(context, stored, DestinationLinkMode.Shareable, Ct));
            Assert.Contains("\"type\":\"anyone\"", web.Seen[^1].Body);
            Assert.Contains("\"role\":\"reader\"", web.Seen[^1].Body);
        }
        finally
        {
            File.Delete(path);
            GoogleDriveAdapter.ForgetFolders(connection.Id);
        }
    }

    [Fact]
    public async Task GoogleDriveRemovesAFileByItsPath()
    {
        var web = new FakeService()
            .On(s => s.Method == HttpMethod.Get && Uri.UnescapeDataString(s.Uri.Query).Contains("name = 'OddSnap-test'", StringComparison.Ordinal), HttpStatusCode.OK, """{"files":[{"id":"folder-9"}]}""")
            .On(s => s.Method == HttpMethod.Get && Uri.UnescapeDataString(s.Uri.Query).Contains("name = 'a.png'", StringComparison.Ordinal), HttpStatusCode.OK, """{"files":[{"id":"file-9"}]}""")
            .On(s => s.Method == HttpMethod.Delete && s.Uri.AbsolutePath == "/drive/v3/files/file-9", HttpStatusCode.NoContent, "");
        var connection = DestinationCatalog.NewConnection(DestinationKind.GoogleDrive);
        await new GoogleDriveAdapter().DeleteAsync(Context(connection, web), new DestinationStored("OddSnap-test/a.png"), Ct);
        var folderQuery = Uri.UnescapeDataString(web.Seen[0].Uri.Query);
        Assert.Contains("'root' in parents", folderQuery);
        Assert.Contains("mimeType = 'application/vnd.google-apps.folder'", folderQuery);
        Assert.Contains("'folder-9' in parents", Uri.UnescapeDataString(web.Seen[1].Uri.Query));
        Assert.DoesNotContain("mimeType", Uri.UnescapeDataString(web.Seen[1].Uri.Query));
        Assert.Equal(HttpMethod.Delete, web.Seen[^1].Method);
    }

    [Fact]
    public async Task GoogleDriveResumesFromWhereGoogleSaysItStopped()
    {
        var pieces = 0;
        var web = new FakeService()
            .On(s => s.Uri.Query.Contains("uploadType=resumable", StringComparison.Ordinal), s =>
            {
                var response = FakeService.Json(HttpStatusCode.OK, "");
                response.Headers.Location = new Uri("https://www.googleapis.com/upload/drive/v3/files?upload_id=u1");
                return response;
            })
            .On(s => s.Uri.Query.Contains("upload_id=u1", StringComparison.Ordinal), s =>
            {
                pieces++;
                if (pieces == 1)
                {
                    // Google kept only the first 600 bytes of the first piece.
                    var partial = new HttpResponseMessage((HttpStatusCode)308);
                    partial.Headers.TryAddWithoutValidation("Range", "bytes=0-599");
                    return partial;
                }

                var range = s.Request.Content!.Headers.ContentRange!;
                return range.To + 1 == range.Length
                    ? FakeService.Json(HttpStatusCode.OK, """{"id":"big-1","webViewLink":"https://drive.google.com/file/d/big-1/view"}""")
                    : new HttpResponseMessage((HttpStatusCode)308);
            });
        var connection = DestinationCatalog.NewConnection(DestinationKind.GoogleDrive);
        connection.Folder = "";
        var context = Context(connection, web);
        var path = TempFile(2000);
        try
        {
            var stored = await new GoogleDriveAdapter { SimpleLimit = 100, ChunkSize = 1000 }.UploadAsync(context, FileFor(path, "big.png"), null, Ct);
            Assert.Equal("big-1", stored.Id);
            var ranges = web.Seen.Where(s => s.Uri.Query.Contains("upload_id", StringComparison.Ordinal)).Select(s => s.Request.Content!.Headers.ContentRange!.ToString()).ToList();
            Assert.Equal(["bytes 0-999/2000", "bytes 600-1599/2000", "bytes 1600-1999/2000"], ranges);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── SharePoint and OneDrive for Business ─────────────────────────────────────

    [Fact]
    public async Task SharePointFindsTheLibraryByNameAndUploadsIntoIt()
    {
        var web = new FakeService()
            .On(s => s.Uri.AbsolutePath == "/v1.0/sites/contoso.sharepoint.com:/sites/Team", HttpStatusCode.OK, """{"id":"site-1","displayName":"Team"}""")
            .On(s => s.Uri.AbsolutePath == "/v1.0/sites/site-1/drives", HttpStatusCode.OK,
                """{"value":[{"id":"drive-docs","name":"Documents","webUrl":"https://contoso.sharepoint.com/sites/Team/Shared%20Documents"},{"id":"drive-shots","name":"Screenshots","webUrl":"https://contoso.sharepoint.com/sites/Team/Screenshots"}]}""")
            .On(s => s.Method == HttpMethod.Put && s.Uri.AbsolutePath.StartsWith("/v1.0/drives/drive-shots/root:/", StringComparison.Ordinal), HttpStatusCode.Created,
                """{"id":"item-9","name":"a.png","webUrl":"https://contoso.sharepoint.com/sites/Team/Screenshots/a.png","parentReference":{"driveId":"drive-shots"}}""");
        var connection = DestinationCatalog.NewConnection(DestinationKind.SharePoint);
        connection.Set("siteUrl", "https://contoso.sharepoint.com/sites/Team");
        connection.Set("library", "screenshots");
        var context = Context(connection, web);
        var path = TempFile(1000);
        try
        {
            var adapter = new GraphDriveAdapter();
            var stored = await adapter.UploadAsync(context, FileFor(path, "2026/a.png"), null, Ct);
            Assert.Equal("item-9", stored.Id);
            Assert.Equal("drive-shots", stored.Extra);
            Assert.EndsWith("/root:/2026/a.png:/content", web.Seen[^1].Uri.AbsolutePath);
            Assert.Contains("conflictBehavior=rename", Uri.UnescapeDataString(web.Seen[^1].Uri.Query));
            Assert.Equal("https://contoso.sharepoint.com/sites/Team/Screenshots/a.png", await adapter.LinkAsync(context, stored, DestinationLinkMode.Private, Ct));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OneDriveForBusinessUsesTheSignedInPersonsDriveAndSaysWhenLinksAreLimited()
    {
        var web = new FakeService()
            .On(s => s.Method == HttpMethod.Put && s.Uri.AbsolutePath.StartsWith("/v1.0/me/drive/root:/", StringComparison.Ordinal), HttpStatusCode.Created,
                """{"id":"item-1","name":"a.png","webUrl":"https://contoso-my.sharepoint.com/a.png","parentReference":{"driveId":"me-drive"}}""")
            .On(s => s.Uri.AbsolutePath.EndsWith("/createLink", StringComparison.Ordinal) && s.Body.Contains("anonymous", StringComparison.Ordinal), HttpStatusCode.Forbidden, """{"error":{"message":"Sharing is disabled"}}""")
            .On(s => s.Uri.AbsolutePath.EndsWith("/createLink", StringComparison.Ordinal), HttpStatusCode.OK, """{"link":{"webUrl":"https://contoso-my.sharepoint.com/:i:/g/org"}}""");
        var context = Context(DestinationCatalog.NewConnection(DestinationKind.OneDriveBusiness), web);
        var path = TempFile(800);
        try
        {
            var adapter = new GraphDriveAdapter();
            var stored = await adapter.UploadAsync(context, FileFor(path, "OddSnap/a.png"), null, Ct);
            Assert.Equal("https://contoso-my.sharepoint.com/:i:/g/org", await adapter.LinkAsync(context, stored, DestinationLinkMode.Shareable, Ct));
            Assert.Contains(context.Notes, n => n.Contains("organisation", StringComparison.Ordinal));
            Assert.Equal("/v1.0/drives/me-drive/items/item-1/createLink", web.Seen[^1].Uri.AbsolutePath);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── Nextcloud ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NextcloudMakesFoldersUploadsAndCreatesAPublicShare()
    {
        var web = new FakeService()
            .On(s => s.Method.Method == "MKCOL" && s.Uri.AbsolutePath.EndsWith("/OddSnap/", StringComparison.Ordinal), HttpStatusCode.MethodNotAllowed)
            .On(s => s.Method.Method == "MKCOL", HttpStatusCode.Created)
            .On(s => s.Method == HttpMethod.Head, HttpStatusCode.NotFound)
            .On(s => s.Method == HttpMethod.Put, HttpStatusCode.Created)
            .On(s => s.Uri.AbsolutePath == "/ocs/v2.php/apps/files_sharing/api/v1/shares", HttpStatusCode.OK,
                """{"ocs":{"meta":{"status":"ok"},"data":{"url":"https://cloud.example.com/s/AbC123"}}}""");
        var connection = DestinationCatalog.NewConnection(DestinationKind.WebDav);
        connection.Set("url", "https://cloud.example.com/remote.php/dav/files/anthony/");
        connection.Set("username", "anthony");
        var secrets = new Dictionary<string, string> { ["password"] = "placeholder" };
        var context = new DestinationContext { Connection = connection, Secret = k => secrets.GetValueOrDefault(k, ""), Http = new HttpClient(web) };
        var path = TempFile(500);
        try
        {
            var adapter = new WebDavAdapter();
            var stored = await adapter.UploadAsync(context, FileFor(path, "OddSnap/2026/a.png"), null, Ct);
            Assert.Equal("OddSnap/2026/a.png", stored.RemotePath);
            Assert.Equal("https://cloud.example.com/s/AbC123", await adapter.LinkAsync(context, stored, DestinationLinkMode.Shareable, Ct));
            var share = web.Seen[^1];
            Assert.Contains("path=%2FOddSnap%2F2026%2Fa.png", share.Body);
            Assert.Contains("shareType=3", share.Body);
            Assert.Equal("true", string.Join("", share.Request.Headers.GetValues("OCS-APIRequest")));
            Assert.Equal("Basic", share.Request.Headers.Authorization!.Scheme);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── Browser sign-in, end to end with a fake browser ──────────────────────────

    public static TheoryData<string> Providers => new() { "microsoft-work", "google", "dropbox", "box" };

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task BrowserSignInCompletesWithPkceAndKeepsTheRenewableSignIn(string providerId)
    {
        var provider = new[] { OAuthProviders.MicrosoftWork, OAuthProviders.Google, OAuthProviders.Dropbox, OAuthProviders.Box }.Single(p => p.Id == providerId);
        string? verifier = null;
        var web = new FakeService().On(s => s.Uri.AbsoluteUri == provider.TokenUrl, s =>
        {
            verifier = System.Web.HttpUtility.ParseQueryString(s.Body)["code_verifier"];
            return FakeService.Json(HttpStatusCode.OK, """{"access_token":"a1","refresh_token":"r1","expires_in":3600}""");
        });
        string? challenge = null;
        string? redirect = null;

        // The "browser": reads the authorize URL, then calls the redirect address with a code, as the service would.
        void Browser(string url)
        {
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
            challenge = query["code_challenge"];
            redirect = query["redirect_uri"];
            Assert.Equal("S256", query["code_challenge_method"]);
            Assert.Equal("code", query["response_type"]);
            _ = Task.Run(async () =>
            {
                using var browser = new HttpClient();
                await browser.GetStringAsync($"{redirect}/?code=the-code&state={Uri.EscapeDataString(query["state"]!)}");
            });
        }

        var tokens = await OAuthSignIn.SignInAsync(provider, new OAuthSignIn.App("client-1", provider.SecretRequired ? "secret-1" : null), Browser, Ct, new HttpClient(web));
        Assert.Equal("r1", tokens.RefreshToken);
        Assert.Equal(challenge, OAuthSignIn.CodeChallenge(verifier!));
        Assert.StartsWith($"http://{provider.RedirectHost}:", redirect);
        if (provider.FixedPorts.Count > 0)
            Assert.Contains(new Uri(redirect!).Port, provider.FixedPorts);
        var form = System.Web.HttpUtility.ParseQueryString(web.Seen.Single().Body);
        Assert.Equal("the-code", form["code"]);
        Assert.Equal(redirect, form["redirect_uri"]);
        Assert.Equal(provider.SecretRequired ? "secret-1" : null, form["client_secret"]);
    }

    [Fact]
    public async Task AForgedBrowserAnswerIsRefused()
    {
        var web = new FakeService();
        void Browser(string url)
        {
            var redirect = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["redirect_uri"];
            _ = Task.Run(async () =>
            {
                using var browser = new HttpClient();
                await browser.GetStringAsync($"{redirect}/?code=stolen&state=not-the-state");
            });
        }

        var error = await Assert.ThrowsAsync<DestinationException>(() => OAuthSignIn.SignInAsync(OAuthProviders.MicrosoftPersonal, new OAuthSignIn.App("client-1", null), Browser, Ct, new HttpClient(web)));
        Assert.Contains("didn't belong", error.Message);
        Assert.Empty(web.Seen);
    }
}
