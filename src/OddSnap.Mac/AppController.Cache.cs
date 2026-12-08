using OddSnap.Mac.Services;

namespace OddSnap.Mac;

/// <summary>Cache clean-up: see <see cref="CacheFiles"/>.</summary>
internal sealed partial class AppController
{
    private CacheFiles? _cacheFiles;

    private CacheFiles Cache => _cacheFiles ??= new CacheFiles(_paths.CacheDirectory);

    /// <summary>Keeps a cache-only capture until the hold is disposed; a no-op for any other file.</summary>
    internal IDisposable HoldCacheFile(string path) => Cache.Hold(path);
}
