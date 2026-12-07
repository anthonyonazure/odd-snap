namespace OddSnap.Services;

public enum HistoryKind
{
    Image,
    Gif,
    Sticker,
    Video
}

public sealed class HistoryEntry
{
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public DateTime CapturedAt { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long FileSizeBytes { get; set; }
    public HistoryKind Kind { get; set; } = HistoryKind.Image;
    public string? UploadUrl { get; set; }
    public string? UploadProvider { get; set; }
    public string? UploadError { get; set; }
}

public sealed class OcrHistoryEntry
{
    public string Text { get; set; } = "";
    public DateTime CapturedAt { get; set; }
}

public sealed class ColorHistoryEntry
{
    public string Hex { get; set; } = "";
    public DateTime CapturedAt { get; set; }
}

public sealed class CodeHistoryEntry
{
    public string Text { get; set; } = "";
    public string Format { get; set; } = "";
    public DateTime CapturedAt { get; set; }
}
