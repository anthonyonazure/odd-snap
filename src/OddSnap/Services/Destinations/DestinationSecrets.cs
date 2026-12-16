namespace OddSnap.Services.Destinations;

/// <summary>
/// Where destination secrets live: the macOS Keychain on the Mac, the Windows Credential Manager
/// on Windows, memory in tests. Never a settings file and never the log.
/// </summary>
public interface IDestinationSecretStore
{
    string? Get(string key);

    /// <summary>Stores <paramref name="value"/>, or removes it when null or empty. False when the store refused.</summary>
    bool Set(string key, string? value);
}

/// <summary>The names destination secrets are kept under.</summary>
public static class DestinationSecretKeys
{
    /// <summary>The renewable browser sign-in (an OAuth refresh token).</summary>
    public const string RefreshToken = "oauth.refresh";

    public static string For(string connectionId, string fieldKey) => $"Destination.{connectionId}.{fieldKey}";

    /// <summary>Every secret a connection of this kind can hold, so removing the connection removes them all.</summary>
    public static IEnumerable<string> AllFor(DestinationConnection connection)
    {
        yield return For(connection.Id, RefreshToken);
        foreach (var field in DestinationCatalog.Info(connection.Kind).Fields.Where(f => f.IsSecret))
            yield return For(connection.Id, field.Key);
    }

    /// <summary>Removes every secret of a connection; false when the store refused one.</summary>
    public static bool Forget(IDestinationSecretStore store, DestinationConnection connection)
    {
        var ok = true;
        foreach (var key in AllFor(connection))
            ok &= store.Set(key, null);
        return ok;
    }
}

/// <summary>Secrets kept in memory only: tests, and checks that must not touch the real store.</summary>
public sealed class InMemoryDestinationSecretStore : IDestinationSecretStore
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public string? Get(string key)
    {
        lock (_gate)
            return _values.TryGetValue(key, out var value) ? value : null;
    }

    public bool Set(string key, string? value)
    {
        lock (_gate)
        {
            if (string.IsNullOrEmpty(value))
                _values.Remove(key);
            else
                _values[key] = value;
        }

        return true;
    }

    public IReadOnlyDictionary<string, string> Snapshot()
    {
        lock (_gate)
            return new Dictionary<string, string>(_values, StringComparer.Ordinal);
    }
}
