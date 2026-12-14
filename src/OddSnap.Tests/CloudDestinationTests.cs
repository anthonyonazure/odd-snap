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
