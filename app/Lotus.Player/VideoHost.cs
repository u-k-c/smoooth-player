using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Lotus.Player;

/// <summary>Janela Win32 filha onde o mpv desenha (opcao wid). O mpv cria a propria superficie D3D11 dentro dela.</summary>
public sealed partial class VideoHost : HwndHost
{
    public event Action? HandleCreated;
    /// <summary>Clique ou duplo clique do mouse no video (true = duplo). O mpv nao recebe o mouse nesta janela filha, entao o app escuta aqui.</summary>
    public event Action<bool>? VideoClick;

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000, SS_NOTIFY = 0x100;  // SS_NOTIFY: sem ele o "static" fica transparente ao mouse
        var h = CreateWindowExW(0, "static", "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS | SS_NOTIFY,
            0, 0, 1, 1, parent.Handle, 0, 0, 0);
        if (h == 0) throw new InvalidOperationException($"CreateWindowEx falhou: {Marshal.GetLastPInvokeError()}");
        Dispatcher.BeginInvoke(() => HandleCreated?.Invoke());  // Handle ja vale h quando isto roda
        return new HandleRef(this, h);
    }

    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONDBLCLK = 0x203;
        if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONDBLCLK) { VideoClick?.Invoke(msg == WM_LBUTTONDBLCLK); handled = true; }
        return 0;
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(int exStyle, string cls, string name, int style,
        int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);
}
