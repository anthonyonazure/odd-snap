using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using OddSnap.Services.Destinations.OAuth;

namespace OddSnap.Services.Destinations;

/// <summary>
/// Sends files to connections: names them by the pattern, reports progress, retries a dropped
/// connection or a busy service, renews an expired sign-in once, and makes the link the
/// connection asks for. It only ever reads the local file, so a failed upload can never harm the
/// capture. Both apps use this one class; only the secret store differs.
/// </summary>
public sealed class DestinationUploader
{
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(6)];
    private readonly IDestinationSecretStore _secrets;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<DestinationKind, IDestinationAdapter> _adapters;

    public DestinationUploader(IDestinationSecretStore secrets, HttpClient? http = null, Func<DateTimeOffset>? now = null, Func<DestinationKind, IDestinationAdapter>? adapters = null)
    {
        _secrets = secrets;
        _http = http ?? DestinationHttp.Client;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _adapters = adapters ?? DestinationCatalog.Adapter;
        Tokens = new OAuthTokenService(secrets, http, now);
    }

    public OAuthTokenService Tokens { get; }

    public IDestinationSecretStore Secrets => _secrets;

    public bool HasSecret(DestinationConnection connection, string key) =>
        !string.IsNullOrEmpty(_secrets.Get(DestinationSecretKeys.For(connection.Id, key)));

    /// <summary>What still has to be filled in or done before <paramref name="connection"/> works, or null.</summary>
    public string? Missing(DestinationConnection connection) =>
        DestinationCatalog.Missing(connection, key => HasSecret(connection, key), Tokens.IsSignedIn(connection));

    public DestinationContext ContextFor(DestinationConnection connection) => new()
    {
        Connection = connection,
        Secret = key => _secrets.Get(DestinationSecretKeys.For(connection.Id, key)) ?? "",
        AccessToken = DestinationCatalog.Info(connection.Kind).SignsInWithBrowser ? ct => Tokens.AccessTokenAsync(connection, ct) : null,
        Http = _http,
        Now = _now,
    };

    /// <summary>Uploads <paramref name="localPath"/> to <paramref name="connection"/>. Never throws for a service's failure: the result says what happened.</summary>
    public async Task<DestinationResult> UploadAsync(DestinationConnection connection, string localPath, DestinationCaptureInfo? info, IProgress<double>? progress, CancellationToken cancellation)
    {
        var name = connection.DisplayName;
        if (!File.Exists(localPath))
            return DestinationResult.Failed("The capture's file is no longer on disk, so there is nothing to upload.", canRetry: false);
        if (Missing(connection) is { } missing)
            return DestinationResult.Failed($"{name} isn't ready: {missing} in Settings, Uploads, Cloud destinations.", canRetry: false);

        var length = new FileInfo(localPath).Length;
        if (length <= 0)
            return DestinationResult.Failed("The capture's file is empty.", canRetry: false);

        var file = new DestinationFile(localPath, DestinationNaming.RemotePath(connection, localPath, info), DestinationNaming.ContentType(localPath), length);
        var started = PerformanceTrace.Timestamp();
        var result = await RunAsync(connection, async (adapter, context) =>
        {
            var stored = await adapter.UploadAsync(context, file, progress, cancellation).ConfigureAwait(false);
            var (link, note) = await LinkAsync(adapter, context, stored, cancellation).ConfigureAwait(false);
            return new DestinationResult { Success = true, Link = link, RemotePath = stored.RemotePath, Stored = stored, Note = note };
        }, cancellation).ConfigureAwait(false);
        PerformanceTrace.LogElapsed("perf.destination-upload", started, $"{connection.Kind} success={result.Success} size={length}");
        if (result.Success)
            AppDiagnostics.LogInfo("destinations.upload", $"Uploaded {Path.GetFileName(localPath)} to {connection.Kind} connection {connection.Id} as {result.RemotePath}.");
        else
            AppDiagnostics.LogWarning("destinations.upload", $"Upload of {Path.GetFileName(localPath)} to {connection.Kind} connection {connection.Id} failed: {result.Error}");
        return result;
    }

    /// <summary>
    /// Checks a connection for real: writes a small file, makes its link the way uploads will
    /// (and opens a shareable one to be sure it works), then removes the file again.
    /// </summary>
    public async Task<DestinationResult> TestAsync(DestinationConnection connection, CancellationToken cancellation)
    {
        if (Missing(connection) is { } missing)
            return DestinationResult.Failed($"Not ready yet: {missing}.", canRetry: false);

        var probe = Path.Combine(Path.GetTempPath(), $"oddsnap-test-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(probe, $"OddSnap checked this destination at {_now():u}. This file is removed straight away.\n", cancellation).ConfigureAwait(false);
        try
        {
            var length = new FileInfo(probe).Length;
            var file = new DestinationFile(probe, DestinationNaming.Join(connection.Folder, Path.GetFileName(probe)), "text/plain", length);
            return await RunAsync(connection, async (adapter, context) =>
            {
                var where = await adapter.DescribeAsync(context, cancellation).ConfigureAwait(false);
                var stored = await adapter.UploadAsync(context, file, null, cancellation).ConfigureAwait(false);
                var notes = new List<string> { $"Connected to {where}.", "Wrote a test file" + (string.IsNullOrEmpty(connection.Folder) ? "." : $" in {connection.Folder}.") };
                try
                {
                    var (link, note) = await LinkAsync(adapter, context, stored, cancellation).ConfigureAwait(false);
                    if (note is not null)
                        notes.Add(note);
                    if (link is not null && connection.LinkMode == DestinationLinkMode.Shareable && await OpensAsync(link, cancellation).ConfigureAwait(false) is { } refused)
                        notes.Add($"The shareable link didn't open for someone without the sign-in: {refused}.");
                    else if (link is not null)
                        notes.Add(connection.LinkMode != DestinationLinkMode.Shareable ? "Made a private link."
                            : LinkIsTheFile(connection) ? "Made a shareable link and opened it without signing in."
                            : "Made a shareable link; its page opened without asking to sign in.");
                }
                finally
                {
                    try
                    {
                        await adapter.DeleteAsync(context, stored, cancellation).ConfigureAwait(false);
                        notes.Add("Removed the test file.");
                    }
                    catch (Exception ex) when (ex is DestinationException or IOException or HttpRequestException)
                    {
                        notes.Add($"Couldn't remove the test file {stored.RemotePath}: {ex.Message}");
                    }
                }

                return new DestinationResult { Success = true, RemotePath = stored.RemotePath, Note = string.Join(" ", notes) };
            }, cancellation).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                File.Delete(probe);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Removes a file an upload made (for checks that clean up after themselves).</summary>
    public async Task<DestinationResult> DeleteAsync(DestinationConnection connection, DestinationStored stored, CancellationToken cancellation) =>
        await RunAsync(connection, async (adapter, context) =>
        {
            await adapter.DeleteAsync(context, stored, cancellation).ConfigureAwait(false);
            return new DestinationResult { Success = true, RemotePath = stored.RemotePath };
        }, cancellation).ConfigureAwait(false);

    /// <summary>Describes the connection (who it's signed in as, or which bucket), for Settings.</summary>
    public async Task<string?> DescribeAsync(DestinationConnection connection, CancellationToken cancellation)
    {
        var result = await RunAsync(connection, async (adapter, context) =>
            new DestinationResult { Success = true, Note = await adapter.DescribeAsync(context, cancellation).ConfigureAwait(false) }, cancellation).ConfigureAwait(false);
        return result.Success ? result.Note : null;
    }

    private async Task<(string? Link, string? Note)> LinkAsync(IDestinationAdapter adapter, DestinationContext context, DestinationStored stored, CancellationToken cancellation)
    {
        var mode = context.Connection.LinkMode;
        if (mode == DestinationLinkMode.None)
            return (null, null);
        var link = await adapter.LinkAsync(context, stored, mode, cancellation).ConfigureAwait(false);
        if (link is null)
        {
            return (null, mode == DestinationLinkMode.Shareable
                ? $"Uploaded, but {DestinationCatalog.Info(context.Connection.Kind).Name} can't make a shareable link with these settings. {DestinationCatalog.Info(context.Connection.Kind).ShareableNote}"
                : "Uploaded, with no link to copy.");
        }

        var signed = mode == DestinationLinkMode.Shareable && context.Value("publicBaseUrl").Length == 0 &&
                     context.Connection.Kind is DestinationKind.S3 or DestinationKind.GoogleCloudStorage or DestinationKind.AzureBlob;
        var notes = new List<string>(context.Notes);
        if (signed)
            notes.Add(SignedLinkDays(context.Connection) == 1 ? "The link works for 1 day." : $"The link works for {SignedLinkDays(context.Connection)} days.");
        return (link, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    /// <summary>How long a signed shareable link lasts: the connection's choice, capped at the 7 days S3 and Google allow.</summary>
    public static int SignedLinkDays(DestinationConnection connection) =>
        Math.Clamp(connection.LinkDays, 1, connection.Kind is DestinationKind.S3 or DestinationKind.GoogleCloudStorage ? 7 : 365);

    private static readonly HttpClient LinkChecker = new(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 8, ConnectTimeout = TimeSpan.FromSeconds(15) })
    {
        Timeout = TimeSpan.FromSeconds(25),
        // Shareable links are made for browsers, and OneDrive refuses its links (403) to anything
        // that doesn't introduce itself as one, so the check does what a browser would.
        DefaultRequestHeaders = { { "User-Agent", "Mozilla/5.0 (compatible; OddSnap link check)" } },
    };

    private static readonly string[] SignInHosts =
    [
        "login.live.com", "login.microsoftonline.com", "accounts.google.com", "account.box.com", "app.box.com/login", "www.dropbox.com/login",
    ];

    /// <summary>
    /// Opens a shareable link as a stranger would (no sign-in, following redirects) and returns why it
    /// didn't work, or null. Landing on a sign-in page counts as not working.
    /// </summary>
    private async Task<string?> OpensAsync(string link, CancellationToken cancellation)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || !(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
            var client = ReferenceEquals(_http, DestinationHttp.Client) ? LinkChecker : _http;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            var landed = response.RequestMessage?.RequestUri ?? uri;
            var where = landed.Host + landed.AbsolutePath;
            if (SignInHosts.Any(h => where.StartsWith(h, StringComparison.OrdinalIgnoreCase)))
                return "it asked to sign in";
            var code = (int)response.StatusCode;
            return code is >= 200 and < 300 ? null : $"error {code}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ex.Message;
        }
    }

    /// <summary>Whether a shareable link of this kind is the file itself (blob stores, public addresses) rather than the service's page for it.</summary>
    private static bool LinkIsTheFile(DestinationConnection connection) =>
        connection.Kind is DestinationKind.S3 or DestinationKind.AzureBlob or DestinationKind.GoogleCloudStorage || connection.Get("publicBaseUrl").Length > 0;

    /// <summary>Runs one operation with the retry rules: a retryable failure twice more, an expired sign-in once more after renewing it.</summary>
    private async Task<DestinationResult> RunAsync(DestinationConnection connection, Func<IDestinationAdapter, DestinationContext, Task<DestinationResult>> operation, CancellationToken cancellation)
    {
        IDestinationAdapter adapter;
        try
        {
            adapter = _adapters(connection.Kind);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DestinationResult.Failed("This kind of destination isn't supported in this version of OddSnap.", canRetry: false);
        }

        var renewed = false;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await operation(adapter, ContextFor(connection)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return DestinationResult.Failed("Upload cancelled.", canRetry: true);
            }
            catch (DestinationException ex) when (ex.Unauthorized && !renewed && DestinationCatalog.Info(connection.Kind).SignsInWithBrowser)
            {
                renewed = true;
                Tokens.Invalidate(connection);
            }
            catch (DestinationException ex) when (ex.Retryable && attempt < RetryDelays.Length)
            {
                AppDiagnostics.LogInfo("destinations.retry", $"{connection.Kind} connection {connection.Id}: {ex.Message} Trying again.");
                await Task.Delay(RetryDelays[attempt], cancellation).ConfigureAwait(false);
            }
            catch (DestinationException ex)
            {
                return DestinationResult.Failed(ex.Message, ex.Retryable) with { HostFingerprint = ex.HostFingerprint };
            }
            catch (IOException ex)
            {
                return DestinationResult.Failed($"OddSnap couldn't read the file: {ex.Message}", canRetry: true);
            }
            catch (UnauthorizedAccessException ex)
            {
                return DestinationResult.Failed($"OddSnap isn't allowed to read the file: {ex.Message}", canRetry: false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (attempt < RetryDelays.Length)
                {
                    await Task.Delay(RetryDelays[attempt], cancellation).ConfigureAwait(false);
                    continue;
                }

                return DestinationResult.Failed($"The connection to {connection.DisplayName} dropped: {ex.Message}", canRetry: true);
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogError("destinations.unexpected", ex, $"{connection.Kind} connection {connection.Id} failed unexpectedly.");
                return DestinationResult.Failed($"{connection.DisplayName}: {ex.Message}", canRetry: true);
            }
        }
    }

    /// <summary>A line for the log that never contains a secret: the connection's kind, ID and non-secret settings.</summary>
    public static string Describe(DestinationConnection connection)
    {
        var builder = new StringBuilder($"{connection.Kind} {connection.Id} \"{connection.DisplayName}\" folder={connection.Folder} link={connection.LinkMode} auto={connection.Automatic}");
        foreach (var (key, value) in connection.Values)
            builder.Append(' ').Append(key).Append('=').Append(value);
        return builder.ToString();
    }

    internal static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;
}
