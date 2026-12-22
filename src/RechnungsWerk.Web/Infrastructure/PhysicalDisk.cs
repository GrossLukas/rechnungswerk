using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace RechnungsWerk.Web.Infrastructure;

/// <summary>
/// Sagt, ob zwei Laufwerke dieselbe Festplatte sind. Der Buchstabe allein genügt nicht: C: und D: sind oft nur zwei Bereiche
/// einer einzigen Platte – geht sie kaputt, ist beides weg.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class PhysicalDisk
{
    /// <param name="first">Wurzel des einen Pfads, z. B. <c>C:\</c>.</param>
    /// <param name="second">Wurzel des anderen.</param>
    public static bool IsShared(string? first, string? second) =>
        first is not null && second is not null
        && (string.Equals(first, second, StringComparison.OrdinalIgnoreCase) || (NumberOf(first) is { } disk && disk == NumberOf(second)));

    /// <summary>Art und Nummer der Platte hinter dem Buchstaben; <c>null</c> bei Netzlaufwerken und wenn das Laufwerk fehlt.</summary>
    internal static (uint Type, uint Number)? NumberOf(string root)
    {
        if (root.Length != 3 || root[1] != ':')
        {
            return null;
        }

        // Ohne Lese- und Schreibrecht geöffnet: Für die Nummer reicht das, und Administratorrechte braucht es so nicht.
        using var volume = CreateFile($@"\\.\{root[..2]}", 0, ShareReadAndWrite, 0, OpenExisting, 0, 0);
        return !volume.IsInvalid && DeviceIoControl(volume, GetDeviceNumber, 0, 0, out var device, Marshal.SizeOf<DeviceNumber>(), out _, 0)
            ? (device.Type, device.Number)
            : null;
    }

    private const uint ShareReadAndWrite = 0x3;
    private const uint OpenExisting = 3;
    private const uint GetDeviceNumber = 0x002D1080;

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceNumber
    {
        public uint Type;
        public uint Number;
        public uint Partition;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize, out DeviceNumber output, int outputSize, out int returned, IntPtr overlapped);
}
