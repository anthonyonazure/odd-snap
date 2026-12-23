namespace OddSnap.Services;

internal static class CaptureFocusClassifier
{
    internal static bool IsApplicationWindow(string processName, string className,
        bool visible, bool minimized, bool cloaked)
    {
        if (!visible || minimized || cloaked)
            return false;

        // Process.ProcessName omits the suffix; accepting it also keeps the input
        // contract unambiguous for shell diagnostics and classification tests.
        if (processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            processName = processName[..^4];

        if (processName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return className.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase)
                || className.Equals("ExploreWClass", StringComparison.OrdinalIgnoreCase);

        return processName.ToUpperInvariant() is not ("STARTMENUEXPERIENCEHOST" or "SEARCHHOST" or "SEARCHAPP" or "SHELLEXPERIENCEHOST")
            && className is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW");
    }
}
