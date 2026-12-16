using OddSnap.Mac.Capture;

namespace OddSnap.Mac;

public enum LaunchAction
{
    None,
    Capture,
    Settings,
    History,
    Edit,
    Card,
    About,
    Quit,
    Tool,
    CheckUpdates,
    OpenMenu,
    Preview,

    /// <summary>--upload FILE --to NAME: send a file to a cloud destination.</summary>
    UploadTo,

    /// <summary>--destination-import FILE: add cloud destinations (and their secrets) from a JSON file, then delete it.</summary>
    DestinationImport,

    /// <summary>--destination-test NAME: run a destination's Test and log the outcome.</summary>
    DestinationTest,

    /// <summary>--destination-signin NAME: start a destination's browser sign-in.</summary>
    DestinationSignIn,

    /// <summary>--destination-remove NAME: forget a destination and its secrets.</summary>
    DestinationRemove,

    /// <summary>--destination-delete-file NAME --path REMOTE: remove one uploaded file (cleaning up after checks).</summary>
    DestinationDeleteFile
}

/// <summary>
/// What OddSnap was asked to do when it started, or when a second launch handed its arguments to
/// the running copy. Each window and each capture can be opened this way, in the spirit of the
/// Windows app's --settings switch, so scripts and checks never need to click the menu bar.
/// </summary>
public sealed record LaunchCommand(LaunchAction Action, CaptureKind CaptureKind = CaptureKind.Area, string? Path = null, int? DelaySeconds = null)
{
    public static readonly LaunchCommand Nothing = new(LaunchAction.None);

    /// <summary>A scripted selection for the overlay (rect:x,y,w,h and so on), for automated checks.</summary>
    public string? Script { get; init; }

    /// <summary>The tool for --tool: ocr, scan, picker, ruler, sticker, upscale, scroll or record.</summary>
    public string? ToolName { get; init; }

    /// <summary>With --card, also open the card's More menu (for checks and pictures).</summary>
    public bool OpenMore { get; init; }

    /// <summary>--size min|large: open the window at its smallest or a large size (for checks and pictures).</summary>
    public string? Size { get; init; }

    /// <summary>--check-layout: log any control that runs past the window's edge.</summary>
    public bool CheckLayout { get; init; }

    public static LaunchCommand Parse(IReadOnlyList<string> args)
    {
        var command = ParseAction(args);
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--size", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                command = command with { Size = args[i + 1].ToLowerInvariant() };
            else if (args[i].Equals("--check-layout", StringComparison.OrdinalIgnoreCase))
                command = command with { CheckLayout = true };
        }

        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i].Equals("--script", StringComparison.OrdinalIgnoreCase))
                return command with { Script = args[i + 1] };
        }

        return command;
    }

    private static LaunchCommand ParseAction(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i].Trim();
            string? Next() => i + 1 < args.Count ? args[i + 1] : null;
            switch (arg.ToLowerInvariant())
            {
                case "--capture":
                    var kind = Next()?.ToLowerInvariant() switch
                    {
                        "window" => CaptureKind.Window,
                        "fullscreen" or "full-screen" or "screen" => CaptureKind.FullScreen,
                        _ => CaptureKind.Area,
                    };
                    return new LaunchCommand(LaunchAction.Capture, kind, DelaySeconds: DelayAfter(args, i));
                case "--settings":
                    return new LaunchCommand(LaunchAction.Settings);
                case "--history":
                    return new LaunchCommand(LaunchAction.History);
                case "--about":
                    return new LaunchCommand(LaunchAction.About);
                case "--quit":
                    return new LaunchCommand(LaunchAction.Quit);
                case "--edit" when Next() is { Length: > 0 } file:
                    return new LaunchCommand(LaunchAction.Edit, Path: file);
                case "--card" when Next() is { Length: > 0 } file:
                    return new LaunchCommand(LaunchAction.Card, Path: file) { OpenMore = args.Any(a => a.Equals("--more", StringComparison.OrdinalIgnoreCase)) };
                case "--menu":
                    return new LaunchCommand(LaunchAction.OpenMenu);
                case "--preview" when Next() is { Length: > 0 } name:
                    return new LaunchCommand(LaunchAction.Preview, Path: name.ToLowerInvariant());
                case "--tool" when Next() is { Length: > 0 } tool:
                    return new LaunchCommand(LaunchAction.Tool) { ToolName = tool.ToLowerInvariant() };
                case "--check-updates":
                    return new LaunchCommand(LaunchAction.CheckUpdates);
                case "--upload" when Next() is { Length: > 0 } file:
                    return new LaunchCommand(LaunchAction.UploadTo, Path: file) { ToolName = ValueAfter(args, "--to") };
                case "--destination-import" when Next() is { Length: > 0 } file:
                    return new LaunchCommand(LaunchAction.DestinationImport, Path: file);
                case "--destination-test" when Next() is { Length: > 0 } name:
                    return new LaunchCommand(LaunchAction.DestinationTest) { ToolName = name };
                case "--destination-signin" when Next() is { Length: > 0 } name:
                    return new LaunchCommand(LaunchAction.DestinationSignIn) { ToolName = name };
                case "--destination-delete-file" when Next() is { Length: > 0 } name:
                    return new LaunchCommand(LaunchAction.DestinationDeleteFile, Path: ValueAfter(args, "--path")) { ToolName = name };
                case "--destination-remove" when Next() is { Length: > 0 } name:
                    return new LaunchCommand(LaunchAction.DestinationRemove) { ToolName = name };
            }
        }

        return Nothing;
    }

    private static string? ValueAfter(IReadOnlyList<string> args, string name)
    {
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }

        return null;
    }

    /// <summary>The value of a --delay switch anywhere after <paramref name="start"/>, clamped to 0 to 60 seconds.</summary>
    private static int? DelayAfter(IReadOnlyList<string> args, int start)
    {
        for (var i = start; i + 1 < args.Count; i++)
        {
            if (args[i].Equals("--delay", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(args[i + 1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                return Math.Clamp(seconds, 0, 60);
        }

        return null;
    }
}
