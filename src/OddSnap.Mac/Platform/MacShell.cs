using System.Diagnostics;

namespace OddSnap.Mac.Platform;

/// <summary>Finder and app actions: open, reveal, move to the Trash, bring OddSnap forward.</summary>
internal static class MacShell
{
    public static void Open(string pathOrUrl) => RunOpen(pathOrUrl);

    public static void RevealInFinder(string path) => RunOpen("-R", path);

    /// <summary>Moves a file to the Trash the way Finder does, so it can be put back.</summary>
    public static bool MoveToTrash(string path)
    {
        var ok = false;
        ObjC.WithAutoreleasePool(() =>
        {
            var url = ObjC.Send(ObjC.Class("NSURL"), ObjC.Sel("fileURLWithPath:"), ObjC.NSString(path));
            var manager = ObjC.Send(ObjC.Class("NSFileManager"), ObjC.Sel("defaultManager"));
            ok = ObjC.SendBool3(manager, ObjC.Sel("trashItemAtURL:resultingItemURL:error:"), url, IntPtr.Zero, IntPtr.Zero);
        });
        return ok;
    }

    /// <summary>
    /// Brings OddSnap to the front. A menu bar app is never active on its own, so its windows
    /// would otherwise open behind the app the person was using.
    /// </summary>
    public static void ActivateApp()
    {
        ObjC.WithAutoreleasePool(() =>
        {
            var app = ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel("sharedApplication"));
            ObjC.SendVoid(app, ObjC.Sel("activateIgnoringOtherApps:"), true);
        });
    }

    /// <summary>The name of the app in front, for the {process} file name placeholder.</summary>
    public static string? FrontmostAppName()
    {
        string? name = null;
        try
        {
            ObjC.WithAutoreleasePool(() =>
            {
                var workspace = ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Sel("sharedWorkspace"));
                var app = ObjC.Send(workspace, ObjC.Sel("frontmostApplication"));
                if (app == IntPtr.Zero)
                    return;
                var localized = ObjC.Send(app, ObjC.Sel("localizedName"));
                if (localized == IntPtr.Zero)
                    return;
                name = System.Runtime.InteropServices.Marshal.PtrToStringUTF8(ObjC.Send(localized, ObjC.Sel("UTF8String")));
            });
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return name;
    }

    private static void RunOpen(params string[] arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
            Process.Start(startInfo)?.Dispose();
        }
        catch (Exception ex)
        {
            MacLog.Warn("shell.open", ex.Message);
        }
    }
}
