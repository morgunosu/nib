using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace Nib;

/// <summary>Where the play window draws: a SkiaSharp canvas the size of the window, shown with <see cref="Present"/>.</summary>
public interface ILabSurface : IDisposable
{
    SKCanvas Canvas { get; }
    /// <summary>"gpu" or "cpu".</summary>
    string Name { get; }
    void Present();
}

/// <summary>
/// SkiaSharp on the gpu: an OpenGL ES context from ANGLE (Direct3D 11) on the window, swap interval 0 so a frame is
/// shown as soon as it is drawn (like osu!'s unlimited frame limiter). ANGLE (av_libglesv2.dll) and SkiaSharp are the
/// ones Avalonia brings along. Made and used on the render thread only.
/// </summary>
public sealed unsafe class GlLabSurface : ILabSurface
{
    private const int None = 0x3038;
    private static nint lib;
    private static delegate* unmanaged<int, nint, int*, nint> getPlatformDisplay;
    private static delegate* unmanaged<nint, int*, int*, int> initialize;
    private static delegate* unmanaged<nint, int*, nint*, int, int*, int> chooseConfig;
    private static delegate* unmanaged<nint, nint, nint, int*, nint> createWindowSurface;
    private static delegate* unmanaged<nint, nint, nint, int*, nint> createContext;
    private static delegate* unmanaged<nint, nint, nint, nint, int> makeCurrent;
    private static delegate* unmanaged<nint, int, int> swapInterval;
    private static delegate* unmanaged<nint, nint, int> swapBuffers;
    private static delegate* unmanaged<nint, nint, int> destroySurface;
    private static delegate* unmanaged<nint, nint, int> destroyContext;
    private static delegate* unmanaged<byte*, nint> getProcAddress;
    private static delegate* unmanaged<int> getError;

    private readonly nint display, surface, context;
    private readonly GRGlInterface gl;
    private readonly GRContext gr;
    private readonly GRBackendRenderTarget target;
    private readonly SKSurface sk;

    public SKCanvas Canvas => sk.Canvas;
    public string Name => "gpu";

    private GlLabSurface(nint display, nint surface, nint context, GRGlInterface gl, GRContext gr, GRBackendRenderTarget target, SKSurface sk) =>
        (this.display, this.surface, this.context, this.gl, this.gr, this.target, this.sk) = (display, surface, context, gl, gr, target, sk);

    /// <summary>The gpu surface for the window, or null (and why) when ANGLE or Skia's gl backend will not start.</summary>
    public static GlLabSurface? Create(nint hwnd, int w, int h, out string why)
    {
        why = "";
        if (!Load(out why)) return null;
        // ANGLE on Direct3D 11
        int* dattr = stackalloc int[] { 0x3203 /* EGL_PLATFORM_ANGLE_TYPE_ANGLE */, 0x3208 /* D3D11 */, None };
        nint dpy = getPlatformDisplay(0x3202 /* EGL_PLATFORM_ANGLE_ANGLE */, 0, dattr);
        int major, minor;
        if (dpy == 0 || initialize(dpy, &major, &minor) == 0) return Fail($"egl display: {getError():x}", out why);
        nint cfg = 0;
        int count = 0, version = 3;
        // rgba 8 bits, stencil 8, a window surface, OpenGL ES 3 (else 2)
        int* cattr = stackalloc int[] { 0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3026, 8, 0x3033, 0x4, 0x3040, 0x40, None };
        if (chooseConfig(dpy, cattr, &cfg, 1, &count) == 0 || count == 0)
        {
            cattr[13] = 0x4;
            version = 2;
            if (chooseConfig(dpy, cattr, &cfg, 1, &count) == 0) count = 0;
        }
        if (count == 0) return Fail("no egl config", out why);
        int* sattr = stackalloc int[] { None };
        nint surf = createWindowSurface(dpy, cfg, hwnd, sattr);
        if (surf == 0) return Fail($"egl surface: {getError():x}", out why);
        int* xattr = stackalloc int[] { 0x3098 /* client version */, version, None };
        nint ctx = createContext(dpy, cfg, 0, xattr);
        if (ctx == 0)
        {
            destroySurface(dpy, surf);
            return Fail($"egl context: {getError():x}", out why);
        }
        if (makeCurrent(dpy, surf, surf, ctx) == 0)
        {
            destroyContext(dpy, ctx);
            destroySurface(dpy, surf);
            return Fail($"egl make current: {getError():x}", out why);
        }
        swapInterval(dpy, 0);  // no vsync: every frame goes out as soon as it is drawn
        GRGlInterface? glif = null;
        GRContext? grc = null;
        GRBackendRenderTarget? rt = null;
        try
        {
            glif = GRGlInterface.CreateGles(Proc) ?? throw new InvalidOperationException("skia gl interface");
            grc = GRContext.CreateGl(glif) ?? throw new InvalidOperationException("skia gl context");
            rt = new GRBackendRenderTarget(w, h, 0, 8, new GRGlFramebufferInfo(0, 0x8058 /* GL_RGBA8 */));
            var s = SKSurface.Create(grc, rt, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888) ?? throw new InvalidOperationException("skia gl surface");
            return new GlLabSurface(dpy, surf, ctx, glif, grc, rt, s);
        }
        catch (Exception e)
        {
            rt?.Dispose();
            grc?.Dispose();
            glif?.Dispose();
            makeCurrent(dpy, 0, 0, 0);
            destroyContext(dpy, ctx);
            destroySurface(dpy, surf);
            return Fail(e.Message, out why);
        }
    }

    private static GlLabSurface? Fail(string reason, out string why)
    {
        why = reason;
        return null;
    }

    private static nint Proc(string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* b = bytes)
        {
            nint p = getProcAddress(b);
            if (p == 0) NativeLibrary.TryGetExport(lib, name, out p);
            return p;
        }
    }

    private static bool Load(out string why)
    {
        why = "";
        if (lib != 0) return true;
        nint h = 0;
        foreach (var name in new[] { "av_libglesv2.dll", "av_libGLESv2.dll" })
            if (NativeLibrary.TryLoad(name, typeof(GlLabSurface).Assembly, null, out h) ||
                NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, name), out h))
                break;
        if (h == 0)
        {
            why = "ANGLE (av_libglesv2.dll) not found";
            return false;
        }
        nint F(string n) => NativeLibrary.TryGetExport(h, n, out var p) ? p : 0;
        nint[] f = [F("EGL_GetPlatformDisplayEXT"), F("EGL_Initialize"), F("EGL_ChooseConfig"), F("EGL_CreateWindowSurface"), F("EGL_CreateContext"),
                    F("EGL_MakeCurrent"), F("EGL_SwapInterval"), F("EGL_SwapBuffers"), F("EGL_DestroySurface"), F("EGL_DestroyContext"),
                    F("EGL_GetProcAddress"), F("EGL_GetError")];
        if (f.Any(p => p == 0))
        {
            why = "ANGLE without the egl entry points";
            return false;
        }
        getPlatformDisplay = (delegate* unmanaged<int, nint, int*, nint>)f[0];
        initialize = (delegate* unmanaged<nint, int*, int*, int>)f[1];
        chooseConfig = (delegate* unmanaged<nint, int*, nint*, int, int*, int>)f[2];
        createWindowSurface = (delegate* unmanaged<nint, nint, nint, int*, nint>)f[3];
        createContext = (delegate* unmanaged<nint, nint, nint, int*, nint>)f[4];
        makeCurrent = (delegate* unmanaged<nint, nint, nint, nint, int>)f[5];
        swapInterval = (delegate* unmanaged<nint, int, int>)f[6];
        swapBuffers = (delegate* unmanaged<nint, nint, int>)f[7];
        destroySurface = (delegate* unmanaged<nint, nint, int>)f[8];
        destroyContext = (delegate* unmanaged<nint, nint, int>)f[9];
        getProcAddress = (delegate* unmanaged<byte*, nint>)f[10];
        getError = (delegate* unmanaged<int>)f[11];
        lib = h;
        return true;
    }

    public void Present()
    {
        gr.Flush();
        swapBuffers(display, surface);
    }

    public void Dispose()
    {
        sk.Dispose();
        target.Dispose();
        gr.Dispose();
        gl.Dispose();
        makeCurrent(display, 0, 0, 0);
        destroyContext(display, context);
        destroySurface(display, surface);
        // the display stays initialized: ANGLE gives the same one to Avalonia's gpu mode
    }
}

/// <summary>SkiaSharp on the cpu, copied into the window with GDI: the fallback when the gpu path will not start.</summary>
public sealed class SoftLabSurface : ILabSurface
{
    private readonly nint hwnd, dc, pixels;
    private readonly int width, height;
    private readonly SKSurface sk;
    private BitmapInfo info;

    public SKCanvas Canvas => sk.Canvas;
    public string Name => "cpu";

    public SoftLabSurface(nint hwnd, int w, int h)
    {
        (this.hwnd, width, height) = (hwnd, w, h);
        dc = GetDC(hwnd);
        sk = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul)) ?? throw new InvalidOperationException("skia raster surface");
        using (var pm = sk.PeekPixels()) pixels = pm.GetPixels();
        info = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
    }

    public void Present() => SetDIBitsToDevice(dc, 0, 0, (uint)width, (uint)height, 0, 0, 0, (uint)height, pixels, ref info, 0);

    public void Dispose()
    {
        sk.Dispose();
        ReleaseDC(hwnd, dc);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
        public int Colors;
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")]
    private static extern int SetDIBitsToDevice(nint dc, int x, int y, uint w, uint h, int sx, int sy, uint start, uint lines, nint bits, ref BitmapInfo info, uint usage);
}
