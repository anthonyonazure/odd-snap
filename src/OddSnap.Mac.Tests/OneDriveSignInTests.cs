using System.Net;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class OneDriveSignInTests
{
    /// <summary>Answers each request with the next canned reply and remembers what was asked.</summary>
    private sealed class CannedHandler(params (HttpStatusCode Status, string Body)[] replies) : HttpMessageHandler
    {
        private int _next;
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var (status, body) = replies[Math.Min(_next++, replies.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    [Fact]
    public void CodeChallengeFollowsThePkceStandard()
    {
        // The worked example in RFC 7636, appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", OneDriveSignIn.CodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void SignInPageAsksOnlyPersonalAccountsForOneDriveWithPkce()
    {
        var url = OneDriveSignIn.AuthorizeUrl("app-id", "http://localhost:51234", "state-1", "challenge-1");

        Assert.StartsWith("https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize?", url);
        Assert.Contains("client_id=app-id", url);
        Assert.Contains("redirect_uri=http%3A%2F%2Flocalhost%3A51234&", url);
        Assert.Contains("code_challenge=challenge-1", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("scope=Files.ReadWrite%20offline_access%20User.Read", url);
        Assert.Contains("state=state-1", url);
    }

    [Fact]
    public void ReadsTokenAnswersAndRefusals()
    {
        var ok = OneDriveSignIn.ParseToken(HttpStatusCode.OK, """{"access_token":"a1","refresh_token":"r1","expires_in":3599}""");
        Assert.Equal(("a1", "r1", 3599), (ok.AccessToken, ok.RefreshToken, ok.ExpiresIn));
        Assert.Null(ok.Error);

        var refused = OneDriveSignIn.ParseToken(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"AADSTS70000: The grant is expired.\r\nTrace ID: x"}""");
        Assert.True(refused.Refused);
        Assert.Contains("AADSTS70000: The grant is expired.", refused.Error);
        Assert.DoesNotContain("Trace ID", refused.Error);

        var outage = OneDriveSignIn.ParseToken(HttpStatusCode.ServiceUnavailable, "<html>busy</html>");
        Assert.False(outage.Refused);
        Assert.Contains("503", outage.Error);
    }

    [Fact]
    public async Task RenewsTheTokenKeepsTheNewestRefreshTokenAndReusesItUntilItRunsOut()
    {
        Environment.SetEnvironmentVariable("ODDSNAP_ONEDRIVE_CLIENT_ID", "test-app");
        try
        {
            var secrets = new InMemorySecretStore();
            secrets.Set(OneDriveSignIn.RefreshAccount, "r0");
            var handler = new CannedHandler(
                (HttpStatusCode.OK, """{"access_token":"a1","refresh_token":"r1","expires_in":3600}"""),
                (HttpStatusCode.OK, """{"access_token":"a2","refresh_token":"r2","expires_in":3600}"""));
            var now = DateTimeOffset.Parse("2026-12-13T10:00:00Z");
            var oneDrive = new OneDriveSignIn(secrets, handler, () => now);

            Assert.Equal(("a1", (string?)null), await oneDrive.AccessTokenAsync(TestContext.Current.CancellationToken));
            Assert.Equal("r1", secrets.Get(OneDriveSignIn.RefreshAccount));
            Assert.Contains("grant_type=refresh_token", handler.Bodies[0]);
            Assert.Contains("refresh_token=r0", handler.Bodies[0]);

            now = now.AddMinutes(30);
            Assert.Equal("a1", (await oneDrive.AccessTokenAsync(TestContext.Current.CancellationToken)).Token);
            Assert.Single(handler.Bodies);

            now = now.AddMinutes(29);
            Assert.Equal("a2", (await oneDrive.AccessTokenAsync(TestContext.Current.CancellationToken)).Token);
            Assert.Equal("r2", secrets.Get(OneDriveSignIn.RefreshAccount));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ODDSNAP_ONEDRIVE_CLIENT_ID", null);
        }
    }

    [Fact]
    public async Task ARefusedRenewalSignsOutAndAsksForANewSignIn()
    {
        Environment.SetEnvironmentVariable("ODDSNAP_ONEDRIVE_CLIENT_ID", "test-app");
        try
        {
            var secrets = new InMemorySecretStore();
            secrets.Set(OneDriveSignIn.RefreshAccount, "old");
            secrets.Set(OneDriveSignIn.AccountNameAccount, "Test (test@example.com)");
            var oneDrive = new OneDriveSignIn(secrets, new CannedHandler((HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")));

            var (token, error) = await oneDrive.AccessTokenAsync(TestContext.Current.CancellationToken);

            Assert.Null(token);
            Assert.Contains("sign in again", error);
            Assert.False(oneDrive.IsSignedIn);
            Assert.Null(oneDrive.AccountName);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ODDSNAP_ONEDRIVE_CLIENT_ID", null);
        }
    }

    [Fact]
    public void DescribesTheAccountInWords()
    {
        Assert.Equal("Ann (ann@example.com)", OneDriveSignIn.DescribeAccount("Ann", "ann@example.com"));
        Assert.Equal("ann@example.com", OneDriveSignIn.DescribeAccount(null, "ann@example.com"));
        Assert.Equal("a personal Microsoft account", OneDriveSignIn.DescribeAccount("", null));
    }
}
