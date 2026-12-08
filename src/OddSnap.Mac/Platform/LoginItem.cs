using System.Runtime.InteropServices;

namespace OddSnap.Mac.Platform;

public enum LoginItemStatus
{
    NotRegistered = 0,
    Enabled = 1,
    RequiresApproval = 2,
    NotFound = 3,
    Unavailable = -1
}

/// <summary>
/// Open at login, through macOS's own login-item service (SMAppService), so it shows in System
/// Settings, General, Login Items, where it can also be turned off.
/// </summary>
internal static class LoginItem
{
    private const string ServiceManagement = "/System/Library/Frameworks/ServiceManagement.framework/ServiceManagement";
    private static bool _loaded;

    public static LoginItemStatus Status()
    {
        var service = MainAppService();
        return service == IntPtr.Zero ? LoginItemStatus.Unavailable : (LoginItemStatus)(int)ObjC.Send(service, ObjC.Sel("status"));
    }

    public static bool SetEnabled(bool enabled)
    {
        var service = MainAppService();
        if (service == IntPtr.Zero)
            return false;
        var ok = ObjC.SendBool1(service, ObjC.Sel(enabled ? "registerAndReturnError:" : "unregisterAndReturnError:"), IntPtr.Zero);
        MacLog.Info("login-item", $"{(enabled ? "Register" : "Unregister")} returned {ok}; status {Status()}.");
        return ok;
    }

    public static void OpenSettings() => MacShell.Open("x-apple.systempreferences:com.apple.LoginItems-Settings.extension");

    private static IntPtr MainAppService()
    {
        try
        {
            if (!_loaded)
            {
                NativeLibrary.Load(ServiceManagement);
                _loaded = true;
            }

            var type = ObjC.Class("SMAppService");
            return type == IntPtr.Zero ? IntPtr.Zero : ObjC.Send(type, ObjC.Sel("mainAppService"));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
    }
}
