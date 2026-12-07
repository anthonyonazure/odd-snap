using System.Text.Json;
using System.Text.Json.Serialization;
using OddSnap.Mac.Hotkeys;

namespace OddSnap.Mac.Services;

/// <summary>What happens right after a capture. Same choices, same names as the Windows app.</summary>
public enum AfterCaptureAction
{
    CopyToClipboard,
    PreviewAndCopy,
    PreviewOnly
}

public enum MacImageFormat
{
    Png,
    Jpeg
}

/// <summary>
/// The Mac app's settings. A separate model from the Windows AppSettings because the Windows one
/// stores hotkeys as Windows virtual key codes and carries many Windows-only options. Setting
/// names match the Windows ones where the meaning is the same, and secrets never live here: they
/// go in the macOS Keychain.
/// </summary>
internal sealed class MacSettings
{
    public bool SaveToFile { get; set; } = true;
    public string SaveDirectory { get; set; } = "";
    public bool SaveInMonthlyFolders { get; set; } = true;
    public MacImageFormat CaptureImageFormat { get; set; } = MacImageFormat.Png;
    public int JpegQuality { get; set; } = 85;
    public string FileNameTemplate { get; set; } = OddSnap.Helpers.FileNameTemplate.DefaultTemplate;
    public AfterCaptureAction AfterCapture { get; set; } = AfterCaptureAction.PreviewAndCopy;
    public bool SaveHistory { get; set; } = true;
    public bool MuteSounds { get; set; }
    public bool IncludeWindowShadow { get; set; }

    /// <summary>Shortcut per action id. A missing key means "use the default"; a null value means "no shortcut".</summary>
    public Dictionary<string, HotkeyCombo?> Hotkeys { get; set; } = [];

    public HotkeyCombo? GetHotkey(HotkeyAction action) =>
        Hotkeys.TryGetValue(action.Id, out var combo) ? combo : action.DefaultCombo;

    public void SetHotkey(HotkeyAction action, HotkeyCombo? combo) => Hotkeys[action.Id] = combo;

    /// <summary>Repairs values a hand-edited or older file could carry.</summary>
    public void Normalize(MacPaths paths)
    {
        if (string.IsNullOrWhiteSpace(SaveDirectory))
            SaveDirectory = paths.DefaultSaveDirectory;
        if (string.IsNullOrWhiteSpace(FileNameTemplate))
            FileNameTemplate = OddSnap.Helpers.FileNameTemplate.DefaultTemplate;
        JpegQuality = Math.Clamp(JpegQuality, 1, 100);
        if (!Enum.IsDefined(CaptureImageFormat))
            CaptureImageFormat = MacImageFormat.Png;
        if (!Enum.IsDefined(AfterCapture))
            AfterCapture = AfterCaptureAction.PreviewAndCopy;
        Hotkeys ??= [];
        foreach (var key in Hotkeys.Keys.ToList())
        {
            if (HotkeyCatalog.Find(key) is null)
                Hotkeys.Remove(key);
        }
    }

    public MacSettings Clone()
    {
        var json = JsonSerializer.Serialize(this, MacSettingsStore.JsonOptions);
        return JsonSerializer.Deserialize<MacSettings>(json, MacSettingsStore.JsonOptions)!;
    }
}

/// <summary>Loads and saves settings.json with an atomic replace, so a crash mid-write never leaves half a file.</summary>
internal sealed class MacSettingsStore
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly MacPaths _paths;

    public MacSettingsStore(MacPaths paths) => _paths = paths;

    public MacSettings Load()
    {
        MacSettings settings;
        try
        {
            settings = File.Exists(_paths.SettingsPath)
                ? JsonSerializer.Deserialize<MacSettings>(File.ReadAllText(_paths.SettingsPath), JsonOptions) ?? new MacSettings()
                : new MacSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            MacLog.Error("settings", ex, "Settings file could not be read; starting from defaults.");
            TryKeepUnreadableCopy();
            settings = new MacSettings();
        }

        settings.Normalize(_paths);
        return settings;
    }

    public void Save(MacSettings settings)
    {
        Directory.CreateDirectory(_paths.DataDirectory);
        var temp = _paths.SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temp, _paths.SettingsPath, overwrite: true);
    }

    private void TryKeepUnreadableCopy()
    {
        try
        {
            if (File.Exists(_paths.SettingsPath))
                File.Copy(_paths.SettingsPath, _paths.SettingsPath + ".unreadable", overwrite: true);
        }
        catch (IOException)
        {
        }
    }
}
