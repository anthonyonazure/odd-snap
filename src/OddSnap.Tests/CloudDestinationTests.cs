using System.IO;
using OddSnap.Services;
using OddSnap.Services.Destinations;
using Xunit;

namespace OddSnap.Tests;

/// <summary>Windows-side pieces of cloud destinations that can be checked without the Credential Manager or the network.</summary>
public class CloudDestinationTests
{
    [Fact]
    public void LongSecretsAreSplitIntoPartsTheCredentialManagerAccepts()
    {
        var bytes = new byte[(WindowsCredentialVault.ChunkBytes * 2) + 17];
        Random.Shared.NextBytes(bytes);
        var parts = WindowsCredentialVault.Split(bytes);
        Assert.Equal(3, parts.Count);
        Assert.All(parts, part => Assert.True(part.Length <= WindowsCredentialVault.MaxBlobBytes));
        Assert.Equal(bytes, parts.SelectMany(p => p).ToArray());
    }

    /// <summary>
    /// Writes, reads back and removes secrets in the real Credential Manager, including one long
    /// enough to be split (with characters that take several bytes). Runs only where
    /// ODDSNAP_IT_CREDENTIAL_MANAGER=1 (the CI runner), since it touches the user's credential store;
    /// the names are test-only and removed afterwards.
    /// </summary>
    [Fact]
    public void CredentialManagerKeepsShortAndLongSecretsAndForgetsThem()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDSNAP_IT_CREDENTIAL_MANAGER") == "1", "Set ODDSNAP_IT_CREDENTIAL_MANAGER=1 to touch the real Credential Manager.");
        var vault = new WindowsCredentialVault();
        var shortKey = $"IT.{Guid.NewGuid():N}.short";
        var longKey = $"IT.{Guid.NewGuid():N}.long";
        var longValue = string.Concat(Enumerable.Repeat("caf\u00e9-placeholder-", 400));
        try
        {
            Assert.True(vault.Set(shortKey, "placeholder-value"));
            Assert.True(vault.Set(longKey, longValue));
            Assert.Equal("placeholder-value", vault.Get(shortKey));
            Assert.Equal(longValue, vault.Get(longKey));
            Assert.True(vault.Set(longKey, "now short"));
            Assert.Equal("now short", vault.Get(longKey));
        }
        finally
        {
            vault.Set(shortKey, null);
            vault.Set(longKey, null);
        }

        Assert.Null(vault.Get(shortKey));
        Assert.Null(vault.Get(longKey));
    }

    [Fact]
    public void SavedConnectionsHoldNoSecretsOnWindowsEither()
    {
        var folder = Path.Combine(Path.GetTempPath(), "oddsnap-dest-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new DestinationStore(Path.Combine(folder, "destinations.json"));
            var connection = DestinationCatalog.NewConnection(DestinationKind.AzureBlob, "Team container");
            connection.Values["connectionString"] = "should-not-be-saved";
            store.Save(new DestinationSettings { Connections = [connection] });
            Assert.DoesNotContain("should-not-be-saved", File.ReadAllText(store.FilePath));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void RemoteNamesUseForwardSlashesEvenFromWindowsPaths()
    {
        var connection = DestinationCatalog.NewConnection(DestinationKind.S3);
        connection.Folder = @"Shots\Team";
        Assert.Equal("Shots/Team/capture 1.png", DestinationNaming.RemotePath(connection, @"C:\Users\me\Pictures\capture 1.png"));
    }
}
