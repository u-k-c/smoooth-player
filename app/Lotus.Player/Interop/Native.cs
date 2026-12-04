using System.Runtime.InteropServices;

namespace Lotus.Player;

internal static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out POINT p);

    [LibraryImport("user32.dll")] public static partial nint GetWindowLongPtrW(nint h, int index);
    [LibraryImport("user32.dll")] public static partial nint SetWindowLongPtrW(nint h, int index, nint value);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmSetWindowAttribute(nint h, int attr, ref int value, int size);

    /// <summary>Barra de titulo escura (Windows 10 20H1+ / 11) e cantos arredondados.</summary>
    public static void DarkTitleBar(nint h)
    {
        int on = 1;
        DwmSetWindowAttribute(h, 20, ref on, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = 0x0010_0B0B;                             // COLORREF 0x00BBGGRR = #0B0B10
        DwmSetWindowAttribute(h, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR (Win11)
    }
}
