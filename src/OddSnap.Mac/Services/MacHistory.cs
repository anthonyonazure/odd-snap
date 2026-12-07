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
    private List<HistoryEntry> _entries = [];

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
            _entries = result.Entries;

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

    /// <summary>Removes the entry and, when <paramref name="deleteFile"/> is set, moves its file to the Trash.</summary>
    public void Remove(HistoryEntry entry, bool deleteFile)
    {
        lock (_gate)
            _entries.RemoveAll(e => string.Equals(e.FilePath, entry.FilePath, StringComparison.Ordinal));

        if (deleteFile && File.Exists(entry.FilePath) && !Platform.MacShell.MoveToTrash(entry.FilePath))
            MacLog.Warn("history", "Could not move a capture to the Trash.");

        Flush([], [entry.FilePath]);
        Changed?.Invoke();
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
