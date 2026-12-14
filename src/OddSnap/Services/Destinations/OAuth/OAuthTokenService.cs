using System.Collections.Concurrent;
using System.Net.Http;

namespace OddSnap.Services.Destinations.OAuth;

/// <summary>
/// Keeps browser-signed-in connections signed in. The renewable sign-in (refresh token) is the
/// only thing stored, as a secret under the connection; short-lived access tokens stay in memory
/// and are renewed a couple of minutes before they run out. Services that hand out a new refresh
/// token on renewal get the newest one saved straight away.
/// </summary>
public sealed class OAuthTokenService
{
    /// <summary>The connection field holding its own app ID, when it doesn't use the built-in one.</summary>
    public const string ClientIdField = "appClientId";

    /// <summary>The connection field (a secret) holding its own app's client secret, for services that need one.</summary>
    public const string ClientSecretField = "appClientSecret";

    private readonly IDestinationSecretStore _secrets;
    private readonly HttpClient? _http;
    private readonly Func<DateTimeOffset> _now;
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> _cache = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public OAuthTokenService(IDestinationSecretStore secrets, HttpClient? http = null, Func<DateTimeOffset>? now = null)
    {
        _secrets = secrets;
        _http = http;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsSignedIn(DestinationConnection connection) =>
        !string.IsNullOrEmpty(_secrets.Get(DestinationSecretKeys.For(connection.Id, DestinationSecretKeys.RefreshToken)));

    public OAuthSignIn.App AppFor(DestinationConnection connection, OAuthProvider provider) =>
        new(provider.ResolveClientId(connection.Get(ClientIdField)),
            _secrets.Get(DestinationSecretKeys.For(connection.Id, ClientSecretField)) is { Length: > 0 } secret ? secret.Trim() : null);

    /// <summary>
    /// Runs the browser sign-in for <paramref name="connection"/> and keeps the renewable sign-in.
    /// Throws <see cref="DestinationException"/> when it doesn't finish.
    /// </summary>
    public async Task SignInAsync(DestinationConnection connection, Action<string> openBrowser, CancellationToken cancellation)
    {
        var provider = OAuthProviders.For(connection.Kind) ?? throw new DestinationException("This kind of destination doesn't sign in through the browser.");
        var tokens = await OAuthSignIn.SignInAsync(provider, AppFor(connection, provider), openBrowser, cancellation, _http).ConfigureAwait(false);
        Remember(connection, tokens);
    }

    public void SignOut(DestinationConnection connection)
    {
        _cache.TryRemove(connection.Id, out _);
        _secrets.Set(DestinationSecretKeys.For(connection.Id, DestinationSecretKeys.RefreshToken), null);
    }

    /// <summary>Forgets the cached access token, so the next call renews it (after the service refused it).</summary>
    public void Invalidate(DestinationConnection connection) => _cache.TryRemove(connection.Id, out _);

    /// <summary>An access token for the next request; throws <see cref="DestinationException"/> when signed out or refused.</summary>
    public async Task<string> AccessTokenAsync(DestinationConnection connection, CancellationToken cancellation)
    {
        var provider = OAuthProviders.For(connection.Kind) ?? throw new DestinationException("This kind of destination doesn't sign in through the browser.");
        if (_cache.TryGetValue(connection.Id, out var cached) && cached.Expires > _now().AddMinutes(2))
            return cached.Token;

        var gate = _locks.GetOrAdd(connection.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(connection.Id, out cached) && cached.Expires > _now().AddMinutes(2))
                return cached.Token;
            var refresh = _secrets.Get(DestinationSecretKeys.For(connection.Id, DestinationSecretKeys.RefreshToken));
            if (string.IsNullOrEmpty(refresh))
                throw new DestinationException($"{connection.DisplayName} isn't signed in. Sign in under Settings, Uploads, Cloud destinations.");
            var tokens = await OAuthSignIn.RefreshAsync(provider, AppFor(connection, provider), refresh, cancellation, _http).ConfigureAwait(false);
            if (tokens.Error is not null)
            {
                if (tokens.Refused)
                {
                    SignOut(connection);
                    throw new DestinationException($"{connection.DisplayName} needs you to sign in again (Settings, Uploads, Cloud destinations). {tokens.Error}");
                }

                throw new DestinationException(tokens.Error, retryable: true);
            }

            return Remember(connection, tokens);
        }
        finally
        {
            gate.Release();
        }
    }

    private string Remember(DestinationConnection connection, OAuthTokens tokens)
    {
        _cache[connection.Id] = (tokens.AccessToken!, _now().AddSeconds(Math.Max(60, tokens.ExpiresIn)));
        // Keep the newest renewable sign-in; some services stop accepting the old one once a new one is issued.
        if (!string.IsNullOrEmpty(tokens.RefreshToken) &&
            !_secrets.Set(DestinationSecretKeys.For(connection.Id, DestinationSecretKeys.RefreshToken), tokens.RefreshToken))
            throw new DestinationException("The sign-in worked, but the system's secret store refused to keep it (Keychain or Credential Manager).");
        return tokens.AccessToken!;
    }
}
