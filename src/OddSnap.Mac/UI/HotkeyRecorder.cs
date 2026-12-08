using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OddSnap.Mac.Hotkeys;

namespace OddSnap.Mac.UI;

/// <summary>A button that shows a shortcut and, when clicked, records the next key combination.</summary>
internal sealed class HotkeyRecorder : Button
{
    private readonly HotkeyAction _action;
    private readonly Func<HotkeyCombo, string?> _refusal;
    private HotkeyCombo? _combo;
    private bool _recording;

    public HotkeyRecorder(HotkeyAction action, HotkeyCombo? combo, Func<HotkeyCombo, string?> refusal)
    {
        _action = action;
        _combo = combo;
        _refusal = refusal;
        MinWidth = 120;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        StatusText = Ui.Caption("");
        Avalonia.Automation.AutomationProperties.SetName(this, $"{action.Title} shortcut");
        Click += (_, _) => StartRecording();
        LostFocus += (_, _) => StopRecording();
        UpdateText();
    }

    protected override Type StyleKeyOverride => typeof(Button);

    public TextBlock StatusText { get; }
    public event Action? RecordingStarted;
    public event Action? RecordingEnded;
    public event Action<HotkeyCombo?>? ComboChanged;

    public void SetCombo(HotkeyCombo? combo)
    {
        _combo = combo;
        StatusText.Text = "";
        UpdateText();
    }

    public void ShowRegistration(bool live)
    {
        if (!live && !_recording)
            StatusText.Text = "macOS or another app already uses this shortcut, so it doesn't work right now. Pick different keys.";
        else if (live && StatusText.Text?.StartsWith("macOS or another app", StringComparison.Ordinal) == true)
            StatusText.Text = "";
    }

    private void StartRecording()
    {
        if (_recording)
            return;
        _recording = true;
        StatusText.Text = "";
        UpdateText();
        RecordingStarted?.Invoke();
    }

    private void StopRecording()
    {
        if (!_recording)
            return;
        _recording = false;
        UpdateText();
        RecordingEnded?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!_recording)
        {
            base.OnKeyDown(e);
            return;
        }

        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            StopRecording();
            return;
        }

        if (e.Key is Key.Back or Key.Delete)
        {
            _combo = null;
            StopRecording();
            ComboChanged?.Invoke(null);
            return;
        }

        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return; // wait for the real key

        var code = MacKeyCodes.FromPhysicalKey(e.PhysicalKey);
        if (code is null)
        {
            StatusText.Text = "OddSnap can't use that key for a shortcut.";
            return;
        }

        var modifiers = HotkeyModifiers.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= HotkeyModifiers.Control;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= HotkeyModifiers.Option;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= HotkeyModifiers.Command;
        var combo = new HotkeyCombo(code.Value, modifiers);

        var refusal = _refusal(combo);
        if (refusal is not null)
        {
            StatusText.Text = refusal;
            return;
        }

        _combo = combo;
        StopRecording();
        ComboChanged?.Invoke(combo);
    }

    private void UpdateText()
    {
        Content = _recording ? "Type the shortcut…" : _combo?.Display ?? "None";
        FontWeight = _recording ? FontWeight.Normal : FontWeight.SemiBold;
    }
}
