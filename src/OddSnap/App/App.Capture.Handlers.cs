using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using OddSnap.Capture;
using OddSnap.Models;
using OddSnap.Services;
using OddSnap.UI;

namespace OddSnap;

public partial class App
{
    private void HandleCaptureResult(Bitmap result, bool useAiRedirect = false)
    {
        ClipboardService.BeginCapture();
        var settings = _settingsService!.Settings;
        var ext = CaptureOutputService.GetExtension(settings.CaptureImageFormat);
        if (!TryResolveCaptureOutputPath(
                () => $"{Helpers.FileNameTemplate.Format(settings.FileNameTemplate, result.Width, result.Height, _captureForegroundProcessName)}.{ext}",
                settings.CaptureImageFormat,
                "Capture error",
                "OddSnap could not prepare the capture save path. Choose another save folder in Settings and try again.",
                out var requestedPath, out var savePathError))
        {
            result.Dispose();
            return;
        }

        _ = PersistCaptureAsync(result, requestedPath, saveHistory: settings.SaveHistory, isSticker: false, providerName: null)
            .ContinueWith(task =>
            {
                if (task.IsFaulted)
                {
                    var error = task.Exception?.GetBaseException();
                    if (!TryPostToAppDispatcher(() =>
                    {
                        ResetCapturing();
                        ShowCaptureProcessingFailed(
                            "Capture error",
                            "OddSnap could not finish the capture result. Try again, or choose another save folder in Settings.",
                            error?.Message ?? "Capture failed");
                        ScheduleIdleMemoryTrim();
                    }, DispatcherPriority.Normal, "capture.result-failed-post"))
                    {
                        if (error is not null)
                            AppDiagnostics.LogError("capture.result-failed", error);
                        ResetCapturingWithoutUiRestore();
                    }
                    return;
                }

                var persisted = task.Result;
                persisted.PersistenceError ??= savePathError;
                var action = NormalizeAfterCaptureAction(settings.AfterCapture);
                var copyRequested = ShouldCopyAfterCapture(action);
                var clipboardPayload = PrepareCaptureClipboardPayload(persisted.Output, persisted.FilePath, copyRequested, out var clipboardPrepareError);
                if (!TryPostToAppDispatcher(() =>
                {
                    if (copyRequested)
                        TryCopyCaptureOutputToClipboard(persisted.Output, persisted.FilePath, clipboardPayload, clipboardPrepareError);
                    ResetCapturing();
                    ShowCapturePersistenceWarning(persisted);

                    bool willAiRedirect = useAiRedirect && persisted.FilePath != null && persisted.PersistenceError is null;
                    bool willUpload = persisted.PersistenceError is null && !willAiRedirect && UploadService.ShouldUploadScreenshot(
                        settings,
                        hasFilePath: persisted.FilePath != null,
                        useAiRedirect: useAiRedirect);

                    if (willAiRedirect)
                    {
                        persisted.Output.Dispose();
                        _ = StartAiRedirectAsync(persisted.FilePath!, persisted.HistoryEntry);
                    }
                    else if (willUpload)
                    {
                        // Don't show preview toast yet — upload handler will show result
                        persisted.Output.Dispose();
                        _ = UploadFileAsync(persisted.FilePath!, "Screenshot", persisted.HistoryEntry);
                    }
                    else
                    {
                        if (ShouldPreviewAfterCapture(action) || persisted.PersistenceError is not null)
                        {
                            ToastWindow.ShowImagePreview(persisted.Output, persisted.FilePath, settings.AutoPinPreviews || persisted.PersistenceError is not null);
                        }
                        else
                        {
                            persisted.Output.Dispose();
                            ToastWindow.Show("Screenshot ready", "", persisted.FilePath);
                        }
                    }

                    // Cloud destinations set to receive every capture (screenshots and scrolling captures).
                    SendToAutomaticDestinations(persisted.FilePath, "Screenshot");
                    ShowRecentCapturesAfterCapture();
                    ScheduleIdleMemoryTrim();
                }, DispatcherPriority.Normal, "capture.result-complete-post"))
                {
                    persisted.Output.Dispose();
                    ResetCapturingWithoutUiRestore();
                }
            }, TaskScheduler.Default);
    }

    private void HandleStickerResult(Bitmap result, string providerName)
    {
        ClipboardService.BeginCapture();
        var settings = _settingsService!.Settings;
        if (!TryResolveCaptureOutputPath(
                () => $"{Helpers.FileNameTemplate.Format(settings.FileNameTemplate, result.Width, result.Height, _captureForegroundProcessName)}_sticker.png",
                CaptureImageFormat.Png,
                "Sticker error",
                "OddSnap could not prepare the sticker save path. Choose another save folder in Settings and try again.",
                out var requestedPath, out var savePathError))
        {
            result.Dispose();
            return;
        }

        _ = PersistCaptureAsync(result, requestedPath, saveHistory: settings.SaveHistory, isSticker: true, providerName: providerName)
            .ContinueWith(task =>
            {
                if (task.IsFaulted)
                {
                    var error = task.Exception?.GetBaseException();
                    if (!TryPostToAppDispatcher(() =>
                    {
                        ResetCapturing();
                        ShowCaptureProcessingFailed(
                            "Sticker error",
                            "OddSnap could not finish the sticker result. Try again, or check Settings -> Stickers.",
                            error?.Message ?? "Sticker processing failed");
                        ScheduleIdleMemoryTrim();
                    }, DispatcherPriority.Normal, "capture.sticker-result-failed-post"))
                    {
                        if (error is not null)
                            AppDiagnostics.LogError("capture.sticker-result-failed", error);
                        ResetCapturingWithoutUiRestore();
                    }
                    return;
                }

                var persisted = task.Result;
                persisted.PersistenceError ??= savePathError;
                var action = NormalizeAfterCaptureAction(settings.AfterCapture);
                var copyRequested = ShouldCopyAfterCapture(action);
                var clipboardPayload = PrepareCaptureClipboardPayload(persisted.Output, persisted.FilePath, copyRequested, out var clipboardPrepareError);
                if (!TryPostToAppDispatcher(() =>
                {
                    var copySucceeded = copyRequested && TryCopyCaptureOutputToClipboard(persisted.Output, persisted.FilePath, clipboardPayload, clipboardPrepareError);
                    ResetCapturing();
                    ShowCapturePersistenceWarning(persisted);

                    if (ShouldPreviewAfterCapture(action) || persisted.PersistenceError is not null)
                    {
                        ToastWindow.ShowImagePreview(persisted.Output, persisted.FilePath, settings.AutoPinPreviews || persisted.PersistenceError is not null);
                    }
                    else
                    {
                        persisted.Output.Dispose();
                        ToastWindow.Show(copySucceeded ? "Sticker copied" : "Sticker ready");
                    }

                    if (persisted.FilePath != null && settings.AutoUploadScreenshots
                        && settings.ImageUploadDestination != UploadDestination.None)
                    {
                        _ = UploadFileAsync(persisted.FilePath, "Sticker", persisted.HistoryEntry);
                    }

                    ShowRecentCapturesAfterCapture();
                    ScheduleIdleMemoryTrim();
                }, DispatcherPriority.Normal, "capture.sticker-result-complete-post"))
                {
                    persisted.Output.Dispose();
                    ResetCapturingWithoutUiRestore();
                }
            }, TaskScheduler.Default);
    }

    private void HandleUpscaleResult(Bitmap result, string providerName)
    {
        ClipboardService.BeginCapture();
        var settings = _settingsService!.Settings;
        if (!TryResolveCaptureOutputPath(
                () => $"{Helpers.FileNameTemplate.Format(settings.FileNameTemplate, result.Width, result.Height, _captureForegroundProcessName)}_upscale.png",
                CaptureImageFormat.Png,
                "Upscale error",
                "OddSnap could not prepare the upscale save path. Choose another save folder in Settings and try again.",
                out var requestedPath, out var savePathError))
        {
            result.Dispose();
            return;
        }

        _ = PersistCaptureAsync(result, requestedPath, saveHistory: settings.SaveHistory, isSticker: false, providerName: providerName)
            .ContinueWith(task =>
            {
                if (task.IsFaulted)
                {
                    var error = task.Exception?.GetBaseException();
                    if (!TryPostToAppDispatcher(() =>
                    {
                        ResetCapturing();
                        ShowCaptureProcessingFailed(
                            "Upscale error",
                            "OddSnap could not finish the upscale result. Try again, or check Settings -> Upscale.",
                            error?.Message ?? "Upscale processing failed");
                        ScheduleIdleMemoryTrim();
                    }, DispatcherPriority.Normal, "capture.upscale-result-failed-post"))
                    {
                        if (error is not null)
                            AppDiagnostics.LogError("capture.upscale-result-failed", error);
                        ResetCapturingWithoutUiRestore();
                    }
                    return;
                }

                var persisted = task.Result;
                persisted.PersistenceError ??= savePathError;
                var action = NormalizeAfterCaptureAction(settings.AfterCapture);
                var copyRequested = ShouldCopyAfterCapture(action);
                var clipboardPayload = PrepareCaptureClipboardPayload(persisted.Output, persisted.FilePath, copyRequested, out var clipboardPrepareError);
                if (!TryPostToAppDispatcher(() =>
                {
                    var copySucceeded = copyRequested && TryCopyCaptureOutputToClipboard(persisted.Output, persisted.FilePath, clipboardPayload, clipboardPrepareError);
                    ResetCapturing();
                    ShowCapturePersistenceWarning(persisted);

                    if (ShouldPreviewAfterCapture(action) || persisted.PersistenceError is not null)
                    {
                        ToastWindow.ShowImagePreview(persisted.Output, persisted.FilePath, settings.AutoPinPreviews || persisted.PersistenceError is not null);
                    }
                    else
                    {
                        persisted.Output.Dispose();
                        ToastWindow.Show(copySucceeded ? "Upscale copied" : "Upscale ready");
                    }

                    if (persisted.FilePath != null && settings.AutoUploadScreenshots
                        && settings.ImageUploadDestination != UploadDestination.None)
                    {
                        _ = UploadFileAsync(persisted.FilePath, "Upscale", persisted.HistoryEntry);
                    }

                    ShowRecentCapturesAfterCapture();
                    ScheduleIdleMemoryTrim();
                }, DispatcherPriority.Normal, "capture.upscale-result-complete-post"))
                {
                    persisted.Output.Dispose();
                    ResetCapturingWithoutUiRestore();
                }
            }, TaskScheduler.Default);
    }

    private bool TryResolveCaptureOutputPath(
        Func<string> fileNameFactory,
        CaptureImageFormat format,
        string errorTitle,
        string errorRecovery,
        out string? requestedPath, out Exception? savePathError)
    {
        requestedPath = null;
        savePathError = null;
        var settings = _settingsService!.Settings;
        if (!settings.SaveToFile)
            return true;

        try
        {
            var defaultPath = Helpers.CaptureSavePath.BuildAvailablePath(
                settings.SaveDirectory,
                fileNameFactory(),
                settings.SaveInMonthlyFolders);

            if (settings.AskForFileNameOnSave)
            {
                // SaveFileDialog must run on the WPF dispatcher thread.
                string? resolved = null;
                if (Dispatcher.CheckAccess())
                    resolved = ResolveSavePath(defaultPath, format);
                else
                    Dispatcher.Invoke(() => resolved = ResolveSavePath(defaultPath, format));
                requestedPath = resolved;
            }
            else
            {
                requestedPath = defaultPath;
            }

            if (requestedPath is null)
            {
                ResetCapturing();
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            savePathError = ex;
            AppDiagnostics.LogWarning("capture.resolve-save-path", "Continuing with the captured image after save path failure.", ex);
            TryPostToAppDispatcher(() =>
                ShowCaptureProcessingFailed(errorTitle, errorRecovery, ex.Message),
                DispatcherPriority.Normal, "capture.resolve-save-path-failed-post");
            return true;
        }
    }

    private static void ShowCapturePersistenceWarning(PersistedCaptureResult persisted)
    {
        if (persisted.PersistenceError is not null)
            ToastWindow.ShowError("Capture save failed",
                "The capture is still available in the preview. Choose another save folder or save it from the preview.");
    }

    private Task<PersistedCaptureResult> PersistCaptureAsync(
        Bitmap source,
        string? requestedPath,
        bool saveHistory,
        bool isSticker,
        string? providerName)
    {
        var settings = _settingsService!.Settings;
        int maxLongEdge = settings.CaptureMaxLongEdge;
        var captureFormat = settings.CaptureImageFormat;
        int jpegQuality = settings.JpegQuality;

        return Task.Run(() =>
        {
            Bitmap? ownedSource = source;
            Bitmap? output = null;
            try
            {
                if (maxLongEdge > 0 && Math.Max(ownedSource.Width, ownedSource.Height) > maxLongEdge)
                {
                    output = CaptureOutputService.PrepareBitmap(ownedSource, maxLongEdge);
                }
                else
                {
                    output = ownedSource;
                    ownedSource = null;
                }

                string? filePath = null;
                Exception? persistenceError = null;
                Services.HistoryEntry? historyEntry = null;

                // Persistence must not own the lifetime of the captured pixels. A disconnected
                // folder or history store should still allow copying and the recovery preview.
                try
                {
                    if (requestedPath != null)
                    {
                        var directory = Path.GetDirectoryName(requestedPath);
                        if (string.IsNullOrWhiteSpace(directory))
                            throw new InvalidOperationException("Save path must include a directory.");

                        Directory.CreateDirectory(directory);
                        CaptureOutputService.SaveBitmap(output, requestedPath,
                            isSticker ? CaptureImageFormat.Png : captureFormat, jpegQuality);
                        filePath = requestedPath;
                    }
                }
                catch (Exception ex)
                {
                    persistenceError = ex;
                    AppDiagnostics.LogWarning("capture.persist.file", "Capture retained in memory after save failed.", ex);
                }

                try
                {
                    if (saveHistory)
                    {
                        var historyService = EnsureHistoryService();
                        if (filePath != null && !isSticker)
                        {
                            historyEntry = historyService.TrackExistingCapture(
                                filePath, output.Width, output.Height, HistoryKind.Image, providerName);
                        }
                        else
                        {
                            historyEntry = isSticker
                                ? historyService.SaveStickerEntry(output, providerName)
                                : historyService.SaveCapture(output);
                            filePath = historyEntry.FilePath;
                        }
                    }
                }
                catch (Exception ex)
                {
                    persistenceError = persistenceError is null ? ex : new AggregateException(persistenceError, ex);
                    AppDiagnostics.LogWarning("capture.persist.history", "Capture retained after history failed.", ex);
                }

                if (historyEntry is not null)
                {
                    try
                    {
                        SettingsWindow.WarmRecentHistoryThumbs(new[] { historyEntry }, maxCount: 1);
                    }
                    catch (Exception ex)
                    {
                        AppDiagnostics.LogWarning("capture.persist.warm-thumbnail", ex.Message, ex);
                    }
                }

                var result = new PersistedCaptureResult
                {
                    Output = output,
                    FilePath = filePath,
                    HistoryEntry = historyEntry,
                    PersistenceError = persistenceError
                };
                output = null;
                return result;
            }
            catch
            {
                output?.Dispose();
                throw;
            }
            finally
            {
                ownedSource?.Dispose();
            }
        });
    }


    private static AfterCaptureAction NormalizeAfterCaptureAction(AfterCaptureAction action) =>
        Enum.IsDefined(typeof(AfterCaptureAction), action)
            ? action
            : AfterCaptureAction.PreviewAndCopy;

    private static bool ShouldCopyAfterCapture(AfterCaptureAction action) =>
        action is AfterCaptureAction.CopyToClipboard or AfterCaptureAction.PreviewAndCopy;

    private static bool ShouldPreviewAfterCapture(AfterCaptureAction action) =>
        action is AfterCaptureAction.PreviewAndCopy or AfterCaptureAction.PreviewOnly;

    private static ClipboardService.ImageClipboardPayload? PrepareCaptureClipboardPayload(
        Bitmap output,
        string? filePath,
        bool copyRequested,
        out Exception? prepareError)
    {
        prepareError = null;
        if (!copyRequested)
            return null;

        try
        {
            return ClipboardService.PrepareImageClipboardPayload(output, filePath);
        }
        catch (Exception ex)
        {
            prepareError = ex;
            AppDiagnostics.LogWarning("capture.clipboard.prepare", $"Failed to prepare capture clipboard data: {ex.Message}", ex);
            return null;
        }
    }

    private static bool TryCopyCaptureOutputToClipboard(
        Bitmap output,
        string? filePath,
        ClipboardService.ImageClipboardPayload? preparedPayload = null,
        Exception? prepareError = null)
    {
        try
        {
            if (prepareError is not null)
            {
                throw new InvalidOperationException(
                    "OddSnap could not prepare the image data for the clipboard. Try saving or dragging the preview instead.",
                    prepareError);
            }

            if (preparedPayload is not null)
                ClipboardService.CopyPreparedImageToClipboard(output, preparedPayload);
            else
                ClipboardService.CopyToClipboard(output, filePath);

            return true;
        }
        catch (Exception ex)
        {
            ToastWindow.ShowError(
                "Copy failed",
                $"OddSnap could not copy the capture. The result flow will continue.\n{ex.Message}");
            return false;
        }
    }

    private static void ShowCaptureProcessingFailed(string title, string recoveryMessage, string details)
    {
        ToastWindow.ShowError(
            title,
            LocalizationService.Translate(recoveryMessage) + "\n" + details);
    }

    private void HandleOcrResult(Bitmap result)
    {
        if (!TryPostToAppDispatcherAsync(async () =>
        {
            try
            {
                var langTag = _settingsService?.Settings.OcrLanguageTag;
                string text = await OcrService.RecognizeAsync(result, langTag);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    SoundService.PlayTextSound();

                    CaptureTextResultFlow.Complete(
                        () =>
                        {
                            if (_settingsService!.Settings.SaveHistory)
                                EnsureHistoryService().SaveOcrEntry(text);
                        },
                        () =>
                        {
                            if (_settingsService!.Settings.OcrAutoCopyToClipboard)
                            {
                                var copied = TryCopyCaptureTextToClipboard(text);
                                ToastWindow.Show(copied
                                    ? ToastSpec.Standard("OCR copied", ToastSpec.CompactTextPreview(text)) with { SuppressSound = true }
                                    : ToastSpec.Standard("OCR ready", "Clipboard copy failed."));
                                if (!copied)
                                {
                                    var window = new OcrResultWindow(text, _settingsService);
                                    window.Show();
                                }
                            }
                            else
                            {
                                var window = new OcrResultWindow(text, _settingsService);
                                window.Show();
                            }
                        },
                        ex => AppDiagnostics.LogWarning("capture.ocr-history", "Could not save OCR history; the recognized text is still available.", ex));
                }
                else
                {
                    ToastWindow.Show("OCR", "No text found");
                }
            }
            catch (Exception ex)
            {
                ShowCaptureProcessingFailed(
                    "OCR error",
                    "OddSnap could not read text from this capture. Try a clearer region, or check Settings -> OCR.",
                    ex.Message);
            }
            finally { result.Dispose(); }
            ScheduleIdleMemoryTrim();
        }, DispatcherPriority.Normal, "capture.ocr-post"))
        {
            result.Dispose();
        }
    }

}
