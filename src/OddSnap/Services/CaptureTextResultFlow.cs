namespace OddSnap.Services;

/// <summary>Keep optional history storage independent of presenting a recognized text result.</summary>
internal static class CaptureTextResultFlow
{
    internal static void Complete(Action saveHistory, Action presentResult, Action<Exception>? onHistoryFailure = null)
    {
        try
        {
            saveHistory();
        }
        catch (Exception ex)
        {
            onHistoryFailure?.Invoke(ex);
        }
        presentResult();
    }
}
