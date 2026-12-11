using System.Runtime.InteropServices;
using System.Windows;

namespace FanControl;

/// <summary>Physical screen pixel position.</summary>
public readonly record struct PxPoint(int X, int Y);

/// <summary>
/// The few Win32 calls the app needs. Replaces WinForms (NotifyIcon / Screen / Cursor), which pulled
/// System.Windows.Forms + System.Drawing (GDI+) into the process just for the tray icon.
/// </summary>
internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();

    private const uint MonitorDefaultToNearest = 2;

    public static PxPoint CursorPos() => GetCursorPos(out var p) ? new PxPoint(p.X, p.Y) : new PxPoint(0, 0);

    /// <summary>Work area (taskbar excluded) of the monitor containing the point, in physical pixels.</summary>
    public static RECT WorkAreaFromPoint(PxPoint p) => WorkArea(MonitorFromPoint(new POINT { X = p.X, Y = p.Y }, MonitorDefaultToNearest));

    public static RECT WorkAreaFromWindow(IntPtr hwnd) => WorkArea(MonitorFromWindow(hwnd, MonitorDefaultToNearest));

    private static RECT WorkArea(IntPtr mon)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi)) return mi.rcWork;
        var wa = SystemParameters.WorkArea;   // fallback: primary work area (DIP ~ px at 100 %)
        return new RECT { Left = (int)wa.Left, Top = (int)wa.Top, Right = (int)wa.Right, Bottom = (int)wa.Bottom };
    }

    /// <summary>Primary screen size in physical pixels.</summary>
    public static (int Width, int Height) PrimaryScreenPx() => (GetSystemMetrics(0), GetSystemMetrics(1));

    /// <summary>
    /// Release memory the process is not using right now (after hiding to the tray): collect garbage,
    /// compact the heap and hand idle pages back to Windows. Pages come back on demand when the
    /// window is shown again.
    /// </summary>
    public static void TrimMemory()
    {
        try
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch { /* best effort */ }
    }
}
