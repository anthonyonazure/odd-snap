using System.Runtime.InteropServices;

namespace OddSnap.Mac.Platform;

/// <summary>Where finished captures and links go. Tests use a fake so they never touch the real clipboard.</summary>
internal interface IClipboardWriter
{
    bool WritePng(byte[] png);
    bool WriteText(string text);

    long? ChangeCount => null;
    bool WriteTextIfUnchanged(string text, long expectedChangeCount) => false;

    bool WriteFileUrl(string path) => false;
}

/// <summary>Prepared PNG items and serialized, ownership-aware commits to the general pasteboard.</summary>
internal sealed class MacPasteboard : IClipboardWriter
{
    private static readonly object Gate = new();
    private const string PngType = "public.png";
    private const string TextType = "public.utf8-plain-text";

    public long? ChangeCount
    {
        get
        {
            lock (Gate)
            {
                long result = 0;
                ObjC.WithAutoreleasePool(() => result = Version(Board()));
                return result;
            }
        }
    }

    private static IntPtr Board() => ObjC.Send(ObjC.Class("NSPasteboard"), ObjC.Sel("generalPasteboard"));
    private static long Version(IntPtr board) => ObjC.Send(board, ObjC.Sel("changeCount")).ToInt64();

    public bool WritePng(byte[] png)
    {
        if (png.Length == 0) return false;
        return Commit(() =>
        {
            var handle = GCHandle.Alloc(png, GCHandleType.Pinned);
            try
            {
                var data = ObjC.Send(ObjC.Class("NSData"), ObjC.Sel("dataWithBytes:length:"), handle.AddrOfPinnedObject(), (nuint)png.Length);
                var item = NewItem();
                return ObjC.SendBool(item, ObjC.Sel("setData:forType:"), data, ObjC.NSString(PngType)) ? item : IntPtr.Zero;
            }
            finally { handle.Free(); }
        });
    }

    public bool WriteFileUrl(string path) => Commit(() =>
        ObjC.Send(ObjC.Class("NSURL"), ObjC.Sel("fileURLWithPath:"), ObjC.NSString(path)));

    public bool WriteText(string text) => WriteTextCore(text, null);
    public bool WriteTextIfUnchanged(string text, long expectedChangeCount) => WriteTextCore(text, expectedChangeCount);

    private bool WriteTextCore(string text, long? expected) => Commit(() =>
    {
        var item = NewItem();
        return ObjC.SendBool(item, ObjC.Sel("setString:forType:"), ObjC.NSString(text), ObjC.NSString(TextType)) ? item : IntPtr.Zero;
    }, expected);

    private static IntPtr NewItem() => ObjC.Send(
        ObjC.Send(ObjC.Send(ObjC.Class("NSPasteboardItem"), ObjC.Sel("alloc")), ObjC.Sel("init")), ObjC.Sel("autorelease"));

    private static bool Commit(Func<IntPtr> prepare, long? expected = null)
    {
        lock (Gate)
        {
            var ok = false;
            ObjC.WithAutoreleasePool(() =>
            {
                // Prepare before clearing: a rejected item leaves the previous clipboard intact.
                var item = prepare();
                if (item == IntPtr.Zero) return;
                var items = ObjC.Send(ObjC.Class("NSArray"), ObjC.Sel("arrayWithObject:"), item);
                var board = Board();
                ok = ClipboardCommit.Try(() => Version(board),
                    () => ObjC.Send(board, ObjC.Sel("clearContents")).ToInt64(),
                    () => ObjC.SendBool1(board, ObjC.Sel("writeObjects:"), items), expected);
            });
            return ok;
        }
    }
}
