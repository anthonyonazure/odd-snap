using System.Text.Json;
using Avalonia;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;
using OddSnap.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class UploadTests
{
    [Fact]
    public void Secrets_GoToTheSecretStoreNotTheFile()
    {
        using var home = new TempHome();
        var secrets = new InMemorySecretStore();
        var store = new MacSettingsStore(home.Paths, secrets);
        var settings = store.Load();
        settings.ImageUploadDestination = UploadDestination.ImgBB;
        settings.ImageUploadSettings.ImgBBApiKey = "placeholder";
        settings.ImageUploadSettings.SftpHost = "files.example.com";

        store.Save(settings);

        var json = File.ReadAllText(home.Paths.SettingsPath);
        Assert.DoesNotContain("placeholder", json);
        Assert.Contains("files.example.com", json);
        Assert.Equal("placeholder", secrets.Get("ImageUpload.ImgBBApiKey"));

        var reloaded = new MacSettingsStore(home.Paths, secrets).Load();
        Assert.Equal("placeholder", reloaded.ImageUploadSettings.ImgBBApiKey);
        Assert.Equal(UploadDestination.ImgBB, reloaded.ImageUploadDestination);
    }

    [Fact]
    public void ClearingASecret_RemovesItFromTheStore()
    {
        using var home = new TempHome();
        var secrets = new InMemorySecretStore();
        var store = new MacSettingsStore(home.Paths, secrets);
        var settings = store.Load();
        settings.ImageUploadSettings.GitHubToken = "ghp_example";
        store.Save(settings);
        settings.ImageUploadSettings.GitHubToken = "";
        store.Save(settings);

        Assert.Null(secrets.Get("ImageUpload.GitHubToken"));
    }

    [Fact]
    public void ASecretTypedIntoTheFile_MovesToTheStore()
    {
        using var home = new TempHome();
        Directory.CreateDirectory(home.Paths.DataDirectory);
        File.WriteAllText(home.Paths.SettingsPath, """{ "ImageUploadSettings": { "FtpPassword": "hand-typed" } }""");
        var secrets = new InMemorySecretStore();

        var settings = new MacSettingsStore(home.Paths, secrets).Load();

        Assert.Equal("hand-typed", settings.ImageUploadSettings.FtpPassword);
        Assert.Equal("hand-typed", secrets.Get("ImageUpload.FtpPassword"));
        Assert.DoesNotContain("hand-typed", File.ReadAllText(home.Paths.SettingsPath));
    }

    [Fact]
    public void AMoveTheKeychainRefuses_LeavesTheSecretInTheFile()
    {
        using var home = new TempHome();
        Directory.CreateDirectory(home.Paths.DataDirectory);
        File.WriteAllText(home.Paths.SettingsPath, """{ "ImageUploadSettings": { "FtpPassword": "hand-typed", "CustomUploadUrl": "https://hooks.example.com/t/placeholder" } }""");

        var settings = new MacSettingsStore(home.Paths, new RefusingSecretStore()).Load();

        Assert.Equal("hand-typed", settings.ImageUploadSettings.FtpPassword);
        var json = File.ReadAllText(home.Paths.SettingsPath);
        Assert.Contains("hand-typed", json);
        Assert.Contains("hooks.example.com", json);
    }

    [Fact]
    public void ANewSecretTheKeychainRefuses_IsReportedAndNotWrittenToTheFile()
    {
        using var home = new TempHome();
        var store = new MacSettingsStore(home.Paths, new RefusingSecretStore());
        var settings = store.Load();
        settings.ImageUploadSettings.ImgBBApiKey = "placeholder";

        var failed = store.Save(settings);

        Assert.Equal(["ImgBBApiKey"], failed);
        Assert.DoesNotContain("placeholder", File.ReadAllText(home.Paths.SettingsPath));
    }

    [Fact]
    public void ACustomUploadAddress_IsKeptInTheKeychain()
    {
        using var home = new TempHome();
        var secrets = new InMemorySecretStore();
        var store = new MacSettingsStore(home.Paths, secrets);
        var settings = store.Load();
        settings.ImageUploadSettings.CustomUploadUrl = "https://hooks.example.com/t/placeholder";

        Assert.Empty(store.Save(settings));

        Assert.DoesNotContain("hooks.example.com", File.ReadAllText(home.Paths.SettingsPath));
        Assert.Equal("https://hooks.example.com/t/placeholder", secrets.Get("ImageUpload.CustomUploadUrl"));
        Assert.Equal("https://hooks.example.com/t/placeholder", new MacSettingsStore(home.Paths, secrets).Load().ImageUploadSettings.CustomUploadUrl);
    }

    private sealed class RefusingSecretStore : ISecretStore
    {
        public string? Get(string name) => null;

        public bool Set(string name, string? value) => false;
    }

    [Fact]
    public void EverySecretLookingSetting_IsTreatedAsASecret()
    {
        // Guards against the shared UploadSettings gaining a key the Mac would write to disk.
        string[] markers = ["Token", "Password", "Secret", "ApiKey", "AccessKey", "ClientId", "SasUrl", "Headers"];
        var secretLooking = typeof(UploadSettings).GetProperties()
            .Where(p => p.PropertyType == typeof(string) && markers.Any(m => p.Name.Contains(m, StringComparison.Ordinal)))
            .Select(p => p.Name);
        foreach (var name in secretLooking)
            Assert.True(UploadSecrets.IsSecret(name), $"{name} looks like a secret but is not kept in the Keychain.");
    }

    [Fact]
    public void Fields_FollowTheSharedSettingsNames()
    {
        var sftp = UploadFields.For(UploadDestination.Sftp);
        Assert.Contains(sftp, f => f.Property.Name == nameof(UploadSettings.SftpHost) && f.Label == "Host" && !f.IsSecret);
        Assert.Contains(sftp, f => f.Property.Name == nameof(UploadSettings.SftpPassword) && f.IsSecret);
        Assert.Contains(sftp, f => f.Property.Name == nameof(UploadSettings.SftpPort) && f.IsNumber);
        Assert.DoesNotContain(UploadFields.For(UploadDestination.Ftp), f => f.Property.Name.StartsWith("Sftp", StringComparison.Ordinal));
        Assert.Equal("SAS URL", Assert.Single(UploadFields.For(UploadDestination.AzureBlob)).Label);
        Assert.Empty(UploadFields.For(UploadDestination.Catbox));

        // Every secret belongs to some destination's form, so each one can be entered.
        var editable = UploadFields.Destinations.SelectMany(UploadFields.For).Select(f => f.Property.Name).ToHashSet();
        foreach (var secret in UploadSecrets.Fields)
            Assert.Contains(secret.Name, editable);
    }

    [Fact]
    public void Destinations_LeaveOutWhatTheMacCannotDo()
    {
        Assert.DoesNotContain(UploadDestination.AiChat, UploadFields.Destinations);
        Assert.DoesNotContain(UploadDestination.TransferSh, UploadFields.Destinations);
        Assert.All(UploadFields.Destinations, d => Assert.True(MacSettings.IsSupportedDestination(d)));

        var settings = new MacSettings { ImageUploadDestination = UploadDestination.AiChat };
        settings.Normalize(new MacPaths("/Users/test"));
        Assert.Equal(UploadDestination.None, settings.ImageUploadDestination);
    }

    [Fact]
    public void AutoUpload_FollowsTheWindowsRule()
    {
        var settings = new MacSettings { ImageUploadDestination = UploadDestination.Catbox, AutoUploadScreenshots = true };
        Assert.True(settings.ShouldAutoUpload(hasFile: true));
        Assert.False(settings.ShouldAutoUpload(hasFile: false));
        settings.AutoUploadScreenshots = false;
        Assert.False(settings.ShouldAutoUpload(hasFile: true));
        settings.ImageUploadDestination = UploadDestination.None;
        settings.AutoUploadScreenshots = true;
        Assert.False(settings.ShouldAutoUpload(hasFile: true));
    }

    [Fact]
    public void History_RecordsTheUploadLink()
    {
        using var home = new TempHome();
        var history = new MacHistory(home.Paths);
        history.Load();
        var file = Path.Combine(home.Root, "up.png");
        File.WriteAllBytes(file, TestImages.Png(4, 4));
        history.Add(file, 4, 4, DateTime.Now);

        history.SetUpload(file, "https://files.example.com/up.png", "Catbox", null);

        var reloaded = new MacHistory(home.Paths);
        reloaded.Load();
        var entry = Assert.Single(reloaded.Entries);
        Assert.Equal("https://files.example.com/up.png", entry.UploadUrl);
        Assert.Equal("Catbox", entry.UploadProvider);
    }

    [Fact]
    public void Card_SitsSixteenPointsInFromTheCorner()
    {
        var area = new PixelRect(0, 50, 3840, 2110);
        Assert.Equal(new PixelPoint(3840 - 640 - 32, 2160 - 600 - 32), CaptureCardWindow.CornerPosition(area, 2, 320, 300));
    }

    [Fact]
    public void Humanize_SpellsOutAbbreviations()
    {
        Assert.Equal("Client ID", UploadFields.Humanize("ClientId"));
        Assert.Equal("Response URL Path", UploadFields.Humanize("ResponseUrlPath"));
        Assert.Equal("API Key", UploadFields.Humanize("ApiKey"));
    }
}
