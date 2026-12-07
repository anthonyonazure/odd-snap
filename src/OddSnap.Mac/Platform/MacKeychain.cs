using System.Runtime.InteropServices;
using System.Text;

namespace OddSnap.Mac.Platform;

/// <summary>Where upload passwords, tokens and API keys live. Tests use an in-memory store.</summary>
internal interface ISecretStore
{
    string? Get(string name);

    /// <summary>Stores <paramref name="value"/>, or removes the secret when it is null or empty.</summary>
    bool Set(string name, string? value);
}

/// <summary>
/// Keeps secrets in the macOS Keychain (the login keychain, as generic passwords under the
/// service "com.jasperdevs.oddsnap"), the Mac counterpart of the Windows app's DPAPI protection.
/// The settings file never holds them. macOS ties each item to OddSnap's code signature, so a
/// differently signed build is asked before it may read them.
/// </summary>
internal sealed unsafe partial class MacKeychain : ISecretStore
{
    public const string DefaultService = "com.jasperdevs.oddsnap";

    private const string SecurityPath = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundationPath = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ErrSecSuccess = 0;
    private const int ErrSecItemNotFound = -25300;

    private static readonly Lazy<Symbols> Sym = new(Symbols.Load);
    private readonly string _service;

    public MacKeychain(string service = DefaultService) => _service = service;

    public string? Get(string name)
    {
        var s = Sym.Value;
        using var query = new CfDictionaryBuilder()
            .Add(s.SecClass, s.SecClassGenericPassword)
            .AddString(s.SecAttrService, _service)
            .AddString(s.SecAttrAccount, name)
            .Add(s.SecReturnData, s.CfBooleanTrue)
            .Add(s.SecMatchLimit, s.SecMatchLimitOne);
        var status = SecItemCopyMatching(query.Build(), out var result);
        if (status == ErrSecItemNotFound)
            return null;
        if (status != ErrSecSuccess)
        {
            MacLog.Warn("keychain", $"Reading {name} failed (status {status}).");
            return null;
        }

        try
        {
            var length = (int)CFDataGetLength(result);
            var bytes = new ReadOnlySpan<byte>((void*)CFDataGetBytePtr(result), length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CFRelease(result);
        }
    }

    public bool Set(string name, string? value)
    {
        var s = Sym.Value;
        using var match = new CfDictionaryBuilder()
            .Add(s.SecClass, s.SecClassGenericPassword)
            .AddString(s.SecAttrService, _service)
            .AddString(s.SecAttrAccount, name);

        if (string.IsNullOrEmpty(value))
        {
            var deleted = SecItemDelete(match.Build());
            return deleted is ErrSecSuccess or ErrSecItemNotFound;
        }

        var data = Encoding.UTF8.GetBytes(value);
        using var update = new CfDictionaryBuilder().AddData(s.SecValueData, data);
        var status = SecItemUpdate(match.Build(), update.Build());
        if (status == ErrSecItemNotFound)
        {
            using var add = new CfDictionaryBuilder()
                .Add(s.SecClass, s.SecClassGenericPassword)
                .AddString(s.SecAttrService, _service)
                .AddString(s.SecAttrAccount, name)
                .AddString(s.SecAttrLabel, $"OddSnap: {name}")
                .AddData(s.SecValueData, data);
            status = SecItemAdd(add.Build(), IntPtr.Zero);
        }

        if (status != ErrSecSuccess)
            MacLog.Warn("keychain", $"Saving {name} failed (status {status}).");
        return status == ErrSecSuccess;
    }

    // ── Security and CoreFoundation ────────────────────────────────────────────

    [LibraryImport(SecurityPath)]
    private static partial int SecItemCopyMatching(IntPtr query, out IntPtr result);

    [LibraryImport(SecurityPath)]
    private static partial int SecItemAdd(IntPtr attributes, IntPtr result);

    [LibraryImport(SecurityPath)]
    private static partial int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

    [LibraryImport(SecurityPath)]
    private static partial int SecItemDelete(IntPtr query);

    [LibraryImport(CoreFoundationPath)]
    private static partial IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr* keys, IntPtr* values, nint count, IntPtr keyCallbacks, IntPtr valueCallbacks);

    [LibraryImport(CoreFoundationPath)]
    private static partial IntPtr CFStringCreateWithCharacters(IntPtr allocator, char* chars, nint length);

    [LibraryImport(CoreFoundationPath)]
    private static partial IntPtr CFDataCreate(IntPtr allocator, byte* bytes, nint length);

    [LibraryImport(CoreFoundationPath)]
    private static partial IntPtr CFDataGetBytePtr(IntPtr data);

    [LibraryImport(CoreFoundationPath)]
    private static partial nint CFDataGetLength(IntPtr data);

    [LibraryImport(CoreFoundationPath)]
    private static partial void CFRelease(IntPtr cf);

    /// <summary>The framework constants, read once. Each export is the address of a CFStringRef variable.</summary>
    private sealed record Symbols(
        IntPtr SecClass,
        IntPtr SecClassGenericPassword,
        IntPtr SecAttrService,
        IntPtr SecAttrAccount,
        IntPtr SecAttrLabel,
        IntPtr SecValueData,
        IntPtr SecReturnData,
        IntPtr SecMatchLimit,
        IntPtr SecMatchLimitOne,
        IntPtr CfBooleanTrue,
        IntPtr KeyCallbacks,
        IntPtr ValueCallbacks)
    {
        public static Symbols Load()
        {
            var security = NativeLibrary.Load(SecurityPath);
            var cf = NativeLibrary.Load(CoreFoundationPath);
            IntPtr Value(IntPtr lib, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(lib, name));
            return new Symbols(
                Value(security, "kSecClass"),
                Value(security, "kSecClassGenericPassword"),
                Value(security, "kSecAttrService"),
                Value(security, "kSecAttrAccount"),
                Value(security, "kSecAttrLabel"),
                Value(security, "kSecValueData"),
                Value(security, "kSecReturnData"),
                Value(security, "kSecMatchLimit"),
                Value(security, "kSecMatchLimitOne"),
                Value(cf, "kCFBooleanTrue"),
                NativeLibrary.GetExport(cf, "kCFTypeDictionaryKeyCallBacks"),
                NativeLibrary.GetExport(cf, "kCFTypeDictionaryValueCallBacks"));
        }
    }

    /// <summary>Builds a CFDictionary and releases everything it created when disposed.</summary>
    private sealed class CfDictionaryBuilder : IDisposable
    {
        private readonly List<IntPtr> _keys = [];
        private readonly List<IntPtr> _values = [];
        private readonly List<IntPtr> _owned = [];
        private IntPtr _dictionary;

        public CfDictionaryBuilder Add(IntPtr key, IntPtr value)
        {
            _keys.Add(key);
            _values.Add(value);
            return this;
        }

        public CfDictionaryBuilder AddString(IntPtr key, string value)
        {
            IntPtr cfString;
            fixed (char* chars = value)
                cfString = CFStringCreateWithCharacters(IntPtr.Zero, chars, value.Length);
            _owned.Add(cfString);
            return Add(key, cfString);
        }

        public CfDictionaryBuilder AddData(IntPtr key, byte[] value)
        {
            IntPtr cfData;
            fixed (byte* bytes = value)
                cfData = CFDataCreate(IntPtr.Zero, bytes, value.Length);
            _owned.Add(cfData);
            return Add(key, cfData);
        }

        public IntPtr Build()
        {
            if (_dictionary != IntPtr.Zero)
                return _dictionary;
            var keys = _keys.ToArray();
            var values = _values.ToArray();
            fixed (IntPtr* k = keys)
            fixed (IntPtr* v = values)
                _dictionary = CFDictionaryCreate(IntPtr.Zero, k, v, keys.Length, Sym.Value.KeyCallbacks, Sym.Value.ValueCallbacks);
            return _dictionary;
        }

        public void Dispose()
        {
            if (_dictionary != IntPtr.Zero)
                CFRelease(_dictionary);
            foreach (var owned in _owned)
            {
                if (owned != IntPtr.Zero)
                    CFRelease(owned);
            }
        }
    }
}

/// <summary>Secrets kept in memory only, for tests and for runs that must not touch the Keychain.</summary>
internal sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _values = [];

    public string? Get(string name) => _values.TryGetValue(name, out var value) ? value : null;

    public bool Set(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
            _values.Remove(name);
        else
            _values[name] = value;
        return true;
    }

    public IReadOnlyDictionary<string, string> Values => _values;
}
