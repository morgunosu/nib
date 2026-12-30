using System.Runtime.InteropServices;
using Avalonia;

namespace Nib;

/// <summary>
/// The notification-area icon, plain Win32: Shell_NotifyIcon plus a hidden window created on the ui thread, so its
/// messages arrive through Avalonia's own message loop. A left or a right click raises <see cref="Clicked"/> with
/// the icon's position in screen pixels. The icon comes back by itself when explorer restarts.
/// </summary>
internal sealed class Tray : IDisposable
{
    public event Action<PixelPoint>? Clicked;

    private const uint WmTray = 0x8000 + 0x41;  // WM_APP + 0x41
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    private const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NifShowTip = 0x80;
    private const uint NotifyIconVersion4 = 4;
    private const int NinSelect = 0x400, NinKeySelect = 0x401, WmContextMenu = 0x7B;
    private const uint WsPopup = 0x80000000, WsExToolWindow = 0x80;
    private const uint ImageIcon = 1, LrLoadFromFile = 0x10;
    private const int SmCxSmIcon = 49;

    private delegate IntPtr WndProcFn(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h,
                                                 IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImageW(IntPtr inst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint msg, ref NotifyIconData data);

    private readonly WndProcFn proc;  // referenced as long as the window lives: windows calls it
    private readonly IntPtr hwnd, icon;
    private readonly uint taskbarCreated;
    private string tip;
    private bool disposed;

    public Tray(string iconPath, string tip)
    {
        this.tip = tip;
        proc = WndProc;
        var inst = GetModuleHandleW(null);
        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
            hInstance = inst,
            lpszClassName = "nib-tray",
        };
        RegisterClassExW(ref wc);
        // a hidden top-level window (not message-only): only those receive explorer's TaskbarCreated broadcast
        hwnd = CreateWindowExW(WsExToolWindow, "nib-tray", "nib", WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        int size = Math.Max(16, GetSystemMetrics(SmCxSmIcon));
        icon = LoadImageW(IntPtr.Zero, iconPath, ImageIcon, size, size, LrLoadFromFile);
        Add();
    }

    private NotifyIconData Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WmTray,
        hIcon = icon,
        szTip = tip,
        szInfo = "",
        szInfoTitle = "",
    };

    private void Add()
    {
        var d = Data(NifMessage | NifIcon | NifTip | NifShowTip);
        Shell_NotifyIconW(NimAdd, ref d);
        d.uVersion = NotifyIconVersion4;  // clicks arrive as NIN_SELECT / WM_CONTEXTMENU with the icon's position
        Shell_NotifyIconW(NimSetVersion, ref d);
    }

    public void SetTip(string text)
    {
        if (disposed) return;
        tip = text.Length > 127 ? text[..127] : text;
        var d = Data(NifTip | NifShowTip);
        Shell_NotifyIconW(NimModify, ref d);
    }

    /// <summary>A one-off notification next to the icon (windows shows it as a toast).</summary>
    public void Notify(string title, string text)
    {
        if (disposed) return;
        var d = Data(NifInfo);
        d.szInfoTitle = title.Length > 63 ? title[..63] : title;
        d.szInfo = text.Length > 255 ? text[..255] : text;
        d.dwInfoFlags = 0x10;  // NIIF_NOSOUND
        Shell_NotifyIconW(NimModify, ref d);
    }

    private IntPtr WndProc(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WmTray)
            {
                int ev = (int)(lParam.ToInt64() & 0xFFFF);
                if (ev is NinSelect or NinKeySelect or WmContextMenu)
                {
                    long w = wParam.ToInt64();
                    Clicked?.Invoke(new PixelPoint((short)(w & 0xFFFF), (short)((w >> 16) & 0xFFFF)));
                }
                return IntPtr.Zero;
            }
            if (taskbarCreated != 0 && msg == taskbarCreated)
            {
                Add();
                return IntPtr.Zero;
            }
        }
        catch (Exception)
        {
            // an exception must never unwind into user32
        }
        return DefWindowProcW(h, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var d = Data(0);
        Shell_NotifyIconW(NimDelete, ref d);
        DestroyWindow(hwnd);
        if (icon != IntPtr.Zero) DestroyIcon(icon);
    }
}
