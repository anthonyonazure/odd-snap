using OddSnap.Services;

namespace OddSnap.Mac.Capture;

/// <summary>Where an action sits on the card: the first row, the tools, passing it on, or capturing again.</summary>
public enum AfterCaptureGroup
{
    Basic,
    Tool,
    Share,
    Capture,
}

/// <summary>One action the card after a capture offers. <paramref name="Description"/> explains it in Settings.</summary>
public sealed record AfterCaptureActionInfo(string Id, string Title, string ShortTitle, AfterCaptureGroup Group, string Description);

/// <summary>
/// Every action the card after a capture offers, in order, declared once: the card, Settings (where
/// each can be hidden) and the tests read this list. Upload and Open Link are added by the card
/// itself, since they depend on an upload destination and on an upload having finished.
/// </summary>
public static class AfterCaptureActions
{
    public static IReadOnlyList<AfterCaptureActionInfo> All { get; } =
    [
        new("copy", "Copy", "Copy", AfterCaptureGroup.Basic, "Copies the picture to the clipboard."),
        new("save", "Save As…", "Save", AfterCaptureGroup.Basic, "Saves a copy where you choose, as PNG or JPEG."),
        new("edit", "Markup", "Markup", AfterCaptureGroup.Basic, "Opens the markup editor: arrows, boxes, pen, highlighter and redact."),
        new("finder", "Show in Finder", "Finder", AfterCaptureGroup.Basic, "Shows the saved file in Finder."),
        new("recognize-text", "Copy Text", "Text", AfterCaptureGroup.Tool, "Reads the text in the picture on this Mac and copies it."),
        new("translate", "Translate Text", "Translate", AfterCaptureGroup.Tool, "Reads the text and translates it on this Mac."),
        new("scan-code", "Scan QR Code", "QR Code", AfterCaptureGroup.Tool, "Reads QR codes and barcodes in the picture and copies them."),
        new("pin", "Pin to Screen", "Pin", AfterCaptureGroup.Tool, "Keeps the picture floating above other windows. Drag to move, Esc or double-click to close."),
        new("sticker", "Sticker", "Sticker", AfterCaptureGroup.Tool, "Cuts out the subject."),
        new("upscale", "Upscale", "Upscale", AfterCaptureGroup.Tool, "Makes a larger, sharper copy."),
        new("visual-search", "Visual Search", "Lens", AfterCaptureGroup.Tool, "Searches the web for the picture with Google Lens."),
        new("ask-ai", "Ask AI", "Ask AI", AfterCaptureGroup.Tool, "Opens the AI chat chosen in Settings, Uploads, ready to paste the picture. Not shown when that choice is Google Lens, which Visual Search already covers."),
        new("share", "Share…", "Share", AfterCaptureGroup.Share, "The Mac's Share menu: AirDrop, Mail, Messages, Notes and more."),
        new("open-with", "Open In…", "Open In", AfterCaptureGroup.Share, "Opens the file in an app you pick, such as Preview."),
        new("copy-file", "Copy as File", "As File", AfterCaptureGroup.Share, "Copies the file itself, to paste into Finder, Mail or a chat."),
        new("capture-again", "Capture Again", "Again", AfterCaptureGroup.Capture, "Takes the same capture again: the same area, window or screen."),
        new("record-area", "Record This Area", "Record", AfterCaptureGroup.Capture, "Starts a screen recording of the same area."),
        new("discard", "Move to Trash", "Trash", AfterCaptureGroup.Capture, "Moves the file to the Trash and takes it out of History."),
    ];

    public static AfterCaptureActionInfo? Find(string id) => All.FirstOrDefault(a => a.Id == id);

    /// <summary>
    /// The actions to show, in order, leaving out the ones hidden in Settings. Ask AI is left out
    /// too when it would only repeat Visual Search (the AI choice is Google Lens, the default) or
    /// has nowhere to go (no AI choice), so the card never offers the same thing twice.
    /// </summary>
    public static IReadOnlyList<AfterCaptureActionInfo> Visible(IEnumerable<string>? hidden, AiChatProvider aiProvider = AiChatProvider.ChatGpt)
    {
        var skip = new HashSet<string>(hidden ?? [], StringComparer.Ordinal);
        if (aiProvider is AiChatProvider.GoogleLens or AiChatProvider.None)
            skip.Add("ask-ai");
        return All.Where(a => !skip.Contains(a.Id)).ToList();
    }
}
