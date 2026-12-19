namespace OddSnap.Mac.UI;

/// <summary>One idle countdown, suspended by hover and balanced interaction scopes.</summary>
internal sealed class CardDismissal(Action stop, Action restart)
{
    private int _holds;
    private bool _hovered;
    private bool _shown;
    private bool _closed;
    public bool CanDismiss => _shown && !_closed && !_hovered && _holds == 0;

    public void Show(bool hovered) { _shown = true; _hovered = hovered; Refresh(); }
    public void Hover(bool hovered) { _hovered = hovered; Refresh(); }
    public void Refresh() { stop(); if (CanDismiss) restart(); }
    public void Close() { _closed = true; stop(); }

    public IDisposable Hold()
    {
        _holds++;
        stop();
        return new Scope(() => { _holds--; Refresh(); });
    }

    private sealed class Scope(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
