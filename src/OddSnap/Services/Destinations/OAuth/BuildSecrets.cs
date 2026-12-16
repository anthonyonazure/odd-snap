using System.Reflection;

namespace OddSnap.Services.Destinations.OAuth;

/// <summary>
/// Values an official release carries but the repository never does. Today that is Google's
/// client secret for desktop sign-in: Google insists on it even with PKCE, while saying an
/// installed app can't keep it confidential. The release workflows pass it from their secrets as
/// an environment variable, and <c>Directory.Build.targets</c> turns that into assembly metadata
/// under the same name. A build without it builds and runs the same; only that sign-in reports
/// that this build doesn't have it.
/// </summary>
public static class BuildSecrets
{
    /// <summary>The value from the environment variable <paramref name="name"/>, else from this build, else null.</summary>
    public static string? Get(string name)
    {
        if (Environment.GetEnvironmentVariable(name) is { } fromEnvironment && !string.IsNullOrWhiteSpace(fromEnvironment))
            return fromEnvironment.Trim();
        foreach (var attribute in typeof(BuildSecrets).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (attribute.Key == name && !string.IsNullOrWhiteSpace(attribute.Value))
                return attribute.Value.Trim();
        }

        return null;
    }
}
