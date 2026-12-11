using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanControl;

public enum FanMode { Auto, Manual, Curve }

/// <summary>Top-level mode chosen with the mode buttons. Custom = per-fan settings.</summary>
public enum Profile { Auto, Silent, Performance, Custom }

public enum WidgetStyle { Full, Compact }

public sealed class FanSettings
{
    public FanMode Mode { get; set; } = FanMode.Auto;
    public int ManualDuty { get; set; } = 50;
}

public sealed class CurvePoint
{
    public int Temp { get; set; }
    public int Duty { get; set; }
    public CurvePoint() { }
    public CurvePoint(int temp, int duty) { Temp = temp; Duty = duty; }
    public CurvePoint Clone() => new(Temp, Duty);
}

public static class Presets
{
    /// <summary>Bump when SilentDefault changes so saved Silent curves are replaced once.</summary>
    public const int SilentCurveRevision = 2;

    // Silent: starts at 15 %, never above 50 %.
    public static List<CurvePoint> SilentDefault() => new()
    {
        new(45, 15), new(55, 22), new(65, 30), new(75, 40), new(85, 50),
    };

    public static List<CurvePoint> PerformanceDefault() => new()
    {
        new(40, 40), new(50, 55), new(60, 70), new(70, 85), new(80, 100),
    };

    public static List<CurvePoint> CustomDefault() => new()
    {
        new(45, 25), new(55, 35), new(65, 50), new(75, 70), new(85, 100),
    };
}

public sealed class AppSettings
{
    public const int CurvePointCount = 5;

    public string Port { get; set; } = PortOption.Default.Key;
    public Profile Profile { get; set; } = Profile.Auto;
    public FanSettings[] Fans { get; set; } = { new(), new() };

    /// <summary>Curve used by fans in "Curve" mode while the profile is Custom.</summary>
    public List<CurvePoint> Curve { get; set; } = Presets.CustomDefault();
    public List<CurvePoint>? SilentCurve { get; set; }
    public int SilentCurveRev { get; set; }
    public List<CurvePoint>? PerformanceCurve { get; set; }

    /// <summary>-1 = hottest valid sensor, otherwise index into EcRegisters.Temperatures.</summary>
    public int CurveSensor { get; set; } = -1;
    public int Hysteresis { get; set; } = 3;
    /// <summary>The curve uses the average temperature over this many seconds (0 = raw reading).</summary>
    public int AverageSeconds { get; set; } = 20;
    public static readonly int[] AverageChoices = { 0, 5, 10, 15, 20, 30, 45, 60 };
    public int EmergencyTemp { get; set; } = 95;
    /// <summary>Emergency 100 % stays on until the control temperature has fallen to this value.</summary>
    public int EmergencyReleaseTemp { get; set; } = 85;

    public AppTheme Theme { get; set; } = AppTheme.System;
    /// <summary>Window background transparency in percent (see Theme.SetTransparency).</summary>
    public int Transparency { get; set; } = 30;
    /// <summary>UI language: "ja" / "en"; null = follow the Windows display language.</summary>
    public string? Language { get; set; }
    /// <summary>Write a CSV line per control tick (see DiagLog).</summary>
    public bool DiagnosticLog { get; set; }

    // window / resident behaviour
    public bool Topmost { get; set; } = true;
    public bool Expanded { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    /// <summary>The widget is anchored by its bottom edge (it grows upwards when the details open).</summary>
    public double? WindowBottom { get; set; }
    /// <summary>Resident widget: the full window, or the small one (fans, mode icons, menu).</summary>
    public WidgetStyle Widget { get; set; } = WidgetStyle.Full;
    public double? CompactLeft { get; set; }
    public double? CompactTop { get; set; }

    public List<CurvePoint>? CurveFor(Profile p) => p switch
    {
        Profile.Silent => SilentCurve,
        Profile.Performance => PerformanceCurve,
        Profile.Custom => Curve,
        _ => null,
    };

    public void ResetCurve(Profile p)
    {
        switch (p)
        {
            case Profile.Silent: SilentCurve = Presets.SilentDefault(); break;
            case Profile.Performance: PerformanceCurve = Presets.PerformanceDefault(); break;
            case Profile.Custom: Curve = Presets.CustomDefault(); break;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string FilePath =>
#if TEST_HOOKS
        Environment.GetEnvironmentVariable("FANCONTROL_SETTINGS") is { Length: > 0 } overridePath ? overridePath :
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                     "GeekomFanControl", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            // a real settings file is a few KB: do not parse anything huge in the (elevated) app
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length < 1024 * 1024)
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (s != null) return s.Normalize();
            }
        }
        catch { /* fall back to defaults */ }
        return new AppSettings().Normalize();
    }

    /// <summary>Folder the settings live under (%APPDATA%): SafeFile refuses links planted below it.</summary>
    public static string BaseDir =>
#if TEST_HOOKS
        Environment.GetEnvironmentVariable("FANCONTROL_SETTINGS") is { Length: > 0 } ? Path.GetDirectoryName(Path.GetFullPath(FilePath))! :
#endif
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public void Save()
    {
        try
        {
            SafeFile.WriteAllText(BaseDir, FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch { /* ignore */ }
    }

    private static bool Valid(List<CurvePoint>? c) => c is { Count: CurvePointCount };

    private AppSettings Normalize()
    {
        if (Fans is not { Length: 2 } || Fans.Any(f => f == null)) Fans = new[] { new FanSettings(), new FanSettings() };
        foreach (var f in Fans)
        {
            f.ManualDuty = Math.Clamp(f.ManualDuty, 0, 100);
            if (!Enum.IsDefined(f.Mode)) f.Mode = FanMode.Auto;
        }
        // the file is user-editable: numbers outside the enums would index past the mode tables
        if (!Enum.IsDefined(Profile)) Profile = Profile.Auto;
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.System;
        if (!Enum.IsDefined(Widget)) Widget = WidgetStyle.Full;
        Transparency = Math.Clamp(Transparency, 0, 90);
        if (Language is not (null or "ja" or "en")) Language = null;
        Curve ??= Presets.CustomDefault();
        if (!Valid(Curve)) Curve = Presets.CustomDefault();
        if (!Valid(SilentCurve) || SilentCurveRev < Presets.SilentCurveRevision)
        {
            SilentCurve = Presets.SilentDefault();
            SilentCurveRev = Presets.SilentCurveRevision;
        }
        if (!Valid(PerformanceCurve)) PerformanceCurve = Presets.PerformanceDefault();
        foreach (var c in new[] { Curve, SilentCurve!, PerformanceCurve! })
            foreach (var p in c) { p.Temp = Math.Clamp(p.Temp, 20, 105); p.Duty = Math.Clamp(p.Duty, 0, 100); }
        if (CurveSensor < -1 || CurveSensor >= EcRegisters.Temperatures.Length) CurveSensor = -1;
        if (PortOption.Find(Port) == null) Port = PortOption.Default.Key;
        Hysteresis = Math.Clamp(Hysteresis, 0, 10);
        AverageSeconds = Math.Clamp(AverageSeconds, 0, AverageChoices[^1]);
        EmergencyTemp = Math.Clamp(EmergencyTemp, 70, 105);
        EmergencyReleaseTemp = Math.Clamp(EmergencyReleaseTemp, 50, EmergencyTemp - 5);
        return this;
    }
}

public sealed record PortOption(string Key, string Label, ushort CommandPort, ushort DataPort)
{
    public static readonly PortOption[] All =
    {
        new("0x662/0x666", "0x662 / 0x666  AMD",  0x666, 0x662),
        new("0x62/0x66",   "0x62 / 0x66  Intel",  0x66,  0x62),
        new("0x68/0x6C",   "0x68 / 0x6C",         0x6C,  0x68),
    };

    public static PortOption Default => All[0];
    public static PortOption? Find(string key) => All.FirstOrDefault(p => p.Key == key);
    public override string ToString() => Label;
}
