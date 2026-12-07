using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.UI;
using OddSnap.Services;

namespace OddSnap.Mac;

/// <summary>
/// AI redirects, as in the Windows app: ChatGPT, Claude and Gemini open in the browser with the
/// capture on the clipboard, ready to paste; Google Lens needs a link, so the capture is uploaded to
/// a temporary host first and Lens opens on it.
/// </summary>
internal sealed partial class AppController
{
    // The Windows app's fallback order for Lens uploads.
    internal static readonly UploadDestination[] LensFallbackHosts =
    [
        UploadDestination.Litterbox, UploadDestination.TmpFiles, UploadDestination.Uguu, UploadDestination.Gofile,
        UploadDestination.ImgBB, UploadDestination.Imgur, UploadDestination.Catbox,
    ];

    public async Task AskAiAsync(CaptureOutput output)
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
            ToastWindow.Show("Google Lens", L.T("Uploading to a temporary host…"));
            var (url, error) = await UploadForLensAsync(output.FilePath, settings);
            if (url is null)
            {
                NoticeWindow.Show(L.T("Google Lens upload failed"), error);
                return;
            }

            _history.SetUpload(output.FilePath, url, "Google Lens", null);
            MacShell.Open(UploadService.BuildGoogleLensUrl(url));
            ToastWindow.Show(L.T("Google Lens Ready"), L.T("Opened in your browser."));
            return;
        }

        var start = UploadService.BuildAiChatStartUrl(provider);
        new MacPasteboard().WritePng(output.Png);
        MacShell.Open(start);
        ToastWindow.Show(L.T("AI Redirect Ready"), string.Format(L.T("Opened {0}. Press ⌘V in the chat box to paste the capture."), name));
    }

    /// <summary>The Lens upload host order: the chosen AI upload host first (unless it is a pool), then the Windows fallbacks.</summary>
    internal static List<UploadDestination> LensCandidates(UploadSettings settings)
    {
        var primary = UploadService.NormalizeAiChatUploadDestination(settings.AiChatUploadDestination);
        var candidates = new List<UploadDestination>();
        if (primary is not (UploadDestination.FileIo or UploadDestination.TempHosts))
            candidates.Add(primary);
        foreach (var fallback in LensFallbackHosts)
        {
            if (!candidates.Contains(fallback))
                candidates.Add(fallback);
        }

        return candidates;
    }

    private static async Task<(string? Url, string Error)> UploadForLensAsync(string filePath, UploadSettings settings)
    {
        var errors = new List<string>();
        using var total = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        foreach (var candidate in LensCandidates(settings))
        {
            if (total.IsCancellationRequested)
                break;
            if (UploadService.GetConfigurationError(candidate, settings) is { } configuration)
            {
                errors.Add($"{UploadService.GetName(candidate)}: {configuration}");
                continue;
            }

            using var host = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
            host.CancelAfter(TimeSpan.FromSeconds(18));
            try
            {
                var result = await UploadService.UploadAsync(filePath, candidate, settings, host.Token);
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
