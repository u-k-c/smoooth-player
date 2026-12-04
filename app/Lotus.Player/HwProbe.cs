using System.Runtime.InteropServices;

namespace Lotus.Player;

/// <summary>Perguntas rapidas sobre o hardware, sem dependencias (user32/kernel32).</summary>
public static unsafe partial class HwProbe
{
    /// <summary>
    /// Nome da GPU que liga o monitor onde a janela esta (ex.: "NVIDIA GeForce RTX 5060 Ti").
    /// Renderizar em outra GPU obriga o Windows a copiar cada quadro entre placas, e isso perde quadros.
    /// </summary>
    public static string? AdapterFor(nint hwnd)
    {
        var mi = new MonitorInfoEx { Size = (uint)sizeof(MonitorInfoEx) };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi)) return null;
        var monitor = new string(mi.Device);
        var dd = new DisplayDevice { Cb = (uint)sizeof(DisplayDevice) };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref dd, 0); i++)
            if (new string(dd.DeviceName) == monitor) return new string(dd.DeviceString);
        return null;
    }

    /// <summary>Notebook fora da tomada.</summary>
    public static bool OnBattery() => GetSystemPowerStatus(out var s) && s.ACLineStatus == 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfoEx
    {
        public uint Size;
        public fixed int Monitor[4];
        public fixed int Work[4];
        public uint Flags;
        public fixed char Device[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayDevice
    {
        public uint Cb;
        public fixed char DeviceName[32];
        public fixed char DeviceString[128];
        public uint StateFlags;
        public fixed char DeviceID[128];
        public fixed char DeviceKey[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfoEx info);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice dd, uint flags);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out PowerStatus status);
}
