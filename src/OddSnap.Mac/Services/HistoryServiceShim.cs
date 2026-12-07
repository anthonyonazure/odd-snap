namespace OddSnap.Services;

/// <summary>
/// The shared <see cref="HistoryStore"/> asks the Windows HistoryService for the sticker folder
/// when it loads. This stands in for it on the Mac, so the store's source is shared unchanged.
/// </summary>
internal static class HistoryService
{
    public static string StickerDir { get; set; } = "";
}
