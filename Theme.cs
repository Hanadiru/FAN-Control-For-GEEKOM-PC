using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace FanControl;

public enum AppTheme { System, Light, Dark }

/// <summary>
/// Light / dark palettes. Every colour in the UI is a DynamicResource looked up here, so switching
/// theme just swaps the brushes in Application.Resources.
/// </summary>
internal static class Theme
{
    public static bool IsLight { get; private set; }
    public static event Action? Changed;

    //                                       dark (smoked glass)  light (frosted paper)
    private static readonly (string Key, uint Dark, uint Light)[] Palette =
    {
        ("Ink",           0xFFF2EFE8, 0xFF1D1C1A),
        ("Muted",         0xFFA29D92, 0xFF5C574F),
        ("Faint",         0xFF6B675F, 0xFF8A847A),
        ("SysInfoInk",    0xFF8E897F, 0xFF847E74),   // quiet system information line
        ("Hairline",      0x24FFFFFF, 0x1C000000),
        ("Wash",          0x10FFFFFF, 0x0A000000),
        ("WashHover",     0x1CFFFFFF, 0x14000000),
        ("Danger",        0xFFEF6A5E, 0xFFCF4A3E),
        ("Ok",            0xFF7FC79A, 0xFF3A9862),
        ("Track",         0x26FFFFFF, 0x1A000000),   // switch / slider / thermometer / gauge track
        ("Tick",          0x30FFFFFF, 0x33000000),
        ("Ghost",         0x12FFFFFF, 0x0D000000),   // spinning blade watermark
        ("GridLine",      0x16FFFFFF, 0x12000000),
        ("Popup",         0xF01C1C1F, 0xF8FBFAF7),   // tooltip, curve drag tag
        ("KnobOn",        0xFF141416, 0xFFFFFFFF),
        ("HandleFill",    0xFFF2EFE8, 0xFFFFFFFF),
        ("Tint",          0xBC121214, 0x9EF8F6F2),   // over the acrylic backdrop
        ("TintSolid",     0xF218181B, 0xF5F6F4F0),   // when acrylic is unavailable
        // pop-up menus: nearly opaque whatever the transparency setting, so menu text stays readable
        // over a bright desktop (the light-text dark theme was hard to read through a 30-90 % tint)
        ("MenuTint",      0xF01A1A1D, 0xF2F8F6F2),
        ("EmergencyWash", 0x33EF6A5E, 0x22CF4A3E),
    };

    /// <summary>Background transparency in percent (0 = solid tint, higher = more of the desktop shows through).</summary>
    public static int Transparency { get; private set; } = 30;
    public static readonly int[] TransparencyChoices = { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90 };

    /// <summary>Changes only the window background tint; text and controls stay fully opaque.</summary>
    public static void SetTransparency(int percent)
    {
        Transparency = Math.Clamp(percent, 0, 90);
        var b = new SolidColorBrush(TintColor());
        b.Freeze();
        Application.Current.Resources["Tint"] = b;
    }

    private static Color TintColor()
    {
        var c = ToColor(IsLight ? 0xFFF8F6F2 : 0xFF121214);
        c.A = (byte)Math.Round(255 * (100 - Transparency) / 100.0);
        return c;
    }

    public static void Apply(AppTheme mode)
    {
        IsLight = mode == AppTheme.Light || (mode == AppTheme.System && SystemPrefersLight());
        var res = Application.Current.Resources;
        foreach (var (key, dark, light) in Palette)
        {
            var c = key == "Tint" ? TintColor() : ToColor(IsLight ? light : dark);
            var b = new SolidColorBrush(c);
            b.Freeze();
            res[key] = b;
            if (key == "Ink") res["InkColor"] = c;
        }
        var sheen = new LinearGradientBrush(new GradientStopCollection
        {
            new(IsLight ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), 0),
            new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.32),
        }, 90);
        sheen.Freeze();
        res["Sheen"] = sheen;
        Changed?.Invoke();
    }

    /// <summary>Windows "app mode" (Settings › Personalization › Colors).</summary>
    public static bool SystemPrefersLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }

    private static Color ToColor(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
