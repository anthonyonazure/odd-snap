using OddSnap.Services;

namespace OddSnap.Mac.Services;

/// <summary>
/// The upload settings that are secrets: the same fields the Windows app protects with DPAPI
/// (SensitiveSettingsProtection), kept in the Keychain on the Mac instead of the settings file.
/// </summary>
internal static class UploadSecrets
{
    public sealed record Field(string Name, Func<UploadSettings, string> Get, Action<UploadSettings, string> Set)
    {
        /// <summary>The Keychain account name for this secret.</summary>
        public string Account => "ImageUpload." + Name;
    }

    public static IReadOnlyList<Field> Fields { get; } =
    [
        new(nameof(UploadSettings.ImgurClientId), s => s.ImgurClientId, (s, v) => s.ImgurClientId = v),
        new(nameof(UploadSettings.ImgurAccessToken), s => s.ImgurAccessToken, (s, v) => s.ImgurAccessToken = v),
        new(nameof(UploadSettings.ImgBBApiKey), s => s.ImgBBApiKey, (s, v) => s.ImgBBApiKey = v),
        new(nameof(UploadSettings.ImgPileApiToken), s => s.ImgPileApiToken, (s, v) => s.ImgPileApiToken = v),
        new(nameof(UploadSettings.GyazoAccessToken), s => s.GyazoAccessToken, (s, v) => s.GyazoAccessToken = v),
        new(nameof(UploadSettings.DropboxAccessToken), s => s.DropboxAccessToken, (s, v) => s.DropboxAccessToken = v),
        new(nameof(UploadSettings.GoogleDriveAccessToken), s => s.GoogleDriveAccessToken, (s, v) => s.GoogleDriveAccessToken = v),
        new(nameof(UploadSettings.OneDriveAccessToken), s => s.OneDriveAccessToken, (s, v) => s.OneDriveAccessToken = v),
        new(nameof(UploadSettings.AzureBlobSasUrl), s => s.AzureBlobSasUrl, (s, v) => s.AzureBlobSasUrl = v),
        new(nameof(UploadSettings.GitHubToken), s => s.GitHubToken, (s, v) => s.GitHubToken = v),
        new(nameof(UploadSettings.ImmichApiKey), s => s.ImmichApiKey, (s, v) => s.ImmichApiKey = v),
        new(nameof(UploadSettings.FtpPassword), s => s.FtpPassword, (s, v) => s.FtpPassword = v),
        new(nameof(UploadSettings.SftpPassword), s => s.SftpPassword, (s, v) => s.SftpPassword = v),
        new(nameof(UploadSettings.WebDavPassword), s => s.WebDavPassword, (s, v) => s.WebDavPassword = v),
        new(nameof(UploadSettings.S3AccessKey), s => s.S3AccessKey, (s, v) => s.S3AccessKey = v),
        new(nameof(UploadSettings.S3SecretKey), s => s.S3SecretKey, (s, v) => s.S3SecretKey = v),
        new(nameof(UploadSettings.CustomHeaders), s => s.CustomHeaders, (s, v) => s.CustomHeaders = v),
        // A custom endpoint's address often carries its token (a webhook URL), so it is a secret too.
        new(nameof(UploadSettings.CustomUploadUrl), s => s.CustomUploadUrl, (s, v) => s.CustomUploadUrl = v),
    ];

    public static bool IsSecret(string propertyName) => Fields.Any(f => f.Name == propertyName);
}
