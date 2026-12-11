using Microsoft.Win32;

namespace FanControl;

/// <summary>
/// The "System information" the vendor EC tool shows (CPU name, BIOS version), read from the
/// registry copy of SMBIOS so no WMI / System.Management dependency is needed.
/// The EC version comes from EC registers 0x00 / 0x01 when connecting.
/// </summary>
internal static class SystemInfo
{
    private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";

    public static string Cpu { get; } =
        Read(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") ?? "—";

    public static string Model { get; } = Join(Read(BiosKey, "SystemManufacturer"), Read(BiosKey, "SystemProductName"));

    public static string Bios { get; } = Join(Read(BiosKey, "BIOSVersion"),
        Read(BiosKey, "BIOSReleaseDate") is { } d ? $"({d})" : null);

    private static string? Read(string key, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            return k?.GetValue(name) is string s && s.Trim() is { Length: > 0 } t ? t : null;
        }
        catch { return null; }
    }

    private static string Join(string? a, string? b)
    {
        var s = string.Join(" ", new[] { a, b }.Where(x => !string.IsNullOrEmpty(x)));
        return s.Length > 0 ? s : "—";
    }
}
