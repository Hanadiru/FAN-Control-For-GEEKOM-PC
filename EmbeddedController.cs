using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace FanControl;

/// <summary>P/Invoke for inpoutx64.dll (same driver EC_Assistant.exe uses).</summary>
internal static class InpOut
{
    private const string Dll = "inpoutx64.dll";
    private const uint LoadWithAlteredSearchPath = 0x8;
    private static IntPtr _handle;

    public static string DllPath => Path.Combine(AppContext.BaseDirectory, Dll);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

    /// <summary>
    /// Loads inpoutx64.dll explicitly from the exe folder (not via the DLL search path) and
    /// routes the DllImports below to that handle. Returns an error message or null.
    /// </summary>
    public static string? Load()
    {
        if (_handle != IntPtr.Zero) return null;
        string path = DllPath;
        if (!File.Exists(path))
            return Loc.F("inpoutx64.dll が見つかりません:\n{0}", path);

        IntPtr h = LoadLibraryExW(path, IntPtr.Zero, LoadWithAlteredSearchPath);
        if (h == IntPtr.Zero)
        {
            int err = Marshal.GetLastPInvokeError();
            return Loc.F("inpoutx64.dll の読み込みに失敗しました（Win32 エラー {0}: {1}）\n{2}", err, new System.ComponentModel.Win32Exception(err).Message, path);
        }
        _handle = h;
        NativeLibrary.SetDllImportResolver(typeof(InpOut).Assembly,
            (name, _, _) => string.Equals(name, Dll, StringComparison.OrdinalIgnoreCase) ? _handle : IntPtr.Zero);
        return null;
    }

    [DllImport(Dll)] public static extern uint IsInpOutDriverOpen();
    [DllImport(Dll)] public static extern void Out32(short portAddress, short data);
    [DllImport(Dll)] public static extern short Inp32(short portAddress);
}

/// <summary>
/// EC register map, recovered from EC_Assistant.exe (GEEKOM / MADIGI EC debug tool).
/// </summary>
public static class EcRegisters
{
    public const byte VersionMajor = 0x00;
    public const byte VersionMinor = 0x01;

    public static readonly (string Name, byte Register)[] Temperatures =
    {
        // short names (they fit the compact sensor tiles); the tile tooltips explain each one
        ("CPU DTS", 0x79),
        ("基板",    0x72),   // vendor tool: "board Temp"
        ("周囲",    0x73),   // "Env. Temp"
        ("充電",    0x76),   // "Chg. Temp"
        ("PD",      0x77),
        ("電池",    0x78),
    };

    public static readonly FanRegisters[] Fans =
    {
        //            name   manual duty  rpmHi rpmLo tgtHi tgtLo
        new("FAN1", 0xA0, 0xA1, 0x9A, 0x9B, 0xBB, 0xBC),
        new("FAN2", 0xA2, 0xA3, 0x9C, 0x9D, 0xBD, 0xBE),
    };
}

/// <param name="ManualFlag">1 = manual duty control, 0 = EC automatic control</param>
/// <param name="Duty">Duty in percent (0-100), used while ManualFlag = 1</param>
public sealed record FanRegisters(string Name, byte ManualFlag, byte Duty,
                                  byte RpmHi, byte RpmLo, byte TargetHi, byte TargetLo);

/// <summary>
/// ACPI-style EC access over a command/status port and a data port
/// (0x666/0x662 on AMD GEEKOM boards, 0x66/0x62 on Intel).
/// </summary>
public sealed class EmbeddedController : IDisposable
{
    private const byte CmdRead = 0x80;
    private const byte CmdWrite = 0x81;
    private const byte StatusObf = 0x01; // output buffer full
    private const byte StatusIbf = 0x02; // input buffer full
    private static readonly long TimeoutTicks = Stopwatch.Frequency / 20; // 50 ms

    private readonly object _lock = new();
    private readonly Mutex? _globalEcMutex;

    public ushort CommandPort { get; }
    public ushort DataPort { get; }

    public EmbeddedController(ushort commandPort, ushort dataPort)
    {
        CommandPort = commandPort;
        DataPort = dataPort;
        // Same mutex name LibreHardwareMonitor / HWiNFO etc. use to serialize EC access between tools.
        try { _globalEcMutex = new Mutex(false, @"Global\Access_EC"); }
        catch { _globalEcMutex = null; }
    }

    /// <summary>Loads inpoutx64 and opens (installing if needed) its kernel driver. Returns an error message or null.</summary>
    public static string? OpenDriver()
    {
        try
        {
            var loadError = InpOut.Load();
            if (loadError != null) return loadError;
            return InpOut.IsInpOutDriverOpen() != 0
                ? null
                : Loc.T("inpoutx64 ドライバを開けませんでした（管理者として実行しているか確認してください）。");
        }
        catch (Exception ex)
        {
            return Loc.F("ドライバ初期化エラー: {0}", ex.Message);
        }
    }

    private static byte In(ushort port) => (byte)(InpOut.Inp32(unchecked((short)port)) & 0xFF);
    private static void Out(ushort port, byte value) => InpOut.Out32(unchecked((short)port), value);

    private byte Status => In(CommandPort);

    private bool WaitIbfClear()
    {
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetTimestamp() - start < TimeoutTicks)
        {
            if ((Status & StatusIbf) == 0) return true;
            Thread.Yield();
        }
        return false;
    }

    private bool WaitObfSet()
    {
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetTimestamp() - start < TimeoutTicks)
        {
            if ((Status & StatusObf) != 0) return true;
            Thread.Yield();
        }
        return false;
    }

    private bool EnterGlobal()
    {
        if (_globalEcMutex == null) return true;
        try { return _globalEcMutex.WaitOne(200); }
        catch (AbandonedMutexException) { return true; }
    }

    private void ExitGlobal()
    {
        try { _globalEcMutex?.ReleaseMutex(); } catch { /* not owned */ }
    }

    public bool TryRead(byte register, out byte value)
    {
        value = 0;
        lock (_lock)
        {
            if (!EnterGlobal()) return false;
            try
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if ((Status & StatusObf) != 0) _ = In(DataPort); // drop stale byte
                    if (!WaitIbfClear()) continue;
                    Out(CommandPort, CmdRead);
                    if (!WaitIbfClear()) continue;
                    Out(DataPort, register);
                    if (!WaitObfSet()) continue;
                    value = In(DataPort);
                    return true;
                }
                return false;
            }
            finally { ExitGlobal(); }
        }
    }

    public bool TryWrite(byte register, byte value)
    {
        lock (_lock)
        {
            if (!EnterGlobal()) return false;
            try
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (!WaitIbfClear()) continue;
                    Out(CommandPort, CmdWrite);
                    if (!WaitIbfClear()) continue;
                    Out(DataPort, register);
                    if (!WaitIbfClear()) continue;
                    Out(DataPort, value);
                    if (!WaitIbfClear()) continue;
                    return true;
                }
                return false;
            }
            finally { ExitGlobal(); }
        }
    }

    /// <summary>Reads a big-endian 16-bit value (hi register, lo register), as EC_Assistant does for RPM.</summary>
    public bool TryReadWord(byte hi, byte lo, out ushort value)
    {
        value = 0;
        if (!TryRead(hi, out byte h) || !TryRead(lo, out byte l)) return false;
        value = (ushort)((h << 8) | l);
        return true;
    }

    public void Dispose() => _globalEcMutex?.Dispose();
}
