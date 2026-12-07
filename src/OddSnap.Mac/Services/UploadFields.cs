using System.Reflection;
using System.Text;
using OddSnap.Services;

namespace OddSnap.Mac.Services;

/// <summary>One setting a destination needs, read straight off the shared UploadSettings class.</summary>
internal sealed record UploadField(PropertyInfo Property, string Label, bool IsSecret)
{
    public bool IsNumber => Property.PropertyType == typeof(int);
}

/// <summary>
/// Which UploadSettings properties belong to which destination. The shared class groups them by
/// name prefix (ImgurClientId, SftpHost, S3Bucket...), so the settings window can be generated
/// from it instead of repeating every field by hand.
/// </summary>
internal static class UploadFields
{
    /// <summary>The destinations the Mac app offers, in the order the picker shows them.</summary>
    public static IReadOnlyList<UploadDestination> Destinations { get; } =
    [
        UploadDestination.None,
        UploadDestination.TempHosts,
        UploadDestination.Catbox,
        UploadDestination.Litterbox,
        UploadDestination.Uguu,
        UploadDestination.TmpFiles,
        UploadDestination.Gofile,
        UploadDestination.FileIo,
        UploadDestination.Imgur,
        UploadDestination.ImgBB,
        UploadDestination.ImgPile,
        UploadDestination.Gyazo,
        UploadDestination.Dropbox,
        UploadDestination.GoogleDrive,
        UploadDestination.OneDrive,
        UploadDestination.AzureBlob,
        UploadDestination.GitHub,
        UploadDestination.Immich,
        UploadDestination.Ftp,
        UploadDestination.Sftp,
        UploadDestination.WebDav,
        UploadDestination.S3Compatible,
        UploadDestination.CustomHttp,
    ];

    public static string Label(UploadDestination destination) => destination switch
    {
        UploadDestination.None => "Don't upload",
        UploadDestination.TempHosts => "Free public hosts (tries each until one works)",
        _ => UploadService.GetName(destination),
    };

    public static string? Prefix(UploadDestination destination) => destination switch
    {
        UploadDestination.Imgur => "Imgur",
        UploadDestination.ImgBB => "ImgBB",
        UploadDestination.ImgPile => "ImgPile",
        UploadDestination.Gyazo => "Gyazo",
        UploadDestination.Dropbox => "Dropbox",
        UploadDestination.GoogleDrive => "GoogleDrive",
        UploadDestination.OneDrive => "OneDrive",
        UploadDestination.AzureBlob => "AzureBlob",
        UploadDestination.GitHub => "GitHub",
        UploadDestination.Immich => "Immich",
        UploadDestination.Ftp => "Ftp",
        UploadDestination.Sftp => "Sftp",
        UploadDestination.WebDav => "WebDav",
        UploadDestination.S3Compatible => "S3",
        UploadDestination.CustomHttp => "Custom",
        _ => null,
    };

    public static IReadOnlyList<UploadField> For(UploadDestination destination)
    {
        var prefix = Prefix(destination);
        if (prefix is null)
            return [];
        return typeof(UploadSettings)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && (p.PropertyType == typeof(string) || p.PropertyType == typeof(int)))
            .Where(p => p.Name.StartsWith(prefix, StringComparison.Ordinal) && p.Name.Length > prefix.Length && char.IsUpper(p.Name[prefix.Length]))
            .Select(p => new UploadField(p, Humanize(p.Name[prefix.Length..]), UploadSecrets.IsSecret(p.Name)))
            .ToList();
    }

    /// <summary>"ClientId" becomes "Client ID", "SasUrl" becomes "SAS URL".</summary>
    internal static string Humanize(string pascal)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var c in pascal)
        {
            if (char.IsUpper(c) && current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }

            current.Append(c);
        }

        if (current.Length > 0)
            words.Add(current.ToString());

        return string.Join(' ', words.Select(w => w switch
        {
            "Id" => "ID",
            "Url" => "URL",
            "Api" => "API",
            "Sas" => "SAS",
            _ => w,
        }));
    }
}
