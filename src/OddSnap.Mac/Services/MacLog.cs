namespace OddSnap.Mac;

/// <summary>
/// A small append-only log in ~/Library/Logs/OddSnap, so a capture that fails on someone's Mac
/// leaves a trace. It never records image contents, clipboard text or secrets.
/// </summary>
internal static class MacLog
{
    private static readonly object Gate = new();
    private static string? _path;

    public static void Initialize(string logDirectory)
    {
        try
        {
            Directory.CreateDirectory(logDirectory);
            _path = Path.Combine(logDirectory, "oddsnap.log");
            var info = new FileInfo(_path);
            if (info.Exists && info.Length > 1_000_000)
                File.Move(_path, Path.Combine(logDirectory, "oddsnap.previous.log"), overwrite: true);
        }
        catch
        {
            _path = null;
        }
    }

    public static void Info(string area, string message) => Write("info", area, message);

    public static void Warn(string area, string message) => Write("warn", area, message);

    public static void Error(string area, Exception ex, string message) => Write("error", area, $"{message} {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string area, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {area}: {message}";
        Console.Error.WriteLine(line);
        if (_path is null)
            return;
        try
        {
            lock (Gate)
                File.AppendAllText(_path, line + Environment.NewLine);
        }
        catch
        {
            // Logging must never break a capture.
        }
    }
}
