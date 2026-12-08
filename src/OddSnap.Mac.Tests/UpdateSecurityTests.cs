using System.Diagnostics;
using System.Security.Cryptography;
using OddSnap.Mac.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

/// <summary>
/// The updater installs only zips signed by the fork's release key. Every key here is made fresh
/// for the test run, so no private key lives in the repository.
/// </summary>
public sealed class UpdateSecurityTests
{
    private const string SignedReleases = """
    [
      {"tag_name":"mac-v0.9.6","draft":false,"prerelease":false,"body":"No signature",
       "assets":[{"name":"OddSnap-0.9.6-macos-arm64.zip","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.6/OddSnap-0.9.6-macos-arm64.zip"}]},
      {"tag_name":"mac-v0.9.5","draft":false,"prerelease":false,"body":"Signature hosted elsewhere",
       "assets":[{"name":"OddSnap-0.9.5-macos-arm64.zip","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.5/OddSnap-0.9.5-macos-arm64.zip"},
                 {"name":"OddSnap-0.9.5-macos-arm64.zip.sig","browser_download_url":"https://evil.example.com/OddSnap-0.9.5-macos-arm64.zip.sig"}]},
      {"tag_name":"mac-v0.9.4","draft":false,"prerelease":false,"body":"Signed",
       "assets":[{"name":"OddSnap-0.9.4-macos-arm64.zip","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.4/OddSnap-0.9.4-macos-arm64.zip"},
                 {"name":"OddSnap-0.9.4-macos-arm64.zip.sig","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.4/OddSnap-0.9.4-macos-arm64.zip.sig"}]}
    ]
    """;

    [Fact]
    public void ReleasesWithoutATrustedSignatureAreNeverOffered()
    {
        var release = UpdateChecker.PickUpdate(SignedReleases, new Version(0, 9, 1), "arm64");
        Assert.NotNull(release);
        Assert.Equal(new Version(0, 9, 4), release!.Version);
        Assert.EndsWith("/mac-v0.9.4/OddSnap-0.9.4-macos-arm64.zip.sig", release.SignatureUrl);
        Assert.Null(UpdateChecker.PickUpdate(SignedReleases, new Version(0, 9, 1), "x64"));
    }

    [Fact]
    public void OnlyTheMatchingKeyAndUntouchedBytesVerify()
    {
        using var dir = new TempHome();
        var zip = Path.Combine(dir.Root, "OddSnap-1.0.0-macos-arm64.zip");
        File.WriteAllBytes(zip, RandomNumberGenerator.GetBytes(200_000));
        using var key = RSA.Create(3072);
        using var other = RSA.Create(3072);
        var signature = key.SignData(File.ReadAllBytes(zip), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        Assert.True(UpdateSignature.Verify(zip, signature, key.ExportSubjectPublicKeyInfoPem()));
        Assert.False(UpdateSignature.Verify(zip, signature, other.ExportSubjectPublicKeyInfoPem()));
        Assert.False(UpdateSignature.Verify(zip, [], key.ExportSubjectPublicKeyInfoPem()));
        Assert.False(UpdateSignature.Verify(zip, new byte[UpdateSignature.MaxSignatureBytes + 1], key.ExportSubjectPublicKeyInfoPem()));
        Assert.False(UpdateSignature.Verify(zip, signature, "not a key"));

        var bytes = File.ReadAllBytes(zip);
        bytes[1234] ^= 0xFF;
        File.WriteAllBytes(zip, bytes);
        Assert.False(UpdateSignature.Verify(zip, signature, key.ExportSubjectPublicKeyInfoPem()));
    }

    [Fact]
    public void TheBuiltInKeyIsAnRsaPublicKeyAndRejectsStrangers()
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(UpdateSignature.PublicKeyPem);
        Assert.True(rsa.KeySize >= 3072);
        Assert.DoesNotContain("PRIVATE", UpdateSignature.PublicKeyPem);

        using var dir = new TempHome();
        var zip = Path.Combine(dir.Root, "a.zip");
        File.WriteAllBytes(zip, [1, 2, 3]);
        using var stranger = RSA.Create(3072);
        Assert.False(UpdateSignature.Verify(zip, stranger.SignData([1, 2, 3], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
    }

    /// <summary>The release workflow signs with openssl; the app must accept exactly that signature.</summary>
    [Fact]
    public void AnOpensslSignatureVerifies()
    {
        const string openssl = "/usr/bin/openssl";
        if (!File.Exists(openssl))
            return;
        using var dir = new TempHome();
        var key = Path.Combine(dir.Root, "key.pem");
        var pub = Path.Combine(dir.Root, "pub.pem");
        var zip = Path.Combine(dir.Root, "OddSnap-1.0.0-macos-arm64.zip");
        var sig = zip + UpdateSignature.Suffix;
        File.WriteAllBytes(zip, RandomNumberGenerator.GetBytes(50_000));
        Run(openssl, "genrsa", "-out", key, "3072");
        Run(openssl, "rsa", "-in", key, "-pubout", "-out", pub);
        Run(openssl, "dgst", "-sha256", "-sign", key, "-out", sig, zip);

        Assert.True(UpdateSignature.Verify(zip, File.ReadAllBytes(sig), File.ReadAllText(pub)));
        Assert.False(UpdateSignature.Verify(zip, File.ReadAllBytes(sig)));
    }

    [Fact]
    public void TheBundleMustBeTheVersionTheReleaseNames()
    {
        Assert.True(AppController.IsSameVersion("0.9.4\n", new Version(0, 9, 4)));
        Assert.True(AppController.IsSameVersion("1.2", new Version(1, 2, 0)));
        Assert.False(AppController.IsSameVersion("0.9.3", new Version(0, 9, 4)));
        Assert.False(AppController.IsSameVersion("", new Version(0, 9, 4)));
        Assert.True(AppController.IsSameVersion("1.2.3-beta", new Version(1, 2, 3)));
        Assert.True(AppController.IsTranslocated("/private/var/folders/x/T/AppTranslocation/ABC/d/OddSnap.app"));
        Assert.False(AppController.IsTranslocated("/Users/me/Applications/OddSnap.app"));
    }

    [Fact]
    public void TheSwapReplacesTheAppAndKeepsTheOldOneInTheTrash()
    {
        using var home = new TempHome();
        var target = MakeApp(home.Root, "Applications/OddSnap.app", "old");
        var update = MakeApp(home.Root, "cache/unzipped/OddSnap.app", "new");

        Assert.Equal(0, Swap(home.Root, target, update));
        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "Contents", "marker")));
        var trashed = Directory.GetDirectories(Path.Combine(home.Root, ".Trash"), "OddSnap-*.app");
        Assert.Single(trashed);
        Assert.Equal("old", File.ReadAllText(Path.Combine(trashed[0], "Contents", "marker")));
        Assert.False(Directory.Exists(target[..^4] + ".updating.app"));
    }

    [Fact]
    public void AFailedCopyLeavesTheOldAppInPlace()
    {
        using var home = new TempHome();
        var target = MakeApp(home.Root, "Applications/OddSnap.app", "old");

        Assert.NotEqual(0, Swap(home.Root, target, Path.Combine(home.Root, "missing", "OddSnap.app")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "Contents", "marker")));
    }

    private static string MakeApp(string root, string relative, string marker)
    {
        var app = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.Combine(app, "Contents"));
        File.WriteAllText(Path.Combine(app, "Contents", "marker"), marker);
        return app;
    }

    private static int Swap(string home, string target, string update)
    {
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardError = true };
        // A process id that has already exited, so the wait loop ends at once.
        using var finished = Process.Start(new ProcessStartInfo("/usr/bin/true") { UseShellExecute = false })!;
        finished.WaitForExit();
        foreach (var argument in new[] { "-c", AppController.SwapScript, "test", finished.Id.ToString(), target, update, "/usr/bin/true" })
            start.ArgumentList.Add(argument);
        start.Environment["HOME"] = home;
        using var process = Process.Start(start)!;
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static void Run(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
