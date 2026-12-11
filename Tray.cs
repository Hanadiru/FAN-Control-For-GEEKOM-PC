using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FanControl;

/// <summary>
/// Notification-area icon: a small fan glyph tinted with the current mode colour.
/// Plain Shell_NotifyIcon on a WPF message-only window (no WinForms / GDI+).
/// </summary>
internal sealed class Tray : IDisposable
{
    private const int WmApp = 0x8000, WmTray = WmApp + 1;
    private const int WmLButtonUp = 0x0202, WmRButtonUp = 0x0205;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint msg, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bpp, byte[]? bits);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    private readonly HwndSource _window;
    private readonly int _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private readonly Dictionary<Profile, IntPtr> _icons = new();
    private IntPtr _current;
    private string _tip = "FAN Control";
    private bool _disposed;

    public event Action? ToggleRequested;
    /// <summary>Right click: show the menu at this cursor position (physical pixels).</summary>
    public event Action<PxPoint>? MenuRequested;

    public Tray(IEnumerable<(Profile Profile, string Name, Color Color)> modes)
    {
        // message-only window (parent HWND_MESSAGE) that receives the icon's callbacks
        _window = new HwndSource(new HwndSourceParameters("FanControlTray") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(WndProc);
        int size = Math.Max(16, Native.GetSystemMetrics(49 /* SM_CXSMICON */));
        foreach (var (p, _, c) in modes) _icons[p] = MakeIcon(c, size);
        _current = _icons[Profile.Auto];
        Notify(NimAdd);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmTray)
        {
            switch ((int)lParam & 0xFFFF)
            {
                case WmLButtonUp: ToggleRequested?.Invoke(); break;
                case WmRButtonUp:
                    SetForegroundWindow(hwnd);
                    MenuRequested?.Invoke(Native.CursorPos());
                    break;
            }
            handled = true;
        }
        else if (msg == _taskbarCreated && !_disposed)
        {
            Notify(NimAdd);   // Explorer restarted: put the icon back
        }
        return IntPtr.Zero;
    }

    private void Notify(uint message)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _window.Handle,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTray,
            hIcon = _current,
            szTip = _tip,
            szInfo = "", szInfoTitle = "",
        };
        Shell_NotifyIconW(message, ref data);
    }

    public void SetProfile(Profile p)
    {
        if (!_icons.TryGetValue(p, out var ic) || ic == _current) return;
        _current = ic;
        Notify(NimModify);
    }

    public void SetTooltip(string text)
    {
        text = text.Length > 127 ? text[..127] : text;
        if (text == _tip) return;   // each change is a Shell_NotifyIcon call
        _tip = text;
        Notify(NimModify);
    }

    /// <summary>Same sickle-blade fan as the app icon (tools/make-icon.ps1), tinted with the mode colour.</summary>
    private static IntPtr MakeIcon(Color color, int size)
    {
        var blade = new PathGeometry(new[]
        {
            new PathFigure(new Point(-8, -17), new PathSegment[]
            {
                new BezierSegment(new Point(-16, -48), new Point(8, -76), new Point(42, -68), true),
                new BezierSegment(new Point(52, -65), new Point(58, -56), new Point(53, -49), true),
                new BezierSegment(new Point(30, -54), new Point(18, -34), new Point(14, -12), true),
            }, closed: true),
        });
        var fill = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        var dv = new DrawingVisual();
        using (var g = dv.RenderOpen())
        {
            // blade geometry lives in a space with radius ~84 around the hub
            g.PushTransform(new TranslateTransform(size / 2.0, size / 2.0));
            g.PushTransform(new ScaleTransform(size / 2.0 / 84, size / 2.0 / 84));
            for (int i = 0; i < 5; i++)
            {
                g.PushTransform(new RotateTransform(i * 72));
                g.DrawGeometry(fill, null, blade);
                g.Pop();
            }
            g.DrawEllipse(new SolidColorBrush(Color.FromRgb(20, 20, 22)), null, new Point(0, 0), 24, 24);
            g.DrawEllipse(null, new Pen(fill, 12), new Point(0, 0), 17, 17);
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        // icons want straight (not premultiplied) alpha
        var straight = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
        var px = new byte[size * size * 4];
        straight.CopyPixels(px, size * 4, 0);

        IntPtr color32 = CreateBitmap(size, size, 1, 32, px);
        IntPtr mask = CreateBitmap(size, size, 1, 1, new byte[((size + 15) / 16) * 2 * size]);
        var info = new ICONINFO { fIcon = true, hbmColor = color32, hbmMask = mask };
        IntPtr icon = CreateIconIndirect(ref info);
        DeleteObject(color32);
        DeleteObject(mask);
        return icon;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Notify(NimDelete);
        _window.RemoveHook(WndProc);
        _window.Dispose();
        foreach (var h in _icons.Values) DestroyIcon(h);
        _icons.Clear();
    }
}
