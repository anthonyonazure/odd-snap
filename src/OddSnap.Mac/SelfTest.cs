using OddSnap.Mac.Platform;

namespace OddSnap.Mac;

/// <summary>
/// Checks that need no screen, run with --self-test NAME and reported on standard output, so a
/// build can be verified on a test Mac over SSH. "keychain" stores, reads and removes a dummy
/// secret under a separate test service name, never touching OddSnap's own items.
/// </summary>
internal static class SelfTest
{
    public static int Run(string name)
    {
        switch (name)
        {
            case "keychain":
                var keychain = new MacKeychain(MacKeychain.DefaultService + ".selftest");
                var value = "selftest-" + Guid.NewGuid().ToString("N")[..8];
                var stored = keychain.Set("probe", value);
                var readBack = keychain.Get("probe");
                var removed = keychain.Set("probe", null);
                var gone = keychain.Get("probe") is null;
                var ok = stored && readBack == value && removed && gone;
                Console.WriteLine($"keychain: store={stored} read={(readBack == value)} remove={removed} gone={gone} => {(ok ? "PASS" : "FAIL")}");
                return ok ? 0 : 1;
            case "probe":
                // What OddSnap (and so its helper) may do: Screen Recording, Accessibility, microphone.
                var result = new NativeHelper().RunAsync(["probe"]).GetAwaiter().GetResult();
                Console.WriteLine("probe: " + result.Root.GetRawText());
                return result.Ok ? 0 : 1;
            default:
                Console.WriteLine($"Unknown self-test '{name}'. Try: keychain, probe");
                return 2;
        }
    }
}
