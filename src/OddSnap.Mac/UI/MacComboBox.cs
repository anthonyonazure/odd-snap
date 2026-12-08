using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace OddSnap.Mac.UI;

/// <summary>
/// A drop-down list that accessibility tools can set. Avalonia's own one refuses a set-value
/// request from VoiceOver or similar tools with an error that closes the whole app; this one
/// selects the item whose text matches instead.
/// </summary>
internal sealed class MacComboBox : ComboBox
{
    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override AutomationPeer OnCreateAutomationPeer() => new SettablePeer(this);

    /// <summary>The index of the item whose text is <paramref name="value"/>, ignoring case, or -1.</summary>
    internal static int IndexOf(IEnumerable<object?> items, string value)
    {
        var index = 0;
        foreach (var item in items)
        {
            var text = item is ComboBoxItem { Content: { } content } ? content.ToString() : item?.ToString();
            if (string.Equals(text?.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase))
                return index;
            index++;
        }

        return -1;
    }

    private sealed class SettablePeer(MacComboBox owner) : ComboBoxAutomationPeer(owner), IValueProvider
    {
        bool IValueProvider.IsReadOnly => false;

        string? IValueProvider.Value => owner.SelectedItem is ComboBoxItem { Content: { } content } ? content.ToString() : owner.SelectedItem?.ToString();

        void IValueProvider.SetValue(string? value)
        {
            var index = value is null ? -1 : IndexOf(owner.Items.Cast<object?>(), value);
            if (index >= 0)
                owner.SelectedIndex = index;
        }
    }
}
