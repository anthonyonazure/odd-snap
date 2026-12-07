using System.Reflection;
using System.Security.Cryptography;

namespace OddSnap.Mac.Services;

/// <summary>
/// Proves a downloaded Mac release came from this fork's release workflow. The workflow signs each
/// zip with a private key held only as a GitHub Actions secret (and in Anthony's Keychain), and the
/// app checks the signature against the public half built into it. A zip anyone else uploads, even
/// to a release in the right repository, fails this check and is never installed.
/// </summary>
internal static class UpdateSignature
{
    /// <summary>A zip's signature is published beside it under the zip's name plus this.</summary>
    public const string Suffix = ".sig";

    /// <summary>Signatures are a few hundred bytes; anything bigger is not one.</summary>
    public const int MaxSignatureBytes = 4096;

    private static readonly Lazy<string> BuiltInKey = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("OddSnap.Mac.UpdateSigningKey")
            ?? throw new InvalidOperationException("The update signing key is missing from the app.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>The public key built into the app (PEM).</summary>
    public static string PublicKeyPem => BuiltInKey.Value;

    /// <summary>
    /// True only when <paramref name="signature"/> is an RSA SHA-256 signature of the file's bytes
    /// made by the key matching <paramref name="publicKeyPem"/> (by default the built-in one).
    /// </summary>
    public static bool Verify(string filePath, byte[] signature, string? publicKeyPem = null)
    {
        if (signature.Length == 0 || signature.Length > MaxSignatureBytes)
            return false;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem ?? PublicKeyPem);
            using var stream = File.OpenRead(filePath);
            return rsa.VerifyData(stream, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or IOException)
        {
            return false;
        }
    }
}
