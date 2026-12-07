using OddSnap.Services;

namespace OddSnap.Mac;

/// <summary>
/// Logging for the Mac app, written through the shared Windows <see cref="AppDiagnostics"/>
/// log so both apps keep the same daily files and the same redaction of tokens and passwords.
/// On a Mac the files live in ~/Library/Logs/OddSnap. Image contents and clipboard text are
/// never logged.
/// </summary>
internal static class MacLog
{
    public static void Initialize(string logDirectory) => AppStoragePaths.LogDirectory = logDirectory;

    public static void Info(string area, string message)
    {
        Echo("info", area, message);
        AppDiagnostics.LogInfo(area, message);
    }

    public static void Warn(string area, string message)
    {
        Echo("warn", area, message);
        AppDiagnostics.LogWarning(area, message);
    }

    public static void Error(string area, Exception ex, string message)
    {
        Echo("error", area, $"{message} {ex.GetType().Name}");
        AppDiagnostics.LogError(area, ex, message);
    }

    private static void Echo(string level, string area, string message)
    {
        try
        {
            Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{level}] {area}: {AppDiagnostics.RedactSensitiveText(message)}");
        }
        catch (IOException)
        {
        }
    }
}
