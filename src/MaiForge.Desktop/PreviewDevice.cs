// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using SkiaSharp;

namespace MaiForge.Desktop;

// A private offscreen context, owned exclusively by the preview thread.
// It never borrows Avalonia's compositor or the encoder's graphics state.
internal sealed class PreviewDevice : IDisposable
{
    private nint _window, _dc, _gl, _metal, _queue;
    private EglPreviewContext? _egl;
    public GRContext Context { get; }

    public PreviewDevice()
    {
        try
        {
            var options = new GRContextOptions { RuntimeProgramCacheSize = 512 };
            Context = OperatingSystem.IsWindows() ? OpenGl(options) :
                OperatingSystem.IsMacOS() ? Metal(options) :
                OperatingSystem.IsLinux() ? (_egl = new EglPreviewContext()).CreateSkiaContext(options) :
                throw new PlatformNotSupportedException();
        }
        catch { Release(); throw; }
    }

    private GRContext OpenGl(GRContextOptions options)
    {
        // Keep the WGL drawable off the desktop and out of the task switcher.
        _window = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 1, 1, -3, 0, 0, 0);
        if (_window == 0 || (_dc = GetDC(_window)) == 0) throw new InvalidOperationException("GetDC");
        var format = new PixelFormatDescriptor();
        int index = ChoosePixelFormat(_dc, ref format);
        if (index == 0 || !SetPixelFormat(_dc, index, ref format))
            throw new InvalidOperationException("SetPixelFormat");
        _gl = wglCreateContext(_dc);
        if (_gl == 0 || !wglMakeCurrent(_dc, _gl)) throw new InvalidOperationException("WGL");
        return GRContext.CreateGl(options) ?? throw new InvalidOperationException("OpenGL");
    }

    private GRContext Metal(GRContextOptions options)
    {
        _metal = MTLCreateSystemDefaultDevice();
        if (_metal == 0 || (_queue = objc_msgSend(_metal, sel_registerName("newCommandQueue"))) == 0)
            throw new InvalidOperationException("MTLCommandQueue");
        using var backend = new GRMtlBackendContext { DeviceHandle = _metal, QueueHandle = _queue };
        return GRContext.CreateMetal(backend, options) ?? throw new InvalidOperationException("Metal");
    }

    public void Dispose()
    {
        try { Context.Dispose(); }
        finally { Release(); }
    }

    private void Release()
    {
        _egl?.Dispose();
        if (_gl != 0) { wglMakeCurrent(0, 0); wglDeleteContext(_gl); }
        if (_dc != 0) ReleaseDC(_window, _dc);
        if (_window != 0) DestroyWindow(_window);
        if (_queue != 0) objc_release(_queue);
        if (_metal != 0) objc_release(_metal);
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct PixelFormatDescriptor()
    {
        [FieldOffset(0)] public ushort Size = 40;
        [FieldOffset(2)] public ushort Version = 1;
        [FieldOffset(4)] public uint Flags = 0x04 | 0x20; // DRAW_TO_WINDOW | SUPPORT_OPENGL
        [FieldOffset(9)] public byte ColorBits = 32;
        [FieldOffset(16)] public byte AlphaBits = 8;
        [FieldOffset(23)] public byte DepthBits = 24;
        [FieldOffset(24)] public byte StencilBits = 8;
    }

    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y,
        int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);
    [DllImport("gdi32")] private static extern int ChoosePixelFormat(nint dc, ref PixelFormatDescriptor format);
    [DllImport("gdi32")] private static extern bool SetPixelFormat(nint dc, int index, ref PixelFormatDescriptor format);
    [DllImport("opengl32")] private static extern nint wglCreateContext(nint dc);
    [DllImport("opengl32")] private static extern bool wglMakeCurrent(nint dc, nint context);
    [DllImport("opengl32")] private static extern bool wglDeleteContext(nint context);

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    // There is no AppKit run loop draining autoreleased Metal objects on this thread.
    internal static IDisposable? AutoreleasePool() => OperatingSystem.IsMacOS() ? new Pool() : null;
    private sealed class Pool : IDisposable
    {
        private readonly nint _pool = objc_autoreleasePoolPush();
        public void Dispose() => objc_autoreleasePoolPop(_pool);
    }
    [DllImport(ObjC)] private static extern nint objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport("/System/Library/Frameworks/Metal.framework/Metal")] private static extern nint MTLCreateSystemDefaultDevice();
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC)] private static extern nint objc_msgSend(nint receiver, nint selector);
    [DllImport(ObjC)] private static extern void objc_release(nint obj);
}
