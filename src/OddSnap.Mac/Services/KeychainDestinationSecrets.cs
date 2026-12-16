using OddSnap.Mac.Platform;
using OddSnap.Services.Destinations;

namespace OddSnap.Mac.Services;

/// <summary>Cloud destination secrets in the macOS Keychain, beside the other upload secrets (service "com.jasperdevs.oddsnap").</summary>
internal sealed class KeychainDestinationSecrets(ISecretStore store) : IDestinationSecretStore
{
    public string? Get(string key) => store.Get(key);

    public bool Set(string key, string? value) => store.Set(key, value);
}
