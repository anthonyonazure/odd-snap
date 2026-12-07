using OddSnap.Services;

namespace OddSnap.Mac.Services;

/// <summary>
/// Capture history on the Mac, kept in the same SQLite database format as the Windows app
/// through the shared <see cref="HistoryStore"/>. Writes go straight to the database (a history
/// entry is one small row), so nothing is lost if the app quits right after a capture.
/// </summary>
internal sealed class MacHistory
{
    private readonly object _gate = new();
    private readonly string _databasePath;
    private const int MaxSmallEntries = 200;
    private List<HistoryEntry> _entries = [];
    private List<OcrHistoryEntry> _ocr = [];
    private List<ColorHistoryEntry> _colors = [];
    private List<CodeHistoryEntry> _codes = [];

    public MacHistory(MacPaths paths)
    {
        _databasePath = paths.HistoryDatabasePath;
        HistoryService.StickerDir = paths.StickerDirectory;
    }

    public event Action? Changed;

    public void Load()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        HistoryStore.EnsureDatabase(_databasePath);
        var result = HistoryStore.Load(_databasePath);
        lock (_gate)
        {
            _entries = result.Entries;
            _ocr = result.OcrEntries;
            _colors = result.ColorEntries;
            _codes = result.CodeEntries;
        }

        // Rows whose files are gone were skipped on load; drop them from the database too.
        if (result.PendingDeletes.Count > 0 || result.PendingUpserts.Count > 0)
            Flush(result.PendingUpserts, result.PendingDeletes);
    }

    public IReadOnlyList<HistoryEntry> Entries
    {
        get
        {
            lock (_gate)
                return _entries.ToList();
        }
    }

    public HistoryEntry Add(string filePath, int width, int height, DateTime capturedAt)
    {
        var entry = new HistoryEntry
        {
            FileName = Path.GetFileName(filePath),
            FilePath = filePath,
            CapturedAt = capturedAt,
            Width = width,
            Height = height,
            FileSizeBytes = new FileInfo(filePath).Length,
            Kind = HistoryEntryUtilities.GetKindForPath(filePath, HistoryKind.Image, HistoryService.StickerDir),
        };

        lock (_gate)
        {
            _entries.RemoveAll(e => string.Equals(e.FilePath, filePath, StringComparison.Ordinal));
            _entries.Insert(0, entry);
        }

        Flush([entry], []);
        Changed?.Invoke();
        return entry;
    }

    public IReadOnlyList<OcrHistoryEntry> OcrEntries { get { lock (_gate) return _ocr.ToList(); } }
    public IReadOnlyList<ColorHistoryEntry> ColorEntries { get { lock (_gate) return _colors.ToList(); } }
    public IReadOnlyList<CodeHistoryEntry> CodeEntries { get { lock (_gate) return _codes.ToList(); } }

    /// <summary>Keeps recognised text, newest first, like the Windows app (200 at most).</summary>
    public void AddOcr(string text)
    {
        lock (_gate)
            Prepend(_ocr, new OcrHistoryEntry { Text = text, CapturedAt = DateTime.Now });
        FlushSmall(ocr: true);
    }

    public void AddColor(string hex)
    {
        lock (_gate)
            Prepend(_colors, new ColorHistoryEntry { Hex = hex, CapturedAt = DateTime.Now });
        FlushSmall(color: true);
    }

    public void AddCode(string text, string format)
    {
        lock (_gate)
            Prepend(_codes, new CodeHistoryEntry { Text = text, Format = format, CapturedAt = DateTime.Now });
        FlushSmall(code: true);
    }

    private static void Prepend<T>(List<T> list, T item)
    {
        list.Insert(0, item);
        if (list.Count > MaxSmallEntries)
            list.RemoveRange(MaxSmallEntries, list.Count - MaxSmallEntries);
    }

    private void FlushSmall(bool ocr = false, bool color = false, bool code = false)
    {
        try
        {
            HistoryFlushRequest request;
            lock (_gate)
            {
                request = new HistoryFlushRequest(
                    Entries: [],
                    OcrEntries: _ocr.ToList(),
                    ColorEntries: _colors.ToList(),
                    CodeEntries: _codes.ToList(),
                    EntriesRewritePending: false,
                    PendingEntryUpserts: new Dictionary<string, HistoryEntry>(),
                    PendingEntryDeletes: [],
                    OcrDirty: ocr,
                    ColorDirty: color,
                    CodeDirty: code);
            }

            HistoryStore.Flush(_databasePath, request);
        }
        catch (Exception ex)
        {
            MacLog.Error("history", ex, "History could not be saved.");
        }

        Changed?.Invoke();
    }

    /// <summary>Records a new size for an entry whose file was edited in place.</summary>
    public void Update(string filePath, int width, int height)
    {
        HistoryEntry? entry;
        lock (_gate)
        {
            entry = _entries.FirstOrDefault(e => string.Equals(e.FilePath, filePath, StringComparison.Ordinal));
            if (entry is null)
                return;
            entry.Width = width;
            entry.Height = height;
            entry.FileSizeBytes = File.Exists(filePath) ? new FileInfo(filePath).Length : entry.FileSizeBytes;
            entry = HistoryEntryUtilities.CloneEntry(entry);
        }

        Flush([entry], []);
        Changed?.Invoke();
    }

    /// <summary>Records the result of an upload on the capture's history entry.</summary>
    public void SetUpload(string filePath, string? url, string provider, string? error)
    {
        HistoryEntry? entry;
        lock (_gate)
        {
            entry = _entries.FirstOrDefault(e => string.Equals(e.FilePath, filePath, StringComparison.Ordinal));
            if (entry is null)
                return;
            if (url is not null)
            {
                entry.UploadUrl = url;
                entry.UploadProvider = provider;
                entry.UploadError = null;
            }
            else
            {
                entry.UploadError = error;
            }

            entry = HistoryEntryUtilities.CloneEntry(entry);
        }

        Flush([entry], []);
        Changed?.Invoke();
    }

    /// <summary>
    /// Removes the entry and, when <paramref name="deleteFile"/> is set, moves its file to the Trash.
    /// If the file can't be moved, the entry stays, so history never loses track of a file that is
    /// still on disk; returns false then.
    /// </summary>
    public bool Remove(HistoryEntry entry, bool deleteFile, Func<string, bool>? moveToTrash = null)
    {
        if (deleteFile && File.Exists(entry.FilePath) && !(moveToTrash ?? Platform.MacShell.MoveToTrash)(entry.FilePath))
        {
            MacLog.Warn("history", "Could not move a capture to the Trash; kept it in history.");
            return false;
        }

        lock (_gate)
            _entries.RemoveAll(e => string.Equals(e.FilePath, entry.FilePath, StringComparison.Ordinal));

        Flush([], [entry.FilePath]);
        Changed?.Invoke();
        return true;
    }

    private void Flush(IReadOnlyList<HistoryEntry> upserts, IReadOnlyCollection<string> deletes)
    {
        try
        {
            var request = new HistoryFlushRequest(
                Entries: [],
                OcrEntries: [],
                ColorEntries: [],
                CodeEntries: [],
                EntriesRewritePending: false,
                PendingEntryUpserts: upserts.ToDictionary(e => e.FilePath, StringComparer.Ordinal),
                PendingEntryDeletes: deletes,
                OcrDirty: false,
                ColorDirty: false,
                CodeDirty: false);
            HistoryStore.Flush(_databasePath, request);
        }
        catch (Exception ex)
        {
            MacLog.Error("history", ex, "History could not be saved.");
        }
    }
}
