using System.Reflection;
using System.Text.RegularExpressions;

namespace OddSnap.Services;

/// <summary>
/// The GitHub repository this build updates from and links to. Upstream builds use the upstream
/// project. A fork's release workflow sets ODDSNAP_UPDATE_REPOSITORY when it builds, and
/// Directory.Build.targets turns that into assembly metadata, so a fork's installs update from the
/// fork and never switch to (or get replaced by) the other project's builds.
/// </summary>
public static partial class AppRepository
{
    public const string Upstream = "jasperdevs/odd-snap";

    /// <summary>"owner/name" of the repository this build belongs to.</summary>
    public static string Name { get; } = Resolve(typeof(AppRepository).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "ODDSNAP_UPDATE_REPOSITORY")?.Value);

    public static string WebUrl => $"https://github.com/{Name}";

    public static string LatestReleasePage => $"{WebUrl}/releases/latest";

    public static string LatestReleaseApi => $"https://api.github.com/repos/{Name}/releases/latest";

    public static string IssuesPage => $"{WebUrl}/issues";

    internal static string UpdateCacheFileName(string repository) =>
        repository == Upstream ? "update-check.json" : $"update-check-{repository.Replace('/', '-')}.json";

    /// <summary>The configured repository when it looks like "owner/name", otherwise the upstream project.</summary>
    public static string Resolve(string? configured) =>
        configured is not null && RepositoryPattern().IsMatch(configured.Trim()) ? configured.Trim() : Upstream;

    [GeneratedRegex(@"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$")]
    private static partial Regex RepositoryPattern();
}
