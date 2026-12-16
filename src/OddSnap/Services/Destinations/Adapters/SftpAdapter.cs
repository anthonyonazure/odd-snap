using System.IO;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace OddSnap.Services.Destinations.Adapters;

/// <summary>
/// SFTP over SSH, with a password or a private key. The server must be the one whose fingerprint
/// was trusted: the first Test reports the fingerprint and Settings asks before trusting it, so
/// a different server in the middle is refused rather than sent the password.
/// </summary>
public sealed class SftpAdapter : IDestinationAdapter
{
    internal sealed record Target(string Host, int Port, string User, string Folder, string? TrustedFingerprint, Func<AuthenticationMethod> Auth);

    internal static Target Resolve(DestinationContext context)
    {
        var host = context.Required("host", "Server");
        var port = int.TryParse(context.Value("port"), out var p) && p is > 0 and < 65536 ? p : 22;
        var user = context.Required("username", "User name");
        var trusted = context.Value("hostKey") is { Length: > 0 } f ? f : null;
        Func<AuthenticationMethod> auth;
        if (context.Value("auth") == "key")
        {
            var key = context.RequiredSecret("privateKey", "Private key");
            var passphrase = context.Secret("passphrase");
            auth = () =>
            {
                try
                {
                    var keyFile = new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(key.Replace("\r\n", "\n").Trim() + "\n")), string.IsNullOrEmpty(passphrase) ? null : passphrase);
                    return new PrivateKeyAuthenticationMethod(user, keyFile);
                }
                catch (Exception ex) when (ex is SshException or SshPassPhraseNullOrEmptyException or InvalidOperationException or ArgumentException)
                {
                    throw new DestinationException($"The private key couldn't be read ({ex.Message}). Paste the whole key, and its passphrase if it has one.");
                }
            };
        }
        else
        {
            var password = context.RequiredSecret("password", "Password");
            auth = () => new PasswordAuthenticationMethod(user, password);
        }

        // A folder starting with "/" is from the server's root; otherwise it is inside the home folder.
        return new Target(host, port, user, context.Connection.Folder.Trim(), trusted, auth);
    }

    /// <summary>The path on the server: absolute when the connection's folder starts with "/".</summary>
    internal static string ServerPath(Target target, string remotePath) =>
        target.Folder.StartsWith('/') ? "/" + remotePath.TrimStart('/') : remotePath;

    /// <summary>"SHA256:…", the form ssh-keygen -l and ssh show.</summary>
    internal static string Fingerprint(byte[] hostKey) =>
        "SHA256:" + Convert.ToBase64String(SHA256.HashData(hostKey)).TrimEnd('=');

    /// <summary>Whether <paramref name="actual"/> is the trusted fingerprint, written either as SHA256:base64 or as 64 hex digits.</summary>
    internal static bool Matches(string trusted, byte[] hostKey)
    {
        trusted = trusted.Trim();
        var hash = SHA256.HashData(hostKey);
        if (trusted.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
            return string.Equals(trusted[7..].TrimEnd('='), Convert.ToBase64String(hash).TrimEnd('='), StringComparison.Ordinal);
        var hex = new string(trusted.Where(Uri.IsHexDigit).ToArray());
        return hex.Length == 64 && hex.Equals(Convert.ToHexString(hash), StringComparison.OrdinalIgnoreCase);
    }

    private static SftpClient Connect(Target target, CancellationToken cancellation)
    {
        var info = new ConnectionInfo(target.Host, target.Port, target.User, target.Auth()) { Timeout = TimeSpan.FromSeconds(20) };
        var client = new SftpClient(info);
        string? seen = null;
        var rejected = false;
        client.HostKeyReceived += (_, e) =>
        {
            seen = Fingerprint(e.HostKey);
            e.CanTrust = target.TrustedFingerprint is not null && Matches(target.TrustedFingerprint, e.HostKey);
            rejected = !e.CanTrust;
        };
        try
        {
            cancellation.ThrowIfCancellationRequested();
            client.Connect();
            return client;
        }
        catch (SshConnectionException) when (rejected)
        {
            client.Dispose();
            throw target.TrustedFingerprint is null
                ? new DestinationException($"OddSnap hasn't been told to trust {target.Host} yet. Its fingerprint is {seen}. Check that matches the server, then trust it.") { HostFingerprint = seen }
                : new DestinationException($"{target.Host} answered with a different fingerprint ({seen}) from the one trusted. That can mean the server was replaced, or someone is in the middle. Check with the server's owner before trusting the new one.") { HostFingerprint = seen };
        }
        catch (SshAuthenticationException ex)
        {
            client.Dispose();
            throw new DestinationException($"{target.Host} refused the user name, password or key ({ex.Message}).");
        }
        catch (Exception ex) when (ex is SshException or System.Net.Sockets.SocketException or SshOperationTimeoutException)
        {
            client.Dispose();
            throw new DestinationException($"Couldn't connect to {target.Host}:{target.Port}: {ex.Message}", retryable: true, ex);
        }
    }

    public Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation)
    {
        var target = Resolve(context);
        return Task.Run(() =>
        {
            using var client = Connect(target, cancellation);
            try
            {
                var folder = ServerPath(target, file.FolderPath);
                EnsureFolders(client, folder);
                var path = ServerPath(target, file.RemotePath);
                var remote = file.RemotePath;
                for (var attempt = 2; client.Exists(path) && attempt < 1000; attempt++)
                {
                    remote = DestinationNaming.WithSuffix(file.RemotePath, attempt);
                    path = ServerPath(target, remote);
                }

                cancellation.ThrowIfCancellationRequested();
                using var input = DestinationHttp.OpenRead(file.LocalPath);
                client.UploadFile(input, path, canOverride: false, uploadCallback: sent => progress?.Report(file.Length <= 0 ? 1 : Math.Clamp((double)sent / file.Length, 0, 1)));
                return new DestinationStored(remote, path);
            }
            catch (Exception ex) when (ex is SshException or SftpPathNotFoundException or SftpPermissionDeniedException)
            {
                throw new DestinationException($"{target.Host} refused the upload: {ex.Message}", retryable: ex is SshConnectionException);
            }
            finally
            {
                if (client.IsConnected)
                    client.Disconnect();
            }
        }, cancellation);
    }

    private static void EnsureFolders(SftpClient client, string folder)
    {
        if (folder.Trim('/').Length == 0)
            return;
        var built = folder.StartsWith('/') ? "" : null;
        foreach (var segment in folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            built = built is null ? segment : built + "/" + segment;
            if (!client.Exists(built))
                client.CreateDirectory(built);
        }
    }

    public Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation)
    {
        var target = Resolve(context);
        string? link = mode switch
        {
            DestinationLinkMode.Shareable when context.Value("publicBaseUrl") is { Length: > 0 } publicBase =>
                DestinationHttp.ParseAddress(publicBase, "public address").AbsoluteUri.TrimEnd('/') + "/" + DestinationHttp.EscapePath(WebDavAdapter.RelativeToFolder(context.Connection.Folder, stored.RemotePath)),
            DestinationLinkMode.Private => $"sftp://{Uri.EscapeDataString(target.User)}@{target.Host}{(target.Port == 22 ? "" : ":" + target.Port)}/{DestinationHttp.EscapePath(ServerPath(target, stored.RemotePath).TrimStart('/'))}",
            _ => null,
        };
        return Task.FromResult(link);
    }

    public Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var target = Resolve(context);
        return Task.Run(() =>
        {
            using var client = Connect(target, cancellation);
            client.DeleteFile(stored.Id ?? ServerPath(target, stored.RemotePath));
            client.Disconnect();
        }, cancellation);
    }

    public Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation)
    {
        var target = Resolve(context);
        return Task.FromResult($"{target.User}@{target.Host}{(target.Port == 22 ? "" : ":" + target.Port)}");
    }
}
