namespace OddSnap.Mac.Platform;

/// <summary>Retry a refused pasteboard write only while the cleared board is still ours.</summary>
internal static class ClipboardCommit
{
    public static bool Try(Func<long> version, Func<long> clear, Func<bool> write, long? expected = null)
    {
        if (expected is { } initial && version() != initial)
            return false;
        var owned = clear();
        if (write())
            return true;
        if (version() != owned)
            return false;
        // One bounded retry; never overwrite another application's intervening copy.
        clear();
        return write();
    }
}
