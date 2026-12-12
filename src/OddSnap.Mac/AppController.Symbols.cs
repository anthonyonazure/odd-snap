using OddSnap.Mac.Services;

namespace OddSnap.Mac;

/// <summary>
/// System symbols for OddSnap's own windows (cards, Settings, History, the editor). macOS draws
/// them when OddSnap starts, into the cache folder, so no symbol artwork ships with the app.
/// </summary>
internal sealed partial class AppController
{
    internal static readonly string[] CardSymbolIds =
    [
        "copy", "edit", "save", "finder", "recognize-text", "sticker", "upscale", "ask-ai", "upload", "link", "more",
        "settings", "capture-area", "open-folder", "record-screen", "tools", "keyboard", "lock",
        "tool-arrow", "tool-rect", "tool-pen", "tool-highlighter", "tool-redact", "undo", "redo",
        "play", "photo", "film", "gif", "xmark", "trash", "translate",
        "scan-code", "pin", "visual-search", "share", "open-with", "copy-file", "capture-again", "record-area", "discard",
    ];

    private string SymbolDirectory => Path.Combine(_paths.CacheDirectory, "symbols");

    private async Task PrepareSymbolsAsync()
    {
        if (!_native.Available || CardSymbolIds.All(id => SymbolPath(id) is not null))
            return;
        var result = await _native.RunAsync(["symbols", "--out", SymbolDirectory, "--size", "40", "--ids", string.Join(",", CardSymbolIds)]);
        if (!result.Ok)
            MacLog.Warn("symbols", $"Card symbols could not be drawn: {result.Error}");
    }

    /// <summary>The PNG for a symbol, or null when it hasn't been drawn.</summary>
    internal string? SymbolPath(string id)
    {
        var path = Path.Combine(SymbolDirectory, id + ".png");
        return File.Exists(path) ? path : null;
    }
}
