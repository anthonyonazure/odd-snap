using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OddSnap.Services.Destinations;
using Xunit;

namespace OddSnap.Mac.Tests;

/// <summary>
/// Real uploads, run only when ODDSNAP_IT_DESTINATIONS names a JSON file of connections (with
/// their secrets) to try: local stand-ins such as MinIO, Azurite, rclone's WebDAV and SFTP
/// servers and fake-gcs-server, or real accounts. Skipped in CI and in normal runs, so the
/// suite still never touches the network by default. Each connection gets a Test, a small
/// upload and a large one (big enough for the chunked path); a shareable link is opened without
/// any sign-in and its bytes compared with the file. Results go to ODDSNAP_IT_REPORT.
/// </summary>
public sealed class DestinationIntegrationTests
{
    [Fact]
    public async Task RealUploadsToEveryConfiguredConnection()
    {
        // The list comes from a file, or straight from ODDSNAP_IT_DESTINATIONS_JSON so a key never has to touch the disk.
        var file = Environment.GetEnvironmentVariable("ODDSNAP_IT_DESTINATIONS");
        var inline = Environment.GetEnvironmentVariable("ODDSNAP_IT_DESTINATIONS_JSON");
        Assert.SkipWhen(string.IsNullOrEmpty(inline) && (string.IsNullOrEmpty(file) || !File.Exists(file)), "ODDSNAP_IT_DESTINATIONS is not set, so no real uploads are tried.");

        var entries = JsonNode.Parse(inline is { Length: > 0 } ? inline : await File.ReadAllTextAsync(file!, TestContext.Current.CancellationToken))!.AsArray();
        var report = new JsonArray();
        var failures = new List<string>();
        var folder = Path.Combine(Path.GetTempPath(), "oddsnap-it-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var entry in entries)
            {
                var connection = entry!["connection"].Deserialize<DestinationConnection>(DestinationStore.JsonOptions)!;
                var secrets = new InMemoryDestinationSecretStore();
                foreach (var (key, value) in entry["secrets"]?.AsObject() ?? [])
                    secrets.Set(DestinationSecretKeys.For(connection.Id, key), value!.GetValue<string>());
                var uploader = new DestinationUploader(secrets);
                var largeMb = entry["largeMb"]?.GetValue<int>() ?? 40;
                var row = new JsonObject { ["name"] = connection.DisplayName, ["kind"] = connection.Kind.ToString(), ["link"] = connection.LinkMode.ToString() };
                report.Add(row);

                // A browser sign-in with no renewable sign-in given: sign in now. With
                // ODDSNAP_SIGNIN_URL_FILE set, the sign-in page's address goes to that file, to be
                // finished in a browser that is already signed in to the service.
                if (DestinationCatalog.Info(connection.Kind).SignsInWithBrowser && !uploader.Tokens.IsSignedIn(connection))
                {
                    await uploader.Tokens.SignInAsync(connection,
                        _ => throw new InvalidOperationException($"Set {OddSnap.Services.Destinations.OAuth.OAuthSignIn.SignInPageFileVariable} to finish this sign-in in a browser."),
                        TestContext.Current.CancellationToken);
                    row["signIn"] = "signed in through the browser";
                }

                // Leftovers from earlier checks to remove first (paths in the destination), when asked.
                foreach (var leftover in entry["deletePaths"]?.AsArray() ?? [])
                {
                    var removed = await uploader.DeleteAsync(connection, new DestinationStored(leftover!.GetValue<string>()), TestContext.Current.CancellationToken);
                    row["deleted " + leftover.GetValue<string>()] = removed.Success ? "removed" : removed.Error;
                }

                var test = await uploader.TestAsync(connection, TestContext.Current.CancellationToken);
                if (entry["trustOnFirstUse"]?.GetValue<bool>() == true)
                {
                    // The first Test must refuse the unknown server and report its fingerprint; trusting it must then pass.
                    row["firstContact"] = test.Success ? "BAD: connected without a trusted fingerprint" : $"refused as expected, fingerprint {test.HostFingerprint}";
                    if (test.Success || test.HostFingerprint is null)
                    {
                        failures.Add($"{connection.DisplayName}: an untrusted server was not refused with a fingerprint ({test.Error})");
                        continue;
                    }

                    connection.Set("hostKey", test.HostFingerprint);
                    test = await uploader.TestAsync(connection, TestContext.Current.CancellationToken);
                }

                row["test"] = test.Success ? "passed: " + test.Note : "failed: " + test.Error;
                if (!test.Success)
                {
                    failures.Add($"{connection.DisplayName} test: {test.Error}");
                    continue;
                }

                foreach (var (label, size) in new[] { ("small", 300_000L), ("large", largeMb * 1024L * 1024) })
                {
                    if (size <= 0)
                        continue;
                    var path = Path.Combine(folder, $"oddsnap-it-{label}-{Guid.NewGuid():N}.png");
                    await using (var stream = File.Create(path))
                    {
                        var buffer = new byte[1024 * 1024];
                        for (long written = 0; written < size; written += buffer.Length)
                        {
                            RandomNumberGenerator.Fill(buffer);
                            await stream.WriteAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size - written)), TestContext.Current.CancellationToken);
                        }
                    }

                    var reports = new List<double>();
                    var started = DateTimeOffset.UtcNow;
                    var result = await uploader.UploadAsync(connection, path, new DestinationCaptureInfo(800, 600, "it"), new Progress<double>(reports.Add), TestContext.Current.CancellationToken);
                    var seconds = (DateTimeOffset.UtcNow - started).TotalSeconds;
                    var check = result.Success ? await LinkServesFileAsync(connection, result.Link, path) : null;
                    row[label] = result.Success
                        ? $"uploaded {size / 1024} KB in {seconds:0.0}s as {result.RemotePath}; progress reports {reports.Count}; link {(result.Link is null ? "none" : check ?? "made")}"
                        : "failed: " + result.Error;
                    if (!result.Success)
                        failures.Add($"{connection.DisplayName} {label}: {result.Error}");
                    else if (entry["cleanup"]?.GetValue<bool>() == true && result.Stored is not null)
                        row[label + "Cleanup"] = (await uploader.DeleteAsync(connection, result.Stored, TestContext.Current.CancellationToken)) is { Success: true } ? "removed" : "NOT removed";
                    else if (check is not null && check.StartsWith("BAD", StringComparison.Ordinal))
                        failures.Add($"{connection.DisplayName} {label} link: {check}");
                    Assert.True(File.Exists(path), "The local file must never be touched by an upload.");
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
            if (Environment.GetEnvironmentVariable("ODDSNAP_IT_REPORT") is { Length: > 0 } reportPath)
                await File.WriteAllTextAsync(reportPath, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), TestContext.Current.CancellationToken);
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>For a shareable link that points straight at the file, downloads it with no sign-in and compares the bytes.</summary>
    private static async Task<string?> LinkServesFileAsync(DestinationConnection connection, string? link, string path)
    {
        if (link is null || connection.LinkMode != DestinationLinkMode.Shareable || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || !uri.Scheme.StartsWith("http", StringComparison.Ordinal))
            return null;
        // Drive-style links open a page, not the file; only blob stores and public addresses serve the bytes directly.
        if (connection.Kind is not (DestinationKind.S3 or DestinationKind.AzureBlob or DestinationKind.GoogleCloudStorage) && connection.Get("publicBaseUrl").Length == 0)
            return "made (a web page link)";
        using var http = new HttpClient();
        try
        {
            var bytes = await http.GetByteArrayAsync(uri, TestContext.Current.CancellationToken);
            var expected = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            return bytes.AsSpan().SequenceEqual(expected) ? "opened without sign-in, bytes match" : $"BAD: link served {bytes.Length} bytes that differ from the file";
        }
        catch (HttpRequestException ex)
        {
            return "BAD: link did not open: " + ex.Message;
        }
    }
}
