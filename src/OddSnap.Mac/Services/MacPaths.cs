namespace OddSnap.Mac.Services;

/// <summary>
/// Where OddSnap keeps its files on a Mac, following the usual macOS places: settings and logs
/// under Application Support, temporary captures under Caches, and pictures under Pictures (the
/// same "OddSnap" and "OddSnap History" folder names the Windows app uses).
/// </summary>
internal sealed class MacPaths
{
    private const string FolderName = "OddSnap";

    public MacPaths(string homeDirectory)
    {
        if (string.IsNullOrWhiteSpace(homeDirectory))
            throw new ArgumentException("A home folder is required.", nameof(homeDirectory));
        Home = homeDirectory;
    }

    /// <summary>The paths for the signed-in user. ODDSNAP_HOME overrides the home folder (tests and scratch runs).</summary>
    public static MacPaths ForCurrentUser()
    {
        var overrideHome = Environment.GetEnvironmentVariable("ODDSNAP_HOME");
        var home = string.IsNullOrWhiteSpace(overrideHome)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : overrideHome;
        return new MacPaths(home);
    }

    public string Home { get; }

    public string DataDirectory => Path.Combine(Home, "Library", "Application Support", FolderName);
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public string LogDirectory => Path.Combine(Home, "Library", "Logs", FolderName);
    public string CacheDirectory => Path.Combine(Home, "Library", "Caches", FolderName);
    public string PicturesDirectory => Path.Combine(Home, "Pictures");
    public string DefaultSaveDirectory => Path.Combine(PicturesDirectory, FolderName);
    public string HistoryDirectory => Path.Combine(PicturesDirectory, "OddSnap History");
    public string HistoryDatabasePath => Path.Combine(HistoryDirectory, "history.db");
    public string StickerDirectory => Path.Combine(HistoryDirectory, "stickers");
    public string SocketPath => Path.Combine(CacheDirectory, "oddsnap.sock");

    /// <summary>A fresh temporary file for one capture, inside the cache folder.</summary>
    public string NewTemporaryCapturePath(string extension = ".png")
    {
        Directory.CreateDirectory(CacheDirectory);
        return Path.Combine(CacheDirectory, $"capture-{Guid.NewGuid():N}{extension}");
    }
}
