using System.Text.Json;
using System.Text.Json.Nodes;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;
using OddSnap.Services;
using OddSnap.Services.Destinations;
using OddSnap.Services.Destinations.OAuth;

namespace OddSnap.Mac;

/// <summary>A card (or anything else) that shows how an upload is going.</summary>
internal interface IUploadProgressView
{
    bool IsOpen { get; }

    void ShowUploading(string target, double? fraction);

    void ShowUploaded(string target, string? link, bool copied, string? note);

    void ShowUploadFailed(string message, Action? retry);
}

/// <summary>
/// Cloud destinations on the Mac: the saved connections (destinations.json beside settings.json,
/// secrets in the Keychain), sending a capture to one, the automatic ones after every capture,
/// and the command-line switches checks use (--upload FILE --to NAME, --destination-import,
/// --destination-test).
/// </summary>
internal sealed partial class AppController
{
    private DestinationStore? _destinationStore;
    private DestinationSettings _destinations = new();
    private DestinationUploader? _destinationUploader;

    public DestinationUploader Destinations => _destinationUploader ??= new DestinationUploader(new KeychainDestinationSecrets(new MacKeychain()));

    public IReadOnlyList<DestinationConnection> Connections => _destinations.Connections;

    private DestinationStore DestinationFile => _destinationStore ??= new DestinationStore(Path.Combine(_paths.DataDirectory, "destinations.json"));

    private void LoadDestinations()
    {
        _destinations = DestinationFile.Load();
        try
        {
            ImportLegacyOneDrive();
        }
        catch (Exception ex)
        {
            MacLog.Error("destinations", ex, "The earlier OneDrive sign-in could not be carried over.");
        }

        MacLog.Info("destinations", $"{_destinations.Connections.Count} cloud destinations, {_destinations.Connections.Count(c => c.Automatic)} automatic.");
    }

    /// <summary>Saves the connections (never their secrets) and refreshes anything that lists them.</summary>
    public void SaveConnections(IEnumerable<DestinationConnection> connections)
    {
        _destinations.Connections = connections.Select(c => c.Clone()).ToList();
        try
        {
            DestinationFile.Save(_destinations);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MacLog.Error("destinations", ex, "Cloud destinations could not be saved.");
            NoticeWindow.Show(L.T("Couldn't save cloud destinations"), ex.Message);
        }

        RefreshTrayMenu();
    }

    public void RemoveConnection(DestinationConnection connection)
    {
        if (!DestinationSecretKeys.Forget(Destinations.Secrets, connection))
            MacLog.Warn("destinations", $"The Keychain kept some secrets of {connection.Id}.");
        SaveConnections(_destinations.Connections.Where(c => c.Id != connection.Id));
        MacLog.Info("destinations", $"Removed {connection.Kind} connection {connection.Id}.");
    }

    /// <summary>
    /// The earlier OneDrive sign-in (one account, in Settings, Uploads) also becomes a "OneDrive"
    /// connection, once, so nobody has to sign in again to use it from the card. The earlier
    /// setting is left exactly as it was: if OneDrive was the automatic upload for screenshots it
    /// stays that way, and recordings don't start uploading on their own.
    /// </summary>
    private void ImportLegacyOneDrive()
    {
        if (_destinations.LegacyImported)
            return;
        var keychain = new MacKeychain();
        var connection = LegacyOneDriveConnection(keychain.Get(OneDriveSignIn.RefreshAccount), keychain.Get(OneDriveSignIn.AccountNameAccount),
            _settings.ImageUploadSettings.OneDriveFolder, _destinations.Connections);
        if (connection is not null && !Destinations.Secrets.Set(DestinationSecretKeys.For(connection.Id, DestinationSecretKeys.RefreshToken), keychain.Get(OneDriveSignIn.RefreshAccount)))
            return;
        if (connection is not null)
            _destinations.Connections.Add(connection);
        _destinations.LegacyImported = true;
        DestinationFile.Save(_destinations);
        if (connection is not null)
            MacLog.Info("destinations", $"Carried the OneDrive sign-in over to cloud destination {connection.Id}; the upload setting is unchanged.");
    }

    /// <summary>The connection the earlier OneDrive sign-in becomes, or null when there is none (or one already exists).</summary>
    internal static DestinationConnection? LegacyOneDriveConnection(string? refreshToken, string? account, string? folder, IReadOnlyList<DestinationConnection> existing)
    {
        if (string.IsNullOrEmpty(refreshToken) || existing.Any(c => c.Kind == DestinationKind.OneDrivePersonal))
            return null;
        var connection = DestinationCatalog.NewConnection(DestinationKind.OneDrivePersonal, "OneDrive");
        connection.Folder = string.IsNullOrWhiteSpace(folder) ? "OddSnap" : folder.Trim('/');
        connection.Account = account;
        connection.Automatic = false;
        connection.LinkMode = DestinationLinkMode.Shareable;
        return connection;
    }

    // ── Sending ─────────────────────────────────────────────────────────────────

    /// <summary>Where a capture can be sent from its card: the single upload setting (when set) and every connection.</summary>
    internal IReadOnlyList<(string Id, string Title)> UploadChoices()
    {
        var choices = new List<(string Id, string Title)>();
        if (_settings.ImageUploadDestination != UploadDestination.None)
            choices.Add(("legacy", UploadTargetName(_settings.ImageUploadDestination)));
        choices.AddRange(_destinations.Connections.Select(c => ("dest:" + c.Id, c.DisplayName)));
        return choices;
    }

    /// <summary>Runs one choice from <see cref="UploadChoices"/>.</summary>
    internal Task UploadChoiceAsync(string choice, CaptureOutput output, IUploadProgressView? view, CaptureCardWindow? card)
    {
        if (choice == "legacy")
            return UploadAsync(output, card);
        var connection = _destinations.Connections.FirstOrDefault(c => "dest:" + c.Id == choice);
        return connection is null ? Task.CompletedTask : SendAsync(connection, output.FilePath, new DestinationCaptureInfo(output.Width, output.Height), view);
    }

    /// <summary>
    /// Sends a file to one connection, with progress on <paramref name="view"/> (or a toast once
    /// the card has gone), copies the link as the connection asks, and records it in History.
    /// A failure offers Retry; the file on this Mac is never touched.
    /// </summary>
    public async Task<DestinationResult> SendAsync(DestinationConnection connection, string path, DestinationCaptureInfo? info, IUploadProgressView? view, bool copyLink = true)
    {
        var clipboardTicket = _clipboardLinks.Begin(copyLink && _settings.AfterCapture != AfterCaptureAction.PreviewOnly);
        using var hold = HoldCacheFile(path);
        var target = connection.DisplayName;
        MacLog.Info("destinations", $"Sending {Path.GetFileName(path)} to {DestinationUploader.Describe(connection)}.");
        var lastShown = -1;
        var progress = new Progress<double>(fraction =>
        {
            var percent = (int)(fraction * 100);
            if (percent == lastShown)
                return;
            lastShown = percent;
            if (view is { IsOpen: true })
                view.ShowUploading(target, fraction);
        });
        if (view is { IsOpen: true })
            view.ShowUploading(target, null);
        else
            ToastWindow.Show(target, L.T("Uploading…"));

        var result = await Task.Run(() => Destinations.UploadAsync(connection, path, info, progress, CancellationToken.None));
        if (result.Success)
        {
            var copied = _clipboardLinks.TryCopy(clipboardTicket, result.Link, _settings.AfterCapture != AfterCaptureAction.PreviewOnly);
            _history.SetUpload(path, result.Link, target, null);
            MacLog.Info("destinations", $"Uploaded to {connection.Kind} {connection.Id} as {result.RemotePath}; link {(result.Link is null ? "none" : LinkHost(result.Link))}.");
            if (view is { IsOpen: true })
            {
                view.ShowUploaded(target, result.Link, copied, result.Note);
            }
            else
            {
                var words = result.Link is null ? L.T("Uploaded.") : copied ? L.T("Uploaded. Link copied.") : L.T("Uploaded.");
                if (result.Note is not null)
                    words += " " + result.Note;
                if (result.Link is not null && IsWebLink(result.Link))
                    ToastWindow.Show(target, words, actionLabel: L.T("Open Link"), action: () => MacShell.Open(result.Link));
                else
                    ToastWindow.Show(target, words);
            }
        }
        else
        {
            _history.SetUpload(path, null, target, result.Error);
            MacLog.Warn("destinations", $"Upload to {connection.Kind} {connection.Id} failed: {result.Error}");
            Action retry = () => _ = SendAsync(connection, path, info, view is { IsOpen: true } ? view : null, copyLink);
            var message = $"{L.T("Upload failed")}: {result.Error} {L.T("The capture is still saved on this Mac.")}";
            if (view is { IsOpen: true })
                view.ShowUploadFailed(message, File.Exists(path) ? retry : null);
            else
                NoticeWindow.Show(string.Format(L.T("Upload to {0} failed"), target), message, File.Exists(path) ? L.T("Retry") : null, File.Exists(path) ? retry : null);
        }

        return result;
    }

    /// <summary>Sends a finished capture or recording to every automatic connection, one after another.</summary>
    internal void SendAutomatically(string path, DestinationCaptureInfo? info, IUploadProgressView? view)
    {
        var automatic = _destinations.Connections.Where(c => c.Automatic).Select(c => c.Clone()).ToList();
        if (automatic.Count > 0)
            _ = SendAllAsync(automatic, path, info, view);
    }

    private async Task SendAllAsync(List<DestinationConnection> connections, string path, DestinationCaptureInfo? info, IUploadProgressView? view)
    {
        // Held for the whole run, so a cache-only capture outlives its card while it uploads.
        using var hold = HoldCacheFile(path);
        foreach (var connection in connections)
            await SendAsync(connection, path, info, view, copyLink: false);
    }

    internal bool HasAutomaticDestinations => _destinations.Connections.Any(c => c.Automatic);

    private static string LinkHost(string link) => Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme.StartsWith("http", StringComparison.Ordinal) ? uri.Host : "local";

    /// <summary>Runs the browser sign-in for a connection, opening the service's page in the default browser.</summary>
    public async Task<string?> SignInAsync(DestinationConnection connection, CancellationToken cancellation)
    {
        try
        {
            await Destinations.Tokens.SignInAsync(connection, MacShell.Open, cancellation);
            connection.Account = await Destinations.DescribeAsync(connection, cancellation) ?? connection.Account;
            MacLog.Info("destinations", $"Signed in {connection.Kind} connection {connection.Id}.");
            return null;
        }
        catch (DestinationException ex)
        {
            MacLog.Warn("destinations", $"Sign-in for {connection.Kind} {connection.Id} did not finish: {ex.Message}");
            return ex.Message;
        }
    }

    // ── Command line (for checks and scripts) ───────────────────────────────────

    private DestinationConnection? FindConnection(string? nameOrId) =>
        _destinations.Connections.FirstOrDefault(c => c.Id == nameOrId)
        ?? _destinations.Connections.FirstOrDefault(c => string.Equals(c.DisplayName, nameOrId, StringComparison.OrdinalIgnoreCase));

    private async Task RunUploadCommandAsync(string? file, string? to)
    {
        var connection = FindConnection(to);
        if (file is null || !File.Exists(file) || connection is null)
        {
            MacLog.Warn("destinations", $"--upload needs an existing file and a destination name: file found {file is not null && File.Exists(file)}, destination found {connection is not null}.");
            return;
        }

        var result = await SendAsync(connection, file, null, null);
        MacLog.Info("destinations", result.Success
            ? $"Command upload done: {result.RemotePath}, link {(result.Link is null ? "none" : LinkHost(result.Link))}."
            : $"Command upload failed: {result.Error}");
    }

    private async Task RunTestCommandAsync(string? name)
    {
        var connection = FindConnection(name);
        if (connection is null)
        {
            MacLog.Warn("destinations", $"--destination-test: no destination called {name}.");
            return;
        }

        var result = await Task.Run(() => Destinations.TestAsync(connection, CancellationToken.None));
        MacLog.Info("destinations", result.Success ? $"Test of {connection.Id} passed: {result.Note}" : $"Test of {connection.Id} failed: {result.Error} {result.HostFingerprint}");
    }

    private async Task RunSignInCommandAsync(string? name)
    {
        var connection = FindConnection(name)?.Clone();
        if (connection is null)
        {
            MacLog.Warn("destinations", $"--destination-signin: no destination called {name}.");
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var problem = await SignInAsync(connection, timeout.Token);
        if (problem is null)
            SaveConnections(_destinations.Connections.Select(c => c.Id == connection.Id ? connection : c).ToList());
        MacLog.Info("destinations", problem is null ? $"Command sign-in of {connection.Id} done." : $"Command sign-in of {connection.Id} failed: {problem}");
    }

    /// <summary>
    /// Adds (or replaces) connections from a JSON file of {"connection": {...}, "secrets": {...}},
    /// or a list of them, putting the secrets in the Keychain, then deletes the file, which held them.
    /// </summary>
    private void RunImportCommand(string? file)
    {
        if (file is null || !File.Exists(file))
        {
            MacLog.Warn("destinations", "--destination-import: the file isn't there.");
            return;
        }

        try
        {
            var node = JsonNode.Parse(File.ReadAllText(file));
            var entries = node is JsonArray array ? array.ToList() : [node];
            var list = _destinations.Connections.ToList();
            foreach (var entry in entries)
            {
                var connection = entry!["connection"].Deserialize<DestinationConnection>(DestinationStore.JsonOptions)!;
                foreach (var (key, value) in entry["secrets"]?.AsObject() ?? [])
                {
                    if (!Destinations.Secrets.Set(DestinationSecretKeys.For(connection.Id, key), value?.GetValue<string>()))
                        MacLog.Warn("destinations", $"The Keychain refused a secret for {connection.Id}.");
                }

                list.RemoveAll(c => c.Id == connection.Id);
                list.Add(connection);
                MacLog.Info("destinations", $"Imported {DestinationUploader.Describe(connection)}.");
            }

            SaveConnections(list);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException)
        {
            MacLog.Warn("destinations", "--destination-import: the file isn't a destination list: " + ex.Message);
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }
}
