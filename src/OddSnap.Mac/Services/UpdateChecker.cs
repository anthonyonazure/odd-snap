using System.Text.Json;

namespace OddSnap.Mac.Services;

/// <summary>A Mac release worth offering: its version, the zip for this Mac's chip and the zip's signature.</summary>
internal sealed record MacRelease(Version Version, string Tag, string AssetName, string DownloadUrl, string Notes, string PageUrl, string SignatureUrl);

/// <summary>
/// Finds Mac updates among the releases of Anthony's fork. Only releases tagged "mac-v..." that
/// carry an OddSnap macOS zip for this chip and its signature (the zip's name plus ".sig") count,
/// so the original project's Windows releases, and unsigned uploads, are never offered.
/// </summary>
internal static class UpdateChecker
{
    public const string Repository = "anthonyonazure/odd-snap";
    public const string ReleasesApi = "https://api.github.com/repos/" + Repository + "/releases?per_page=30";
    public const string TagPrefix = "mac-v";

    /// <summary>The newest suitable release newer than <paramref name="current"/>, or null.</summary>
    public static MacRelease? PickUpdate(string releasesJson, Version current, string arch)
    {
        var best = default(MacRelease);
        using var doc = JsonDocument.Parse(releasesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (Bool(release, "draft") || Bool(release, "prerelease"))
                continue;
            var tag = Str(release, "tag_name");
            var version = ParseTag(tag);
            if (version is null || version <= current || (best is not null && version <= best.Version))
                continue;
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;
            var urls = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var asset in assets.EnumerateArray())
            {
                var url = Str(asset, "browser_download_url");
                if (IsTrustedDownload(url))
                    urls[Str(asset, "name")] = url;
            }

            foreach (var (name, url) in urls)
            {
                if (IsMacZip(name, arch) && urls.TryGetValue(name + UpdateSignature.Suffix, out var signatureUrl))
                {
                    best = new MacRelease(version, tag, name, url, Str(release, "body"), Str(release, "html_url"), signatureUrl);
                    break;
                }
            }
        }

        return best;
    }

    /// <summary>"mac-v0.9.2" gives 0.9.2; anything else gives null.</summary>
    public static Version? ParseTag(string tag)
    {
        if (!tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var text = tag[TagPrefix.Length..];
        var dash = text.IndexOf('-');
        if (dash > 0)
            text = text[..dash];
        return Version.TryParse(text, out var version) ? Normalize(version) : null;
    }

    public static Version Normalize(Version version) =>
        new(version.Major, Math.Max(0, version.Minor), Math.Max(0, version.Build));

    public static bool IsMacZip(string name, string arch) =>
        name.StartsWith("OddSnap-", StringComparison.Ordinal) && name.EndsWith($"-macos-{arch}.zip", StringComparison.Ordinal);

    /// <summary>Downloads come from GitHub over HTTPS and nowhere else.</summary>
    public static bool IsTrustedDownload(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith("/" + Repository + "/releases/download/", StringComparison.OrdinalIgnoreCase);

    public static bool IsDue(DateTime? lastCheckUtc, DateTime nowUtc) =>
        lastCheckUtc is null || nowUtc - lastCheckUtc.Value >= TimeSpan.FromHours(24);

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
