using System.Runtime.InteropServices;

namespace OddSnap.Mac.Platform;

/// <summary>Where finished captures and links go. Tests use a fake so they never touch the real clipboard.</summary>
internal interface IClipboardWriter
{
    bool WritePng(byte[] png);
    bool WriteText(string text);

    bool WriteFileUrl(string path) => false;
}

/// <summary>
/// Writes to the general pasteboard. Images go on as PNG only: macOS converts to TIFF on demand
/// for apps that ask for it, so a large capture does not also put an uncompressed copy on the
/// clipboard.
/// </summary>
internal sealed class MacPasteboard : IClipboardWriter
{
    private const string PngType = "public.png";
    private const string TextType = "public.utf8-plain-text";

    public bool WritePng(byte[] png)
    {
        if (png.Length == 0)
            return false;

        var ok = false;
        ObjC.WithAutoreleasePool(() =>
        {
            var handle = GCHandle.Alloc(png, GCHandleType.Pinned);
            try
            {
                var data = ObjC.Send(
                    ObjC.Class("NSData"),
                    ObjC.Sel("dataWithBytes:length:"),
                    handle.AddrOfPinnedObject(),
                    (nuint)png.Length);
                var pasteboard = ObjC.Send(ObjC.Class("NSPasteboard"), ObjC.Sel("generalPasteboard"));
                ObjC.Send(pasteboard, ObjC.Sel("clearContents"));
                ok = ObjC.SendBool(pasteboard, ObjC.Sel("setData:forType:"), data, ObjC.NSString(PngType));
            }
            finally
            {
                handle.Free();
            }
        });
        return ok;
    }

    /// <summary>Puts a file itself on the clipboard (as Finder's Copy does), for recordings.</summary>
    public bool WriteFileUrl(string path)
    {
        var ok = false;
        ObjC.WithAutoreleasePool(() =>
        {
            var url = ObjC.Send(ObjC.Class("NSURL"), ObjC.Sel("fileURLWithPath:"), ObjC.NSString(path));
            var array = ObjC.Send(ObjC.Class("NSArray"), ObjC.Sel("arrayWithObject:"), url);
            var pasteboard = ObjC.Send(ObjC.Class("NSPasteboard"), ObjC.Sel("generalPasteboard"));
            ObjC.Send(pasteboard, ObjC.Sel("clearContents"));
            ok = ObjC.SendBool1(pasteboard, ObjC.Sel("writeObjects:"), array);
        });
        return ok;
    }

    public bool WriteText(string text)
    {
        var ok = false;
        ObjC.WithAutoreleasePool(() =>
        {
            var pasteboard = ObjC.Send(ObjC.Class("NSPasteboard"), ObjC.Sel("generalPasteboard"));
            ObjC.Send(pasteboard, ObjC.Sel("clearContents"));
            ok = ObjC.SendBool(pasteboard, ObjC.Sel("setString:forType:"), ObjC.NSString(text), ObjC.NSString(TextType));
        });
        return ok;
    }
}
