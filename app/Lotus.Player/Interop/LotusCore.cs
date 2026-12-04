using System.Runtime.InteropServices;

namespace Lotus.Player.Interop;

/// <summary>P/Invoke para native\lotus_core (versao e log). Sem a DLL, o app segue sem log.</summary>
internal static partial class LotusCore
{
    private const string Lib = "lotus_core.dll";
    public enum Level { Debug = 0, Info = 1, Warn = 2, Error = 3 }

    [LibraryImport(Lib, EntryPoint = "lotus_version")] private static partial nint VersionNative();
    [LibraryImport(Lib, EntryPoint = "lotus_log_open", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int LogOpenNative(string path);
    [LibraryImport(Lib, EntryPoint = "lotus_log", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void LogNative(int level, string message);
    [LibraryImport(Lib, EntryPoint = "lotus_log_close")] private static partial void LogCloseNative();

    private static bool _ok;

    public static string Version => _ok ? Marshal.PtrToStringUTF8(VersionNative()) ?? "?" : "indisponivel";

    public static void Open(string path)
    {
        try { _ok = LogOpenNative(path) == 0; }
        catch (DllNotFoundException) { _ok = false; }
    }

    public static void Log(Level level, string message)
    {
        if (_ok) LogNative((int)level, message);
    }

    public static void Close()
    {
        if (_ok) LogCloseNative();
        _ok = false;
    }
}
