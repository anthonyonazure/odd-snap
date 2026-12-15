using OddSnap.Services.Destinations.Adapters;
using OddSnap.Services.Destinations.OAuth;

namespace OddSnap.Services.Destinations;

/// <summary>What a kind of destination is called, how it signs in, which settings it needs and which links it can make.</summary>
public sealed record DestinationInfo(
    DestinationKind Kind,
    string Name,
    string Description,
    DestinationAuthStyle Auth,
    IReadOnlyList<DestinationField> Fields,
    IReadOnlyList<DestinationLinkMode> LinkModes)
{
    /// <summary>What the folder setting means for this kind.</summary>
    public string FolderLabel { get; init; } = "Folder";

    /// <summary>A sentence about the shareable link (how long it lasts, what it needs), for Settings.</summary>
    public string ShareableNote { get; init; } = "";

    /// <summary>
    /// Whether the Add menu offers this kind. Off for a kind whose code exists but was never proven
    /// with a real upload (Box), so nothing is offered that hasn't been seen working.
    /// </summary>
    public bool Offered { get; init; } = true;

    /// <summary>
    /// For a kind offered before it has been seen working with the real service (Dropbox): a
    /// sentence settings show beside it, so nobody mistakes it for a proven one.
    /// </summary>
    public string? Untested { get; init; }

    /// <summary>The name as menus and lists show it, marked when not yet tested.</summary>
    public string MenuLabel => Untested is null ? Name : $"{Name} (not yet tested)";

    /// <summary>The description with the not-yet-tested sentence, for the editor.</summary>
    public string FullDescription => Untested is null ? Description : $"{Description} {Untested}";

    public bool SignsInWithBrowser => Auth == DestinationAuthStyle.Browser;
}

/// <summary>The kinds of storage OddSnap can send captures to, in the order the "Add" menu lists them.</summary>
public static class DestinationCatalog
{
    private static readonly DestinationField AppClientId = new(OAuthTokenService.ClientIdField, "App ID")
    {
        Advanced = true,
        Help = "Leave blank to use OddSnap's own app. Fill in to sign in through an app you registered yourself.",
    };

    private static readonly DestinationField AppClientSecret = new(OAuthTokenService.ClientSecretField, "App client secret", DestinationFieldKind.Secret)
    {
        Advanced = true,
        Help = "Only when your own app has one.",
    };

    private static readonly DestinationField PublicBaseUrl = new("publicBaseUrl", "Public address")
    {
        Advanced = true,
        Placeholder = "https://files.example.com/shots",
        Help = "If the files can be read on the web at an address of your own (a public bucket, a CDN, a web server), shareable links use it and never expire.",
    };

    private static readonly IReadOnlyList<DestinationLinkMode> AllModes = [DestinationLinkMode.Shareable, DestinationLinkMode.Private, DestinationLinkMode.None];

    /// <summary>The kinds the Add menu offers: every kind proven with a real upload.</summary>
    public static IEnumerable<DestinationInfo> Offered => All.Where(info => info.Offered);

    public static IReadOnlyList<DestinationInfo> All { get; } =
    [
        new(DestinationKind.OneDrivePersonal, "OneDrive (personal)", "Your personal Microsoft account's OneDrive.", DestinationAuthStyle.Browser,
            [AppClientId], AllModes)
        {
            ShareableNote = "Anyone with the link can view the file.",
        },
        new(DestinationKind.OneDriveBusiness, "OneDrive for Business", "A work or school account's OneDrive (Microsoft 365).", DestinationAuthStyle.Browser,
            [AppClientId], AllModes)
        {
            ShareableNote = "Anyone with the link can view the file, if your organisation allows it; otherwise the link works for people in your organisation.",
        },
        new(DestinationKind.SharePoint, "SharePoint", "A document library on a SharePoint site (Microsoft 365).", DestinationAuthStyle.Browser,
            [
                new("siteUrl", "Site address") { Required = true, Placeholder = "https://contoso.sharepoint.com/sites/Team" },
                new("library", "Document library") { Default = "Documents", Placeholder = "Documents", Help = "The library's name as SharePoint shows it. Blank means the site's main library." },
                AppClientId,
            ], AllModes)
        {
            FolderLabel = "Folder in the library",
            ShareableNote = "Anyone with the link can view the file, if your organisation allows it; otherwise the link works for people in your organisation.",
        },
        new(DestinationKind.GoogleDrive, "Google Drive", "My Drive in a Google account. OddSnap can only see the files and folders it makes.", DestinationAuthStyle.Browser,
            [AppClientId, AppClientSecret with { Help = "Google gives desktop apps a client secret it does not treat as confidential. Needed only with your own app ID." }], AllModes)
        {
            ShareableNote = "Anyone with the link can view the file.",
        },
        new(DestinationKind.Dropbox, "Dropbox", "A Dropbox account.", DestinationAuthStyle.Browser,
            [AppClientId], AllModes)
        {
            ShareableNote = "Anyone with the link can view the file.",
            Untested = "Not yet tested with a real Dropbox account. This build has no Dropbox app of its own, so it needs your own Dropbox app key under Advanced.",
        },
        new(DestinationKind.Box, "Box", "A Box account. Box needs your own Box app's ID and client secret (Box doesn't allow sign-in without one).", DestinationAuthStyle.Browser,
            [
                AppClientId with { Advanced = false, Required = true, Label = "Box app client ID", Help = "From your Box app's Configuration page. Its redirect address must be http://localhost:53682." },
                AppClientSecret with { Advanced = false, Required = true, Label = "Box app client secret", Help = "Kept in the Keychain or Credential Manager." },
            ], AllModes)
        {
            ShareableNote = "Anyone with the link can view the file, if your Box company allows open links; otherwise people in your company.",
            Offered = false,
        },
        new(DestinationKind.AzureBlob, "Azure Blob Storage", "A container in an Azure storage account.", DestinationAuthStyle.Keys,
            [
                new("auth", "Sign in with", DestinationFieldKind.Choice)
                {
                    Default = "connectionString",
                    Choices = [new("connectionString", "Connection string"), new("accountKey", "Account name and key"), new("sas", "Container SAS URL")],
                },
                new("connectionString", "Connection string", DestinationFieldKind.Secret) { Required = true, DependsOn = "auth", DependsOnValues = ["connectionString"], Placeholder = "DefaultEndpointsProtocol=https;AccountName=...;AccountKey=...;EndpointSuffix=core.windows.net" },
                new("accountName", "Storage account name") { Required = true, DependsOn = "auth", DependsOnValues = ["accountKey"] },
                new("accountKey", "Account key", DestinationFieldKind.Secret) { Required = true, DependsOn = "auth", DependsOnValues = ["accountKey"] },
                new("sasUrl", "Container SAS URL", DestinationFieldKind.Secret) { Required = true, DependsOn = "auth", DependsOnValues = ["sas"], Placeholder = "https://ACCOUNT.blob.core.windows.net/CONTAINER?sv=...&sig=...", Help = "Needs create and write permission. With only a SAS, shareable links need a public address." },
                new("container", "Container") { Placeholder = "screenshots", Help = "Blank with a SAS URL uses the container the URL names." },
                new("endpoint", "Blob service address") { Advanced = true, Placeholder = "https://ACCOUNT.blob.core.windows.net", Help = "Only for other Azure clouds or a local emulator (Azurite)." },
                PublicBaseUrl,
            ], AllModes)
        {
            FolderLabel = "Folder in the container",
            ShareableNote = "A read-only link that lasts the number of days you choose (signed with the account key), or a public address if you set one.",
        },
        new(DestinationKind.S3, "Amazon S3 and compatible", "Amazon S3, Cloudflare R2, Google Cloud Storage (HMAC keys), MinIO or another S3 compatible service at its own address.", DestinationAuthStyle.Keys,
            [
                new("provider", "Service", DestinationFieldKind.Choice)
                {
                    Default = "aws",
                    Choices =
                    [
                        new("aws", "Amazon S3"), new("r2", "Cloudflare R2"), new("gcs", "Google Cloud Storage (HMAC keys)"),
                        new("minio", "MinIO"), new("custom", "Other S3 compatible service (its address)"),
                    ],
                },
                new("region", "Region") { Placeholder = "us-east-1", DependsOn = "provider", DependsOnValues = ["aws", "minio", "custom"] },
                new("accountId", "Cloudflare account ID") { Required = true, DependsOn = "provider", DependsOnValues = ["r2"] },
                new("endpoint", "Service address") { Required = true, DependsOn = "provider", DependsOnValues = ["minio", "custom"], Placeholder = "https://s3.example.com" },
                new("bucket", "Bucket") { Required = true },
                new("accessKeyId", "Access key ID", DestinationFieldKind.Secret) { Required = true },
                new("secretAccessKey", "Secret access key", DestinationFieldKind.Secret) { Required = true },
                new("pathStyle", "Bucket in the path, not the host name", DestinationFieldKind.Toggle) { Advanced = true, Help = "On for most self-hosted services. MinIO and custom addresses use it unless you turn it off." },
                PublicBaseUrl,
            ], AllModes)
        {
            FolderLabel = "Folder in the bucket",
            ShareableNote = "A signed read-only link that lasts up to 7 days, or a public address if you set one.",
        },
        new(DestinationKind.GoogleCloudStorage, "Google Cloud Storage", "A Google Cloud Storage bucket, with a service account key.", DestinationAuthStyle.Keys,
            [
                new("bucket", "Bucket") { Required = true },
                new("serviceAccountJson", "Service account key (JSON)", DestinationFieldKind.LongSecret) { Required = true, Help = "Paste the whole key file. The account needs Storage Object Creator (and Viewer for signed links)." },
                new("endpoint", "Storage address") { Advanced = true, Placeholder = "https://storage.googleapis.com", Help = "Only for a local emulator." },
                PublicBaseUrl,
            ], AllModes)
        {
            FolderLabel = "Folder in the bucket",
            ShareableNote = "A signed read-only link that lasts up to 7 days, or a public address if you set one.",
        },
        new(DestinationKind.WebDav, "WebDAV (Nextcloud, ownCloud)", "Any WebDAV server, including Nextcloud and ownCloud.", DestinationAuthStyle.Keys,
            [
                new("url", "WebDAV address") { Required = true, Placeholder = "https://cloud.example.com/remote.php/dav/files/USER/" },
                new("username", "User name") { Required = true },
                new("password", "Password or app password", DestinationFieldKind.Secret) { Required = true },
                new("nextcloud", "Make Nextcloud or ownCloud share links", DestinationFieldKind.Toggle) { Default = "true", Help = "Turn off for other WebDAV servers; then shareable links need a public address." },
                PublicBaseUrl,
            ], AllModes)
        {
            ShareableNote = "A Nextcloud or ownCloud public share link, or a public address if you set one.",
        },
        new(DestinationKind.Sftp, "SFTP", "Any server you can reach with SSH.", DestinationAuthStyle.Keys,
            [
                new("host", "Server") { Required = true, Placeholder = "files.example.com" },
                new("port", "Port", DestinationFieldKind.Number) { Default = "22" },
                new("username", "User name") { Required = true },
                new("auth", "Sign in with", DestinationFieldKind.Choice) { Default = "password", Choices = [new("password", "Password"), new("key", "Private key")] },
                new("password", "Password", DestinationFieldKind.Secret) { Required = true, DependsOn = "auth", DependsOnValues = ["password"] },
                new("privateKey", "Private key", DestinationFieldKind.LongSecret) { Required = true, DependsOn = "auth", DependsOnValues = ["key"], Help = "Paste the key (OpenSSH or PEM)." },
                new("passphrase", "Key passphrase", DestinationFieldKind.Secret) { DependsOn = "auth", DependsOnValues = ["key"] },
                new("hostKey", "Server fingerprint (SHA-256)") { Help = "Filled in by Test the first time, after you check it matches the server." },
                PublicBaseUrl with { Advanced = false, Help = "The web address the uploaded folder can be read at. Without it there is no shareable link." },
            ], AllModes)
        {
            FolderLabel = "Folder on the server",
            ShareableNote = "Needs a public address: SFTP itself has no shareable links.",
        },
        new(DestinationKind.LocalFolder, "Folder (iCloud Drive, synced folders)", "A folder on this computer, such as iCloud Drive or a folder another sync app watches.", DestinationAuthStyle.None,
            [
                new("path", "Folder") { Required = true, Placeholder = "~/Library/Mobile Documents/com~apple~CloudDocs/OddSnap" },
                PublicBaseUrl,
            ], [DestinationLinkMode.None, DestinationLinkMode.Private, DestinationLinkMode.Shareable])
        {
            FolderLabel = "Subfolder",
            ShareableNote = "Needs a public address. The private link is the file's place on this computer.",
        },
    ];

    public static DestinationInfo Info(DestinationKind kind) =>
        All.FirstOrDefault(i => i.Kind == kind) ?? throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown destination kind.");

    public static IDestinationAdapter Adapter(DestinationKind kind) => kind switch
    {
        DestinationKind.OneDrivePersonal or DestinationKind.OneDriveBusiness or DestinationKind.SharePoint => new GraphDriveAdapter(),
        DestinationKind.GoogleDrive => new GoogleDriveAdapter(),
        DestinationKind.Dropbox => new DropboxAdapter(),
        DestinationKind.Box => new BoxAdapter(),
        DestinationKind.AzureBlob => new AzureBlobAdapter(),
        DestinationKind.S3 => new S3Adapter(),
        DestinationKind.GoogleCloudStorage => new GoogleCloudStorageAdapter(),
        DestinationKind.WebDav => new WebDavAdapter(),
        DestinationKind.Sftp => new SftpAdapter(),
        DestinationKind.LocalFolder => new LocalFolderAdapter(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown destination kind."),
    };

    /// <summary>A new connection of <paramref name="kind"/> with each field's default filled in.</summary>
    public static DestinationConnection NewConnection(DestinationKind kind, string? name = null)
    {
        var info = Info(kind);
        var connection = new DestinationConnection { Kind = kind, Name = name ?? info.Name };
        foreach (var field in info.Fields.Where(f => !f.IsSecret && f.Default is not null))
            connection.Values[field.Key] = field.Default!;
        if (kind == DestinationKind.LocalFolder)
            connection.Folder = "";
        return connection;
    }

    /// <summary>
    /// What is missing before this connection can be used, in words, or null when nothing is.
    /// <paramref name="hasSecret"/> says whether a secret field holds a value.
    /// </summary>
    public static string? Missing(DestinationConnection connection, Func<string, bool> hasSecret, bool signedIn)
    {
        var info = Info(connection.Kind);
        foreach (var field in info.Fields.Where(f => f.Required && f.AppliesTo(connection)))
        {
            var filled = field.IsSecret ? hasSecret(field.Key) : connection.Get(field.Key).Trim().Length > 0;
            if (!filled)
                return $"fill in {field.Label}";
        }

        if (connection.Kind == DestinationKind.AzureBlob && connection.Get("auth") != "sas" && connection.Get("container").Trim().Length == 0)
            return "fill in Container";
        if (info.SignsInWithBrowser && !signedIn)
            return "sign in";
        return null;
    }
}
