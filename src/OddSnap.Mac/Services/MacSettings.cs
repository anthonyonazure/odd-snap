using System.Text.Json;
using System.Text.Json.Serialization;
using OddSnap.Mac.Hotkeys;
using OddSnap.Mac.Platform;
using OddSnap.Services;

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
/// How the menu bar icon opens, and the matching capture card: a rounded panel with big buttons
/// (the default), the standard menu, or a compact bar of icons.
/// </summary>
public enum MacMenuStyle
{
    Panel,
    Menu,
    IconBar
}

/// <summary>Where the card after a capture appears: just under (or above) the capture, or in the corner of the main display.</summary>
public enum CardPlacement
{
    UnderCapture,
    Corner
}

/// <summary>Recording formats the Mac can write with its own encoders (WebM and MKV need ffmpeg, which the Mac app does not bundle).</summary>
public enum MacRecordingFormat
{
    MP4,
    GIF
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

    /// <summary>Where the card after a capture appears. Under the capture when there is room, else the corner.</summary>
    public CardPlacement CardPlacement { get; set; } = CardPlacement.UnderCapture;

    /// <summary>Ids from <see cref="OddSnap.Mac.Capture.AfterCaptureActions"/> the person hid from the card.</summary>
    public List<string> HiddenCardActions { get; set; } = [];

    public bool SaveHistory { get; set; } = true;
    public bool MuteSounds { get; set; }
    public bool IncludeWindowShadow { get; set; }

    /// <summary>Seconds to wait before a capture starts (0, 3, 5 or 10), for menus and hovers that close on a click.</summary>
    public int CaptureDelaySeconds { get; set; }

    public static IReadOnlyList<int> DelayChoices { get; } = [0, 3, 5, 10];

    /// <summary>
    /// "Press Enter to confirm a selection". Off (the default): a dragged area captures the moment
    /// the mouse comes up, every time. On: the box stays until Return, Enter or a click on it. This
    /// is the only thing that ever makes a selection wait for Return.
    /// </summary>
    public bool ConfirmSelectionWithEnter { get; set; }

    /// <summary>
    /// The setting this replaced: milliseconds to wait after the mouse came up, or -1 to wait for
    /// Return. Read once so a "Wait for Return" choice carries over; never written back.
    /// </summary>
    [JsonPropertyName("ReleaseCaptureDelayMs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyReleaseCaptureDelayMs { get; set; }

    // Text recognition and translation (all on the Mac).
    public string OcrLanguages { get; set; } = "";
    public bool CopyRecognizedText { get; set; } = true;
    public string TranslateFrom { get; set; } = "auto";
    public string TranslateTo { get; set; } = "en";

    // Stickers and upscaling (on the Mac).
    public bool StickerAddStroke { get; set; } = true;
    public bool StickerAddShadow { get; set; }
    public int UpscaleFactor { get; set; } = 2;
    public bool UpscaleAllowModelDownload { get; set; } = true;

    // Screen recording.
    public MacRecordingFormat RecordingFormat { get; set; } = MacRecordingFormat.MP4;

    public MacMenuStyle MenuStyle { get; set; } = MacMenuStyle.Panel;
    public int RecordingFps { get; set; } = 30;
    public bool RecordDesktopAudio { get; set; }
    public bool RecordMicrophone { get; set; }
    public int GifFps { get; set; } = 12;
    public int GifMaxWidth { get; set; } = 960;

    // Scrolling capture.
    public int ScrollMaxFrames { get; set; } = 60;

    // Updates and interface language.
    public bool AutoCheckForUpdates { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    public string SkippedUpdateVersion { get; set; } = "";
    public string Language { get; set; } = "";

    // Uploads, with the same names and meaning as the Windows settings. The secret fields of
    // ImageUploadSettings are blank in the settings file; the store keeps them in the Keychain.
    public UploadDestination ImageUploadDestination { get; set; } = UploadDestination.None;
    public bool AutoUploadScreenshots { get; set; } = true;
    public UploadSettings ImageUploadSettings { get; set; } = new();

    /// <summary>Upload destinations the Mac app offers (AI redirects and the retired transfer.sh are left out).</summary>
    public static bool IsSupportedDestination(UploadDestination destination) =>
        Enum.IsDefined(destination) && destination is not (UploadDestination.AiChat or UploadDestination.TransferSh);

    /// <summary>Whether a finished capture should upload on its own, by the Windows app's rule.</summary>
    public bool ShouldAutoUpload(bool hasFile) =>
        UploadService.ShouldUploadScreenshot(
            new OddSnap.Models.AppSettings { AutoUploadScreenshots = AutoUploadScreenshots, ImageUploadDestination = ImageUploadDestination },
            hasFile,
            useAiRedirect: false);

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
        if (!Enum.IsDefined(CardPlacement))
            CardPlacement = CardPlacement.UnderCapture;
        HiddenCardActions = (HiddenCardActions ?? []).Where(id => OddSnap.Mac.Capture.AfterCaptureActions.Find(id) is not null).Distinct().ToList();
        if (!DelayChoices.Contains(CaptureDelaySeconds))
            CaptureDelaySeconds = 0;
        // Only the old "Wait for Return" choice carries over; any delay now means "at once".
        if (LegacyReleaseCaptureDelayMs is < 0)
            ConfirmSelectionWithEnter = true;
        LegacyReleaseCaptureDelayMs = null;
        OcrLanguages ??= "";
        TranslateFrom = string.IsNullOrWhiteSpace(TranslateFrom) ? "auto" : TranslateFrom.Trim();
        TranslateTo = string.IsNullOrWhiteSpace(TranslateTo) ? "en" : TranslateTo.Trim();
        UpscaleFactor = UpscaleFactor >= 4 ? 4 : 2;
        if (!Enum.IsDefined(RecordingFormat))
            RecordingFormat = MacRecordingFormat.MP4;
        if (!Enum.IsDefined(MenuStyle))
            MenuStyle = MacMenuStyle.Panel;
        RecordingFps = Math.Clamp(RecordingFps, 5, 60);
        GifFps = Math.Clamp(GifFps, 1, 30);
        GifMaxWidth = Math.Clamp(GifMaxWidth, 240, 3840);
        ScrollMaxFrames = Math.Clamp(ScrollMaxFrames, 2, 200);
        Language ??= "";
        ImageUploadSettings ??= new UploadSettings();
        if (!IsSupportedDestination(ImageUploadDestination))
            ImageUploadDestination = UploadDestination.None;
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
    private readonly ISecretStore _secrets;
    private readonly Dictionary<string, string> _savedSecrets = [];

    // Secrets found in the settings file that the Keychain does not hold yet.
    private readonly Dictionary<string, string> _fileSecrets = [];

    public MacSettingsStore(MacPaths paths, ISecretStore secrets)
    {
        _paths = paths;
        _secrets = secrets;
    }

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
        var migrated = LoadSecrets(settings.ImageUploadSettings);
        if (migrated)
        {
            var failed = Save(settings);
            if (failed.Count > 0)
                MacLog.Warn("settings", $"Could not move {string.Join(", ", failed)} to the Keychain; left in the settings file for now.");
        }

        return settings;
    }

    /// <summary>
    /// Writes settings.json without any secret, and each changed secret to the Keychain. Returns the
    /// names of secrets the Keychain refused. A secret that was found in the file stays in the file
    /// until the Keychain holds it, so a refused move never loses it.
    /// </summary>
    public IReadOnlyList<string> Save(MacSettings settings)
    {
        var failed = new List<string>();
        foreach (var field in UploadSecrets.Fields)
        {
            var value = field.Get(settings.ImageUploadSettings) ?? "";
            if (_savedSecrets.TryGetValue(field.Account, out var saved) ? saved == value : value.Length == 0)
                continue;
            if (_secrets.Set(field.Account, value))
            {
                _savedSecrets[field.Account] = value;
                _fileSecrets.Remove(field.Account);
            }
            else
            {
                failed.Add(field.Name);
            }
        }

        var forFile = settings.Clone();
        foreach (var field in UploadSecrets.Fields)
        {
            var keepInFile = _fileSecrets.TryGetValue(field.Account, out var fromFile) && fromFile == (field.Get(settings.ImageUploadSettings) ?? "");
            if (!keepInFile)
                field.Set(forFile.ImageUploadSettings, "");
        }

        Directory.CreateDirectory(_paths.DataDirectory);
        var temp = _paths.SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(forFile, JsonOptions));
        File.Move(temp, _paths.SettingsPath, overwrite: true);
        return failed;
    }

    /// <summary>
    /// Fills the secret fields from the Keychain. A secret found in the file instead (typed in
    /// by hand) wins and is moved to the Keychain; returns true when that happened.
    /// </summary>
    private bool LoadSecrets(UploadSettings upload)
    {
        var migrated = false;
        foreach (var field in UploadSecrets.Fields)
        {
            var inFile = field.Get(upload) ?? "";
            if (inFile.Length > 0)
            {
                _fileSecrets[field.Account] = inFile;
                migrated = true;
                continue;
            }

            var stored = _secrets.Get(field.Account) ?? "";
            _savedSecrets[field.Account] = stored;
            field.Set(upload, stored);
        }

        return migrated;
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
