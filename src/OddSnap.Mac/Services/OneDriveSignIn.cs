using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OddSnap.Mac.Platform;

namespace OddSnap.Mac.Services;

/// <summary>
/// Signs OddSnap in to a personal OneDrive and keeps it signed in. The shared upload code takes a
/// Microsoft Graph access token, which lasts about an hour, so pasting one stops working the same
/// day. Instead the person signs in once in the browser (Microsoft's own page, with PKCE and a
/// one-time local address for the answer); the renewable sign-in (a refresh token) is kept in the
/// Keychain, and a fresh access token is fetched before each upload.
/// Only personal Microsoft accounts can sign in: uploads get anyone-with-the-link share links, which
/// a work account's organisation may forbid, and a work file should not be shared that way by accident.
/// </summary>
internal sealed class OneDriveSignIn
{
    /// <summary>
    /// The app registration "OddSnap for Mac" (personal Microsoft accounts only; a public client
    /// with no secret, so its ID is nothing to protect).
    /// ODDSNAP_ONEDRIVE_CLIENT_ID overrides it for checks.
    /// </summary>
    internal const string RegisteredClientId = "8603fe63-966d-440e-9107-a9c45270b5d6";

    internal const string Authority = "https://login.microsoftonline.com/consumers/oauth2/v2.0";
    internal const string Scopes = "Files.ReadWrite offline_access User.Read";
    internal const string RefreshAccount = "OneDrive.RefreshToken";
    internal const string AccountNameAccount = "OneDrive.Account";

    private static readonly TimeSpan BrowserWait = TimeSpan.FromMinutes(5);
    private readonly ISecretStore _secrets;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _expires;

    public OneDriveSignIn(ISecretStore secrets, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null)
    {
        _secrets = secrets;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public static string ClientId =>
        Environment.GetEnvironmentVariable("ODDSNAP_ONEDRIVE_CLIENT_ID") is { Length: > 0 } id ? id : RegisteredClientId;

    /// <summary>False until the app registration's ID is in the build: the button explains instead of failing.</summary>
    public static bool Available => ClientId.Length > 0;

    public bool IsSignedIn => !string.IsNullOrEmpty(_secrets.Get(RefreshAccount));

    /// <summary>"Name (email)" of the account signed in, as Microsoft gave it.</summary>
    public string? AccountName => _secrets.Get(AccountNameAccount);

    /// <summary>
    /// Opens Microsoft's sign-in page through <paramref name="openBrowser"/> and waits (up to five
    /// minutes) for the answer on a one-time local address. Returns null when signed in, otherwise
    /// what went wrong, in words.
    /// </summary>
    public async Task<string?> SignInAsync(Action<string> openBrowser, CancellationToken cancellation)
    {
        if (!Available)
            return "OneDrive sign-in isn't set up in this build yet.";
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        var port = FreePort();
        // The registration lists http://localhost; Microsoft accepts any port on it, and the answer
        // arrives at the root of that address.
        var redirect = $"http://localhost:{port}";
        using var listener = new HttpListener();
        listener.Prefixes.Add(redirect + "/");
        listener.Start();
        openBrowser(AuthorizeUrl(ClientId, redirect, state, CodeChallenge(verifier)));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(BrowserWait);
        HttpListenerContext context;
        try
        {
            context = await listener.GetContextAsync().WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            return cancellation.IsCancellationRequested ? "Sign-in was cancelled." : "Sign-in timed out: nothing came back from the browser in five minutes.";
        }

        var query = System.Web.HttpUtility.ParseQueryString(context.Request.Url?.Query ?? "");
        string? problem = null;
        if (query["state"] != state)
            problem = "The answer from the browser didn't belong to this sign-in.";
        else if (query["error"] is { } error)
            problem = error == "access_denied" ? "Sign-in was declined in the browser." : $"Microsoft said: {query["error_description"] ?? error}";
        else if (string.IsNullOrEmpty(query["code"]))
            problem = "The browser came back without a sign-in code.";

        if (problem is null)
        {
            var tokens = await PostTokenAsync(new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["grant_type"] = "authorization_code",
                ["code"] = query["code"]!,
                ["redirect_uri"] = redirect,
                ["code_verifier"] = verifier,
                ["scope"] = Scopes,
            }, cancellation);
            problem = tokens.Error;
            if (problem is null)
            {
                Remember(tokens);
                _secrets.Set(AccountNameAccount, await AccountAsync(tokens.AccessToken!, cancellation));
            }
        }

        await Reply(context, problem is null
            ? "OddSnap is signed in to OneDrive. You can close this tab and go back to OddSnap."
            : "OddSnap couldn't sign in to OneDrive: " + problem);
        return problem;
    }

    /// <summary>An access token for the next upload, renewed when it is about to run out. Null with a reason when signed out or refused.</summary>
    public async Task<(string? Token, string? Error)> AccessTokenAsync(CancellationToken cancellation = default)
    {
        if (!Available)
            return (null, "OneDrive sign-in isn't set up in this build yet.");
        await _refreshing.WaitAsync(cancellation);
        try
        {
            if (_accessToken is not null && _expires > _now().AddMinutes(2))
                return (_accessToken, null);
            var refresh = _secrets.Get(RefreshAccount);
            if (string.IsNullOrEmpty(refresh))
                return (null, "Sign in to OneDrive in Settings, Uploads.");
            var tokens = await PostTokenAsync(new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refresh,
                ["scope"] = Scopes,
            }, cancellation);
            if (tokens.Error is not null)
            {
                // A refused renewal (password changed, access removed, or unused for months) needs a new sign-in.
                if (tokens.Refused)
                    SignOut();
                return (null, tokens.Refused ? "OneDrive needs you to sign in again (Settings, Uploads)." : tokens.Error);
            }

            Remember(tokens);
            return (_accessToken, null);
        }
        finally
        {
            _refreshing.Release();
        }
    }

    public void SignOut()
    {
        _accessToken = null;
        _secrets.Set(RefreshAccount, null);
        _secrets.Set(AccountNameAccount, null);
    }

    private void Remember(TokenAnswer tokens)
    {
        _accessToken = tokens.AccessToken;
        _expires = _now().AddSeconds(Math.Max(60, tokens.ExpiresIn));
        // Microsoft hands out a new refresh token with each renewal; the newest one is kept.
        if (!string.IsNullOrEmpty(tokens.RefreshToken))
            _secrets.Set(RefreshAccount, tokens.RefreshToken);
    }

    internal sealed record TokenAnswer(string? AccessToken, string? RefreshToken, int ExpiresIn, string? Error, bool Refused);

    internal static TokenAnswer ParseToken(HttpStatusCode status, string body)
    {
        JsonNode? node = null;
        try
        {
            node = JsonNode.Parse(body);
        }
        catch (System.Text.Json.JsonException)
        {
        }

        var access = node?["access_token"]?.GetValue<string>();
        if ((int)status is >= 200 and < 300 && !string.IsNullOrEmpty(access))
        {
            var expires = node?["expires_in"] is JsonValue value && value.TryGetValue<int>(out var seconds) ? seconds : 3600;
            return new TokenAnswer(access, node?["refresh_token"]?.GetValue<string>(), expires, null, false);
        }

        var error = node?["error"]?.GetValue<string>();
        var description = node?["error_description"]?.GetValue<string>();
        // invalid_grant: the refresh token is expired, revoked or for another app; only a new sign-in helps.
        var refused = error is "invalid_grant" or "interaction_required";
        var words = description is { Length: > 0 } ? description.Split('\n')[0].Trim() : error ?? $"HTTP {(int)status}";
        return new TokenAnswer(null, null, 0, "Microsoft refused the OneDrive sign-in: " + words, refused);
    }

    private async Task<TokenAnswer> PostTokenAsync(Dictionary<string, string> form, CancellationToken cancellation)
    {
        try
        {
            using var response = await _http.PostAsync(Authority + "/token", new FormUrlEncodedContent(form), cancellation);
            return ParseToken(response.StatusCode, await response.Content.ReadAsStringAsync(cancellation));
        }
        catch (HttpRequestException ex)
        {
            return new TokenAnswer(null, null, 0, "Couldn't reach Microsoft to sign in to OneDrive: " + ex.Message, false);
        }
        catch (TaskCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new TokenAnswer(null, null, 0, "Microsoft took too long to answer the OneDrive sign-in.", false);
        }
    }

    private async Task<string> AccountAsync(string accessToken, CancellationToken cancellation)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/me?$select=displayName,userPrincipalName,mail");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await _http.SendAsync(request, cancellation);
            var node = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellation));
            return DescribeAccount(node?["displayName"]?.GetValue<string>(), node?["mail"]?.GetValue<string>() ?? node?["userPrincipalName"]?.GetValue<string>());
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException or InvalidOperationException)
        {
            return "a personal Microsoft account";
        }
    }

    internal static string DescribeAccount(string? name, string? email) =>
        (name, email) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"{name} ({email})",
            ({ Length: > 0 }, _) => name,
            (_, { Length: > 0 }) => email,
            _ => "a personal Microsoft account",
        };

    internal static string AuthorizeUrl(string clientId, string redirect, string state, string challenge) =>
        Authority + "/authorize?" + string.Join("&", new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirect,
            ["response_mode"] = "query",
            ["scope"] = Scopes,
            ["state"] = state,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
        }.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));

    internal static string CodeChallenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task Reply(HttpListenerContext context, string message)
    {
        var html = "<!doctype html><meta charset=\"utf-8\"><title>OddSnap</title>" +
                   "<body style=\"font:16px -apple-system,sans-serif;margin:15vh auto;max-width:34em;text-align:center\"><p>" +
                   WebUtility.HtmlEncode(message) + "</p></body>";
        var bytes = Encoding.UTF8.GetBytes(html);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }
}
