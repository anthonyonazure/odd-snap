using System.IO;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// A folder on this computer, typically one a sync app watches: iCloud Drive, a Dropbox or
/// OneDrive folder, a mounted network share. The capture is copied there (never moved), under
/// a new name when the name is taken.
/// </summary>
public sealed class LocalFolderAdapter : IDestinationAdapter
{
    internal static string Root(DestinationContext context)
    {
        var path = context.Required("path", "Folder");
        if (path.StartsWith('~'))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[1..].TrimStart('/', '\\'));
        path = Environment.ExpandEnvironmentVariables(path);
        if (!Path.IsPathRooted(path))
            throw new DestinationException("The folder must be a full path, for example ~/Library/Mobile Documents/com~apple~CloudDocs/OddSnap.");
        return Path.GetFullPath(path);
    }

    private static string FullPath(string root, string remotePath) =>
        Path.Combine([root, .. remotePath.Split('/', StringSplitOptions.RemoveEmptyEntries)]);

    public async Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var root = Root(context);
        var path = file.RemotePath;
        var destination = FullPath(root, path);
        for (var attempt = 2; File.Exists(destination) && attempt < 1000; attempt++)
        {
            path = DestinationNaming.WithSuffix(file.RemotePath, attempt);
            destination = FullPath(root, path);
        }

        var created = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var counter = new ByteProgress(file.Length, progress);
            await using (var input = DestinationHttp.OpenRead(file.LocalPath))
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true))
            {
                created = true;
                var buffer = new byte[256 * 1024];
                int read;
                while ((read = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                    counter.Add(read);
                }
            }

            File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(file.LocalPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (created)
                TryDeletePartial(destination);
            throw new DestinationException($"Couldn't copy into {root}: {ex.Message}", retryable: ex is IOException and not DirectoryNotFoundException);
        }
        catch (OperationCanceledException)
        {
            if (created)
                TryDeletePartial(destination);
            throw;
        }

        return new DestinationStored(path, destination, new Uri(destination).AbsoluteUri);
    }

    /// <summary>Removes a half-written copy this upload made (never a file that was there before).</summary>
    private static void TryDeletePartial(string destination)
    {
        try
        {
            File.Delete(destination);
        }
        catch (IOException)
        {
        }
    }

    public Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        string? link = mode switch
        {
            DestinationLinkMode.Shareable when context.Value("publicBaseUrl") is { Length: > 0 } publicBase =>
                DestinationHttp.ParseAddress(publicBase, "public address").AbsoluteUri.TrimEnd('/') + "/" + DestinationHttp.EscapePath(stored.RemotePath),
            DestinationLinkMode.Private => stored.Id,
            _ => null,
        };
        return Task.FromResult(link);
    }

    public Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var path = stored.Id ?? FullPath(Root(context), stored.RemotePath);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    public Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation) =>
        Task.FromResult($"the folder {Root(context)}");
}
