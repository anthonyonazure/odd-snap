namespace OddSnap.Mac.Platform;

/// <summary>A delayed upload may replace only the clipboard it observed when explicitly requested.</summary>
internal sealed class ClipboardLinkGuard(IClipboardWriter clipboard)
{
    private long _generation;
    internal readonly record struct Ticket(long Generation, long? ChangeCount, bool Allowed);

    public void NewCapture() => _generation++;
    public Ticket Begin(bool allowed) => new(_generation, allowed ? clipboard.ChangeCount : null, allowed);

    public bool TryCopy(Ticket ticket, string? link, bool allowedNow) =>
        ticket.Allowed && allowedNow && ticket.Generation == _generation &&
        ticket.ChangeCount is { } version && link is not null &&
        clipboard.WriteTextIfUnchanged(link, version);
}
