using System.Runtime.InteropServices;
using System.Windows.Threading;
using Lotus.Player.Interop;

namespace Lotus.Player;

/// <summary>
/// Uma instancia do libmpv desenhando dentro de uma janela Win32 (wid).
/// Eventos do mpv chegam numa thread propria e sao repassados ao Dispatcher da UI.
/// </summary>
public sealed unsafe class MpvPlayer : IDisposable
{
    private nint _h;
    private readonly Thread _events;
    private static readonly string[] Sampled = ["time-pos", "estimated-vf-fps", "container-fps", "frame-drop-count"];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> _latest = new();

    /// <summary>Ultimo valor observado de uma das propriedades em Sampled (NaN se nao houver).</summary>
    public double Latest(string name) => _latest.TryGetValue(name, out var v) ? v : double.NaN;
    private readonly Dispatcher _ui;

    public event Action<string, object?>? PropertyChanged;
    public event Action<string[]>? ClientMessage;
    public event Action? FileLoaded;
    public event Action? Preloaded;  // arquivo aberto, antes de existir decoder; o mpv espera os ouvintes terminarem
    public event Action? SeekStarted, PlaybackRestart;  // chamados na thread de eventos
    public event Action<int>? EndFile;   // 0 = eof, 2 = parado, 4 = erro (mpv_end_file_reason)

    public MpvPlayer(nint wid, Settings s, Dispatcher ui)
    {
        _ui = ui;
        _h = Mpv.Create();
        if (_h == 0) throw new InvalidOperationException("mpv_create falhou");

        void Opt(string k, string v)
        {
            int r = Mpv.SetOptionString(_h, k, v);
            if (r < 0) LotusCore.Log(LotusCore.Level.Warn, $"mpv opcao {k}={v}: {Mpv.Utf8(Mpv.ErrorString(r))}");
        }

        Opt("wid", wid.ToString());
        Opt("config", "no");                 // ignora o mpv.conf do usuario: comportamento previsivel
        Opt("profile", "high-quality");      // upscale ewa_lanczos e deband (faixas em cena escura de streaming)
        Opt("vo", "gpu-next");
        // com config=no o mpv nao tem pasta de cache: sem isto os shaders recompilam (e engasgam) a cada abertura
        Opt("gpu-shader-cache-dir", System.IO.Path.Combine(Settings.Dir, "shaders"));
        Opt("gpu-api", "d3d11");
        // renderiza na GPU do monitor da janela (com iGPU + placa dedicada, a padrao do Windows e a do
        // monitor principal; a outra pagaria uma copia entre placas por quadro e perderia quadros)
        // ponytail: decidido ao abrir; mover a janela para o outro monitor nao troca a GPU
        if (HwProbe.AdapterFor(wid) is { } adapter)
        {
            Opt("d3d11-adapter", adapter);
            LotusCore.Log(LotusCore.Level.Info, $"GPU de video: {adapter}");
        }
        Opt("hwdec", s.HwDec);               // zero-copy d3d11va quando nao ha filtro de CPU
        // o relogio do audio manda: no display-resample o mpv acompanha o vsync medido pela janela, e aqui (janela
        // filha, flip-model, 2 monitores com Hz diferentes) a medida sai errada e o video toca 6x mais rapido,
        // com o audio junto (medido 2026-12-31, 24 fps em 120 Hz). Pelo audio o ritmo nunca depende da tela.
        Opt("video-sync", "audio");
        Opt("interpolation", "no");          // so existe com display-sync; o suavizado de verdade e o RIFE
        // o filtro RIFE e do arquivo atual: sem isto o proximo (outra resolucao) abria dentro do filtro antigo e
        // compilava um engine novo com a janela travada
        Opt("reset-on-next-file", "vf");
        Opt("keep-open", "yes");             // no fim, fica no ultimo quadro em vez de fechar
        Opt("idle", "yes");
        Opt("force-window", "yes");
        Opt("osc", "no");
        Opt("input-default-bindings", "no"); // atalhos sao nossos (Bind abaixo)
        Opt("input-vo-keyboard", "yes");
        Opt("cursor-autohide", "1500");
        Opt("osd-bar", "no");
        Opt("osd-font-size", "36");
        Opt("osd-duration", "900");
        Opt("sub-auto", "fuzzy");
        Opt("slang", s.SubtitleLanguages);
        Opt("alang", s.AudioLanguages);
        Opt("volume-max", "150");
        Opt("volume", s.Volume.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Opt("mute", s.Muted ? "yes" : "no");
        Opt("screenshot-directory", "~~desktop/");
        Opt("demuxer-max-bytes", "150MiB");  // cache moderado: memoria baixa
        Opt("demuxer-max-back-bytes", "50MiB");
        // series: abrir um episodio poe a pasta inteira na playlist (o proximo comeca sozinho) e cada
        // arquivo continua de onde parou, com a faixa de audio e a legenda escolhidas
        Opt("autocreate-playlist", "filter");
        Opt("directory-filter-types", "video");
        Opt("watch-later-dir", System.IO.Path.Combine(Settings.Dir, "retomar"));
        Opt("watch-later-options", "start,aid,sid");

        // diagnostico: LOTUS_MPV_OPTS="ao=null;video-sync=audio" e LOTUS_MPV_LOG=v
        if (Environment.GetEnvironmentVariable("LOTUS_MPV_OPTS") is { Length: > 0 } extra)
            foreach (var kv in extra.Split(';')) if (kv.IndexOf('=') is > 0 and var i) { Opt(kv[..i], kv[(i + 1)..]); _forced[kv[..i]] = kv[(i + 1)..]; }

        Check(Mpv.Initialize(_h), "mpv_initialize");
        Mpv.RequestLogMessages(_h, Environment.GetEnvironmentVariable("LOTUS_MPV_LOG") ?? "warn");

        foreach (var (name, fmt) in new[] {
            ("pause", Mpv.FormatFlag), ("duration", Mpv.FormatDouble), ("volume", Mpv.FormatDouble),
            ("mute", Mpv.FormatFlag), ("idle-active", Mpv.FormatFlag), ("media-title", 1) })
            Mpv.ObserveProperty(_h, 0, name, fmt);
        // alta frequencia: so guarda o ultimo valor; a UI le no proprio ritmo, sem travar o nucleo do mpv
        foreach (var name in Sampled) Mpv.ObserveProperty(_h, 1, name, Mpv.FormatDouble);

        Mpv.HookAdd(_h, 0, "on_preloaded", 0);
        BindKeys();
        _events = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
        _events.Start();
    }

    private void BindKeys()
    {
        // tecla -> comando do mpv. "script-message lotus ..." vira ClientMessage para a UI.
        (string key, string cmd)[] binds =
        [
            ("SPACE", "cycle pause"), ("k", "cycle pause"),
            // clique no video: pausa (depois do intervalo de duplo clique) ou, com duplo clique, tela cheia; quem decide e o MainWindow
            ("MBTN_LEFT", "script-message lotus click"), ("MBTN_LEFT_DBL", "script-message lotus dblclick"),
            ("f", "script-message lotus fullscreen"), ("ENTER", "script-message lotus fullscreen"),
            ("ESC", "script-message lotus exit-fullscreen"),
            ("RIGHT", "seek 5 exact"), ("LEFT", "seek -5 exact"), ("Shift+RIGHT", "seek 1 exact"), ("Shift+LEFT", "seek -1 exact"),
            ("Ctrl+RIGHT", "seek 30 exact"), ("Ctrl+LEFT", "seek -30 exact"), ("l", "seek 10 exact"), ("j", "seek -10 exact"),
            (".", "frame-step"), (",", "frame-back-step"),
            ("UP", "add volume 5"), ("DOWN", "add volume -5"), ("WHEEL_UP", "add volume 5"), ("WHEEL_DOWN", "add volume -5"),
            ("m", "cycle mute"), ("s", "cycle sub"), ("Shift+s", "cycle sub down"), ("v", "cycle sub-visibility"),
            ("a", "script-message lotus audio"), ("HOME", "seek 0 absolute"), ("o", "script-message lotus open"),
            ("Ctrl+o", "script-message lotus open"), ("i", "script-message lotus stats"),
            ("PGUP", "playlist-prev"), ("PGDWN", "playlist-next"), ("F12", "screenshot"),
            ("[", "add speed -0.25"), ("]", "add speed 0.25"), ("BS", "set speed 1"),
            ("MBTN_FORWARD", "seek 5 exact"), ("MBTN_BACK", "seek -5 exact"),
            ("F1", "script-message lotus interp"), ("t", "script-message lotus interp"),
            ("p", "script-message lotus settings"),
        ];
        foreach (var (key, cmd) in binds) Mpv.Command(_h, false, "keybind", key, cmd);
    }

    private void EventLoop()
    {
        var h = _h;
        while (true)
        {
            var ev = Mpv.WaitEvent(h, -1);
            switch (ev->Id)
            {
                case Mpv.EventId.Shutdown:
                    return;
                case Mpv.EventId.PropertyChange:
                    var p = (Mpv.EventProperty*)ev->Data;
                    var name = Mpv.Utf8(p->Name)!;
                    if (ev->ReplyUserdata == 1)
                    {
                        _latest[name] = p->Format == Mpv.FormatDouble ? *(double*)p->Data : double.NaN;
                        break;
                    }
                    object? value = p->Format switch
                    {
                        Mpv.FormatFlag => *(int*)p->Data != 0,
                        Mpv.FormatDouble => *(double*)p->Data,
                        1 => Mpv.Utf8(*(nint*)p->Data),
                        _ => null,
                    };
                    _ui.BeginInvoke(() => PropertyChanged?.Invoke(name, value));
                    break;
                case Mpv.EventId.ClientMessage:
                    var m = (Mpv.EventClientMessage*)ev->Data;
                    var args = new string[m->NumArgs];
                    for (int i = 0; i < args.Length; i++) args[i] = Mpv.Utf8(((nint*)m->Args)[i]) ?? "";
                    _ui.BeginInvoke(() => ClientMessage?.Invoke(args));
                    break;
                case Mpv.EventId.Seek:
                    SeekStarted?.Invoke();
                    break;
                case Mpv.EventId.PlaybackRestart:  // primeiro quadro e audio prontos depois de abrir ou pular
                    PlaybackRestart?.Invoke();
                    break;
                case Mpv.EventId.Hook:
                    ulong hook = ((Mpv.EventHook*)ev->Data)->Id;
                    _ui.BeginInvoke(() =>
                    {
                        try { Preloaded?.Invoke(); }
                        finally { if (_h != 0) Mpv.HookContinue(_h, hook); }
                    });
                    break;
                case Mpv.EventId.FileLoaded:
                    _ui.BeginInvoke(() => FileLoaded?.Invoke());
                    break;
                case Mpv.EventId.EndFile:
                    int reason = *(int*)ev->Data;  // mpv_event_end_file.reason e o 1o campo
                    _ui.BeginInvoke(() => EndFile?.Invoke(reason));
                    break;
                case Mpv.EventId.LogMessage:
                    var l = (Mpv.EventLogMessage*)ev->Data;
                    var level = l->LogLevel <= 20 ? LotusCore.Level.Error : LotusCore.Level.Warn;
                    LotusCore.Log(level, $"mpv[{Mpv.Utf8(l->Prefix)}] {Mpv.Utf8(l->Text)?.TrimEnd()}");
                    break;
            }
        }
    }

    // ------------------------------------------------------------------ comandos
    public void Load(string path, bool append = false) =>
        Command("loadfile", path, append ? "append-play" : "replace");
    public void AddSubtitle(string path) => Command("sub-add", path, "select");
    public void Command(params string[] args) => Mpv.Command(_h, true, args);
    /// <summary>So volta depois de o comando valer (usado no gancho de abertura, antes de o mpv seguir).</summary>
    public void CommandNow(params string[] args) => Mpv.Command(_h, false, args);
    public void Keypress(string key) => Mpv.Command(_h, true, "keypress", key);
    public void ShowText(string text, int ms = 900) => Command("show-text", text, ms.ToString());

    private readonly Dictionary<string, string> _forced = [];  // LOTUS_MPV_OPTS vence o que o app muda em tempo de execucao
    public void SetString(string name, string value) => Mpv.SetPropertyString(_h, name, _forced.GetValueOrDefault(name, value));

    public void SetDouble(string name, double value) => Mpv.SetProperty(_h, name, Mpv.FormatDouble, &value);

    public double GetDouble(string name)
    {
        double v = double.NaN;
        return Mpv.GetProperty(_h, name, Mpv.FormatDouble, &v) >= 0 ? v : double.NaN;
    }

    public long GetLong(string name)
    {
        long v = -1;
        return Mpv.GetProperty(_h, name, Mpv.FormatInt64, &v) >= 0 ? v : -1;
    }

    public string? GetString(string name)
    {
        var p = Mpv.GetPropertyString(_h, name);
        if (p == 0) return null;
        try { return Marshal.PtrToStringUTF8(p); } finally { Mpv.Free(p); }
    }

    private static void Check(int r, string what)
    {
        if (r < 0) throw new InvalidOperationException($"{what}: {Mpv.Utf8(Mpv.ErrorString(r))}");
    }

    public void Dispose()
    {
        var h = _h;
        if (h == 0) return;
        Mpv.Command(h, false, "quit");   // a thread de eventos recebe SHUTDOWN e sai
        _events.Join(3000);
        _h = 0;
        Mpv.TerminateDestroy(h);
    }
}
