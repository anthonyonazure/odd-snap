using System.Runtime.InteropServices;
using System.Text;
using OddSnap.Services.Destinations;

namespace OddSnap.Services;

/// <summary>
/// Cloud destination secrets in the Windows Credential Manager (generic credentials named
/// "OddSnap:Destination.ID.FIELD", stored per user and protected by Windows). Settings files never
/// hold them. A credential holds at most 2,560 bytes, so a longer value (a Google service account
/// key, a long sign-in) is split across numbered parts and joined again when read.
/// </summary>
public sealed partial class WindowsCredentialVault : IDestinationSecretStore
{
    internal const int MaxBlobBytes = 5 * 512;
    internal const int ChunkBytes = 2048;
    private const string Prefix = "OddSnap:";
    private const string ChunkMarker = "oddsnap-chunks:";
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public string? Get(string key)
    {
        var first = Read(Prefix + key);
        if (first is null)
            return null;
        var text = Encoding.UTF8.GetString(first);
        if (!text.StartsWith(ChunkMarker, StringComparison.Ordinal) || !int.TryParse(text[ChunkMarker.Length..], out var count))
            return text;
        var all = new List<byte>();
        for (var i = 0; i < count; i++)
        {
            var part = Read($"{Prefix}{key}#{i}");
            if (part is null)
                return null;
            all.AddRange(part);
        }

        return Encoding.UTF8.GetString(all.ToArray());
    }

    public bool Set(string key, string? value)
    {
        DeleteParts(key);
        if (string.IsNullOrEmpty(value))
            return Delete(Prefix + key);

        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length <= MaxBlobBytes)
            return Write(Prefix + key, bytes);

        var parts = Split(bytes);
        for (var i = 0; i < parts.Count; i++)
        {
            if (!Write($"{Prefix}{key}#{i}", parts[i]))
                return false;
        }

        return Write(Prefix + key, Encoding.UTF8.GetBytes(ChunkMarker + parts.Count));
    }

    internal static List<byte[]> Split(byte[] bytes)
    {
        var parts = new List<byte[]>();
        for (var offset = 0; offset < bytes.Length; offset += ChunkBytes)
            parts.Add(bytes.AsSpan(offset, Math.Min(ChunkBytes, bytes.Length - offset)).ToArray());
        return parts;
    }

    private void DeleteParts(string key)
    {
        var first = Read(Prefix + key);
        if (first is null)
            return;
        var text = Encoding.UTF8.GetString(first);
        if (text.StartsWith(ChunkMarker, StringComparison.Ordinal) && int.TryParse(text[ChunkMarker.Length..], out var count))
        {
            for (var i = 0; i < count; i++)
                Delete($"{Prefix}{key}#{i}");
        }
    }

    private static byte[]? Read(string target)
    {
        if (!CredRead(target, CredTypeGeneric, 0, out var handle))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
                AppDiagnostics.LogWarning("credentials.read", $"Credential Manager refused to read an OddSnap secret (error {error}).");
            return null;
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(handle);
            if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == IntPtr.Zero)
                return [];
            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            CredFree(handle);
        }
    }

    private static bool Write(string target, byte[] bytes)
    {
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = "OddSnap",
            };
            if (CredWrite(ref credential, 0))
                return true;
            AppDiagnostics.LogWarning("credentials.write", $"Credential Manager refused to save an OddSnap secret (error {Marshal.GetLastWin32Error()}).");
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    private static bool Delete(string target) =>
        CredDelete(target, CredTypeGeneric, 0) || Marshal.GetLastWin32Error() == ErrorNotFound;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr buffer);
}
