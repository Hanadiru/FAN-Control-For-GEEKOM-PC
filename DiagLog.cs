using System.Globalization;
using System.IO;
using System.Text;

namespace FanControl;

/// <summary>
/// Optional CSV log of every control tick: what the app measured, what it asked the EC for, and
/// what the EC reports back (flag / duty / rpm). Used to check that the fans really follow.
///
/// One file per day (fanlog-yyyyMMdd.csv) in "logs" next to the exe (falls back to
/// %APPDATA%\GeekomFanControl\logs). Only the last <see cref="KeepDays"/> days are kept.
/// Lines are buffered in memory and written every <see cref="FlushInterval"/> instead of every
/// second, so the disk sees a few small writes per minute (about 10 MB per day in total).
/// </summary>
internal sealed class DiagLog : IDisposable
{
    public const int KeepDays = 3;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(30);

    private static readonly string Header =
        "time,profile,hysteresis,average_seconds," +
        string.Join(",", EcRegisters.Temperatures.Select(s => $"temp_{s.Name}")) +
        ",control_temp,average_temp,curve_ref_temp,emergency," +
        "fan1_requested,fan1_ec_flag,fan1_ec_duty,fan1_rpm,fan1_target_rpm," +
        "fan2_requested,fan2_ec_flag,fan2_ec_duty,fan2_rpm,fan2_target_rpm";

    private readonly string _dir, _base;
    private StreamWriter _w;
    private DateTime _day;
    private DateTime _lastFlush = DateTime.UtcNow;
    private readonly StringBuilder _sb = new(256);

    public string Path { get; private set; }

    private DiagLog(string baseDir, string dir, StreamWriter w, string path, DateTime day)
    {
        _base = baseDir; _dir = dir; _w = w; Path = path; _day = day;
    }

    public static DiagLog? Open(out string? error)
    {
        error = null;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var (baseDir, dir) in new[]
        {
            (AppContext.BaseDirectory, System.IO.Path.Combine(AppContext.BaseDirectory, "logs")),
            (appData, System.IO.Path.Combine(appData, "GeekomFanControl", "logs")),
        })
        {
            try
            {
                // the %APPDATA% fallback is user-writable: SafeFile refuses junctions / links planted there
                SafeFile.CreateDirectory(baseDir, dir);
                var today = DateTime.Now.Date;
                var (w, path) = OpenDay(baseDir, dir, today);
                Cleanup(baseDir, dir, today);
                return new DiagLog(baseDir, dir, w, path, today);
            }
            catch (Exception ex) { error = ex.Message; }
        }
        return null;
    }

    /// <summary>Opens (appends to) the file for that day; a file with an older column layout gets a new name.</summary>
    private static (StreamWriter, string) OpenDay(string baseDir, string dir, DateTime day)
    {
        for (int n = 1; ; n++)
        {
            var name = n == 1 ? $"fanlog-{day:yyyyMMdd}.csv" : $"fanlog-{day:yyyyMMdd}-{n}.csv";
            var path = System.IO.Path.Combine(dir, name);
            bool exists = File.Exists(path) && new FileInfo(path).Length > 0;
            if (exists)
            {
                string? first;
                using (var fsr = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var r = new StreamReader(fsr, Encoding.UTF8, true)) first = r.ReadLine();
                if (first != Header) continue;   // written by another version: don't mix layouts
            }
            var fs = SafeFile.OpenWrite(baseDir, path, truncate: false, 64 * 1024, FileShare.ReadWrite);
            var w = new StreamWriter(fs, new UTF8Encoding(!exists), 64 * 1024) { AutoFlush = false };
            if (!exists) { w.WriteLine(Header); w.Flush(); }
            return (w, path);
        }
    }

    /// <summary>Deletes fan logs older than the last KeepDays days (today counts as one).</summary>
    private static void Cleanup(string baseDir, string dir, DateTime today)
    {
        var oldest = today.AddDays(-(KeepDays - 1));
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("fanlog-*.csv"))
        {
            try
            {
                // date from the name (fanlog-yyyyMMdd...), else the last write time
                var stamp = f.Name.Length >= 15 &&
                            DateTime.TryParseExact(f.Name.Substring(7, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? d : f.LastWriteTime.Date;
                if (stamp < oldest) SafeFile.DeleteFile(baseDir, f.FullName);
            }
            catch { /* in use or no permission: try again next time */ }
        }
    }

    public void Write(Telemetry t, AppSettings s)
    {
        var nowLocal = DateTime.Now;
        try
        {
            if (nowLocal.Date != _day) RollTo(nowLocal.Date);

            static string V(int? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "";
            var sb = _sb.Clear();
            sb.Append(nowLocal.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
              .Append(s.Profile).Append(',').Append(s.Hysteresis).Append(',').Append(s.AverageSeconds);
            foreach (var v in t.Temps) sb.Append(',').Append(V(v));
            sb.Append(',').Append(V(t.ControlTemp)).Append(',').Append(V(t.AverageTemp)).Append(',')
              .Append(V(t.CurveRefTemp)).Append(',').Append(t.Emergency ? 1 : 0);
            foreach (var f in t.Fans)
                sb.Append(',').Append(f.Requested.HasValue ? V(f.Requested) : "auto")
                  .Append(',').Append(V(f.ManualFlag)).Append(',').Append(V(f.Duty))
                  .Append(',').Append(V(f.Rpm)).Append(',').Append(V(f.TargetRpm));
            _w.WriteLine(sb);

            var now = DateTime.UtcNow;
            if (now - _lastFlush >= FlushInterval) { _w.Flush(); _lastFlush = now; }
        }
        catch { /* disk full etc.: drop the line */ }
    }

    private void RollTo(DateTime day)
    {
        try { _w.Dispose(); } catch { }
        var (w, path) = OpenDay(_base, _dir, day);
        _w = w; Path = path; _day = day;
        Cleanup(_base, _dir, day);
    }

    /// <summary>Writes buffered lines now (before sleep, or when the user opens the folder).</summary>
    public void Flush() { try { _w.Flush(); _lastFlush = DateTime.UtcNow; } catch { } }

    public void Dispose() { try { _w.Dispose(); } catch { } }
}
