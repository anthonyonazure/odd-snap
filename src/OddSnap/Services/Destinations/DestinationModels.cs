using System.Text.Json.Serialization;

namespace OddSnap.Services.Destinations;

// Cloud destinations: named connections to cloud storage (OneDrive, Google Drive, S3 and the
// rest) that any capture can be sent to. They live beside the original single upload slot
// (UploadService), in their own files, so the app can keep taking updates from upstream.
// Everything in this folder is platform neutral: the Windows app compiles it, and the Mac app
// links it. Secrets never live on these classes; see IDestinationSecretStore.

/// <summary>The kinds of storage a connection can point at. Saved by number, so never renumber.</summary>
public enum DestinationKind
{
    OneDrivePersonal = 1,
    OneDriveBusiness = 2,
    SharePoint = 3,
    GoogleDrive = 4,
    Dropbox = 5,
    Box = 6,
    AzureBlob = 7,
    S3 = 8,
    GoogleCloudStorage = 9,
    WebDav = 10,
    Sftp = 11,
    LocalFolder = 12,
}

/// <summary>What goes on the clipboard after an upload.</summary>
public enum DestinationLinkMode
{
    /// <summary>Nothing: the file is uploaded and the clipboard is left alone.</summary>
    None = 0,

    /// <summary>A link only the owner (or people already allowed in) can open.</summary>
    Private = 1,

    /// <summary>A link anyone who has it can open (for blob stores, a time limited signed link unless a public address is set).</summary>
    Shareable = 2,
}

public enum DestinationFieldKind
{
    Text,
    Secret,

    /// <summary>A secret that spans lines: a private key or a service account file.</summary>
    LongSecret,
    Number,
    Choice,
    Toggle,
}

/// <summary>How a connection signs in.</summary>
public enum DestinationAuthStyle
{
    /// <summary>Browser sign-in (OAuth with PKCE); the renewable sign-in is kept as a secret.</summary>
    Browser,

    /// <summary>Keys, passwords or tokens typed into the connection's fields.</summary>
    Keys,

    /// <summary>Nothing to sign in to (a folder on this computer).</summary>
    None,
}

/// <summary>One setting a kind of destination needs. The settings windows on both platforms are built from these.</summary>
public sealed record DestinationField(string Key, string Label, DestinationFieldKind Kind = DestinationFieldKind.Text)
{
    public string? Help { get; init; }
    public bool Required { get; init; }
    public string? Placeholder { get; init; }
    public string? Default { get; init; }

    /// <summary>For <see cref="DestinationFieldKind.Choice"/>: the saved value and what people see.</summary>
    public IReadOnlyList<DestinationChoice> Choices { get; init; } = [];

    /// <summary>Shown under "Advanced"; most people never need it.</summary>
    public bool Advanced { get; init; }

    /// <summary>Only shown (and only required) while the field <see cref="DependsOn"/> holds one of <see cref="DependsOnValues"/>.</summary>
    public string? DependsOn { get; init; }

    public IReadOnlyList<string> DependsOnValues { get; init; } = [];

    public bool IsSecret => Kind is DestinationFieldKind.Secret or DestinationFieldKind.LongSecret;

    /// <summary>Whether this field applies, given the connection's current (non-secret) values.</summary>
    public bool AppliesTo(DestinationConnection connection) =>
        DependsOn is null || DependsOnValues.Contains(connection.Get(DependsOn), StringComparer.OrdinalIgnoreCase);
}

public sealed record DestinationChoice(string Value, string Label);

/// <summary>
/// A named connection to one storage account, bucket, container, server or folder. Saved in
/// destinations.json without any secret: passwords, keys and sign-ins are kept in the macOS
/// Keychain or the Windows Credential Manager under the connection's <see cref="Id"/>.
/// </summary>
public sealed class DestinationConnection
{
    public string Id { get; set; } = NewId();
    public string Name { get; set; } = "";
    public DestinationKind Kind { get; set; }

    /// <summary>The kind's non-secret settings, by field key.</summary>
    public Dictionary<string, string> Values { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Folder inside the store (bucket, container, drive or library) that captures go to; "/" separated.</summary>
    public string Folder { get; set; } = "OddSnap";

    /// <summary>File name pattern for uploads, with the same tokens as the save name ({year}, {month}, {name}...). Blank keeps the capture's own name.</summary>
    public string NamingPattern { get; set; } = "";

    public DestinationLinkMode LinkMode { get; set; } = DestinationLinkMode.Shareable;

    /// <summary>How long a signed shareable link lasts, for stores whose shareable links expire.</summary>
    public int LinkDays { get; set; } = 7;

    /// <summary>Every capture goes here on its own, without being asked.</summary>
    public bool Automatic { get; set; }

    /// <summary>Who this connection is signed in as, or where it points, for Settings to show. Not a secret.</summary>
    public string? Account { get; set; }

    public string Get(string key) => Values.TryGetValue(key, out var value) ? value : "";

    public void Set(string key, string? value)
    {
        if (string.IsNullOrEmpty(value))
            Values.Remove(key);
        else
            Values[key] = value;
    }

    public DestinationConnection Clone() => new()
    {
        Id = Id,
        Name = Name,
        Kind = Kind,
        Values = new Dictionary<string, string>(Values, StringComparer.Ordinal),
        Folder = Folder,
        NamingPattern = NamingPattern,
        LinkMode = LinkMode,
        LinkDays = LinkDays,
        Automatic = Automatic,
        Account = Account,
    };

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? DestinationCatalog.Info(Kind).Name : Name.Trim();
}

/// <summary>A local file on its way up, and the name and folder it will have there.</summary>
public sealed record DestinationFile(string LocalPath, string RemotePath, string ContentType, long Length)
{
    /// <summary>The last part of <see cref="RemotePath"/>.</summary>
    public string FileName => RemotePath[(RemotePath.LastIndexOf('/') + 1)..];

    /// <summary>The folder part of <see cref="RemotePath"/>, without a trailing slash; empty at the top.</summary>
    public string FolderPath => RemotePath.Contains('/') ? RemotePath[..RemotePath.LastIndexOf('/')] : "";
}

/// <summary>Where an upload landed: the path (which may differ from the one asked for, after a rename) and what the store calls it.</summary>
public sealed record DestinationStored(string RemotePath, string? Id = null, string? WebUrl = null)
{
    /// <summary>Anything else a store needs later to make a link (a drive ID, a share token).</summary>
    public string? Extra { get; init; }
}

/// <summary>What a capture is, for the naming pattern.</summary>
public sealed record DestinationCaptureInfo(int Width = 0, int Height = 0, string? Process = null);

/// <summary>The outcome of sending one file to one connection, in words a person can act on.</summary>
public sealed record DestinationResult
{
    public bool Success { get; init; }

    /// <summary>The link for the clipboard, by the connection's link mode; null for "no link".</summary>
    public string? Link { get; init; }

    public string? RemotePath { get; init; }

    /// <summary>What the store calls the file (an item ID, or the path), and anything else it needs to find it again.</summary>
    public DestinationStored? Stored { get; init; }

    public string? Error { get; init; }

    /// <summary>A retry might work (a dropped connection, a busy service); false when settings must change first.</summary>
    public bool CanRetry { get; init; }

    /// <summary>Something worth saying beside a success (for example, "the link lasts 7 days").</summary>
    public string? Note { get; init; }

    /// <summary>An SFTP server's fingerprint, when it isn't trusted yet; Settings offers to trust it.</summary>
    public string? HostFingerprint { get; init; }

    public static DestinationResult Failed(string error, bool canRetry) => new() { Error = error, CanRetry = canRetry };
}

/// <summary>
/// A failure a person can act on. Adapters throw it with plain words; <see cref="Retryable"/>
/// says whether trying again could help.
/// </summary>
public sealed class DestinationException(string message, bool retryable = false, Exception? inner = null)
    : Exception(message, inner)
{
    public bool Retryable { get; } = retryable;

    /// <summary>The service refused the sign-in or keys (HTTP 401), which a fresh token may fix.</summary>
    public bool Unauthorized { get; init; }

    /// <summary>An SFTP server's fingerprint, when it isn't trusted yet; Settings offers to trust it.</summary>
    public string? HostFingerprint { get; init; }
}
