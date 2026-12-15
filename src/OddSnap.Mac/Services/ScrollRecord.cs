using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OddSnap.Mac.Services;

/// <summary>One step of a scrolling capture as the helper measured it.</summary>
/// <param name="Number">The step's number, from 1.</param>
/// <param name="Kind">How it scrolled: gesture (a trackpad swipe), precise (plain steps) or lines (wheel clicks).</param>
/// <param name="Down">True when it asked the page to go down as first guessed; false when that way was turned around.</param>
/// <param name="Asked">How far it asked the page to move, in points.</param>
/// <param name="Moved">How far the page really moved down past the last frame kept, in points; null when that could not be told.</param>
/// <param name="Result">moved, nudged, ignored, bounced, backwards, unclear or doubtful.</param>
internal readonly record struct ScrollStep(int Number, string Kind, bool Down, int Asked, int? Moved, string Result);

/// <summary>
/// The written record of a scrolling capture: every step, how far it asked the page to move, how far
/// the page really moved, and why the capture stopped, in a line short enough for the log, so a
/// report can be diagnosed from the record alone.
/// </summary>
internal static class ScrollRecord
{
    public static IReadOnlyList<ScrollStep> Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<ScrollStep>();
        foreach (var step in steps.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object)
                continue;
            list.Add(new ScrollStep(
                Int(step, "n") ?? list.Count + 1,
                Text(step, "kind") ?? "?",
                !step.TryGetProperty("down", out var down) || down.ValueKind != JsonValueKind.False,
                Int(step, "asked") ?? 0,
                Int(step, "moved"),
                Text(step, "result") ?? "?"));
        }

        return list;
    }

    /// <summary>
    /// For each kept frame, how far below the one before the scrolling expects it, in pixels; null
    /// where unknown (always the first frame).
    /// </summary>
    public static IReadOnlyList<int?> ExpectedShifts(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("shifts", out var shifts) || shifts.ValueKind != JsonValueKind.Array)
            return [];
        return shifts.EnumerateArray()
            .Select(s => s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var value) ? value : (int?)null)
            .ToList();
    }

    /// <summary>
    /// The steps in order, runs of alike steps together, for example
    /// "1-4 swipe down 1213 pt: moved 1180 to 1213; 5 swipe down 1213 pt: nudged 170; 6 swipe down 1213 pt: nothing changed".
    /// </summary>
    public static string Describe(IReadOnlyList<ScrollStep> steps)
    {
        if (steps.Count == 0)
            return "no steps";
        var text = new StringBuilder();
        var start = 0;
        for (var i = 1; i <= steps.Count; i++)
        {
            if (i < steps.Count && Alike(steps[start], steps[i]))
                continue;
            if (text.Length > 0)
                text.Append("; ");
            var first = steps[start];
            var last = steps[i - 1];
            text.Append(first.Number == last.Number ? Num(first.Number) : $"{Num(first.Number)}-{Num(last.Number)}");
            if (first.Kind == "pointer")
            {
                text.Append(": ").Append(Outcome(first.Result, []));
                start = i;
                continue;
            }

            text.Append(' ').Append(KindName(first.Kind)).Append(first.Down ? " down " : " up ").Append(Num(first.Asked)).Append(" pt: ");
            text.Append(Outcome(first.Result, steps.Skip(start).Take(i - start).Select(s => s.Moved).OfType<int>().ToList()));
            start = i;
        }

        return text.ToString();
    }

    private static bool Alike(ScrollStep a, ScrollStep b) => a.Kind == b.Kind && a.Down == b.Down && a.Asked == b.Asked && a.Result == b.Result;

    private static string KindName(string kind) => kind switch
    {
        "gesture" => "swipe",
        "precise" => "plain steps",
        "lines" => "wheel",
        _ => kind,
    };

    private static string Outcome(string result, IReadOnlyList<int> moved)
    {
        var range = moved.Count == 0 ? "" : moved.Min() == moved.Max() ? Num(moved[0]) : $"{Num(moved.Min())} to {Num(moved.Max())}";
        return result switch
        {
            "moved" => $"moved {range}",
            "nudged" => $"nudged {range}",
            "bounced" => moved.Count == 0 ? "bounced" : $"bounced {range}",
            "backwards" => $"went backwards {range}",
            "ignored" => "nothing changed",
            "unclear" => "changed, distance unclear",
            "doubtful" => "changed after scrolling the other way, not kept",
            "moved-pointer" => "little moved, so the pointer moved to the middle and the capture started again",
            _ => result,
        };
    }

    private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
