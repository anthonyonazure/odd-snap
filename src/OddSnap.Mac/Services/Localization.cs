using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using OddSnap.Mac.Platform;

namespace OddSnap.Mac;

/// <summary>
/// Interface translations from the Windows app's own language files (Localization/*.json, linked
/// in unchanged): each file maps the English text to the translation. Text the Windows files do
/// not have stays in English.
/// </summary>
internal static class L
{
    /// <summary>The languages the Windows app ships, by file name.</summary>
    public static readonly string[] LanguageCodes =
    [
        "en", "ar", "bg", "ca", "cs", "da", "de", "el", "es", "et", "fi", "fr", "he", "hi", "hr", "hu", "id", "it", "ja", "ko",
        "lt", "lv", "ms", "nb", "nl", "pl", "pt-BR", "pt-PT", "ro", "ru", "sk", "sl", "sr-Latn", "sv", "th", "tr", "uk", "vi",
        "zh-Hans", "zh-Hant",
    ];

    private static Dictionary<string, string> _table = new(StringComparer.Ordinal);

    public static string Current { get; private set; } = "en";

    public static string Directory { get; set; } = Path.Combine(AppContext.BaseDirectory, "Localization");

    /// <summary>The translation of <paramref name="english"/>, or the English itself.</summary>
    public static string T(string english) =>
        _table.TryGetValue(english, out var translated) && !string.IsNullOrWhiteSpace(translated) ? translated : english;

    /// <summary>Loads a language: an empty setting follows the Mac's preferred language.</summary>
    public static void Use(string? setting)
    {
        var code = Resolve(setting, PreferredMacLanguage());
        Current = code;
        _table = code == "en" ? new(StringComparer.Ordinal) : Load(code);
        MacLog.Info("language", $"Interface language {code} ({_table.Count} translations).");
    }

    public static Dictionary<string, string> Load(string code)
    {
        var path = Path.Combine(Directory, code + ".json");
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            MacLog.Warn("language", $"Could not read {code}.json: {ex.Message}");
        }

        return new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Picks the language file for a setting, or for the Mac's language when the setting is empty:
    /// "de-AT" uses de.json, "zh-Hans-CN" zh-Hans.json, "pt-BR" pt-BR.json, anything unknown English.
    /// </summary>
    public static string Resolve(string? setting, string? macLanguage)
    {
        var wanted = string.IsNullOrWhiteSpace(setting) ? macLanguage : setting;
        if (string.IsNullOrWhiteSpace(wanted))
            return "en";
        wanted = wanted.Replace('_', '-');
        var exact = LanguageCodes.FirstOrDefault(c => c.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;
        var parts = wanted.Split('-');
        if (parts[0].Equals("zh", StringComparison.OrdinalIgnoreCase))
        {
            var traditional = wanted.Contains("Hant", StringComparison.OrdinalIgnoreCase) || parts.Any(p => p is "TW" or "HK" or "MO");
            return traditional ? "zh-Hant" : "zh-Hans";
        }

        if (parts[0].Equals("pt", StringComparison.OrdinalIgnoreCase))
            return parts.Skip(1).Any(p => p.Equals("PT", StringComparison.OrdinalIgnoreCase)) ? "pt-PT" : "pt-BR";
        if (parts[0].Equals("sr", StringComparison.OrdinalIgnoreCase))
            return "sr-Latn";
        if (parts[0].Equals("no", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("nn", StringComparison.OrdinalIgnoreCase))
            return "nb";
        return LanguageCodes.FirstOrDefault(c => c.Equals(parts[0], StringComparison.OrdinalIgnoreCase)) ?? "en";
    }

    /// <summary>The language's own name, for the settings list.</summary>
    public static string NativeName(string code)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            var name = culture.NativeName;
            return name.Length > 0 ? char.ToUpper(name[0], culture) + name[1..] : code;
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    /// <summary>The first language in the Mac's preferred list (System Settings, Language &amp; Region).</summary>
    public static string? PreferredMacLanguage()
    {
        string? result = null;
        try
        {
            ObjC.WithAutoreleasePool(() =>
            {
                var list = ObjC.Send(ObjC.Class("NSLocale"), ObjC.Sel("preferredLanguages"));
                if (list == IntPtr.Zero || ObjC.SendNUInt(list, ObjC.Sel("count")) == 0)
                    return;
                var first = ObjC.Send(list, ObjC.Sel("objectAtIndex:"), (nuint)0);
                result = Marshal.PtrToStringUTF8(ObjC.Send(first, ObjC.Sel("UTF8String")));
            });
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return result ?? CultureInfo.CurrentUICulture.Name;
    }
}
