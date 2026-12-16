using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OddSnap.Services.Destinations;
using OddSnap.Services.Destinations.Adapters;
using OddSnap.Services.Destinations.OAuth;
using Xunit;

namespace OddSnap.Mac.Tests;

/// <summary>The shared cloud destination layer, checked without the network (a fake web handler answers instead).</summary>
public sealed class DestinationTests
{
    /// <summary>Answers each request with the first rule that matches, and keeps what was sent.</summary>
    private sealed class FakeWeb : HttpMessageHandler
    {
        private readonly List<(Func<HttpRequestMessage, bool> Match, Func<HttpRequestMessage, HttpResponseMessage> Reply)> _rules = [];

        public List<(HttpRequestMessage Request, string Body)> Sent { get; } = [];

        public FakeWeb On(Func<HttpRequestMessage, bool> match, HttpStatusCode status, string body = "", Action<HttpResponseMessage>? extra = null)
        {
            _rules.Add((match, _ =>
            {
                var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                extra?.Invoke(response);
                return response;
            }
            ));
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : request.Content is FileSliceContent ? "<file>" : await request.Content.ReadAsStringAsync(cancellationToken);
            if (request.Content is FileSliceContent slice)
                await slice.CopyToAsync(Stream.Null, cancellationToken);
            Sent.Add((request, body));
            foreach (var (match, reply) in _rules)
            {
                if (match(request))
                    return reply(request);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private static string TempFile(long size, string extension = ".png")
    {
        var path = Path.Combine(Path.GetTempPath(), $"oddsnap-dest-{Guid.NewGuid():N}{extension}");
        var bytes = new byte[size];
        RandomNumberGenerator.Fill(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // ── Signatures ──────────────────────────────────────────────────────────────

    [Fact]
    public void SigV4HeaderSignatureMatchesAmazonsPublishedExample()
    {
        // "GET Bucket Lifecycle" from the AWS Signature Version 4 examples for S3.
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://examplebucket.s3.amazonaws.com/?lifecycle");
        AwsSigV4.Sign(request, new AwsSigV4.Credentials("AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", "us-east-1"),
            AwsSigV4.EmptyPayloadHash, new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero));
        var authorization = string.Join("", request.Headers.GetValues("Authorization"));
        Assert.EndsWith("Signature=fea454ca298b7da1c68078a5d1bdbfbbe0d65c699e0f91ac7a200a0136783543", authorization);
        Assert.Contains("SignedHeaders=host;x-amz-content-sha256;x-amz-date", authorization);
    }

    [Fact]
    public void SigV4PresignedLinkMatchesAmazonsPublishedExample()
    {
        var link = AwsSigV4.Presign(new Uri("https://examplebucket.s3.amazonaws.com/test.txt"),
            new AwsSigV4.Credentials("AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", "us-east-1"),
            TimeSpan.FromSeconds(86400), new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero));
        Assert.EndsWith("X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", link);
    }

    [Fact]
    public void PresignedLinksNeverLastLongerThanSevenDays()
    {
        var link = AwsSigV4.Presign(new Uri("https://b.s3.amazonaws.com/k"), new AwsSigV4.Credentials("id", "secret", "us-east-1"), TimeSpan.FromDays(30), Now);
        Assert.Contains("X-Amz-Expires=604800", link);
    }

    [Fact]
    public void GoogleSignedUrlVerifiesWithTheServiceAccountKey()
    {
        using var rsa = RSA.Create(2048);
        var account = new GoogleCloudStorageAdapter.ServiceAccount("bot@project.iam.gserviceaccount.com", rsa.ExportPkcs8PrivateKeyPem(), "https://oauth2.googleapis.com/token");
        var target = new GoogleCloudStorageAdapter.Target(new Uri("https://storage.googleapis.com"), "shots", account);
        var link = new Uri(GoogleCloudStorageAdapter.SignedUrl(target, "a b/c.png", TimeSpan.FromDays(3), Now));
        Assert.Equal("/shots/a%20b/c.png", link.AbsolutePath);
        var query = System.Web.HttpUtility.ParseQueryString(link.Query);
        Assert.Equal("259200", query["X-Goog-Expires"]);
        Assert.Equal("bot@project.iam.gserviceaccount.com/20261214/auto/storage/goog4_request", query["X-Goog-Credential"]);

        // The JWT a service account sends for its token must verify with the same key.
        var jwt = GoogleCloudStorageAdapter.Assertion(account, Now).Split('.');
        var signature = Convert.FromBase64String(jwt[2].Replace('-', '+').Replace('_', '/').PadRight((jwt[2].Length + 3) / 4 * 4, '='));
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes(jwt[0] + "." + jwt[1]), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    /// <summary>
    /// Google's own V4 signing conformance vectors (googleapis/conformance-tests, storage/v1:
    /// v4_signatures.json and test_service_account.not-a-test.json). Runs when
    /// ODDSNAP_IT_GCS_VECTORS names a folder holding both; the key file is not kept in this repo.
    /// </summary>
    [Fact]
    public void GoogleSignedUrlsMatchGooglesPublishedVectors()
    {
        var folder = Environment.GetEnvironmentVariable("ODDSNAP_IT_GCS_VECTORS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder) || !File.Exists(Path.Combine(folder, "v4_signatures.json")), "ODDSNAP_IT_GCS_VECTORS is not set.");
        var account = GoogleCloudStorageAdapter.ParseKey(File.ReadAllText(Path.Combine(folder!, "test_service_account.not-a-test.json")));
        var vectors = JsonNode.Parse(File.ReadAllText(Path.Combine(folder!, "v4_signatures.json")))!["signingV4Tests"]!.AsArray();
        var checkedCount = 0;
        foreach (var vector in vectors)
        {
            var description = (string)vector!["description"]!;
            if (description is not ("Simple GET" or "Vary expiration and timestamp" or "Vary bucket and object" or "Forward Slashes should not be stripped"))
                continue;
            var target = new GoogleCloudStorageAdapter.Target(new Uri("https://storage.googleapis.com"), (string)vector["bucket"]!, account);
            var url = GoogleCloudStorageAdapter.SignedUrl(target, (string)vector["object"]!,
                TimeSpan.FromSeconds((int)vector["expiration"]!), DateTimeOffset.Parse((string)vector["timestamp"]!, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal((string)vector["expectedUrl"]!, url);
            checkedCount++;
        }

        Assert.Equal(4, checkedCount);
    }

    [Fact]
    public void AzureShareableLinkIsReadOnlyAndNeverTheConnectionsOwnSas()
    {
        var target = new AzureBlobAdapter.Target(new Uri("https://acct.blob.core.windows.net/shots"), "acct", "shots", RandomNumberGenerator.GetBytes(64), null);
        var link = new Uri(AzureBlobAdapter.ReadOnlySas(target, "2026/a.png", Now.AddDays(7)));
        var query = System.Web.HttpUtility.ParseQueryString(link.Query);
        Assert.Equal("r", query["sp"]);
        Assert.Equal("b", query["sr"]);
        Assert.Equal("2026-12-21T09:00:00Z", query["se"]);
        Assert.Equal("/shots/2026/a.png", link.AbsolutePath);
    }

    [Fact]
    public async Task AzureSasConnectionGivesNoShareableLinkWithoutAPublicAddress()
    {
        var connection = DestinationCatalog.NewConnection(DestinationKind.AzureBlob);
        connection.Set("auth", "sas");
        connection.LinkMode = DestinationLinkMode.Shareable;
        var secrets = new InMemoryDestinationSecretStore();
        secrets.Set(DestinationSecretKeys.For(connection.Id, "sasUrl"), "https://acct.blob.core.windows.net/shots?sv=2022-11-02&sp=racw&sig=placeholder");
        var context = new DestinationUploader(secrets).ContextFor(connection);
        var link = await new AzureBlobAdapter().LinkAsync(context, new DestinationStored("a.png"), DestinationLinkMode.Shareable, TestContext.Current.CancellationToken);
        Assert.Null(link);
        var privateLink = await new AzureBlobAdapter().LinkAsync(context, new DestinationStored("a.png"), DestinationLinkMode.Private, TestContext.Current.CancellationToken);
        Assert.Equal("https://acct.blob.core.windows.net/shots/a.png", privateLink);
    }

    // ── Naming, folders and the saved file ──────────────────────────────────────

    [Theory]
    [InlineData("", "/tmp/shot 1.png", "shot 1.png")]
    [InlineData("{year}/{month}/{name}", "/tmp/shot.png", "2026/12/shot.png")]
    [InlineData("team-{name}", "/tmp/clip.mp4", "team-clip.mp4")]
    [InlineData("../{name}", "/tmp/clip.gif", "clip.gif")]
    [InlineData("{name}.png", "/tmp/a.png", "a.png")]
    public void RemoteNamesFollowThePattern(string pattern, string local, string expected)
    {
        var name = DestinationNaming.RemoteName(pattern, local);
        if (pattern.Contains("{year}", StringComparison.Ordinal))
            expected = expected.Replace("2026/12", $"{DateTime.Now:yyyy}/{DateTime.Now:MM}", StringComparison.Ordinal);
        Assert.Equal(expected, name);
    }

    [Fact]
    public void SuffixesKeepTheFolderAndExtension() =>
        Assert.Equal("a/b/shot-3.png", DestinationNaming.WithSuffix("a/b/shot.png", 3));

    [Fact]
    public void SavedConnectionsNeverHoldSecrets()
    {
        var folder = Path.Combine(Path.GetTempPath(), "oddsnap-dest-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new DestinationStore(Path.Combine(folder, "destinations.json"));
            var connection = DestinationCatalog.NewConnection(DestinationKind.S3, "Team bucket");
            connection.Set("bucket", "shots");
            // Even if a secret value lands in Values by mistake, it is not written.
            connection.Values["secretAccessKey"] = "should-not-be-saved";
            connection.Values[DestinationSecretKeys.RefreshToken] = "should-not-be-saved";
            store.Save(new DestinationSettings { Connections = [connection] });
            var text = File.ReadAllText(store.FilePath);
            Assert.DoesNotContain("should-not-be-saved", text);
            var loaded = store.Load();
            Assert.Equal("Team bucket", loaded.Connections.Single().Name);
            Assert.Equal("shots", loaded.Connections.Single().Get("bucket"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void EveryKindHasAnAdapterAndAName()
    {
        foreach (var kind in Enum.GetValues<DestinationKind>())
        {
            Assert.NotNull(DestinationCatalog.Adapter(kind));
            Assert.False(string.IsNullOrWhiteSpace(DestinationCatalog.Info(kind).Name));
        }
    }

    [Fact]
    public void MissingSaysWhatToFillInOrToSignIn()
    {
        var s3 = DestinationCatalog.NewConnection(DestinationKind.S3);
        Assert.Equal("fill in Bucket", DestinationCatalog.Missing(s3, _ => false, signedIn: false));
        s3.Set("bucket", "shots");
        Assert.Equal("fill in Access key ID", DestinationCatalog.Missing(s3, _ => false, signedIn: false));
        Assert.Null(DestinationCatalog.Missing(s3, _ => true, signedIn: false));

        var drive = DestinationCatalog.NewConnection(DestinationKind.GoogleDrive);
        Assert.Equal("sign in", DestinationCatalog.Missing(drive, _ => false, signedIn: false));
        Assert.Null(DestinationCatalog.Missing(drive, _ => false, signedIn: true));
    }

    [Fact]
    public async Task FailuresNeverRepeatASecret()
    {
        // A mistyped SAS URL, and a SAS URL for a host that can't be reached: neither message may contain the signature.
        var connection = DestinationCatalog.NewConnection(DestinationKind.AzureBlob);
        connection.Set("auth", "sas");
        connection.Set("container", "shots");
        var secrets = new InMemoryDestinationSecretStore();
        var uploader = new DestinationUploader(secrets, new HttpClient(new FakeWeb()));
        var path = TempFile(10);
        try
        {
            foreach (var sas in new[] { "not a url sig=placeholdersecret", "https://acct.blob.core.windows.net/shots?sv=1&sig=placeholdersecret" })
            {
                secrets.Set(DestinationSecretKeys.For(connection.Id, "sasUrl"), sas);
                var result = await uploader.UploadAsync(connection, path, null, null, TestContext.Current.CancellationToken);
                Assert.False(result.Success);
                Assert.DoesNotContain("placeholdersecret", result.Error);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheEarlierOneDriveSignInBecomesAConnectionWithoutChangingWhatUploadsOnItsOwn()
    {
        var made = AppController.LegacyOneDriveConnection("refresh-1", "Anthony (a@example.com)", "/Shots/", []);
        Assert.NotNull(made);
        Assert.Equal(DestinationKind.OneDrivePersonal, made!.Kind);
        Assert.Equal("Shots", made.Folder);
        Assert.Equal("Anthony (a@example.com)", made.Account);
        Assert.False(made.Automatic);
        Assert.Equal(DestinationLinkMode.Shareable, made.LinkMode);
        Assert.Null(AppController.LegacyOneDriveConnection(null, null, null, []));
        Assert.Null(AppController.LegacyOneDriveConnection("refresh-1", null, null, [DestinationCatalog.NewConnection(DestinationKind.OneDrivePersonal)]));
        Assert.Equal("OddSnap", AppController.LegacyOneDriveConnection("refresh-1", null, " ", [])!.Folder);
    }

    [Fact]
    public void PlainHttpIsOnlyAllowedOnThisComputer()
    {
        Assert.True(DestinationHttp.IsAllowed(new Uri("http://127.0.0.1:9000")));
        Assert.True(DestinationHttp.IsAllowed(new Uri("http://localhost:8081/")));
        Assert.False(DestinationHttp.IsAllowed(new Uri("http://files.example.com/")));
        Assert.Throws<DestinationException>(() => DestinationHttp.ParseAddress("http://10.0.0.5:9000", "service address"));
        Assert.Equal("https://s3.example.com/", DestinationHttp.ParseAddress("s3.example.com", "service address").AbsoluteUri);
    }

    // ── Uploading: retries, renewals, and the local file ─────────────────────────

    private sealed class ScriptedAdapter(Queue<Exception?> failures) : IDestinationAdapter
    {
        public int Uploads { get; private set; }

        public Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
        {
            Uploads++;
            if (failures.Count > 0 && failures.Dequeue() is { } failure)
                throw failure;
            progress?.Report(1);
            return Task.FromResult(new DestinationStored(file.RemotePath, "id-1"));
        }

        public Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation) =>
            Task.FromResult<string?>(mode == DestinationLinkMode.None ? null : "https://example.com/" + stored.RemotePath);

        public Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation) => Task.CompletedTask;

        public Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation) => Task.FromResult("fake");
    }

    private static (DestinationUploader Uploader, DestinationConnection Connection) LocalFolderWith(IDestinationAdapter adapter)
    {
        var connection = DestinationCatalog.NewConnection(DestinationKind.LocalFolder);
        connection.Set("path", "/tmp");
        return (new DestinationUploader(new InMemoryDestinationSecretStore(), now: () => Now, adapters: _ => adapter), connection);
    }

    [Fact]
    public async Task ADroppedConnectionIsRetriedAndTheFileIsLeftAlone()
    {
        var path = TempFile(1000);
        try
        {
            var before = File.ReadAllBytes(path);
            var adapter = new ScriptedAdapter(new Queue<Exception?>([new DestinationException("busy", retryable: true)]));
            var (uploader, connection) = LocalFolderWith(adapter);
            var result = await uploader.UploadAsync(connection, path, null, null, TestContext.Current.CancellationToken);
            Assert.True(result.Success, result.Error);
            Assert.Equal(2, adapter.Uploads);
            Assert.Equal(before, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ARefusalThatSettingsMustFixIsNotRetriedAndKeepsTheFile()
    {
        var path = TempFile(1000);
        try
        {
            var adapter = new ScriptedAdapter(new Queue<Exception?>([new DestinationException("The bucket doesn't exist.")]));
            var (uploader, connection) = LocalFolderWith(adapter);
            var result = await uploader.UploadAsync(connection, path, null, null, TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.False(result.CanRetry);
            Assert.Equal("The bucket doesn't exist.", result.Error);
            Assert.Equal(1, adapter.Uploads);
            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LinkModeNoneCopiesNothing()
    {
        var path = TempFile(10);
        try
        {
            var (uploader, connection) = LocalFolderWith(new ScriptedAdapter(new Queue<Exception?>()));
            connection.LinkMode = DestinationLinkMode.None;
            var result = await uploader.UploadAsync(connection, path, null, null, TestContext.Current.CancellationToken);
            Assert.True(result.Success);
            Assert.Null(result.Link);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AMissingFileFailsWithoutCallingTheService()
    {
        var adapter = new ScriptedAdapter(new Queue<Exception?>());
        var (uploader, connection) = LocalFolderWith(adapter);
        var result = await uploader.UploadAsync(connection, "/tmp/does-not-exist-" + Guid.NewGuid() + ".png", null, null, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal(0, adapter.Uploads);
    }

    // ── Browser sign-in ─────────────────────────────────────────────────────────

    [Fact]
    public void AuthorizeUrlUsesPkceAndTheServicesOwnParameters()
    {
        var url = OAuthSignIn.AuthorizeUrl(OAuthProviders.Dropbox, "app-id", "http://localhost:53682", "state1", "challenge1");
        Assert.StartsWith("https://www.dropbox.com/oauth2/authorize?", url);
        Assert.Contains("code_challenge=challenge1", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("token_access_type=offline", url);
        Assert.Contains("redirect_uri=http%3A%2F%2Flocalhost%3A53682", url);
        Assert.Equal(OAuthSignIn.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes("verifier"))), OAuthSignIn.CodeChallenge("verifier"));
    }

    [Fact]
    public async Task TokensRenewAndTheNewestRenewableSignInIsKept()
    {
        var web = new FakeWeb().On(r => r.RequestUri!.AbsoluteUri == OAuthProviders.Box.TokenUrl, HttpStatusCode.OK,
            """{"access_token":"access-2","refresh_token":"refresh-2","expires_in":3600}""");
        var secrets = new InMemoryDestinationSecretStore();
        var connection = DestinationCatalog.NewConnection(DestinationKind.Box);
        connection.Set(OAuthTokenService.ClientIdField, "box-app");
        secrets.Set(DestinationSecretKeys.For(connection.Id, OAuthTokenService.ClientSecretField), "box-secret");
        secrets.Set(DestinationSecretKeys.For(connection.Id, DestinationSecretKeys.RefreshToken), "refresh-1");
        var tokens = new OAuthTokenService(secrets, new HttpClient(web), () => Now);

        Assert.Equal("access-2", await tokens.AccessTokenAsync(connection, TestContext.Current.CancellationToken));
        Assert.Equal("refresh-2", secrets.Get(DestinationSecretKeys.For(connection.Id, DestinationSecretKeys.RefreshToken)));
        Assert.Contains("client_secret=box-secret", web.Sent.Single().Body);
        // Cached until it nears its end.
        Assert.Equal("access-2", await tokens.AccessTokenAsync(connection, TestContext.Current.CancellationToken));
        Assert.Single(web.Sent);
    }

    [Fact]
    public async Task ARevokedSignInSignsOutAndSaysToSignInAgain()
    {
        var web = new FakeWeb().On(_ => true, HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"expired"}""");
        var secrets = new InMemoryDestinationSecretStore();
        var connection = DestinationCatalog.NewConnection(DestinationKind.OneDrivePersonal, "Home OneDrive");
        secrets.Set(DestinationSecretKeys.For(connection.Id, DestinationSecretKeys.RefreshToken), "old");
        var tokens = new OAuthTokenService(secrets, new HttpClient(web), () => Now);
        var error = await Assert.ThrowsAsync<DestinationException>(() => tokens.AccessTokenAsync(connection, TestContext.Current.CancellationToken));
        Assert.Contains("sign in again", error.Message);
        Assert.False(tokens.IsSignedIn(connection));
    }

    [Fact]
    public async Task LoopbackReceiverAnswersTheBrowserAndIgnoresOtherRequests()
    {
        using var receiver = LoopbackReceiver.Start([]);
        var waiting = receiver.WaitAsync(TestContext.Current.CancellationToken);
        using (var favicon = new TcpClient())
        {
            await favicon.ConnectAsync(IPAddress.Loopback, receiver.Port, TestContext.Current.CancellationToken);
            await favicon.GetStream().WriteAsync(Encoding.ASCII.GetBytes("GET /favicon.ico HTTP/1.1\r\nHost: localhost\r\n\r\n"), TestContext.Current.CancellationToken);
            var reply = new byte[64];
            var read = await favicon.GetStream().ReadAsync(reply, TestContext.Current.CancellationToken);
            Assert.StartsWith("HTTP/1.1 404", Encoding.ASCII.GetString(reply, 0, read));
        }

        using var browser = new TcpClient();
        await browser.ConnectAsync(IPAddress.Loopback, receiver.Port, TestContext.Current.CancellationToken);
        await browser.GetStream().WriteAsync(Encoding.ASCII.GetBytes("GET /?code=abc&state=xyz HTTP/1.1\r\nHost: localhost\r\n\r\n"), TestContext.Current.CancellationToken);
        var answer = await waiting;
        Assert.Equal("abc", answer.Query["code"]);
        Assert.Equal("xyz", answer.Query["state"]);
        await answer.ReplyAsync("done");
    }

    // ── OneDrive and SharePoint through Microsoft Graph ──────────────────────────

    private static (DestinationContext Context, FakeWeb Web) GraphContext(DestinationKind kind)
    {
        var web = new FakeWeb();
        var connection = DestinationCatalog.NewConnection(kind);
        connection.Folder = "Shots";
        return (new DestinationContext
        {
            Connection = connection,
            Secret = _ => "",
            AccessToken = _ => Task.FromResult("token"),
            Http = new HttpClient(web),
            Now = () => Now,
        }, web);
    }

    [Fact]
    public async Task LargeOneDriveUploadsGoInPiecesWithoutTheSignInHeader()
    {
        var (context, web) = GraphContext(DestinationKind.OneDrivePersonal);
        var path = TempFile(GraphDriveAdapter.DefaultSessionChunk * 2 + 1000);
        try
        {
            web.On(r => r.RequestUri!.AbsoluteUri.EndsWith(":/createUploadSession", StringComparison.Ordinal), HttpStatusCode.OK, """{"uploadUrl":"https://upload.example.com/session"}""");
            var pieces = 0;
            web.On(r => r.RequestUri!.Host == "upload.example.com" && ++pieces < 3, HttpStatusCode.Accepted, """{"nextExpectedRanges":["0-"]}""");
            web.On(r => r.RequestUri!.Host == "upload.example.com", HttpStatusCode.Created, """{"id":"item-1","name":"a.png","webUrl":"https://onedrive.live.com/a","parentReference":{"driveId":"d1"}}""");
            var file = new DestinationFile(path, "Shots/a.png", "image/png", new FileInfo(path).Length);
            var stored = await new GraphDriveAdapter().UploadAsync(context, file, null, TestContext.Current.CancellationToken);
            Assert.Equal("item-1", stored.Id);
            var chunks = web.Sent.Where(s => s.Request.RequestUri!.Host == "upload.example.com").ToList();
            Assert.Equal(3, chunks.Count);
            Assert.All(chunks, c => Assert.Null(c.Request.Headers.Authorization));
            Assert.Equal($"bytes 0-{GraphDriveAdapter.DefaultSessionChunk - 1}/{file.Length}", chunks[0].Request.Content!.Headers.ContentRange!.ToString());
            Assert.Contains("conflictBehavior", web.Sent[0].Body);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task WorkAccountsFallBackToAnOrganisationLinkWhenAnyoneLinksAreBlocked()
    {
        var (context, web) = GraphContext(DestinationKind.OneDriveBusiness);
        web.On(r => r.Content is not null && r.Content.ReadAsStringAsync().Result.Contains("anonymous", StringComparison.Ordinal), HttpStatusCode.Forbidden, """{"error":{"message":"Sharing is restricted"}}""");
        web.On(r => r.RequestUri!.AbsoluteUri.EndsWith("/createLink", StringComparison.Ordinal), HttpStatusCode.OK, """{"link":{"webUrl":"https://contoso.sharepoint.com/:i:/r/org-link"}}""");
        var link = await new GraphDriveAdapter().LinkAsync(context, new DestinationStored("Shots/a.png", "item-1") { Extra = "d1" }, DestinationLinkMode.Shareable, TestContext.Current.CancellationToken);
        Assert.Equal("https://contoso.sharepoint.com/:i:/r/org-link", link);
        Assert.Contains("organization", web.Sent.Last().Body);
    }

    [Fact]
    public void DropboxArgumentHeaderEscapesNonAsciiNames()
    {
        var arg = DropboxAdapter.Arg(new JsonObject { ["path"] = "/Shots/Café.png" });
        Assert.DoesNotContain("é", arg);
        Assert.Contains("\\u00E9", arg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NextcloudSharePathsComeFromTheWebDavAddress()
    {
        var target = new WebDavAdapter.Target(new Uri("https://cloud.example.com/remote.php/dav/files/anthony/"), "anthony", "pw", true);
        var paths = WebDavAdapter.NextcloudPaths(target, "OddSnap/a.png")!.Value;
        Assert.Equal("https://cloud.example.com/", paths.Root.AbsoluteUri);
        Assert.Equal("/OddSnap/a.png", paths.SharePath);
    }

    [Fact]
    public void SftpFingerprintsMatchInEitherForm()
    {
        var key = RandomNumberGenerator.GetBytes(51);
        var hash = SHA256.HashData(key);
        Assert.True(SftpAdapter.Matches(SftpAdapter.Fingerprint(key), key));
        Assert.True(SftpAdapter.Matches(Convert.ToHexString(hash), key));
        Assert.False(SftpAdapter.Matches(SftpAdapter.Fingerprint(RandomNumberGenerator.GetBytes(51)), key));
    }

    [Fact]
    public void S3PartsStayWithinTheTenThousandPartLimit()
    {
        Assert.Equal(S3Adapter.MinimumPartSize, S3Adapter.PartSize(100L * 1024 * 1024));
        var huge = 500L * 1024 * 1024 * 1024;
        Assert.True(huge / S3Adapter.PartSize(huge) < 10_000);
    }

    // ── Built-in apps and build-time secrets ─────────────────────────────────────

    [Fact]
    public void WorkAccountsSignInThroughTheSameMicrosoftAppAsPersonalOnes()
    {
        Assert.Equal(OAuthProviders.MicrosoftClientId, OAuthProviders.MicrosoftPersonal.ResolveApp(null, null).ClientId);
        Assert.Equal(OAuthProviders.MicrosoftClientId, OAuthProviders.MicrosoftWork.ResolveApp(null, null).ClientId);
        Assert.Contains("/organizations/", OAuthProviders.MicrosoftWork.AuthorizeUrl, StringComparison.Ordinal);
        Assert.Contains("/consumers/", OAuthProviders.MicrosoftPersonal.AuthorizeUrl, StringComparison.Ordinal);
        Assert.Null(OAuthProviders.MicrosoftWork.Unavailable(OAuthProviders.MicrosoftWork.ResolveApp(null, null), ownApp: false));
    }

    [Fact]
    public void ABuildWithoutTheAppSecretSaysPlainlyThatSignInIsUnavailable()
    {
        var google = OAuthProviders.Google with { BuiltInClientId = "built-in.apps.googleusercontent.com", SecretRequired = true, BuiltInSecretName = "ODDSNAP_TEST_SECRET_NEVER_SET" };
        var app = google.ResolveApp(null, null);
        Assert.Equal("built-in.apps.googleusercontent.com", app.ClientId);
        Assert.Null(app.ClientSecret);
        var why = google.Unavailable(app, ownApp: false);
        Assert.Contains("isn't available in this build", why, StringComparison.Ordinal);

        // A secret typed for the connection never pairs with OddSnap's own app ID.
        Assert.Null(google.ResolveApp(null, "typed").ClientSecret);
    }

    [Fact]
    public void TheBuildSecretIsUsedWithTheBuiltInAppAndYourOwnAppUsesYourOwn()
    {
        const string name = "ODDSNAP_TEST_SECRET_FOR_BUILT_IN_APP";
        Environment.SetEnvironmentVariable(name, "build-secret");
        try
        {
            var google = OAuthProviders.Google with { BuiltInClientId = "built-in", SecretRequired = true, BuiltInSecretName = name };
            var builtIn = google.ResolveApp(null, null);
            Assert.Equal("build-secret", builtIn.ClientSecret);
            Assert.Null(google.Unavailable(builtIn, ownApp: false));

            var own = google.ResolveApp("my-own-id", "my-own-secret");
            Assert.Equal(new OAuthSignIn.App("my-own-id", "my-own-secret"), own);
            Assert.Contains("client secret", google.Unavailable(google.ResolveApp("my-own-id", null), ownApp: true), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void BoxWithoutYourOwnAppAsksForIt()
    {
        var why = OAuthProviders.Box.Unavailable(OAuthProviders.Box.ResolveApp(null, null), ownApp: false);
        Assert.Contains("your own Box app", why, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSignInPageCanGoToAFileInsteadOfTheBrowser()
    {
        var file = Path.Combine(Path.GetTempPath(), $"oddsnap-signin-{Guid.NewGuid():N}.txt");
        try
        {
            string? opened = null;
            await OAuthSignIn.ShowPageAsync("https://example.com/authorize?x=1", url => opened = url, file, TestContext.Current.CancellationToken);
            Assert.Null(opened);
            Assert.Equal("https://example.com/authorize?x=1", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));

            await OAuthSignIn.ShowPageAsync("https://example.com/authorize?x=2", url => opened = url, null, TestContext.Current.CancellationToken);
            Assert.Equal("https://example.com/authorize?x=2", opened);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void OnlyKindsProvenWithARealUploadAreOffered()
    {
        Assert.DoesNotContain(DestinationCatalog.Offered, info => info.Kind == DestinationKind.Box);
        Assert.Contains(DestinationCatalog.Offered, info => info.Kind == DestinationKind.S3);
        var providers = DestinationCatalog.Info(DestinationKind.S3).Fields.Single(f => f.Key == "provider").Choices.Select(c => c.Value).ToList();
        Assert.DoesNotContain("b2", providers);
        Assert.DoesNotContain("wasabi", providers);
        Assert.DoesNotContain("r2", providers);
        Assert.Contains("custom", providers);

        // Dropbox stays offered but is marked until a real upload proves it.
        var dropbox = DestinationCatalog.Info(DestinationKind.Dropbox);
        Assert.True(dropbox.Offered);
        Assert.Equal("Dropbox (not yet tested)", dropbox.MenuLabel);
        Assert.Contains("Not yet tested", dropbox.FullDescription, StringComparison.Ordinal);
        Assert.Equal("Google Drive", DestinationCatalog.Info(DestinationKind.GoogleDrive).MenuLabel);
    }

    [Fact]
    public void GoogleSignInUsesTheBuiltInAppAndNeedsTheBuildsSecret()
    {
        var app = OAuthProviders.Google.ResolveApp(null, null);
        Assert.EndsWith(".apps.googleusercontent.com", app.ClientId, StringComparison.Ordinal);
        Assert.True(OAuthProviders.Google.SecretRequired);
        if (BuildSecrets.Get("ODDSNAP_GOOGLE_CLIENT_SECRET") is null)
            Assert.Contains("isn't available in this build", OAuthProviders.Google.Unavailable(app, ownApp: false), StringComparison.Ordinal);
    }

    [Fact]
    public void ABuildCarriesTheGoogleSecretItWasBuiltWith()
    {
        // Run only after building with ODDSNAP_GOOGLE_CLIENT_SECRET set to a dummy value, with that
        // variable unset at run time and ODDSNAP_IT_EXPECT_BUILD_SECRET naming the same value.
        var expected = Environment.GetEnvironmentVariable("ODDSNAP_IT_EXPECT_BUILD_SECRET");
        Assert.SkipWhen(string.IsNullOrEmpty(expected), "Not a build-secret check run.");
        Assert.Null(Environment.GetEnvironmentVariable("ODDSNAP_GOOGLE_CLIENT_SECRET"));
        var app = OAuthProviders.Google.ResolveApp(null, null);
        Assert.Equal(expected, app.ClientSecret);
        Assert.Null(OAuthProviders.Google.Unavailable(app, ownApp: false));
    }
}
