using System.Runtime.InteropServices;

namespace Lotus.Player.Interop;

/// <summary>Subconjunto da API C do libmpv (client.h, API 2.x) que o player usa.</summary>
internal static unsafe partial class Mpv
{
    private const string Lib = "libmpv-2.dll";

    public const int FormatFlag = 3, FormatInt64 = 4, FormatDouble = 5;

    public enum EventId
    {
        None = 0, Shutdown = 1, LogMessage = 2, StartFile = 6, EndFile = 7, FileLoaded = 8,
        Idle = 11, ClientMessage = 16, VideoReconfig = 17, Seek = 20, PlaybackRestart = 21, PropertyChange = 22, Hook = 25,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Event { public EventId Id; public int Error; public ulong ReplyUserdata; public nint Data; }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventProperty { public nint Name; public int Format; public nint Data; }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventLogMessage { public nint Prefix; public nint Level; public nint Text; public int LogLevel; }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventClientMessage { public int NumArgs; public nint Args; }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventHook { public nint Name; public ulong Id; }

    [LibraryImport(Lib, EntryPoint = "mpv_hook_add", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int HookAdd(nint h, ulong userdata, string name, int priority);

    [LibraryImport(Lib, EntryPoint = "mpv_hook_continue")] public static partial int HookContinue(nint h, ulong id);

    [LibraryImport(Lib, EntryPoint = "mpv_create")] public static partial nint Create();
    [LibraryImport(Lib, EntryPoint = "mpv_initialize")] public static partial int Initialize(nint h);
    [LibraryImport(Lib, EntryPoint = "mpv_terminate_destroy")] public static partial void TerminateDestroy(nint h);
    [LibraryImport(Lib, EntryPoint = "mpv_wakeup")] public static partial void Wakeup(nint h);
    [LibraryImport(Lib, EntryPoint = "mpv_free")] public static partial void Free(nint data);
    [LibraryImport(Lib, EntryPoint = "mpv_error_string")] public static partial nint ErrorString(int error);
    [LibraryImport(Lib, EntryPoint = "mpv_wait_event")] public static partial Event* WaitEvent(nint h, double timeout);

    [LibraryImport(Lib, EntryPoint = "mpv_set_option_string", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetOptionString(nint h, string name, string value);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property_string", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetPropertyString(nint h, string name, string value);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property_string", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint GetPropertyString(nint h, string name);

    [LibraryImport(Lib, EntryPoint = "mpv_get_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int GetProperty(nint h, string name, int format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_set_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int SetProperty(nint h, string name, int format, void* data);

    [LibraryImport(Lib, EntryPoint = "mpv_observe_property", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ObserveProperty(nint h, ulong userdata, string name, int format);

    [LibraryImport(Lib, EntryPoint = "mpv_request_log_messages", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int RequestLogMessages(nint h, string minLevel);

    [LibraryImport(Lib, EntryPoint = "mpv_command_async")]
    private static partial int CommandAsync(nint h, ulong userdata, nint* args);

    [LibraryImport(Lib, EntryPoint = "mpv_command")]
    private static partial int CommandSync(nint h, nint* args);

    /// <summary>Roda um comando sem passar por parser de string (caminhos com \ e aspas ficam intactos).</summary>
    public static int Command(nint h, bool async, params string[] args)
    {
        var ptrs = stackalloc nint[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            ptrs[args.Length] = 0;
            return async ? CommandAsync(h, 0, ptrs) : CommandSync(h, ptrs);
        }
        finally
        {
            for (int i = 0; i < args.Length; i++) Marshal.FreeCoTaskMem(ptrs[i]);
        }
    }

    public static string? Utf8(nint p) => p == 0 ? null : Marshal.PtrToStringUTF8(p);
}
