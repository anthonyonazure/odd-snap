using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using OddSnap.Models;
using OddSnap.Services;
using OddSnap.Services.Destinations;
using OddSnap.UI;

namespace OddSnap;

/// <summary>
/// Cloud destinations on Windows: the saved connections (destinations.json beside settings.json,
/// secrets in the Credential Manager), sending a capture to one with progress, a link and Retry,
/// the automatic ones after every capture, and the startup switches checks use
/// (--destination-import FILE, --destination-test NAME, --upload FILE --to NAME).
/// Kept in its own files so the upstream app stays easy to update.
/// </summary>
public partial class App
{
    private static DestinationStore? _destinationStore;
    private static DestinationSettings? _destinationSettings;
    private static DestinationUploader? _destinationUploader;
    private static readonly object DestinationGate = new();

    public static DestinationUploader CloudUploader
    {
        get
        {
            lock (DestinationGate)
                return _destinationUploader ??= new DestinationUploader(new WindowsCredentialVault());
        }
    }

    private static DestinationStore CloudStore => _destinationStore ??= new DestinationStore(Path.Combine(AppStoragePaths.DataDirectory, "destinations.json"));

    /// <summary>The saved connections (loaded on first use).</summary>
    public static IReadOnlyList<DestinationConnection> CloudConnections
    {
        get
        {
            lock (DestinationGate)
            {
                _destinationSettings ??= CloudStore.Load();
                return _destinationSettings.Connections.Select(c => c.Clone()).ToList();
            }
        }
    }

    public static event Action? CloudConnectionsChanged;

    public static void SaveCloudConnections(IEnumerable<DestinationConnection> connections)
    {
        lock (DestinationGate)
        {
            _destinationSettings ??= CloudStore.Load();
            _destinationSettings.Connections = connections.Select(c => c.Clone()).ToList();
            try
            {
                CloudStore.Save(_destinationSettings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppDiagnostics.LogError("destinations.save", ex);
                ToastWindow.ShowError("Couldn't save cloud destinations", ex.Message);
            }
        }

        CloudConnectionsChanged?.Invoke();
    }

    public static void RemoveCloudConnection(DestinationConnection connection)
    {
        if (!DestinationSecretKeys.Forget(CloudUploader.Secrets, connection))
            AppDiagnostics.LogWarning("destinations.remove", $"Credential Manager kept some secrets of {connection.Id}.");
        SaveCloudConnections(CloudConnections.Where(c => c.Id != connection.Id));
    }

    /// <summary>
    /// Sends a file to one connection, showing progress in a small window (which turns into the
    /// link, or the reason and a Retry button), copies the link as the connection asks and records
    /// it in History. The saved capture is only ever read.
    /// </summary>
    public static async Task<DestinationResult> SendToCloudAsync(DestinationConnection connection, string path, DestinationCaptureInfo? info = null, bool copyLink = true)
    {
        var clipboardToken = ClipboardService.CaptureLinkToken();
        var status = CloudUploadStatusWindow.Begin(connection.DisplayName, path);
        var progress = new Progress<double>(fraction => status.ShowProgress(fraction));
        var result = await Task.Run(() => CloudUploader.UploadAsync(connection, path, info, progress, CancellationToken.None));
        var app = Current as App;
        if (result.Success)
        {
            var copied = false;
            if (result.Link is not null && copyLink
                && app?._settingsService?.Settings.AfterCapture != AfterCaptureAction.PreviewOnly)
            {
                try
                {
                    copied = ClipboardService.TryCopyLink(result.Link, clipboardToken);
                }
                catch (Exception ex)
                {
                    AppDiagnostics.LogWarning("destinations.copy-link", $"The link could not be copied: {ex.Message}");
                }
            }

            app?.SaveUploadSuccess(path, null, result.Link ?? "", connection.DisplayName);
            SoundService.PlayUploadDoneSound();
            status.ShowSuccess(result.Link, copied, result.Note);
        }
        else
        {
            app?.SaveUploadFailure(path, null, connection.DisplayName, result.Error ?? "Upload failed");
            status.ShowFailure(result.Error ?? "Upload failed.", File.Exists(path) ? () => _ = SendToCloudAsync(connection, path, info, copyLink) : null);
        }

        return result;
    }

    /// <summary>Sends a finished capture (screenshot, scrolling capture, recording or GIF) to every automatic connection, one after another.</summary>
    internal static void SendToAutomaticDestinations(string? path, string label)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;
        var automatic = CloudConnections.Where(c => c.Automatic).ToList();
        if (automatic.Count == 0)
            return;
        AppDiagnostics.LogInfo("destinations.auto", $"{label} {Path.GetFileName(path)} goes to {automatic.Count} automatic destinations.");
        _ = SendAllAsync(automatic, path);
    }

    private static async Task SendAllAsync(List<DestinationConnection> connections, string path)
    {
        foreach (var connection in connections)
            await SendToCloudAsync(connection, path, copyLink: false);
    }

    private static DestinationConnection? FindCloudConnection(string? nameOrId) =>
        CloudConnections.FirstOrDefault(c => c.Id == nameOrId)
        ?? CloudConnections.FirstOrDefault(c => string.Equals(c.DisplayName, nameOrId, StringComparison.OrdinalIgnoreCase));

    // ── Startup switches, for scripted checks ─────────────────────────────────

    /// <summary>Every value that follows <paramref name="name"/> on the command line, in order.</summary>
    private static List<string> ArgsAfter(IReadOnlyList<string> args, string name)
    {
        var values = new List<string>();
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                values.Add(args[i + 1]);
        }

        return values;
    }

    /// <summary>
    /// Runs --destination-import FILE, then each --destination-signin NAME, then each --destination-test NAME, then each
    /// --upload FILE --to NAME pair, in order, once the app has started. --exit-after-destinations
    /// closes OddSnap when they are done (for scripted checks).
    /// </summary>
    private void RunCloudDestinationSwitches(IReadOnlyList<string> args)
    {
        var imports = ArgsAfter(args, "--destination-import");
        var signIns = ArgsAfter(args, "--destination-signin");
        var tests = ArgsAfter(args, "--destination-test");
        var uploads = ArgsAfter(args, "--upload");
        var targets = ArgsAfter(args, "--to");
        var exit = args.Any(a => a.Equals("--exit-after-destinations", StringComparison.OrdinalIgnoreCase));
        if (imports.Count == 0 && signIns.Count == 0 && tests.Count == 0 && uploads.Count == 0)
            return;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            foreach (var import in imports)
                ImportCloudConnections(import);
            foreach (var signIn in signIns)
            {
                var connection = FindCloudConnection(signIn);
                if (connection is null)
                {
                    AppDiagnostics.LogWarning("destinations.signin", $"No destination called {signIn}.");
                    continue;
                }

                try
                {
                    await CloudUploader.Tokens.SignInAsync(connection, CloudDestinationEditorWindow.OpenBrowser, CancellationToken.None);
                    AppDiagnostics.LogInfo("destinations.signin", $"Command sign-in of {connection.Id} done.");
                }
                catch (DestinationException ex)
                {
                    AppDiagnostics.LogWarning("destinations.signin", $"Command sign-in of {connection.Id} did not finish: {ex.Message}");
                }
            }

            foreach (var test in tests)
            {
                var connection = FindCloudConnection(test);
                var result = connection is null
                    ? DestinationResult.Failed($"No destination called {test}.", false)
                    : await Task.Run(() => CloudUploader.TestAsync(connection, CancellationToken.None));
                AppDiagnostics.LogInfo("destinations.test", result.Success ? $"Test of {test} passed: {result.Note}" : $"Test of {test} failed: {result.Error} {result.HostFingerprint}");
            }

            for (var i = 0; i < uploads.Count; i++)
            {
                var upload = uploads[i];
                var connection = FindCloudConnection(i < targets.Count ? targets[i] : null);
                if (connection is null || !File.Exists(upload))
                {
                    AppDiagnostics.LogWarning("destinations.command", $"--upload needs an existing file and a destination: file found {File.Exists(upload)}, destination found {connection is not null}.");
                    continue;
                }

                var result = await SendToCloudAsync(connection, upload);
                AppDiagnostics.LogInfo("destinations.command", result.Success
                    ? $"Command upload to {connection.Id} done: {result.RemotePath}, link {(result.Link is null ? "none" : Uri.TryCreate(result.Link, UriKind.Absolute, out var u) ? u.Host : "local")}."
                    : $"Command upload to {connection.Id} failed: {result.Error}");
            }

            if (exit)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                Shutdown();
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>Adds connections (and their secrets, into the Credential Manager) from a JSON file or named pipe, then deletes the file.</summary>
    private static void ImportCloudConnections(string file)
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(file));
            var entries = node is JsonArray array ? array.ToList() : [node];
            var list = CloudConnections.ToList();
            foreach (var entry in entries)
            {
                var connection = entry!["connection"].Deserialize<DestinationConnection>(DestinationStore.JsonOptions)!;
                foreach (var (key, value) in entry["secrets"]?.AsObject() ?? [])
                {
                    if (!CloudUploader.Secrets.Set(DestinationSecretKeys.For(connection.Id, key), value?.GetValue<string>()))
                        AppDiagnostics.LogWarning("destinations.import", $"Credential Manager refused a secret for {connection.Id}.");
                }

                list.RemoveAll(c => c.Id == connection.Id);
                list.Add(connection);
                AppDiagnostics.LogInfo("destinations.import", $"Imported {DestinationUploader.Describe(connection)}.");
            }

            SaveCloudConnections(list);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or NullReferenceException)
        {
            AppDiagnostics.LogWarning("destinations.import", $"--destination-import failed: {ex.Message}");
        }
        finally
        {
            // A named pipe (\\.\pipe\NAME) lets a check hand over secrets without them touching the disk; there is nothing to delete.
            if (!file.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
