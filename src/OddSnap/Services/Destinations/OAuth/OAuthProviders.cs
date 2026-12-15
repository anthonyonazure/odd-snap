namespace OddSnap.Services.Destinations.OAuth;

/// <summary>
/// One sign-in service. Every browser sign-in uses the authorization code flow with PKCE and a
/// one-time address on this computer for the answer, so no app secret is needed, except where
/// the service itself insists on one (Box always; Google issues one for desktop apps and says it
/// is not confidential). Box's comes from the connection's own "app" fields, kept as secrets;
/// Google's goes into official releases at build time (<see cref="BuildSecrets"/>).
/// </summary>
public sealed record OAuthProvider
{
    public required string Id { get; init; }
    public required string Service { get; init; }
    public required string AuthorizeUrl { get; init; }
    public required string TokenUrl { get; init; }
    public required string Scopes { get; init; }

    /// <summary>The app ID built into OddSnap for this service, or empty when none is registered yet.</summary>
    public string BuiltInClientId { get; init; } = "";

    /// <summary>An environment variable that replaces the built-in app ID (for checks, or a private build).</summary>
    public string? ClientIdVariable { get; init; }

    /// <summary>The service needs an app secret beside the app ID (Box, Google).</summary>
    public bool SecretRequired { get; init; }

    /// <summary>
    /// The name under which a release build (or the environment) carries the secret that goes with
    /// the built-in app ID, or null when the built-in app needs none.
    /// </summary>
    public string? BuiltInSecretName { get; init; }

    /// <summary>The redirect host: "localhost" or "127.0.0.1", as the service wants it registered.</summary>
    public string RedirectHost { get; init; } = "localhost";

    /// <summary>
    /// Ports registered with the service, for services that match the redirect address exactly
    /// (Dropbox, Box). Empty means any free port (Microsoft, Google).
    /// </summary>
    public IReadOnlyList<int> FixedPorts { get; init; } = [];

    public IReadOnlyDictionary<string, string> ExtraAuthorizeParameters { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether the service hands out a new renewable sign-in each time and stops accepting the old one (Box).</summary>
    public bool RotatesRefreshToken { get; init; }

    /// <summary>The app ID to use: the connection's own, then the environment variable, then the built-in one.</summary>
    public string ResolveClientId(string? connectionClientId)
    {
        if (!string.IsNullOrWhiteSpace(connectionClientId))
            return connectionClientId.Trim();
        if (ClientIdVariable is not null && Environment.GetEnvironmentVariable(ClientIdVariable) is { Length: > 0 } fromEnvironment)
            return fromEnvironment.Trim();
        return BuiltInClientId;
    }

    /// <summary>
    /// The app to sign in through: the connection's own ID and secret when it names its own app,
    /// otherwise OddSnap's, with the secret this build carries for it (if the service needs one).
    /// </summary>
    public OAuthSignIn.App ResolveApp(string? connectionClientId, string? connectionSecret)
    {
        if (!string.IsNullOrWhiteSpace(connectionClientId))
            return new(connectionClientId.Trim(), string.IsNullOrWhiteSpace(connectionSecret) ? null : connectionSecret.Trim());
        var secret = BuiltInSecretName is null
            ? (string.IsNullOrWhiteSpace(connectionSecret) ? null : connectionSecret.Trim())
            : BuildSecrets.Get(BuiltInSecretName);
        return new(ResolveClientId(null), secret);
    }

    /// <summary>
    /// Why sign-in can't start with <paramref name="app"/>, in words, or null when it can. A build
    /// without the built-in app's ID or secret says so plainly instead of failing at the service.
    /// </summary>
    public string? Unavailable(OAuthSignIn.App app, bool ownApp)
    {
        if (!ownApp && string.IsNullOrWhiteSpace(app.ClientId))
            return SecretRequired && BuiltInSecretName is null
                ? $"{Service} sign-in needs your own {Service} app. Fill in its client ID and secret."
                : $"{Service} sign-in isn't available in this build of OddSnap. Use an official release, or fill in your own {Service} app's ID under Advanced.";
        if (string.IsNullOrWhiteSpace(app.ClientId))
            return $"{Service} sign-in needs an app ID. Fill in the app ID under Advanced.";
        if (SecretRequired && string.IsNullOrWhiteSpace(app.ClientSecret))
            return ownApp || BuiltInSecretName is null
                ? $"{Service} needs the app's client secret as well as its ID. Fill in both."
                : $"{Service} sign-in isn't available in this build of OddSnap: it was built without {Service}'s app secret, which official releases include. Use an official release, or fill in your own {Service} app's ID and secret under Advanced.";
        return null;
    }
}

public static class OAuthProviders
{
    /// <summary>The fixed sign-in ports registered with Dropbox and Box, as http://localhost:PORT with no trailing slash.</summary>
    public static readonly IReadOnlyList<int> RegisteredPorts = [53682, 53683, 53684];

    /// <summary>OddSnap's Microsoft app: a public client with no secret, redirect http://localhost, open to personal and work accounts.</summary>
    public const string MicrosoftClientId = "8603fe63-966d-440e-9107-a9c45270b5d6";

    /// <summary>Personal Microsoft accounts (OneDrive at home), through OddSnap's Microsoft app.</summary>
    public static readonly OAuthProvider MicrosoftPersonal = new()
    {
        Id = "microsoft-personal",
        Service = "Microsoft",
        AuthorizeUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize",
        TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
        Scopes = "Files.ReadWrite offline_access User.Read",
        BuiltInClientId = MicrosoftClientId,
        ClientIdVariable = "ODDSNAP_ONEDRIVE_CLIENT_ID",
        ExtraAuthorizeParameters = new Dictionary<string, string> { ["prompt"] = "select_account", ["response_mode"] = "query" },
    };

    /// <summary>
    /// Work or school accounts (OneDrive for Business, SharePoint), through the same app. Both
    /// permissions are ones a person can grant for themselves, unless their organisation requires
    /// an administrator's approval for apps; then a connection can name its own app instead.
    /// </summary>
    public static readonly OAuthProvider MicrosoftWork = new()
    {
        Id = "microsoft-work",
        Service = "Microsoft",
        AuthorizeUrl = "https://login.microsoftonline.com/organizations/oauth2/v2.0/authorize",
        TokenUrl = "https://login.microsoftonline.com/organizations/oauth2/v2.0/token",
        Scopes = "Files.ReadWrite.All Sites.ReadWrite.All offline_access User.Read",
        BuiltInClientId = MicrosoftClientId,
        ClientIdVariable = "ODDSNAP_MICROSOFT_WORK_CLIENT_ID",
        ExtraAuthorizeParameters = new Dictionary<string, string> { ["prompt"] = "select_account", ["response_mode"] = "query" },
    };

    /// <summary>
    /// Google (Drive). drive.file lets OddSnap see only the files and folders it made, which
    /// keeps the consent screen short and needs no Google security review.
    /// </summary>
    public static readonly OAuthProvider Google = new()
    {
        Id = "google",
        Service = "Google",
        AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth",
        TokenUrl = "https://oauth2.googleapis.com/token",
        Scopes = "https://www.googleapis.com/auth/drive.file openid email profile",
        // OddSnap's "Desktop app" client. Google refuses the code exchange without the client
        // secret even with PKCE ("client_secret is missing", checked for real), so the secret
        // comes from the release build (BuildSecrets), never from this repository.
        BuiltInClientId = "895544920585-p8ae5ki9mva2cc6bv14gqu2ag4gl70ml.apps.googleusercontent.com",
        ClientIdVariable = "ODDSNAP_GOOGLE_CLIENT_ID",
        SecretRequired = true,
        BuiltInSecretName = "ODDSNAP_GOOGLE_CLIENT_SECRET",
        RedirectHost = "127.0.0.1",
        ExtraAuthorizeParameters = new Dictionary<string, string> { ["access_type"] = "offline", ["prompt"] = "consent select_account" },
    };

    public static readonly OAuthProvider Dropbox = new()
    {
        Id = "dropbox",
        Service = "Dropbox",
        AuthorizeUrl = "https://www.dropbox.com/oauth2/authorize",
        TokenUrl = "https://api.dropboxapi.com/oauth2/token",
        Scopes = "account_info.read files.metadata.read files.content.write sharing.read sharing.write",
        BuiltInClientId = "",
        ClientIdVariable = "ODDSNAP_DROPBOX_CLIENT_ID",
        FixedPorts = RegisteredPorts,
        ExtraAuthorizeParameters = new Dictionary<string, string> { ["token_access_type"] = "offline" },
    };

    public static readonly OAuthProvider Box = new()
    {
        Id = "box",
        Service = "Box",
        AuthorizeUrl = "https://account.box.com/api/oauth2/authorize",
        TokenUrl = "https://api.box.com/oauth2/token",
        Scopes = "root_readwrite",
        BuiltInClientId = "",
        ClientIdVariable = "ODDSNAP_BOX_CLIENT_ID",
        SecretRequired = true,
        FixedPorts = RegisteredPorts,
        RotatesRefreshToken = true,
    };

    public static OAuthProvider? For(DestinationKind kind) => kind switch
    {
        DestinationKind.OneDrivePersonal => MicrosoftPersonal,
        DestinationKind.OneDriveBusiness or DestinationKind.SharePoint => MicrosoftWork,
        DestinationKind.GoogleDrive => Google,
        DestinationKind.Dropbox => Dropbox,
        DestinationKind.Box => Box,
        _ => null,
    };
}
