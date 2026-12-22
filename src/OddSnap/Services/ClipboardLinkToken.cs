namespace OddSnap.Services;

internal readonly record struct ClipboardLinkToken(uint Sequence, long CaptureGeneration)
{
    // Zero means clipboard access is unavailable; it is never evidence of ownership.
    internal bool Matches(uint sequence, long generation) =>
        Sequence != 0 && Sequence == sequence && CaptureGeneration == generation;
}
