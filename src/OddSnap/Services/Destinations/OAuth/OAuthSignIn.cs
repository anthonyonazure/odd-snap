using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace OddSnap.Services.Destinations.OAuth;

/// <summary>What a token endpoint answered.</summary>
public sealed record OAuthTokens(string? AccessToken, string? RefreshToken, int ExpiresIn, string? Error, bool Refused)
{
    public string? IdToken { get; init; }
}

/// <summary>
/// The browser sign-in: opens the service's own page in the default browser, with PKCE, and waits
/// for the answer on a one-time address on this computer. It listens with a plain socket rather
/// than the system web server, so Windows needs no administrator rights to reserve the address.
/// </summary>
public static class OAuthSignIn
{
    private static readonly TimeSpan BrowserWait = TimeSpan.FromMinutes(5);

    public sealed record App(string ClientId, string? ClientSecret);

    /// <summary>Names a file that receives the sign-in page's address instead of the browser (checks only).</summary>
    public const string SignInPageFileVariable = "ODDSNAP_SIGNIN_URL_FILE";

    /// <summary>
    /// Opens the sign-in page, or, for checks on a computer with no signed-in browser, writes its
    /// address (which holds nothing secret) to <paramref name="pageFile"/> so it can be finished in
    /// a browser elsewhere through a forwarded port.
    /// </summary>
    public static async Task ShowPageAsync(string page, Action<string> openBrowser, string? pageFile, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(pageFile))
            openBrowser(page);
        else
            await File.WriteAllTextAsync(pageFile, page, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Signs in and returns the tokens, or throws <see cref="DestinationException"/> with what went
    /// wrong. <paramref name="openBrowser"/> opens a URL in the person's browser.
    /// </summary>
    public static async Task<OAuthTokens> SignInAsync(OAuthProvider provider, App app, Action<string> openBrowser, CancellationToken cancellation, HttpClient? http = null)
    {
        if (provider.Unavailable(app, app.ClientId != provider.ResolveClientId(null)) is { } unavailable)
            throw new DestinationException(unavailable);

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        using var receiver = LoopbackReceiver.Start(provider.FixedPorts);
        // No trailing slash: Microsoft's registration is http://localhost (any port), and Dropbox and
        // Box match the registered http://localhost:PORT exactly.
        var redirect = $"http://{provider.RedirectHost}:{receiver.Port}";
        await ShowPageAsync(AuthorizeUrl(provider, app.ClientId, redirect, state, CodeChallenge(verifier)), openBrowser,
            Environment.GetEnvironmentVariable(SignInPageFileVariable), cancellation).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(BrowserWait);
        LoopbackReceiver.Answer answer;
        try
        {
            answer = await receiver.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new DestinationException(cancellation.IsCancellationRequested
                ? "Sign-in was cancelled."
                : "Sign-in timed out: nothing came back from the browser in five minutes.");
        }

        string? problem = null;
        if (answer.Query["state"] != state)
            problem = "The answer from the browser didn't belong to this sign-in.";
        else if (answer.Query["error"] is { } error)
            problem = error == "access_denied" ? "Sign-in was declined in the browser." : $"{provider.Service} said: {answer.Query["error_description"] ?? error}";
        else if (string.IsNullOrEmpty(answer.Query["code"]))
            problem = "The browser came back without a sign-in code.";

        OAuthTokens? tokens = null;
        if (problem is null)
        {
            var form = new Dictionary<string, string>
            {
                ["client_id"] = app.ClientId,
                ["grant_type"] = "authorization_code",
                ["code"] = answer.Query["code"]!,
                ["redirect_uri"] = redirect,
                ["code_verifier"] = verifier,
            };
            if (!string.IsNullOrWhiteSpace(app.ClientSecret))
                form["client_secret"] = app.ClientSecret!;
            tokens = await PostTokenAsync(provider, form, cancellation, http).ConfigureAwait(false);
            problem = tokens.Error;
            if (problem is null && string.IsNullOrEmpty(tokens.RefreshToken))
                problem = $"{provider.Service} didn't give OddSnap a lasting sign-in (no refresh token).";
        }

        await answer.ReplyAsync(problem is null
            ? $"OddSnap is signed in to {provider.Service}. You can close this tab and go back to OddSnap."
            : $"OddSnap couldn't sign in to {provider.Service}: {problem}").ConfigureAwait(false);
        if (problem is not null)
            throw new DestinationException(problem);
        return tokens!;
    }

    public static string AuthorizeUrl(OAuthProvider provider, string clientId, string redirect, string state, string challenge)
    {
        var parameters = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirect,
            ["scope"] = provider.Scopes,
            ["state"] = state,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        };
        foreach (var (key, value) in provider.ExtraAuthorizeParameters)
            parameters[key] = value;
        return provider.AuthorizeUrl + "?" + string.Join("&", parameters.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));
    }

    /// <summary>Trades a refresh token for a fresh access token.</summary>
    public static Task<OAuthTokens> RefreshAsync(OAuthProvider provider, App app, string refreshToken, CancellationToken cancellation, HttpClient? http = null)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        };
        // Microsoft wants the scopes again on renewal; the others ignore or reject the extra field.
        if (provider.Id.StartsWith("microsoft", StringComparison.Ordinal))
            form["scope"] = provider.Scopes;
        if (!string.IsNullOrWhiteSpace(app.ClientSecret))
            form["client_secret"] = app.ClientSecret!;
        return PostTokenAsync(provider, form, cancellation, http);
    }

    private static async Task<OAuthTokens> PostTokenAsync(OAuthProvider provider, Dictionary<string, string> form, CancellationToken cancellation, HttpClient? http)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, provider.TokenUrl) { Content = new FormUrlEncodedContent(form) };
            using var response = await (http ?? DestinationHttp.Client).SendAsync(request, cancellation).ConfigureAwait(false);
            return ParseToken(provider, response.StatusCode, await DestinationHttp.ReadTextAsync(response, cancellation).ConfigureAwait(false));
        }
        catch (HttpRequestException ex)
        {
            return new OAuthTokens(null, null, 0, $"Couldn't reach {provider.Service} to sign in: {ex.Message}", false);
        }
        catch (TaskCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new OAuthTokens(null, null, 0, $"{provider.Service} took too long to answer the sign-in.", false);
        }
    }

    public static OAuthTokens ParseToken(OAuthProvider provider, HttpStatusCode status, string body)
    {
        var node = DestinationHttp.TryParse(body);
        var access = DestinationHttp.Str(node, "access_token");
        if ((int)status is >= 200 and < 300 && !string.IsNullOrEmpty(access))
        {
            var expires = node?["expires_in"] is JsonValue value && (value.TryGetValue<int>(out var seconds) || (value.TryGetValue<string>(out var text) && int.TryParse(text, out seconds))) ? seconds : 3600;
            return new OAuthTokens(access, DestinationHttp.Str(node, "refresh_token"), expires, null, false) { IdToken = DestinationHttp.Str(node, "id_token") };
        }

        var error = DestinationHttp.Str(node, "error");
        var description = DestinationHttp.Str(node, "error_description");
        // invalid_grant: the renewable sign-in expired, was revoked, or belongs to another app; only a new sign-in helps.
        var refused = error is "invalid_grant" or "interaction_required" or "unauthorized_client" || (int)status == 401;
        var words = description is { Length: > 0 } ? description.Split('\n')[0].Trim() : error ?? $"HTTP {(int)status}";
        return new OAuthTokens(null, null, 0, $"{provider.Service} refused the sign-in: {words}", refused);
    }

    public static string CodeChallenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The claims inside an OpenID id_token (not verified: used only to show who signed in).</summary>
    public static JsonNode? ReadIdToken(string? idToken)
    {
        var parts = idToken?.Split('.');
        if (parts is not { Length: >= 2 })
            return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
            return DestinationHttp.TryParse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// A tiny one-shot web listener on this computer's loopback address. It answers the browser's
/// redirect, and nothing else: requests without a code or an error (a favicon) get a 404.
/// </summary>
public sealed class LoopbackReceiver : IDisposable
{
    private readonly List<TcpListener> _listeners;

    private LoopbackReceiver(List<TcpListener> listeners, int port)
    {
        _listeners = listeners;
        Port = port;
    }

    public int Port { get; }

    /// <summary>Starts listening on one of <paramref name="ports"/> (the first that is free), or on any free port when the list is empty.</summary>
    public static LoopbackReceiver Start(IReadOnlyList<int> ports)
    {
        var candidates = ports.Count > 0 ? ports : [0];
        foreach (var candidate in candidates)
        {
            var listeners = new List<TcpListener>();
            try
            {
                var v4 = new TcpListener(IPAddress.Loopback, candidate);
                v4.Start();
                listeners.Add(v4);
                var port = ((IPEndPoint)v4.LocalEndpoint).Port;
                // "localhost" may resolve to the IPv6 loopback first; listen there too when it exists.
                try
                {
                    var v6 = new TcpListener(IPAddress.IPv6Loopback, port);
                    v6.Start();
                    listeners.Add(v6);
                }
                catch (SocketException)
                {
                }

                return new LoopbackReceiver(listeners, port);
            }
            catch (SocketException)
            {
                foreach (var listener in listeners)
                    listener.Stop();
            }
        }

        throw new DestinationException(ports.Count > 0
            ? $"OddSnap couldn't open a sign-in port ({string.Join(", ", ports)} are all in use). Close the other program using them, then try again."
            : "OddSnap couldn't open a port on this computer for the sign-in answer.");
    }

    public sealed class Answer(TcpClient client, NetworkStream stream, System.Collections.Specialized.NameValueCollection query)
    {
        public System.Collections.Specialized.NameValueCollection Query { get; } = query;

        public async Task ReplyAsync(string message)
        {
            try
            {
                var html = "<!doctype html><meta charset=\"utf-8\"><title>OddSnap</title>" +
                           "<body style=\"font:16px -apple-system,Segoe UI,sans-serif;margin:15vh auto;max-width:34em;text-align:center\"><p>" +
                           WebUtility.HtmlEncode(message) + "</p></body>";
                await WriteAsync(stream, 200, "OK", html).ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
            finally
            {
                client.Dispose();
            }
        }
    }

    public async Task<Answer> WaitAsync(CancellationToken cancellation)
    {
        using var registration = cancellation.Register(() =>
        {
            foreach (var listener in _listeners)
                listener.Stop();
        });
        var accepts = _listeners.Select(l => AcceptLoopAsync(l, cancellation)).ToList();
        try
        {
            var first = await Task.WhenAny(accepts).ConfigureAwait(false);
            return await first.ConfigureAwait(false);
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
        finally
        {
            // The other listener (IPv4 or IPv6) is still waiting; it fails when the receiver stops.
            // Observe that failure so it isn't reported later as an unhandled background error.
            foreach (var accept in accepts)
                _ = accept.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private static async Task<Answer> AcceptLoopAsync(TcpListener listener, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var client = await listener.AcceptTcpClientAsync(cancellation).ConfigureAwait(false);
            var stream = client.GetStream();
            try
            {
                var target = await ReadRequestTargetAsync(stream, cancellation).ConfigureAwait(false);
                var queryStart = target?.IndexOf('?') ?? -1;
                var query = System.Web.HttpUtility.ParseQueryString(queryStart >= 0 ? target![(queryStart + 1)..] : "");
                if (query["code"] is not null || query["error"] is not null)
                    return new Answer(client, stream, query);
                await WriteAsync(stream, 404, "Not Found", "").ConfigureAwait(false);
            }
            catch (IOException)
            {
            }

            client.Dispose();
        }
    }

    /// <summary>Reads "GET /path?query HTTP/1.1" and the headers after it; returns the path and query.</summary>
    private static async Task<string?> ReadRequestTargetAsync(NetworkStream stream, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var buffer = new byte[16 * 1024];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), timeout.Token).ConfigureAwait(false);
            if (read <= 0)
                break;
            length += read;
            if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n", StringComparison.Ordinal))
                break;
        }

        var firstLine = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n")[0];
        var parts = firstLine.Split(' ');
        return parts.Length >= 2 && parts[0] == "GET" ? parts[1] : null;
    }

    private static async Task WriteAsync(NetworkStream stream, int status, string reason, string html)
    {
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
        await stream.WriteAsync(head).ConfigureAwait(false);
        await stream.WriteAsync(body).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        foreach (var listener in _listeners)
            listener.Stop();
    }
}
