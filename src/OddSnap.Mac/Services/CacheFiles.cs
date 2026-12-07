namespace OddSnap.Mac.Services;

/// <summary>
/// OddSnap's temporary files in the cache folder. With saving and history both off, a capture lives
/// only here, and is deleted as soon as nothing uses it any more: the corner card, the editor, a
/// tool working on it, or a question about it. Leftovers from an earlier run are swept at start.
/// </summary>
internal sealed class CacheFiles(string cacheDirectory)
{
    // Everything OddSnap puts in the cache, apart from its single-instance socket.
    private static readonly string[] SessionPrefixes = ["capture-", "scroll-", "translate-"];
    private const string UpdatePrefix = "update-";

    private readonly Dictionary<string, int> _holds = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public string Directory { get; } = cacheDirectory;

    /// <summary>
    /// Marks a file as in use until the returned hold is disposed. Only cache captures are counted;
    /// any other file (a saved capture, a picture opened from Finder) is never deleted. The last
    /// hold to go deletes the file.
    /// </summary>
    public IDisposable Hold(string path)
    {
        if (!IsCacheCapture(path))
            return Lease.None;
        lock (_gate)
            _holds[path] = _holds.GetValueOrDefault(path) + 1;
        return new Lease(() => Release(path));
    }

    public bool IsHeld(string path)
    {
        lock (_gate)
            return _holds.ContainsKey(path);
    }

    private void Release(string path)
    {
        lock (_gate)
        {
            var left = _holds.GetValueOrDefault(path) - 1;
            if (left > 0)
            {
                _holds[path] = left;
                return;
            }

            _holds.Remove(path);
        }

        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MacLog.Warn("cache", $"Could not remove {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    public bool IsCacheCapture(string path)
    {
        try
        {
            return string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(Directory).TrimEnd('/'), StringComparison.Ordinal)
                && Path.GetFileName(path).StartsWith("capture-", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Removes OddSnap's temporary files and folders. At start, update folders go too; at quit they
    /// stay, because the update being installed is copied out of one after OddSnap has quit.
    /// </summary>
    public int Sweep(bool includeUpdates)
    {
        if (!System.IO.Directory.Exists(Directory))
            return 0;
        var removed = 0;
        foreach (var entry in System.IO.Directory.EnumerateFileSystemEntries(Directory))
        {
            var name = Path.GetFileName(entry);
            var ours = SessionPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) ||
                       (includeUpdates && name.StartsWith(UpdatePrefix, StringComparison.Ordinal));
            if (!ours)
                continue;
            try
            {
                if (System.IO.Directory.Exists(entry))
                    System.IO.Directory.Delete(entry, recursive: true);
                else
                    File.Delete(entry);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MacLog.Warn("cache", $"Could not remove {name}: {ex.Message}");
            }
        }

        return removed;
    }

    private sealed class Lease(Action? release) : IDisposable
    {
        public static readonly Lease None = new(null);
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
