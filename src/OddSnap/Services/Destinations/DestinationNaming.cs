using System.IO;
using OddSnap.Helpers;

namespace OddSnap.Services.Destinations;

/// <summary>
/// The name an upload gets. The pattern uses the save name's tokens ({year}, {month}, {day},
/// {hour}, {min}, {sec}, {rand}, {w}, {h}, {process}...) plus {name} for the capture's own file
/// name. A "/" starts a subfolder, so "{year}/{month}/{name}" files captures by month. A blank
/// pattern keeps the capture's own name.
/// </summary>
public static class DestinationNaming
{
    public static string RemotePath(DestinationConnection connection, string localPath, DestinationCaptureInfo? info = null) =>
        Join(connection.Folder, RemoteName(connection.NamingPattern, localPath, info));

    public static string RemoteName(string? pattern, string localPath, DestinationCaptureInfo? info = null)
    {
        var extension = Path.GetExtension(localPath).ToLowerInvariant();
        var ownName = Path.GetFileNameWithoutExtension(localPath);
        if (string.IsNullOrWhiteSpace(pattern))
            return Clean(ownName) + extension;

        var segments = pattern.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(segment => segment is not ("." or ".."))
            .Select(segment => FileNameTemplate.Format(segment.Replace("{name}", ownName, StringComparison.OrdinalIgnoreCase), info?.Width ?? 0, info?.Height ?? 0, info?.Process))
            .Where(segment => segment.Length > 0 && segment != "." && segment != "..")
            .ToList();
        if (segments.Count == 0)
            return Clean(ownName) + extension;

        // Keep the file's real extension, even when the pattern wrote one of its own.
        var last = segments[^1];
        if (Path.GetExtension(last).Equals(extension, StringComparison.OrdinalIgnoreCase))
            last = last[..^extension.Length];
        segments[^1] = last + extension;
        return string.Join('/', segments);
    }

    /// <summary>Joins folder parts with single slashes, dropping empty, "." and ".." parts.</summary>
    public static string Join(params string?[] parts) =>
        string.Join('/', parts.SelectMany(p => (p ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(p => p is not ("." or "..")));

    /// <summary>A name made safe for every store: no slashes and no characters Windows refuses.</summary>
    private static string Clean(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']))
            name = name.Replace(c, '_');
        name = name.Trim(' ', '.');
        return name.Length == 0 ? "capture" : name;
    }

    /// <summary>"name-2.png" for the second try at "name.png", for stores that would otherwise overwrite.</summary>
    public static string WithSuffix(string remotePath, int attempt)
    {
        var slash = remotePath.LastIndexOf('/');
        var folder = slash >= 0 ? remotePath[..(slash + 1)] : "";
        var file = remotePath[(slash + 1)..];
        var extension = Path.GetExtension(file);
        return $"{folder}{file[..^extension.Length]}-{attempt}{extension}";
    }

    public static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".heic" => "image/heic",
        ".tif" or ".tiff" => "image/tiff",
        ".mp4" => "video/mp4",
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".mkv" => "video/x-matroska",
        ".txt" => "text/plain",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream",
    };
}
