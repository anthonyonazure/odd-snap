using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.UI;
using OddSnap.Services;

namespace OddSnap.Mac;

/// <summary>
/// AI redirects, as in the Windows app: ChatGPT, Claude and Gemini open in the browser with the
/// capture on the clipboard, ready to paste; Google Lens needs a link, so the capture is uploaded
/// first and Lens opens on it. The upload goes only to the host chosen in Settings. When none was
/// chosen, OddSnap asks before using a temporary public host, and never falls back to a permanent
/// one such as Catbox.
/// </summary>
internal sealed partial class AppController
{
    /// <summary>Public hosts that delete uploads on their own: Litterbox after 72 hours, the others sooner.</summary>
    internal static readonly UploadDestination[] LensTemporaryHosts =
        [UploadDestination.Litterbox, UploadDestination.TmpFiles, UploadDestination.Uguu];

    public void AskAi(CaptureOutput output)
    {
        var settings = _settings.ImageUploadSettings;
        var provider = settings.AiChatProvider == AiChatProvider.ClaudeOpus ? AiChatProvider.Claude : settings.AiChatProvider;
        var name = UploadService.GetAiChatProviderName(provider);
        if (provider == AiChatProvider.None)
        {
            NoticeWindow.Show(L.T("AI Redirect not configured"), L.T("Choose an AI Redirect provider in Settings -> Uploads."));
            return;
        }

        if (provider == AiChatProvider.GoogleLens)
        {
            VisualSearch(output);
            return;
        }

        var start = UploadService.BuildAiChatStartUrl(provider);
        new MacPasteboard().WritePng(output.Png);
        MacShell.Open(start);
        ToastWindow.Show(L.T("AI Redirect Ready"), string.Format(L.T("Opened {0}. Press ⌘V in the chat box to paste the capture."), name));
    }

    /// <summary>
    /// Searches the web for the capture with Google Lens (the card's Visual Search). Lens needs the
    /// picture online, so without a chosen host OddSnap asks before using a temporary public one.
    /// </summary>
    public void VisualSearch(CaptureOutput output)
    {
        var settings = _settings.ImageUploadSettings;
        if (LensHostChosen(settings))
        {
            _ = SendToLensAsync(output, settings);
            return;
        }

        MacLog.Info("lens", "No Google Lens host chosen; asking before using a temporary public host.");
        var hold = HoldCacheFile(output.FilePath);
        NoticeWindow.Show(L.T("Upload for Google Lens?"),
            "Google Lens needs the capture online. OddSnap can upload it to a temporary public host: Litterbox, or tmpfiles.org or Uguu if Litterbox is busy. " +
            "Anyone with the link can see it until the host deletes it, within three days. To skip this question, choose a host in Settings, Uploads, Google Lens upload host.",
            L.T("Upload"), () => _ = SendToLensAsync(output, settings), closed: hold.Dispose, dismissLabel: L.T("Cancel"));
    }

    private async Task SendToLensAsync(CaptureOutput output, UploadSettings settings)
    {
        using var hold = HoldCacheFile(output.FilePath);
        ToastWindow.Show("Google Lens", L.T("Uploading…"));
        var (url, error) = await UploadForLensAsync(output.FilePath, settings);
        if (url is null)
        {
            NoticeWindow.Show(L.T("Google Lens upload failed"), error);
            return;
        }

        _history.SetUpload(output.FilePath, url, "Google Lens", null);
        MacShell.Open(UploadService.BuildGoogleLensUrl(url));
        ToastWindow.Show(L.T("Google Lens Ready"), L.T("Opened in your browser."));
    }

    /// <summary>True when the person picked a specific Lens upload host, rather than leaving the default pool.</summary>
    internal static bool LensHostChosen(UploadSettings settings) =>
        UploadService.NormalizeAiChatUploadDestination(settings.AiChatUploadDestination) is not UploadDestination.TempHosts;

    /// <summary>
    /// Where a Lens upload may go: only the chosen host, or, when none was chosen (and the person
    /// agreed), the temporary public hosts. The shared pool is never used, because it ends in Catbox.
    /// </summary>
    internal static List<UploadDestination> LensCandidates(UploadSettings settings) =>
        LensHostChosen(settings)
            ? [UploadService.NormalizeAiChatUploadDestination(settings.AiChatUploadDestination)]
            : [.. LensTemporaryHosts];

    private async Task<(string? Url, string Error)> UploadForLensAsync(string filePath, UploadSettings settings)
    {
        var errors = new List<string>();
        using var total = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        foreach (var candidate in LensCandidates(settings))
        {
            if (total.IsCancellationRequested)
                break;
            var (prepared, configuration) = await UploadSettingsForAsync(candidate, settings);
            if (configuration is not null)
            {
                errors.Add($"{UploadService.GetName(candidate)}: {configuration}");
                continue;
            }

            using var host = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
            host.CancelAfter(TimeSpan.FromSeconds(18));
            try
            {
                var result = await UploadService.UploadAsync(filePath, candidate, prepared, host.Token);
                if (result.Success && !string.IsNullOrWhiteSpace(result.Url))
                    return (result.Url, "");
                errors.Add($"{UploadService.GetName(candidate)}: {result.Error}");
            }
            catch (OperationCanceledException)
            {
                errors.Add($"{UploadService.GetName(candidate)}: timed out");
            }
        }

        return (null, string.Join(Environment.NewLine, errors.Take(4)));
    }
}
