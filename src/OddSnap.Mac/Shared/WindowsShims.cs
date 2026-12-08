// Stand-ins for the three Windows-app classes that the shared source files (history store,
// diagnostics log, upload service) reach for. Each carries only what those files use, so the
// shared files compile unchanged on the Mac and the Windows project keeps its layout.

namespace OddSnap.Services
{
    /// <summary>The history store asks this for the sticker folder when it loads.</summary>
    internal static class HistoryService
    {
        public static string StickerDir { get; set; } = "";
    }

    /// <summary>The shared diagnostics log asks this where to write.</summary>
    internal static class AppStoragePaths
    {
        public static string LogDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "OddSnap", "logs");
    }
}

namespace OddSnap.Models
{
    /// <summary>
    /// The upload service's ShouldUploadScreenshot takes the Windows settings type. On the Mac it
    /// is filled from <c>MacSettings</c> with just the fields that method reads.
    /// </summary>
    public sealed class AppSettings
    {
        public bool AutoUploadScreenshots { get; set; }
        public OddSnap.Services.UploadDestination ImageUploadDestination { get; set; }
    }
}
