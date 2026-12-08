using OddSnap.Mac.Services;

namespace OddSnap.Mac.Tests;

/// <summary>A throwaway home folder in the temp directory, so no test touches the real one.</summary>
internal sealed class TempHome : IDisposable
{
    public TempHome()
    {
        Root = Path.Combine(Path.GetTempPath(), "oddsnap-mac-tests", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Root);
        Paths = new MacPaths(Root);
    }

    public string Root { get; }
    public MacPaths Paths { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
