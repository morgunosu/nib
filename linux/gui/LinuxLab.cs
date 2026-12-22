// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Nib;

internal sealed class LinuxLab : ILabSurface
{
    const string Native="libnib-lab.so";
    [DllImport(Native)] static extern nint lab_create(int x,int y,int w,int h,nint pixels);
    [DllImport(Native)] static extern void lab_close(nint handle);
    [DllImport(Native)] static extern int lab_stop(nint handle);
    [DllImport(Native)] static extern void lab_show(nint handle);
    [DllImport("libX11.so.6")] internal static extern nint XOpenDisplay(nint name);
    [DllImport("libX11.so.6")] internal static extern int XCloseDisplay(nint display);
    [DllImport("libX11.so.6")] static extern nint XDefaultRootWindow(nint d);
    [DllImport("libX11.so.6")] static extern int XQueryPointer(nint d,nint win,out nint root,out nint child,
        out int x,out int y,out int wx,out int wy,out uint mask);
    internal static bool Position(nint d,out double x,out double y)
    {
        int ok=XQueryPointer(d,XDefaultRootWindow(d),out _,out _,out int px,out int py,out _,out _,out _);
        x=px; y=py;
        return ok!=0;
    }
    readonly SKBitmap bitmap;
    readonly nint window;
    public SKCanvas Canvas {get;}
    public string Name => "x11 cpu";
    public LinuxLab(int x,int y,int w,int h)
    {
        bitmap=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Opaque);
        window=lab_create(x,y,w,h,bitmap.GetPixels());
        if(window==0){bitmap.Dispose();throw new IOException("lab needs a 24-bit X11 display");}
        Canvas=new SKCanvas(bitmap);
    }
    public bool Cancelled()=>lab_stop(window)!=0;
    public void Present(){ Canvas.Flush(); lab_show(window); }
    public void Dispose(){ lab_close(window); Canvas.Dispose(); bitmap.Dispose(); }
}
