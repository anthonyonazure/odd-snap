using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OddSnap.Services.Destinations;

/// <summary>The saved list of connections, as written to destinations.json. Holds no secrets.</summary>
public sealed class DestinationSettings
{
    public List<DestinationConnection> Connections { get; set; } = [];

    /// <summary>Set once an older single upload setting has been carried over, so it is never repeated.</summary>
    public bool LegacyImported { get; set; }
}

/// <summary>
/// Reads and writes destinations.json beside the app's other settings. It is a file of its own
/// (not part of the main settings) so the upstream settings classes stay as they are. Writes go
/// to a temporary file first and then replace the old one, so a crash never leaves half a file.
/// </summary>
public sealed class DestinationStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly object _gate = new();

    public DestinationStore(string path) => _path = path;

    public string FilePath => _path;

    public DestinationSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                    return new DestinationSettings();
                var loaded = JsonSerializer.Deserialize<DestinationSettings>(File.ReadAllText(_path), JsonOptions) ?? new DestinationSettings();
                loaded.Connections.RemoveAll(c => !Enum.IsDefined(c.Kind));
                foreach (var connection in loaded.Connections)
                    Scrub(connection);
                return loaded;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppDiagnostics.LogWarning("destinations.load", $"Cloud destinations could not be read; starting with none. {ex.Message}");
                return new DestinationSettings();
            }
        }
    }

    public void Save(DestinationSettings settings)
    {
        lock (_gate)
        {
            foreach (var connection in settings.Connections)
                Scrub(connection);
            var folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(temporary, _path, overwrite: true);
        }
    }

    /// <summary>Removes any value that belongs to a secret field, so a secret can never reach the file.</summary>
    internal static void Scrub(DestinationConnection connection)
    {
        foreach (var field in DestinationCatalog.Info(connection.Kind).Fields.Where(f => f.IsSecret))
            connection.Values.Remove(field.Key);
        connection.Values.Remove(DestinationSecretKeys.RefreshToken);
        connection.LinkDays = Math.Clamp(connection.LinkDays <= 0 ? 7 : connection.LinkDays, 1, 365);
    }
}
