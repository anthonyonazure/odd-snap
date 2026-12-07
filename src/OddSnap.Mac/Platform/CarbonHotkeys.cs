using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OddSnap.Mac.Hotkeys;

namespace OddSnap.Mac.Platform;

internal interface IGlobalHotkeys : IDisposable
{
    /// <summary>Raised on the main thread when a registered shortcut is pressed (true) or released (false).</summary>
    event Action<string, bool>? Triggered;

    /// <summary>Registers <paramref name="combo"/> for <paramref name="actionId"/>, replacing any earlier one. Returns false when macOS refuses it.</summary>
    bool Register(string actionId, HotkeyCombo combo);

    void Unregister(string actionId);

    void UnregisterAll();
}

/// <summary>
/// System-wide shortcuts through Carbon's RegisterEventHotKey, the same mechanism the
/// KeyboardShortcuts library behind Snapcraft uses. It needs no Accessibility grant and does not
/// watch other keys. Must be created and called on the main thread.
/// </summary>
internal sealed unsafe partial class CarbonHotkeys : IGlobalHotkeys
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint KEventClassKeyboard = 0x6B657962; // 'keyb'
    private const uint KEventHotKeyPressed = 5;
    private const uint KEventHotKeyReleased = 6;
    private const uint KEventParamDirectObject = 0x2D2D2D2D; // '----'
    private const uint TypeEventHotKeyId = 0x686B6964; // 'hkid'
    private const uint Signature = 0x4F534E50; // 'OSNP'
    private const int EventNotHandledErr = -9874;

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTypeSpec
    {
        public uint EventClass;
        public uint EventKind;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHotKeyId
    {
        public uint Signature;
        public uint Id;
    }

    [LibraryImport(Carbon)]
    private static partial IntPtr GetApplicationEventTarget();

    [LibraryImport(Carbon)]
    private static partial int InstallEventHandler(IntPtr target, IntPtr handler, uint numTypes, EventTypeSpec* list, IntPtr userData, out IntPtr handlerRef);

    [LibraryImport(Carbon)]
    private static partial int RemoveEventHandler(IntPtr handlerRef);

    [LibraryImport(Carbon)]
    private static partial int RegisterEventHotKey(uint keyCode, uint modifiers, EventHotKeyId id, IntPtr target, uint options, out IntPtr hotKeyRef);

    [LibraryImport(Carbon)]
    private static partial int UnregisterEventHotKey(IntPtr hotKeyRef);

    [LibraryImport(Carbon)]
    private static partial int GetEventParameter(IntPtr evt, uint name, uint desiredType, IntPtr actualType, nuint bufferSize, IntPtr actualSize, EventHotKeyId* data);

    [LibraryImport(Carbon)]
    private static partial uint GetEventKind(IntPtr evt);

    // The Carbon callback is static; it finds the live instance here.
    private static CarbonHotkeys? _current;

    private readonly Dictionary<string, (uint Id, IntPtr Ref)> _registered = [];
    private readonly Dictionary<uint, string> _actionsById = [];
    private IntPtr _handlerRef;
    private uint _nextId = 1;

    public event Action<string, bool>? Triggered;

    public CarbonHotkeys()
    {
        var specs = stackalloc EventTypeSpec[2];
        specs[0] = new EventTypeSpec { EventClass = KEventClassKeyboard, EventKind = KEventHotKeyPressed };
        specs[1] = new EventTypeSpec { EventClass = KEventClassKeyboard, EventKind = KEventHotKeyReleased };
        delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int> handler = &OnHotKeyEvent;
        var status = InstallEventHandler(GetApplicationEventTarget(), (IntPtr)handler, 2, specs, IntPtr.Zero, out _handlerRef);
        if (status != 0)
            throw new InvalidOperationException($"macOS refused the hotkey handler (status {status}).");
        _current = this;
    }

    public bool Register(string actionId, HotkeyCombo combo)
    {
        Unregister(actionId);
        var id = _nextId++;
        var status = RegisterEventHotKey(
            (uint)combo.KeyCode,
            combo.CarbonModifiers,
            new EventHotKeyId { Signature = Signature, Id = id },
            GetApplicationEventTarget(),
            0,
            out var hotKeyRef);
        if (status != 0)
        {
            MacLog.Warn("hotkeys", $"Could not register {combo.Display} for {actionId} (status {status}).");
            return false;
        }

        _registered[actionId] = (id, hotKeyRef);
        _actionsById[id] = actionId;
        MacLog.Info("hotkeys", $"Registered {combo.Display} for {actionId}.");
        return true;
    }

    public void Unregister(string actionId)
    {
        if (!_registered.Remove(actionId, out var entry))
            return;
        _actionsById.Remove(entry.Id);
        UnregisterEventHotKey(entry.Ref);
    }

    public void UnregisterAll()
    {
        foreach (var actionId in _registered.Keys.ToList())
            Unregister(actionId);
    }

    public void Dispose()
    {
        UnregisterAll();
        if (_handlerRef != IntPtr.Zero)
        {
            RemoveEventHandler(_handlerRef);
            _handlerRef = IntPtr.Zero;
        }

        if (ReferenceEquals(_current, this))
            _current = null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnHotKeyEvent(IntPtr nextHandler, IntPtr evt, IntPtr userData)
    {
        try
        {
            var self = _current;
            if (self is null)
                return EventNotHandledErr;

            EventHotKeyId hotKeyId;
            var status = GetEventParameter(evt, KEventParamDirectObject, TypeEventHotKeyId, IntPtr.Zero,
                (nuint)sizeof(EventHotKeyId), IntPtr.Zero, &hotKeyId);
            if (status != 0 || hotKeyId.Signature != Signature || !self._actionsById.TryGetValue(hotKeyId.Id, out var actionId))
                return EventNotHandledErr;

            var pressed = GetEventKind(evt) == KEventHotKeyPressed;
            self.Triggered?.Invoke(actionId, pressed);
            return 0;
        }
        catch (Exception ex)
        {
            MacLog.Error("hotkeys", ex, "Hotkey handler failed.");
            return EventNotHandledErr;
        }
    }
}
