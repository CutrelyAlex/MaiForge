// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using SkiaSharp;

namespace MaiForge.Desktop;

// Use a surfaceless display so the preview does not share an EGL display with
// the UI compositor (on either X11 or Wayland). The pbuffer is only a drawable;
// Skia renders into its own surfaces sized by PreviewGpu.
internal sealed class EglPreviewContext : IDisposable
{
    private const string Library = "libEGL.so.1";
    private const uint PlatformSurfaceless = 0x31DD, OpenGlApi = 0x30A2;
    private const int None = 0x3038, SurfaceType = 0x3033, PbufferBit = 1,
        RenderableType = 0x3040, OpenGlBit = 8, Width = 0x3057, Height = 0x3056,
        ContextMajorVersion = 0x3098, ContextMinorVersion = 0x30FB,
        ContextProfileMask = 0x30FD, CoreProfileBit = 1;

    // eglGetPlatformDisplay returns the same display for each preview thread.
    // eglInitialize is not reference counted by EGL, so keep our own leases.
    private static readonly object DisplayLock = new();
    private static nint _sharedDisplay;
    private static int _displayUsers;
    private nint _display, _surface, _context;
    private bool _current;

    private static nint AcquireDisplay()
    {
        lock (DisplayLock)
        {
            if (_displayUsers == 0)
            {
                var display = eglGetPlatformDisplay(PlatformSurfaceless, 0, 0);
                if (display == 0) throw Error(nameof(eglGetPlatformDisplay));
                Check(eglInitialize(display, out _, out _), nameof(eglInitialize));
                _sharedDisplay = display;
            }
            _displayUsers++;
            return _sharedDisplay;
        }
    }

    internal GRContext CreateSkiaContext(GRContextOptions options)
    {
        var display = _display = AcquireDisplay();
        Check(eglBindAPI(OpenGlApi), nameof(eglBindAPI));
        Check(eglChooseConfig(display, [SurfaceType, PbufferBit, RenderableType, OpenGlBit, None],
            out var config, 1, out int count), nameof(eglChooseConfig));
        if (count == 0) throw new InvalidOperationException("EGL: no OpenGL pbuffer configuration");

        _surface = eglCreatePbufferSurface(display, config, [Width, 1, Height, 1, None]);
        if (_surface == 0) throw Error(nameof(eglCreatePbufferSurface));
        _context = eglCreateContext(display, config, 0,
            [ContextMajorVersion, 3, ContextMinorVersion, 3, ContextProfileMask, CoreProfileBit, None]);
        if (_context == 0) throw Error(nameof(eglCreateContext));
        Check(eglMakeCurrent(display, _surface, _surface, _context), nameof(eglMakeCurrent));
        _current = true;

        using var gl = GRGlInterface.CreateOpenGl(eglGetProcAddress);
        if (gl == null || !gl.Validate()) throw new InvalidOperationException("EGL: invalid Skia OpenGL interface");
        return GRContext.CreateGl(gl, options) ?? throw new InvalidOperationException("EGL: Skia OpenGL context");
    }

    public void Dispose()
    {
        if (_display == 0) return;
        if (_current) eglMakeCurrent(_display, 0, 0, 0);
        if (_context != 0) eglDestroyContext(_display, _context);
        if (_surface != 0) eglDestroySurface(_display, _surface);
        eglReleaseThread();
        lock (DisplayLock)
        {
            if (--_displayUsers == 0)
            {
                eglTerminate(_sharedDisplay);
                _sharedDisplay = 0;
            }
        }
        _display = 0;
    }

    private static void Check(uint ok, string operation)
    {
        if (ok == 0) throw Error(operation);
    }

    private static InvalidOperationException Error(string operation) =>
        new($"{operation} failed (EGL 0x{eglGetError():X4})");

    [DllImport(Library)] private static extern nint eglGetPlatformDisplay(uint platform, nint nativeDisplay, nint attributes);
    [DllImport(Library)] private static extern uint eglInitialize(nint display, out int major, out int minor);
    [DllImport(Library)] private static extern uint eglBindAPI(uint api);
    [DllImport(Library)] private static extern uint eglChooseConfig(nint display, int[] attributes, out nint config, int capacity, out int count);
    [DllImport(Library)] private static extern nint eglCreatePbufferSurface(nint display, nint config, int[] attributes);
    [DllImport(Library)] private static extern nint eglCreateContext(nint display, nint config, nint shared, int[] attributes);
    [DllImport(Library)] private static extern uint eglMakeCurrent(nint display, nint draw, nint read, nint context);
    [DllImport(Library)] private static extern nint eglGetProcAddress([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Library)] private static extern int eglGetError();
    [DllImport(Library)] private static extern uint eglDestroyContext(nint display, nint context);
    [DllImport(Library)] private static extern uint eglDestroySurface(nint display, nint surface);
    [DllImport(Library)] private static extern uint eglTerminate(nint display);
    [DllImport(Library)] private static extern uint eglReleaseThread();
}
