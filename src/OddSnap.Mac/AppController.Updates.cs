using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;

namespace OddSnap.Mac;

/// <summary>Updates from Mac releases in Anthony's fork, and open at login.</summary>
internal sealed partial class AppController
{
    private static readonly HttpClient UpdateHttp = CreateUpdateClient();
    private bool _checkingForUpdates;

    private static HttpClient CreateUpdateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OddSnap-Mac-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    internal static Version CurrentVersion => UpdateChecker.Normalize(typeof(AppController).Assembly.GetName().Version ?? new Version(0, 0, 0));

    internal static string ChipName => RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "x64" : "arm64";

    /// <summary>Checks once a day when allowed, quietly unless there is something new.</summary>
    private void CheckForUpdatesInBackground()
    {
        if (_settings.AutoCheckForUpdates && UpdateChecker.IsDue(_settings.LastUpdateCheckUtc, DateTime.UtcNow))
            _ = CheckForUpdatesAsync(userAsked: false);
    }

    public async Task CheckForUpdatesAsync(bool userAsked)
    {
        if (_checkingForUpdates)
            return;
        _checkingForUpdates = true;
        try
        {
            var json = await UpdateHttp.GetStringAsync(UpdateChecker.ReleasesApi);
            var updated = _settings.Clone();
            updated.LastUpdateCheckUtc = DateTime.UtcNow;
            ApplySettings(updated);

            var release = UpdateChecker.PickUpdate(json, CurrentVersion, ChipName);
            if (release is null)
            {
                if (userAsked)
                    NoticeWindow.Show(L.T("You're up to date"), string.Format(L.T("OddSnap {0} is the newest Mac version in the releases."), CurrentVersion));
                return;
            }

            if (!userAsked && release.Version.ToString() == _settings.SkippedUpdateVersion)
                return;
            var window = new UpdateWindow(release, CurrentVersion,
                install: () => _ = InstallUpdateAsync(release),
                skip: () =>
                {
                    var skipped = _settings.Clone();
                    skipped.SkippedUpdateVersion = release.Version.ToString();
                    ApplySettings(skipped);
                });
            MacShell.ActivateApp();
            window.Show();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            MacLog.Warn("update", ex.Message);
            if (userAsked)
                NoticeWindow.Show(L.T("Couldn't check for updates"), ex.Message);
        }
        finally
        {
            _checkingForUpdates = false;
        }
    }

    /// <summary>
    /// Downloads the new zip and its signature, refuses it unless the signature matches the key built
    /// into this app, checks it is OddSnap at the version the release names, then swaps it in after
    /// this copy quits and opens it. The old copy goes to the Trash, so it can be put back.
    /// </summary>
    private async Task InstallUpdateAsync(MacRelease release)
    {
        var bundle = AppBundlePath();
        if (bundle is null)
        {
            NoticeWindow.Show(L.T("Update"), "This copy is not running from OddSnap.app, so it can't update itself. Download the zip from the release page instead.");
            MacShell.Open(release.PageUrl);
            return;
        }

        if (IsTranslocated(bundle))
        {
            NoticeWindow.Show(L.T("Update"), "macOS is running this copy from a temporary place because it was opened straight from Downloads, so it can't replace itself. Move OddSnap to your Applications folder, open it from there, and update again.");
            return;
        }

        var work = Path.Combine(_paths.CacheDirectory, $"update-{Guid.NewGuid():N}");
        try
        {
            ToastWindow.Show(L.T("Downloading update..."), $"OddSnap {release.Version}");
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, release.AssetName);
            await using (var stream = await UpdateHttp.GetStreamAsync(release.DownloadUrl))
            await using (var file = File.Create(zip))
                await stream.CopyToAsync(file);
            var signature = await DownloadSmallAsync(release.SignatureUrl, UpdateSignature.MaxSignatureBytes);
            if (!UpdateSignature.Verify(zip, signature))
                throw new InvalidOperationException("The download isn't signed with OddSnap's release key, so it wasn't installed.");

            var staged = Path.Combine(work, "unzipped");
            Directory.CreateDirectory(staged);
            await RunToolAsync("/usr/bin/ditto", "-x", "-k", zip, staged);
            var app = Path.Combine(staged, "OddSnap.app");
            var info = Path.Combine(app, "Contents", "Info");
            var identifier = await RunToolAsync("/usr/bin/defaults", "read", info, "CFBundleIdentifier");
            if (identifier.Trim() != "com.jasperdevs.oddsnap")
                throw new InvalidOperationException("The download is not OddSnap.");
            var shortVersion = await RunToolAsync("/usr/bin/defaults", "read", info, "CFBundleShortVersionString");
            if (!IsSameVersion(shortVersion, release.Version))
                throw new InvalidOperationException($"The download is version {shortVersion.Trim()}, not {release.Version}, so it wasn't installed.");
            await RunToolAsync("/usr/bin/codesign", "--verify", "--deep", "--strict", app);

            var startInfo = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            foreach (var argument in new[] { "-c", SwapScript, "oddsnap-update", Environment.ProcessId.ToString(), bundle, app, "/usr/bin/open" })
                startInfo.ArgumentList.Add(argument);
            Process.Start(startInfo)?.Dispose();
            MacLog.Info("update", $"Installing {release.Version}; quitting so it can be swapped in.");
            Quit();
        }
        catch (Exception ex)
        {
            MacLog.Error("update", ex, "Update failed.");
            TryDeleteDirectory(work);
            NoticeWindow.Show(L.T("Update failed"), ex.Message);
        }
    }

    /// <summary>
    /// Waits for OddSnap ($1) to quit, copies the new app ($3) next to the old one ($2), then swaps
    /// them. If the swap fails half way, the old app is put back, so OddSnap is never left missing.
    /// Nothing is deleted: the old app and any leftovers go to the Trash. $4 opens the result
    /// (always /usr/bin/open, except in tests).
    /// </summary>
    internal const string SwapScript =
        "while kill -0 \"$1\" 2>/dev/null; do sleep 0.5; done; " +
        "mkdir -p \"$HOME/.Trash\"; stamp=$(date +%Y%m%d-%H%M%S); staged=\"${2%.app}.updating.app\"; " +
        "if [ -e \"$staged\" ]; then mv \"$staged\" \"$HOME/.Trash/OddSnap-leftover-$stamp.app\"; fi; " +
        "if ! /usr/bin/ditto \"$3\" \"$staged\"; then " +
        "if [ -e \"$staged\" ]; then mv \"$staged\" \"$HOME/.Trash/OddSnap-failed-$stamp.app\"; fi; \"$4\" \"$2\"; exit 1; fi; " +
        "if mv \"$2\" \"$HOME/.Trash/OddSnap-$stamp.app\"; then " +
        "if mv \"$staged\" \"$2\"; then xattr -dr com.apple.quarantine \"$2\"; " +
        "else mv \"$HOME/.Trash/OddSnap-$stamp.app\" \"$2\"; mv \"$staged\" \"$HOME/.Trash/OddSnap-failed-$stamp.app\"; fi; " +
        "else mv \"$staged\" \"$HOME/.Trash/OddSnap-failed-$stamp.app\"; fi; " +
        "\"$4\" \"$2\"";

    /// <summary>A copy opened straight from Downloads runs from a read-only App Translocation folder.</summary>
    internal static bool IsTranslocated(string bundlePath) =>
        bundlePath.Contains("/AppTranslocation/", StringComparison.Ordinal);

    /// <summary>The bundle's version matches the release's, ignoring a suffix such as "-beta" as the tag does.</summary>
    internal static bool IsSameVersion(string bundleShortVersion, Version releaseVersion) =>
        UpdateChecker.ParseTag(UpdateChecker.TagPrefix + bundleShortVersion.Trim()) == releaseVersion;

    private static async Task<byte[]> DownloadSmallAsync(string url, int maxBytes)
    {
        using var response = await UpdateHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await stream.ReadAsync(chunk)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxBytes)
                throw new InvalidOperationException("The signature file is too large to be one.");
        }

        return buffer.ToArray();
    }

    private static async Task<string> RunToolAsync(string tool, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{tool} did not start.");
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(tool)} failed: {error.Trim()}");
        return output;
    }

    // ── Open at login ──────────────────────────────────────────────────────────

    public LoginItemStatus LoginStatus => LoginItem.Status();

    public void SetOpenAtLogin(bool enabled)
    {
        if (!LoginItem.SetEnabled(enabled) || (enabled && LoginItem.Status() == LoginItemStatus.RequiresApproval))
        {
            NoticeWindow.Show(L.T("Open at login"), "macOS wants you to allow OddSnap in System Settings, General, Login Items.");
            LoginItem.OpenSettings();
        }
    }
}
