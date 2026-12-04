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

    /// <summary>
    /// Uso da GPU NVIDIA (0-100) e nome, via NVML (vem com o driver). null sem placa/driver NVIDIA.
    /// ponytail: so a GPU 0; multi-GPU NVIDIA fica para quando aparecer.
    /// </summary>
    public static (int Util, string Name)? NvidiaLoad()
    {
        try
        {
            if (nvmlInit_v2() != 0) return null;
            try
            {
                if (nvmlDeviceGetHandleByIndex_v2(0, out var dev) != 0 || nvmlDeviceGetUtilizationRates(dev, out var u) != 0) return null;
                var name = stackalloc byte[96];
                var n = nvmlDeviceGetName(dev, name, 96) == 0 ? Marshal.PtrToStringUTF8((nint)name) ?? "" : "";
                return ((int)u.Gpu, n);
            }
            finally { nvmlShutdown(); }
        }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization { public uint Gpu, Memory; }

    [LibraryImport("nvml.dll")] private static partial int nvmlInit_v2();
    [LibraryImport("nvml.dll")] private static partial int nvmlShutdown();
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetUtilizationRates(nint device, out NvmlUtilization u);
    [LibraryImport("nvml.dll")] private static partial int nvmlDeviceGetName(nint device, byte* name, uint length);

    /// <summary>
    /// G-SYNC/VRR pedido e possivel no monitor da janela, via NVAPI (vem com o driver). null sem NVIDIA.
    /// ponytail: so informa; o Planner continua pela cadencia do Hz fixo, porque em janela o VRR
    /// costuma estar inativo. Usar no plano quando houver re-plano ao entrar em tela cheia.
    /// </summary>
    public static bool? Vrr(nint hwnd)
    {
        var mi = new MonitorInfoEx { Size = (uint)sizeof(MonitorInfoEx) };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, 2), ref mi)) return null;
        try
        {
            // IDs de nvapi_interface.h (github.com/NVIDIA/nvapi)
            var init = (delegate* unmanaged<int>)nvapi_QueryInterface(0x0150E828);
            var byName = (delegate* unmanaged<byte*, uint*, int>)nvapi_QueryInterface(0xAE457190);
            var vrrInfo = (delegate* unmanaged<uint, uint*, int>)nvapi_QueryInterface(0xDF8FDA57);
            if (init == null || byName == null || vrrInfo == null || init() != 0) return null;
            var name = System.Text.Encoding.ASCII.GetBytes(new string(mi.Device) + "\0");
            uint id;
            fixed (byte* n = name) if (byName(n, &id) != 0) return null;
            var info = stackalloc uint[6];  // NV_GET_VRR_INFO_V1: version, flags, reservedEx[4]
            new Span<uint>(info, 6).Clear();
            info[0] = 24 | (1 << 16);
            if (vrrInfo(id, info) != 0) return null;
            return (info[1] & 0b110) == 0b110;  // bIsVRRPossible e bIsVRRRequested
        }
        catch (DllNotFoundException) { return null; }
    }

    [LibraryImport("nvapi64.dll")] private static partial nint nvapi_QueryInterface(uint id);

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
