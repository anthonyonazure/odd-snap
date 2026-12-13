using System.Text.Json;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Services;

namespace OddSnap.Mac;

internal sealed partial class AppController
{
    private OneDriveSignIn? _oneDrive;

    /// <summary>OneDrive's sign-in, kept in the Keychain.</summary>
    public OneDriveSignIn OneDrive => _oneDrive ??= new OneDriveSignIn(new MacKeychain());

    /// <summary>
    /// The settings an upload to <paramref name="destination"/> uses, or why it can't start. For
    /// OneDrive that is a copy holding a fresh access token from the sign-in (the token is never
    /// saved); a token pasted before sign-in existed still works until it runs out.
    /// </summary>
    internal async Task<(UploadSettings Settings, string? Error)> UploadSettingsForAsync(UploadDestination destination, UploadSettings settings)
    {
        if (destination != UploadDestination.OneDrive)
            return (settings, UploadService.GetConfigurationError(destination, settings));
        if (!OneDrive.IsSignedIn)
            return (settings, string.IsNullOrWhiteSpace(settings.OneDriveAccessToken) ? OneDriveNotSignedInText : null);

        var (token, error) = await OneDrive.AccessTokenAsync();
        if (token is null)
        {
            MacLog.Warn("upload", "OneDrive: " + error);
            return (settings, error);
        }

        var copy = JsonSerializer.Deserialize<UploadSettings>(JsonSerializer.Serialize(settings, MacSettingsStore.JsonOptions), MacSettingsStore.JsonOptions)!;
        copy.OneDriveAccessToken = token;
        return (copy, null);
    }

    internal const string OneDriveNotSignedInText = "Sign in to OneDrive in Settings, Uploads.";
}
