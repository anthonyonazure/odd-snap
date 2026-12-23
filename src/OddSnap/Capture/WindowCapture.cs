using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OddSnap.Native;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using static Vortice.Direct3D11.D3D11;

namespace OddSnap.Capture;

internal readonly record struct WindowCaptureTarget(nint Handle, uint ProcessId, uint ThreadId, Rectangle Bounds)
{
    internal static WindowCaptureTarget FromWindow(nint handle)
    {
        uint thread = User32.GetWindowThreadProcessId(handle, out uint process);
        return new(handle, process, thread, Dwm.GetExtendedFrameBounds(handle));
    }

    internal bool IsCurrent()
    {
        uint thread = User32.GetWindowThreadProcessId(Handle, out uint process);
        return User32.IsWindow(Handle) && thread == ThreadId && process == ProcessId &&
            !User32.IsIconic(Handle) && User32.IsWindowVisible(Handle) && !Dwm.IsWindowCloaked(Handle) &&
            Bounds == Dwm.GetExtendedFrameBounds(Handle);
    }
}

/// <summary>
/// Captures a window's compositor surface, never the desktop rectangle underneath it.
/// Hardware and software D3D devices are tried; failure is explicit and produces no image.
/// </summary>
internal static class WindowCapture
{
    internal const string FailureMessage = "This window could not be captured independently. It may be protected, unavailable, or unsupported in this session. Try again, or drag an area to capture exactly what is visible.";
    internal const string BlackFrameNotice = "This window came out completely black. It may be blocking screenshots. Drag an area to capture what you see instead.";

    internal static Bitmap Capture(WindowCaptureTarget target, bool includeCursor = false, bool softwareOnly = false,
        Action<string>? notice = null)
    {
        Validate(target);
        if (!GraphicsCaptureSession.IsSupported())
            throw new InvalidOperationException(FailureMessage);
        var result = CaptureUsingBackends(software =>
        {
            var bitmap = CaptureCore(target, software ? DriverType.Warp : DriverType.Hardware);
            try { Validate(target); return bitmap; }
            catch { bitmap.Dispose(); throw; }
        }, softwareOnly, notice);
        try
        {
            // Validate window pixels before adding a cursor: a cursor alone must not
            // make an otherwise empty/protected frame look like successful acquisition.
            if (includeCursor) ScreenCapture.DrawCursor(result, target.Bounds);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    internal static Bitmap CaptureUsingBackends(Func<bool, Bitmap> capture, bool softwareOnly = false,
        Action<string>? notice = null)
    {
        Exception? last = null;
        foreach (bool software in softwareOnly ? new[] { true } : new[] { false, true })
        {
            Bitmap bitmap;
            try
            {
                bitmap = capture(software);
                try
                {
                    if (!HasVisibleContent(bitmap))
                        throw new InvalidOperationException("Windows returned a fully transparent window image. " + FailureMessage);
                }
                catch { bitmap.Dispose(); throw; }
            }
            catch (Exception ex) { last = ex; continue; }
            try
            {
                if (IsCompletelyBlack(bitmap))
                {
                    // Black can be valid content or an unavailable compositor surface.
                    // Retry once without hardware before returning it with a notice.
                    if (!software) { bitmap.Dispose(); continue; }
                    notice?.Invoke(BlackFrameNotice);
                }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
        throw new InvalidOperationException(FailureMessage, last);
    }

    private static void Validate(WindowCaptureTarget target)
    {
        if (!target.IsCurrent() || target.Bounds.Width < 3 || target.Bounds.Height < 3 ||
            (long)target.Bounds.Width * target.Bounds.Height > 64_000_000)
            throw new InvalidOperationException("The selected window closed, moved, resized, or became unavailable. Try selecting it again.");
        // Failure to query another process is not permission to bypass protection. WGC still
        // enforces capture policy; fully transparent results are rejected below.
        if (User32.GetWindowDisplayAffinity(target.Handle, out uint affinity) && affinity != 0)
            throw new InvalidOperationException("This window is protected from capture.");
    }

    private static Bitmap CaptureCore(WindowCaptureTarget target, DriverType driver)
    {
        D3D11CreateDevice(null, driver, DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
            out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
        using (device)
        using (context)
        using (var dxgi = device.QueryInterface<IDXGIDevice>())
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out nint pointer));
            IDirect3DDevice winrtDevice;
            try { winrtDevice = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(pointer); }
            finally { Marshal.Release(pointer); }
            using (winrtDevice)
            {
                var item = CreateItem(target.Handle);
                var size = item.Size;
                if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 64_000_000)
                    throw new InvalidOperationException(FailureMessage);
                using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                using var session = pool.CreateCaptureSession(item);
                session.IsCursorCaptureEnabled = false;
                // Retain the system's capture indicator. Borderless requires additional consent
                // and a newer OS; neither is needed for a one-shot capture on Windows 10 2004+.
                session.StartCapture();
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed < TimeSpan.FromSeconds(2))
                {
                    using var frame = pool.TryGetNextFrame();
                    if (frame is null) { Thread.Sleep(10); continue; }
                    if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
                        throw new InvalidOperationException("The window resized during capture. Try again.");
                    using var texture = GetTexture(frame.Surface);
                    var desc = texture.Description;
                    // Reject unexplained geometry rather than scale, clip to a monitor, or
                    // accidentally include invisible resize borders. All sizes are physical pixels.
                    var crop = GetFrameCrop(new Size(size.Width, size.Height), target.Bounds.Size);
                    if (desc.Width < size.Width || desc.Height < size.Height)
                        throw new InvalidOperationException(FailureMessage);
                    desc.Usage = ResourceUsage.Staging;
                    desc.BindFlags = BindFlags.None;
                    desc.CPUAccessFlags = CpuAccessFlags.Read;
                    desc.MiscFlags = ResourceOptionFlags.None;
                    using var staging = device.CreateTexture2D(desc);
                    context.CopyResource(staging, texture);
                    return ReadBitmap(context, staging, crop);
                }
                throw new TimeoutException("Windows did not supply a window image in time. " + FailureMessage);
            }
        }
    }

    internal static Rectangle GetFrameCrop(Size content, Size frame)
    {
        if (content != frame || frame.Width < 3 || frame.Height < 3)
            throw new InvalidOperationException("Windows returned unexpected window bounds. Try again or drag an area.");
        return new Rectangle(Point.Empty, frame);
    }

    // RGB uniformity cannot distinguish an empty document from a capture failure.
    // Trust successful WGC acquisition plus protection checks, including for opaque black;
    // reject only a frame with no visible pixels. Never infer protection from its colors.
    internal static bool HasVisibleContent(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                for (int y = 0; y < bitmap.Height; y++)
                {
                    byte* row = (byte*)data.Scan0 + y * data.Stride;
                    for (int x = 0; x < bitmap.Width; x++)
                    {
                        byte* p = row + x * 4;
                        if (p[3] > 0) return true;
                    }
                }
            }
            return false;
        }
        finally { bitmap.UnlockBits(data); }
    }

    internal static bool IsCompletelyBlack(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            bool visible = false;
            unsafe
            {
                for (int y = 0; y < bitmap.Height; y++)
                {
                    byte* row = (byte*)data.Scan0 + y * data.Stride;
                    for (int x = 0; x < bitmap.Width; x++)
                    {
                        byte* p = row + x * 4;
                        if (p[3] == 0) continue;
                        visible = true;
                        if (p[0] != 0 || p[1] != 0 || p[2] != 0) return false;
                    }
                }
            }
            return visible;
        }
        finally { bitmap.UnlockBits(data); }
    }

    private static Bitmap ReadBitmap(ID3D11DeviceContext context, ID3D11Texture2D texture, Rectangle crop)
    {
        var bitmap = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppPArgb);
        try
        {
            var map = context.Map(texture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var data = bitmap.LockBits(crop, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    unsafe
                    {
                        int bytes = crop.Width * 4;
                        for (int y = 0; y < crop.Height; y++)
                            Buffer.MemoryCopy((byte*)map.DataPointer + y * (long)map.RowPitch,
                                (byte*)data.Scan0 + y * data.Stride, bytes, bytes);
                    }
                }
                finally { bitmap.UnlockBits(data); }
            }
            finally { context.Unmap(texture, 0); }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private static unsafe GraphicsCaptureItem CreateItem(nint hwnd)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out nint name));
        nint factory = 0;
        try
        {
            var interop = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, ref interop, out factory));
            var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            nint item = 0;
            var create = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)(*(nint**)factory)[3];
            Marshal.ThrowExceptionForHR(create(factory, hwnd, &iid, &item));
            try { return WinRT.MarshalInterface<GraphicsCaptureItem>.FromAbi(item); }
            finally { Marshal.Release(item); }
        }
        finally
        {
            if (factory != 0) Marshal.Release(factory);
            WindowsDeleteString(name);
        }
    }

    private static unsafe ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        nint unknown = WinRT.MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        nint access = 0;
        try
        {
            var accessId = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in accessId, out access));
            var textureId = typeof(ID3D11Texture2D).GUID;
            nint texture = 0;
            var get = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)access)[3];
            Marshal.ThrowExceptionForHR(get(access, &textureId, &texture));
            return new ID3D11Texture2D(texture);
        }
        finally
        {
            if (access != 0) Marshal.Release(access);
            Marshal.Release(unknown);
        }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device, out nint result);
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out nint result);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint name, ref Guid iid, out nint result);
}
