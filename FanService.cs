namespace FanControl;

/// <summary>Immutable copy of what the UI wants; handed to the worker thread.</summary>
public sealed record ControlSnapshot(
    Profile Profile,
    FanMode[] Modes,
    int[] ManualDuty,
    CurvePoint[] Curve,
    CurvePoint[] SilentCurve,
    CurvePoint[] PerformanceCurve,
    int CurveSensor,
    int Hysteresis,
    int AverageSeconds,
    int EmergencyTemp,
    int EmergencyReleaseTemp)
{
    public static ControlSnapshot From(AppSettings s) => new(
        s.Profile,
        s.Fans.Select(f => f.Mode).ToArray(),
        s.Fans.Select(f => f.ManualDuty).ToArray(),
        s.Curve.Select(p => p.Clone()).ToArray(),
        s.SilentCurve!.Select(p => p.Clone()).ToArray(),
        s.PerformanceCurve!.Select(p => p.Clone()).ToArray(),
        s.CurveSensor,
        s.Hysteresis,
        s.AverageSeconds,
        s.EmergencyTemp,
        s.EmergencyReleaseTemp);
}

/// <summary>Time-window moving average of the control temperature.</summary>
public sealed class TempAverage
{
    private readonly Queue<(DateTime At, int Value)> _samples = new();

    /// <summary>Adds a reading and returns the rounded average over the window (null if no reading).</summary>
    public int? Add(int? value, DateTime now, TimeSpan window)
    {
        if (value is not int v) { _samples.Clear(); return null; }   // sensor lost: start over
        if (window <= TimeSpan.Zero) { _samples.Clear(); return v; }
        _samples.Enqueue((now, v));
        while (_samples.Count > 1 && now - _samples.Peek().At >= window) _samples.Dequeue();
        return (int)Math.Round(_samples.Average(s => s.Value), MidpointRounding.AwayFromZero);
    }
}

public sealed class FanTelemetry
{
    public int? Rpm;
    public int? TargetRpm;
    public int? ManualFlag;   // read back from EC
    public int? Duty;         // read back from EC
    public int? Requested;    // what this app is asking for (null = EC auto)
}

public sealed class Telemetry
{
    public bool Ok;
    public int? AverageTemp;  // control temperature averaged over AverageSeconds
    public int? CurveRefTemp; // average after hysteresis, used to evaluate the curve
    public string? Error;
    public int?[] Temps = new int?[EcRegisters.Temperatures.Length];
    public FanTelemetry[] Fans = { new(), new() };
    public int? ControlTemp;
    public bool Emergency;
}

/// <summary>
/// Owns all EC traffic: polls sensors once per second and enforces the requested fan state.
/// Runs on its own thread so a slow/unresponsive EC never freezes the UI.
/// </summary>
public sealed class FanService : IDisposable
{
    private static readonly TimeSpan ReassertInterval = TimeSpan.FromSeconds(5);

    private readonly EmbeddedController _ec;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEvent _stop = new(false);
    private Thread? _thread;
    private volatile ControlSnapshot _state;

    private readonly int?[] _lastRequested = new int?[2];  // null = auto
    private readonly DateTime[] _lastWrite = { DateTime.MinValue, DateTime.MinValue };
    private int? _curveRefTemp;
    private readonly TempAverage _average = new();
    private bool _emergency;

    public event Action<Telemetry>? TelemetryUpdated;

    public FanService(EmbeddedController ec, ControlSnapshot initial)
    {
        _ec = ec;
        _state = initial;
    }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "FanService" };
        _thread.Start();
    }

    public void Update(ControlSnapshot snapshot)
    {
        _state = snapshot;
        _wake.Set();
    }

    /// <summary>After resume from sleep the EC may have reset; rewrite immediately.</summary>
    public void ForceReapply()
    {
        for (int i = 0; i < _lastWrite.Length; i++) _lastWrite[i] = DateTime.MinValue;
        _wake.Set();
    }

    private void Run()
    {
        var handles = new WaitHandle[] { _stop, _wake };
        while (true)
        {
            try { Tick(); }
            catch (Exception ex) { TelemetryUpdated?.Invoke(new Telemetry { Ok = false, Error = ex.Message }); }
            if (WaitHandle.WaitAny(handles, 1000) == 0) break;
        }
    }

    private static bool IsValidTemp(int t) => t is > 0 and < 125;

    private void Tick()
    {
        var snap = _state;
        var t = new Telemetry();
        int okReads = 0;

        for (int i = 0; i < EcRegisters.Temperatures.Length; i++)
        {
            if (_ec.TryRead(EcRegisters.Temperatures[i].Register, out byte v)) { okReads++; t.Temps[i] = v; }
        }

        for (int i = 0; i < 2; i++)
        {
            var r = EcRegisters.Fans[i];
            var f = t.Fans[i];
            if (_ec.TryReadWord(r.RpmHi, r.RpmLo, out ushort rpm)) { okReads++; f.Rpm = rpm; }
            if (_ec.TryReadWord(r.TargetHi, r.TargetLo, out ushort tgt)) { okReads++; f.TargetRpm = tgt; }
            if (_ec.TryRead(r.ManualFlag, out byte flag)) { okReads++; f.ManualFlag = flag; }
            if (_ec.TryRead(r.Duty, out byte duty)) { okReads++; f.Duty = duty; }
        }

        if (okReads == 0)
        {
            t.Ok = false;
            t.Error = "EC が応答しません（I/O ポート設定を確認してください）";
            TelemetryUpdated?.Invoke(t);
            return;
        }
        t.Ok = true;

        // --- temperature used for curve / emergency ---
        int? ctrl;
        if (snap.CurveSensor < 0)
        {
            var valid = t.Temps.Where(x => x.HasValue && IsValidTemp(x.Value)).Select(x => x!.Value).ToList();
            ctrl = valid.Count > 0 ? valid.Max() : null;
        }
        else
        {
            var v = t.Temps[snap.CurveSensor];
            ctrl = v.HasValue && IsValidTemp(v.Value) ? v : null;
        }
        t.ControlTemp = ctrl;

        if (ctrl.HasValue && ctrl.Value >= snap.EmergencyTemp) _emergency = true;
        // stay at 100 % until the temperature has come all the way down to the release target
        else if (!ctrl.HasValue || ctrl.Value <= snap.EmergencyReleaseTemp) _emergency = false;
        t.Emergency = _emergency;

        // hysteresis (dead band): the curve only sees a new temperature once it has moved by N degrees
        // (emergency above still uses the raw temperature, so a fast real rise is never ignored)
        // averaging: short spikes (a burst of load) barely move the average, a sustained load still does
        var now0 = DateTime.UtcNow;
        int? avg = _average.Add(ctrl, now0, TimeSpan.FromSeconds(snap.AverageSeconds));
        t.AverageTemp = avg;
        _curveRefTemp = NextReference(_curveRefTemp, avg, snap.Hysteresis);
        t.CurveRefTemp = _curveRefTemp;

        // --- enforce requested state ---
        var now = DateTime.UtcNow;
        for (int i = 0; i < 2; i++)
        {
            var r = EcRegisters.Fans[i];
            var f = t.Fans[i];
            int? requested;
            switch (snap.Profile)
            {
                case Profile.Auto:
                    requested = null;
                    break;
                case Profile.Silent:
                case Profile.Performance:
                    // without a usable temperature hand control back to the EC rather than guess
                    var curve = snap.Profile == Profile.Silent ? snap.SilentCurve : snap.PerformanceCurve;
                    requested = _curveRefTemp.HasValue ? EvaluateCurve(curve, _curveRefTemp.Value) : null;
                    break;
                default:
                    requested = snap.Modes[i] switch
                    {
                        FanMode.Manual => snap.ManualDuty[i],
                        // no usable temperature -> hand control back to the EC rather than guess
                        FanMode.Curve => _curveRefTemp.HasValue ? EvaluateCurve(snap.Curve, _curveRefTemp.Value) : null,
                        _ => null,
                    };
                    break;
            }
            if (_emergency && requested != null) requested = 100;
            f.Requested = requested;

            bool changed = requested != _lastRequested[i];
            bool mismatch = requested == null
                ? f.ManualFlag is not null and not 0
                : f.ManualFlag != 1 || f.Duty != requested;
            bool reassertDue = now - _lastWrite[i] >= ReassertInterval;

            if (changed || (mismatch && reassertDue))
            {
                bool ok = requested == null
                    ? _ec.TryWrite(r.ManualFlag, 0) && _ec.TryWrite(r.Duty, 0)
                    : _ec.TryWrite(r.ManualFlag, 1) && _ec.TryWrite(r.Duty, (byte)requested.Value);
                _lastWrite[i] = now;
                if (ok) _lastRequested[i] = requested;
            }
        }

        TelemetryUpdated?.Invoke(t);
    }

    /// <summary>
    /// Temperature the curve is evaluated at. It only follows the measured temperature once that has
    /// moved at least <paramref name="hysteresis"/> °C away (up or down), so sensor jitter smaller than
    /// that never changes the fan speed. 0 = follow every 1 °C change.
    /// </summary>
    public static int? NextReference(int? previous, int? measured, int hysteresis)
    {
        if (measured is not int m) return null;
        if (previous is not int p) return m;
        return Math.Abs(m - p) >= Math.Max(1, hysteresis) ? m : p;
    }

    public static int EvaluateCurve(IReadOnlyList<CurvePoint> curve, int temp)
    {
        var pts = curve.OrderBy(p => p.Temp).ToArray();
        if (pts.Length == 0) return 100;
        if (temp <= pts[0].Temp) return Math.Clamp(pts[0].Duty, 0, 100);
        for (int i = 1; i < pts.Length; i++)
        {
            if (temp <= pts[i].Temp)
            {
                var a = pts[i - 1]; var b = pts[i];
                if (b.Temp == a.Temp) return Math.Clamp(b.Duty, 0, 100);
                double k = (double)(temp - a.Temp) / (b.Temp - a.Temp);
                return Math.Clamp((int)Math.Round(a.Duty + k * (b.Duty - a.Duty)), 0, 100);
            }
        }
        return Math.Clamp(pts[^1].Duty, 0, 100);
    }

    /// <summary>Stops polling and hands both fans back to EC automatic control.</summary>
    public void StopAndRestoreAuto()
    {
        _stop.Set();
        // may be called from the crash handler on any thread, including this service's own
        if (_thread != null && _thread != Thread.CurrentThread) _thread.Join(3000);
        foreach (var r in EcRegisters.Fans)
        {
            _ec.TryWrite(r.ManualFlag, 0);
            _ec.TryWrite(r.Duty, 0);
        }
    }

    public void Dispose()
    {
        _stop.Set();
        _thread?.Join(3000);
        _wake.Dispose();
        _stop.Dispose();
    }
}
