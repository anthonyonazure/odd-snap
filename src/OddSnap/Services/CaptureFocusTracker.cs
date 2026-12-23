using System.Runtime.InteropServices;
using OddSnap.Native;

namespace OddSnap.Services;

/// <summary>Remembers application focus before our UI or the desktop shell takes it.</summary>
internal sealed partial class CaptureFocusTracker : IDisposable
{
    private readonly ForegroundCallback _callback;
    private IntPtr _hook;
    private IntPtr _lastApplication;
    private uint _lastProcess;

    // Created and used on the application dispatcher. Out-of-context WinEvents are
    // delivered on that same thread; no UI work runs inside the callback.
    internal CaptureFocusTracker()
    {
        _callback = (_, _, window, _, _, _, _) => Remember(window);
        _hook = SetWinEventHook(3, 3, IntPtr.Zero, _callback, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
        if (_hook == IntPtr.Zero)
            AppDiagnostics.LogWarning("capture.focus-hook", "Windows did not enable application focus tracking.");
        Remember(User32.GetForegroundWindow());
    }

    internal IntPtr WindowAtRequest()
    {
        Remember(User32.GetForegroundWindow());
        return IsApplicationWindow(_lastApplication)
            && User32.GetWindowThreadProcessId(_lastApplication, out var process) != 0
            && process == _lastProcess ? _lastApplication : IntPtr.Zero;
    }

    private void Remember(IntPtr window)
    {
        if (!IsApplicationWindow(window)) return;
        User32.GetWindowThreadProcessId(window, out _lastProcess);
        _lastApplication = window;
    }

    internal static bool IsApplicationWindow(IntPtr window)
    {
        if (window == IntPtr.Zero || !User32.IsWindow(window) || !User32.IsWindowVisible(window)
            || User32.GetWindowThreadProcessId(window, out var process) == 0
            || process == Environment.ProcessId)
            return false;
        var name = new char[256];
        int length = User32.GetClassNameW(window, name, name.Length);
        if (new string(name, 0, length) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW")
            return false;
        try
        {
            using var owner = System.Diagnostics.Process.GetProcessById(checked((int)process));
            return owner.ProcessName is not ("StartMenuExperienceHost" or "SearchHost" or "SearchApp" or "ShellExperienceHost");
        }
        catch (ArgumentException) { return false; } // Window closed while focus was being delivered.
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    public void Dispose()
    {
        var hook = _hook;
        _hook = IntPtr.Zero;
        if (hook != IntPtr.Zero) UnhookWinEvent(hook);
        GC.KeepAlive(_callback);
    }

    private delegate void ForegroundCallback(IntPtr hook, uint eventType, IntPtr window,
        int objectId, int childId, uint threadId, uint time);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        ForegroundCallback callback, uint process, uint thread, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWinEvent(IntPtr hook);
}
