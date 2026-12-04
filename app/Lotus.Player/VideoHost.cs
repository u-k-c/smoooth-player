using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Lotus.Player;

/// <summary>Janela Win32 filha onde o mpv desenha (opcao wid). O mpv cria a propria superficie D3D11 dentro dela.</summary>
public sealed partial class VideoHost : HwndHost
{
    public event Action? HandleCreated;

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
        var h = CreateWindowExW(0, "static", "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            0, 0, 1, 1, parent.Handle, 0, 0, 0);
        if (h == 0) throw new InvalidOperationException($"CreateWindowEx falhou: {Marshal.GetLastPInvokeError()}");
        Dispatcher.BeginInvoke(() => HandleCreated?.Invoke());  // Handle ja vale h quando isto roda
        return new HandleRef(this, h);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(int exStyle, string cls, string name, int style,
        int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);
}
