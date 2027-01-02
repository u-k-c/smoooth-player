using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Lotus.Player.Interop;
using Microsoft.Win32;

namespace Lotus.Player;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> SubExts = new(StringComparer.OrdinalIgnoreCase)
        { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".sup", ".idx" };

    private readonly Settings _settings = Settings.Load();
    private readonly StartupArgs _args;
    private readonly ControlsOverlay _bar = new();
    private readonly DispatcherTimer _tick;
    private MpvPlayer? _mpv;

    private bool _paused = true, _idle = true, _fullscreen;
    private Native.POINT _lastCursor;
    private DateTime _lastMove = DateTime.UtcNow;
    private DateTime _lastPreviewSeek;
    private readonly System.Diagnostics.Stopwatch _seekClock = new();  // so no teste de pulos (LOTUS_AUTOTEST_SEEKS)
    private string _seekCmd = "";
    private int _seekStep;
    private WindowState _restoreState;
    private DateTime? _autotestStart;
    private double _startupMs;

    private readonly Interpolation _interp;
    private InterpPlan? _plan;           // plano do video atual quando o filtro esta ligado
    private DateTime _interpSince;
    private bool _interpLive;            // filtro entregando o fps alvo
    private readonly Governor _gov = new();
    private DateTime _lastBenchTry = DateTime.UtcNow;

    public MainWindow(StartupArgs args)
    {
        _args = args;
        _interp = new Interpolation(_settings);  // antes do mpv: ajusta PATH/VSSCRIPT_PATH
        Benchmarker.Load();
        InitializeComponent();
        RestoreBounds_();

        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher);

        SourceInitialized += (_, _) => Native.DarkTitleBar(new WindowInteropHelper(this).Handle);
        Video.HandleCreated += StartMpv;
        Loaded += (_, _) =>
        {
            Video.Visibility = Visibility.Visible;  // cria a janela do video; volta a esconder se ficar ocioso
            _bar.Owner = this;
            WireBar();
        };
        Closing += (_, _) => { SaveResume(); SaveState(); };
        Closed += (_, _) => { _tick.Stop(); Benchmarker.Cancel(); _mpv?.Dispose(); };
        LocationChanged += (_, _) => PlaceBar();
        SizeChanged += (_, _) => PlaceBar();
        StateChanged += (_, _) => { PlaceBar(); MatchRefresh(); };
        Activated += (_, _) => PlaceBar();
        Drop += OnDrop;
        _bar.Drop += OnDrop;
        PreviewKeyDown += OnKey;
    }

    // ------------------------------------------------------------------ mpv
    private void StartMpv()
    {
        _mpv = new MpvPlayer(Video.Handle, _settings, Dispatcher);
        _mpv.PropertyChanged += OnProperty;
        _mpv.ClientMessage += OnClientMessage;
        // com o filtro ja na cadeia antes do primeiro quadro o video comeca direto interpolado. Posto depois, ele parava ~1 s
        // logo apos comecar (o mpv refaz o decoder e o VapourSynth carrega o engine), com engasgo no audio
        _mpv.Preloaded += () => ApplyInterpolation(userToggled: false, preload: true);
        _mpv.FileLoaded += () =>
        {
            Benchmarker.Cancel();
            OpenHint.Text = "ou clique para abrir  ·  Ctrl+O";
            _bar.SetDuration(_mpv.GetDouble("duration"));
            ApplyInterpolation(userToggled: false);
            LotusCore.Log(LotusCore.Level.Info, $"arquivo: {_mpv.GetString("filename")} · inicio {_mpv.GetDouble("time-pos"):0} s · " +
                $"{_mpv.GetLong("playlist-pos") + 1}/{_mpv.GetLong("playlist-count")} da playlist");
            if (_args.AutotestSeconds == 0 && _mpv.GetDouble("time-pos") is > 10 and var start)
                Toast($"Continuando de {TimeSpan.FromSeconds(start):h\\:mm\\:ss} · Home volta ao início");
            if (_args.AutotestSeconds > 0 && _autotestStart is null)
            {
                _autotestStart = DateTime.UtcNow;
                _startupMs = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
            }
        };
        // O pulo exato faz o mpv decodificar desde o keyframe e passar cada quadro pelo filtro so para descarta-lo no alvo:
        // com o RIFE ligado isso eram 0,4 a 0,8 s de inferencia jogada fora. Sem ele nesse trecho o pulo volta a ser imediato.
        int seekGen = 0;
        _mpv.SeekStarted += () => { Interlocked.Increment(ref seekGen); _govGraceUntil = Environment.TickCount64 + 5000; if (_plan is not null) _interp.AbOn = false; };
        _mpv.PlaybackRestart += () =>
        {
            if (_plan is null) return;
            int gen = seekGen;
            Task.Delay(150).ContinueWith(_ =>  // os quadros ja pedidos ao filtro saem sem RIFE: espera eles passarem
            {
                if (gen == seekGen && _plan is not null) _interp.AbOn = _settings.InterpolationEnabled && !_gov.Paused;
            });
        };
        if (Environment.GetEnvironmentVariable("LOTUS_AUTOTEST_SEEKS") is not null)
        {
            _mpv.SeekStarted += () => _seekClock.Restart();
            _mpv.PlaybackRestart += () => LotusCore.Log(LotusCore.Level.Info, $"seek '{_seekCmd}': video e audio prontos em {_seekClock.ElapsedMilliseconds} ms; time-pos {_mpv.GetDouble("time-pos"):F2}");
        }
        _mpv.EndFile += reason =>
        {
            (_plan, _interpLive) = (null, false);  // o filtro sai junto com o arquivo (reset-on-next-file)
            if (reason != 4) return;
            LotusCore.Log(LotusCore.Level.Warn, "nao foi possivel abrir o arquivo");
            // no ocioso o video fica escondido e um aviso do mpv nao apareceria
            OpenHint.Text = "Não foi possível abrir o arquivo · clique para escolher outro";
        };
        _tick.Start();
        if (_args.AutotestSeconds > 0)
        {
            _mpv.SetString("loop-file", "inf");  // testes longos com clipes curtos
            _mpv.SetString("resume-playback", "no");
            _mpv.SetString("autocreate-playlist", "no");
            _mpv.SetString("mute", "yes");  // teste nao faz barulho no PC de quem esta usando
        }
        LotusCore.Log(LotusCore.Level.Info, $"mpv pronto; hwdec={_settings.HwDec}");
        if (_args.Files.Length > 0) LoadFiles(_args.Files);
        else ShowIdle(true);
    }

    private void OnProperty(string name, object? value)
    {
        switch (name)
        {
            case "pause": _paused = value is true; LotusCore.Log(LotusCore.Level.Info, _paused ? "pausou" : "continuou"); _bar.SetPaused(_paused); if (_paused) ShowBar(); break;
            case "duration": _bar.SetDuration(value is double d ? d : 0); break;
            case "volume": if (value is double v) { _bar.SetVolume(v); _settings.Volume = v; } break;
            case "mute":
                _settings.Muted = value is true;
                _bar.SetMuted(_settings.Muted);
                LotusCore.Log(LotusCore.Level.Info, $"mute={_settings.Muted}");
                break;
            case "idle-active": ShowIdle(value is true); break;
            case "media-title":
                var t = value as string;
                Title = string.IsNullOrEmpty(t) ? "KLSH Video Player" : $"{t} — KLSH Video Player";
                _bar.SetTitle(t);
                break;
        }
    }

    private long _lastClickMs, _dblBlockUntil;
    private int _clickToken;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    /// <summary>
    /// Um clique no video pausa; dois seguidos alternam a tela cheia. O mpv so manda o duplo clique se o 2o clique cair
    /// no mesmo lugar e as vezes manda os dois juntos, entao o intervalo e contado aqui: a pausa espera o tempo de
    /// duplo clique do Windows e cai se vier o segundo.
    /// </summary>
    private void VideoClick(bool doubleClick)
    {
        long now = Environment.TickCount64;
        int gap = (int)GetDoubleClickTime();
        if (now < _dblBlockUntil) return;  // a outra metade do mesmo duplo clique
        if (doubleClick || (_lastClickMs != 0 && now - _lastClickMs <= gap))
        {
            _clickToken++;  // cancela a pausa pendente
            _lastClickMs = 0;
            _dblBlockUntil = now + gap;
            SetFullscreen(!_fullscreen);
            return;
        }
        _lastClickMs = now;
        int token = ++_clickToken;
        _ = Task.Delay(gap).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (token != _clickToken || _mpv is null) return;
            _lastClickMs = 0;
            _mpv.Command("cycle", "pause");
        }));
    }

    private void OnClientMessage(string[] a)
    {
        if (a.Length < 2 || a[0] != "lotus") return;
        switch (a[1])
        {
            case "fullscreen": SetFullscreen(!_fullscreen); break;
            case "click": VideoClick(false); break;
            case "dblclick": VideoClick(true); break;
            case "exit-fullscreen": SetFullscreen(false); break;
            case "open": OpenDialog(); break;
            case "stats": _mpv?.Command("script-binding", "stats/display-stats-toggle"); break;
            case "interp": ToggleInterpolation(); break;
            case "settings": OpenSettings(); break;
            case "audio": CycleAudio(); break;
        }
    }

    /// <summary>Proxima faixa de audio, sem passar pelo "nenhuma": no mpv isso deixava o video mudo sem explicacao.</summary>
    private void CycleAudio()
    {
        if (_mpv is null || _idle) return;
        var tracks = Enumerable.Range(0, (int)Math.Max(0, _mpv.GetLong("track-list/count")))
            .Where(i => _mpv.GetString($"track-list/{i}/type") == "audio").ToList();
        if (tracks.Count == 0) { Toast("Este vídeo não tem áudio"); return; }
        int next = tracks.FindIndex(i => _mpv.GetString($"track-list/{i}/selected") == "yes") + 1;
        int t = tracks[next % tracks.Count];
        _govGraceUntil = Environment.TickCount64 + 5000;  // trocar a faixa reposiciona o video e perde quadros
        _mpv.SetString("aid", _mpv.GetString($"track-list/{t}/id")!);
        var name = _mpv.GetString($"track-list/{t}/title") ?? _mpv.GetString($"track-list/{t}/lang");
        Toast($"Áudio {next % tracks.Count + 1}/{tracks.Count}" + (name is null ? "" : $": {name}"));
    }

    // ------------------------------------------------------------------ interpolacao
    private void ToggleInterpolation()
    {
        _settings.InterpolationEnabled = !_settings.InterpolationEnabled;
        if (_plan is not null)
        {
            // filtro ja carregado: so troca o byte do A/B, sem reiniciar nada
            _interp.AbOn = _settings.InterpolationEnabled;
            _gov.Reset();
            Toast(_settings.InterpolationEnabled ? $"Suave: {_plan.Fps} fps" : "Suave desligado (original)");
            _bar.SetInterp(_settings.InterpolationEnabled, _settings.InterpolationEnabled && _interpLive, _plan.Fps);
            return;
        }
        if (!_interp.Available)
        {
            Toast($"Interpolação indisponível: {_interp.RuntimeError}");
            _settings.InterpolationEnabled = false;
        }
        else ApplyInterpolation(userToggled: true);
        _bar.SetInterp(_settings.InterpolationEnabled, _interpLive, null);
    }

    private void ApplyInterpolation(bool userToggled, bool preload = false)
    {
        if (_mpv is null || (_idle && !preload)) return;  // no gancho o aviso de "saiu do ocioso" ainda nao chegou
        var (srcFps, w, h) = VideoInfo(preload);
        var plan = _settings.InterpolationEnabled && _interp.Available
            ? Interpolation.Plan(_settings, srcFps, w, h, _matchedHz is null ? DisplayHz() : _desktopHz)  // o plano olha o Hz do desktop
            : null;
        var file = _mpv.GetString("path") ?? "";
        if (file != _capFile) { _capFile = file; _fpsCap = null; _capRetryMs = 120_000; }  // outro video: recomeca do fps cheio
        if (plan is { On: true } && _fpsCap is { } cap && plan.Fps > cap)
            plan = plan with { Fps = cap, Reason = plan.Reason + $"; reduzido para {cap} fps (GPU ocupada)" };
        // na bateria o RIFE drena a carga em minutos; so liga se o usuario fixou um fps
        if (plan is { On: true } && _settings.InterpTargetFps == 0 && HwProbe.OnBattery())
            plan = plan with { On = false, Reason = "notebook na bateria" };

        if (!userToggled && _plan is not null && plan == _plan) return;  // ja esta no ar (posto antes do primeiro quadro)
        // antes do primeiro quadro so entra o que nao precisa compilar; o resto fica para depois de o video abrir
        if (preload && (plan is not { On: true } || _interp.NeedsWarm(plan, w, h)))
        {
            UseRife(false);  // o decoder ja nasce como o video vai tocar (o anterior podia estar com o filtro)
            return;
        }
        _warmToken++;  // cancela um preparo de engine pendente (outro video ou outra configuracao)

        if (_plan is not null) _mpv.Command("vf", "remove", Interpolation.FilterLabel);
        _plan = null;
        _interpLive = false;
        _gov.Reset();

        if (plan is not { On: true })
        {
            UseRife(false);
            if (userToggled) Toast(plan is null ? "Interpolação desligada" : $"Sem interpolação: {plan.Reason}");
            _bar.SetInterp(_settings.InterpolationEnabled, false, null);
            MatchRefresh();
            return;
        }

        var vf = _interp.Filter(plan);  // grava o interp.json que o preparo do engine tambem le
        if (!_interp.NeedsWarm(plan, w, h)) { StartFilter(plan, vf, preload); return; }

        // engine novo: compila fora do mpv, que segue tocando o video normal (no filtro travava a janela por ~1 min)
        int token = ++_warmToken;
        LotusCore.Log(LotusCore.Level.Info, $"interpolacao: preparando engine {plan.Model} {w}x{h} em segundo plano");
        _mpv.ShowText("Preparando a interpolação (primeira vez neste tamanho, ~1 min). O vídeo segue normal.", 120000);
        _bar.SetInterp(true, false, plan.Fps);
        _ = _interp.WarmAsync(plan, w, h).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (token != _warmToken || _plan is not null || _idle || _mpv is null) return;
            if (t.IsCompletedSuccessfully && t.Result)
            {
                StartFilter(plan, vf);
                _announce = true;  // tira da tela o aviso de preparo
                return;
            }
            Toast("A interpolação não iniciou. Detalhes no log.");  // no filtro falharia igual, travando a janela
            _bar.SetInterp(_settings.InterpolationEnabled, false, null);
        }));
    }

    private int _warmToken;
    private bool _announce;  // avisar na tela quando a interpolacao entrar (so depois de um preparo demorado)

    private double DisplayHz()
    {
        var hz = _mpv!.GetDouble("display-fps");
        // ao abrir o primeiro video o mpv ainda nao sabe o Hz: pergunta ao Windows
        return double.IsFinite(hz) ? hz : HwProbe.Display(new WindowInteropHelper(this).Handle)?.Hz ?? double.NaN;
    }

    /// <summary>fps e tamanho do video. Antes de existir decoder so a lista de faixas sabe.</summary>
    private (double Fps, int W, int H) VideoInfo(bool preload)
    {
        if (!preload) return (_mpv!.GetDouble("container-fps"), (int)_mpv.GetLong("width"), (int)_mpv.GetLong("height"));
        for (int i = 0; i < _mpv!.GetLong("track-list/count"); i++)
            if (_mpv.GetString($"track-list/{i}/type") == "video" && _mpv.GetString($"track-list/{i}/albumart") != "yes")
                return (_mpv.GetDouble($"track-list/{i}/demux-fps"), (int)_mpv.GetLong($"track-list/{i}/demux-w"),
                    (int)_mpv.GetLong($"track-list/{i}/demux-h"));
        return (double.NaN, 0, 0);
    }

    private void StartFilter(InterpPlan plan, string vf, bool preload = false)
    {
        UseRife(true);
        _interp.AbOn = true;
        _announce = false;
        if (preload) _mpv!.CommandNow("vf", "add", vf);
        else _mpv!.Command("vf", "add", vf);
        _plan = plan;
        MatchRefresh();
        _interpSince = DateTime.UtcNow;
        LotusCore.Log(LotusCore.Level.Info, $"interpolacao: RIFE {plan.Model} scale {plan.Scale} -> {plan.Fps} fps ({plan.Reason})");
        _bar.SetInterp(true, false, plan.Fps);
    }

    /// <summary>Ajustes do mpv com e sem o filtro RIFE.</summary>
    private void UseRife(bool on)
    {
        // o filtro VapourSynth precisa dos quadros na memoria: com ele decodifica na GPU e copia de volta
        _mpv!.SetString("hwdec", on ? "auto-copy-safe" : _settings.HwDec);
    }

    private int? _matchedHz;  // Hz trocado agora (null = desktop)
    private int _desktopHz;
    private string _matchedDevice = "";

    /// <summary>Em tela cheia, deixa o monitor num multiplo exato do fps do video; fora dela, volta ao Hz do desktop.</summary>
    private void MatchRefresh()
    {
        if (_mpv is null) return;
        int? target = null;
        if (_fullscreen && _settings.MatchRefreshHz && WindowState != WindowState.Minimized
            && HwProbe.Vrr(new System.Windows.Interop.WindowInteropHelper(this).Handle) != true  // com G-SYNC o monitor ja segue o video
            && HwProbe.Display(new System.Windows.Interop.WindowInteropHelper(this).Handle) is { } d)
        {
            double fps = _plan?.Fps ?? _mpv.GetDouble("container-fps");
            if (!double.IsFinite(fps)) return;  // entre um video e outro: nao fica piscando a tela
            if (_matchedHz is null) (_desktopHz, _matchedDevice) = (d.Hz, d.Device);
            target = Interpolation.MatchHz(fps, _desktopHz, d.Modes);
        }
        if (target == _matchedHz) return;
        HoldForSwitch();
        if (target is { } hz && !HwProbe.SetHz(_matchedDevice, hz)) target = null;
        if (target is null) HwProbe.RestoreHz(_matchedDevice);
        LotusCore.Log(LotusCore.Level.Info, target is null ? $"monitor: de volta a {_desktopHz} Hz" : $"monitor: {_desktopHz} -> {target} Hz");
        _matchedHz = target;
        _govGraceUntil = Environment.TickCount64 + 5000;  // a troca de modo derruba alguns quadros
        // o video e uma janela filha: nao recebe o aviso de troca de modo do Windows
        _mpv.SetString("display-fps-override", (target ?? 0).ToString());
    }

    private bool _held, _closing;
    private int _holdToken;

    /// <summary>A tela fica preta cerca de 1 s na troca de Hz: segura o video para nao perder cena nem engasgar o audio.</summary>
    private void HoldForSwitch()
    {
        if (_closing) return;
        if (!_held)
        {
            if (_mpv!.GetString("pause") == "yes") return;  // pausado pelo usuario: continua assim
            _held = true;
            _mpv.SetString("pause", "yes");
        }
        int token = ++_holdToken;
        _ = Task.Delay(1500).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (token != _holdToken || _mpv is null || _closing) return;
            _held = false;
            _mpv.SetString("pause", "no");
        }));
    }

    /// <summary>Chamado pelo Tick: confirma que o filtro esta entregando o fps alvo, ou desiste.</summary>
    private void WatchInterpolation()
    {
        if (_plan is null || _interpLive || _mpv is null) return;
        var vf = _mpv.Latest("estimated-vf-fps");
        var src = _mpv.Latest("container-fps");
        if (double.IsFinite(vf) && double.IsFinite(src) && vf > src * 1.3)
        {
            _interpLive = true;
            _govGraceUntil = Environment.TickCount64 + 8000;
            var dt = (DateTime.UtcNow - _interpSince).TotalSeconds;
            LotusCore.Log(LotusCore.Level.Info, $"interpolacao ativa: {vf:0.00} fps apos {dt:0.0} s");
            if (_announce) _mpv.ShowText($"Interpolação ativa · {_plan.Fps} fps", 1500);  // no resto o botao da barra ja mostra
            _bar.SetInterp(true, true, _plan.Fps);
        }
        else if ((DateTime.UtcNow - _interpSince).TotalSeconds > 180)  // engine TensorRT novo leva ~1 min
        {
            LotusCore.Log(LotusCore.Level.Error, "interpolacao nao comecou em 180 s; desligando");
            Toast("A interpolação não iniciou. Detalhes no log.");
            _mpv.Command("vf", "remove", Interpolation.FilterLabel);
            UseRife(false);
            _plan = null;
            _bar.SetInterp(_settings.InterpolationEnabled, false, null);
        }
    }

    private SettingsWindow? _settingsWin;

    private void OpenSettings()
    {
        if (_settingsWin is not null) { _settingsWin.Activate(); return; }
        _settingsWin = new SettingsWindow(_settings, StatusText()) { Owner = this };
        _settingsWin.Changed += () =>
        {
            _settings.Save();
            if (!_idle) ApplyInterpolation(userToggled: true);
            else _bar.SetInterp(_settings.InterpolationEnabled && _interp.Available, false, null);
        };
        _settingsWin.Closed += (_, _) => _settingsWin = null;
        _settingsWin.Show();
    }

    /// <summary>O que a janela de configuracoes mostra em Desempenho.</summary>
    private string StatusText()
    {
        var lines = new List<string>();
        if (!_interp.Available) lines.Add($"Interpolação indisponível: {_interp.RuntimeError}");
        if (HwProbe.NvidiaLoad() is { } g) lines.Add($"{g.Name} · em uso agora: {g.Util}%");
        var hz = _mpv?.GetDouble("display-fps") ?? double.NaN;
        var vrr = HwProbe.Vrr(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        if (double.IsFinite(hz)) lines.Add($"Monitor: {hz:0} Hz" + (vrr is { } v ? (v ? " · G-SYNC ligado" : " · sem G-SYNC") : ""));
        lines.Add(Benchmarker.Measured() is not { } m1
            ? "Capacidade ainda não medida: o app mede sozinho com o player parado e a GPU livre."
            : $"Capacidade medida (RIFE {Interpolation.DefaultModel}): 1080p {m1.SynthFps * m1.Pixels / (1920 * 1080):0} quadros/s");
        if (_plan is not null)
            lines.Add($"Agora: RIFE {_plan.Model}, {_plan.Reason}" + (_gov.Paused ? " (pausado: GPU ocupada)" : ""));
        return string.Join("\n", lines);
    }

    private long _govGraceUntil;  // TickCount64

    /// <summary>Reduz o fps e depois pausa o RIFE quando outro programa toma a GPU e a reproducao comeca a perder quadros.</summary>
    private void Govern()
    {
        if (_plan is null || !_interpLive || !_settings.InterpolationEnabled || _paused || _mpv is null) return;
        // carga da abertura e de um pulo (decodificar ate o alvo, o motor acordando) nao e falta de GPU: o Governor
        // pausava o RIFE sem motivo logo nos primeiros segundos
        if (Environment.TickCount64 < _govGraceUntil)
        {
            _gov.Rebase(Environment.TickCount64 / 1000.0, _mpv.Latest("frame-drop-count"));
            return;
        }
        // GPU liberou: depois de um tempo sem problemas tenta de novo o fps cheio (o tempo dobra a cada recaida)
        if (_fpsCap is not null && Environment.TickCount64 - _capSince > _capRetryMs)
        {
            LotusCore.Log(LotusCore.Level.Info, "governor: tentando o fps cheio de novo");
            _fpsCap = null;
            ApplyInterpolation(userToggled: false);
            return;
        }
        if (_gov.Update(Environment.TickCount64 / 1000.0, _mpv.Latest("frame-drop-count")) is not { } on) return;
        if (!on && StepDown()) return;
        _interp.AbOn = on;
        LotusCore.Log(LotusCore.Level.Warn, on ? "governor: tentando o RIFE de novo" : "governor: GPU sem folga, RIFE pausado");
        if (!on) _mpv.ShowText("GPU ocupada: interpolação pausada", 2500);
        _bar.SetInterp(true, on, _plan.Fps, busy: !on);
    }

    private int? _fpsCap;
    private long _capSince, _capRetryMs = 120_000;
    private string _capFile = "";

    /// <summary>
    /// GPU sem folga: antes de pausar o RIFE (voltar a 24 fps e tudo "travar"), cai para 2x (24 -> 48), que gasta metade
    /// da GPU. O filtro reinicia em ~0,1 s porque o engine fica guardado no plugin. Devolve false se ja esta no minimo.
    /// </summary>
    private bool StepDown()
    {
        double src = _mpv!.GetDouble("container-fps");
        int floor = (int)Math.Round(src * 2);
        if (_plan is not { } p || !double.IsFinite(src) || p.Fps <= floor) return false;
        _capRetryMs = _fpsCap is null ? _capRetryMs : Math.Min(_capRetryMs * 2, 960_000);  // recaida: espera mais
        _fpsCap = floor;
        _capSince = Environment.TickCount64;
        LotusCore.Log(LotusCore.Level.Warn, $"governor: GPU sem folga, interpolacao reduzida de {p.Fps} para {floor} fps");
        ApplyInterpolation(userToggled: false);
        _mpv.ShowText($"GPU ocupada: interpolação reduzida para {floor} fps", 2500);
        return true;
    }

    private long _ticks;

    /// <summary>Guarda onde o video parou (ou esquece, se ja esta nos creditos).</summary>
    private void SaveResume()
    {
        if (_mpv is null || _idle || _args.AutotestSeconds > 0) return;
        double pos = _mpv.GetDouble("time-pos"), dur = _mpv.GetDouble("duration");
        if (!double.IsFinite(pos) || !double.IsFinite(dur) || dur < 300) return;  // clipe curto: sempre do inicio
        if (dur - pos < Math.Max(90, dur * 0.05)) _mpv.Command("delete-watch-later-config");
        else if (pos > 10) _mpv.Command("write-watch-later-config");
    }

    /// <summary>Outro "Abrir com" enquanto o Lotus esta aberto: troca o video nesta janela.</summary>
    public void OpenFromOtherInstance(string[] files)
    {
        if (files.Length > 0) LoadFiles(files);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void Tick()
    {
        if (_mpv is null) return;
        if (!_idle) _bar.SetPosition(_mpv.Latest("time-pos"));
        if (++_ticks % 100 == 0) SaveResume();  // a cada 10 s: trocar de episodio ou fechar nao perde a posicao
        WatchInterpolation();
        Govern();
        _bar.SetPerf(_plan is not null && _interpLive && _settings.InterpolationEnabled
            ? $"RIFE {_plan.Model} · {_mpv.Latest("estimated-vf-fps"):0.#} fps entregues · {_mpv.Latest("frame-drop-count"):0} quadros perdidos"
            : null);
        // player parado por 1 min: mede a GPU em segundo plano (uma tentativa por minuto)
        if (_idle && (DateTime.UtcNow - _lastBenchTry).TotalSeconds > 60)
        {
            _lastBenchTry = DateTime.UtcNow;
            Benchmarker.StartIfNeeded(_interp);
        }

        // barra aparece com o mouse e some 2,5 s depois (se estiver tocando)
        Native.GetCursorPos(out var c);
        if (c.X != _lastCursor.X || c.Y != _lastCursor.Y)
        {
            _lastCursor = c;
            if (IsActive || _bar.IsMouseOver) ShowBar();
        }
        bool hide = !_paused && !_idle && !_bar.IsInteracting && (DateTime.UtcNow - _lastMove).TotalSeconds > 2.5;
        _bar.Reveal(!hide && !_idle);

        if (_autotestStart is { } t0)
        {
            var el = (DateTime.UtcNow - t0).TotalSeconds;
            if ((int)(el * 10) % 30 == 0)
                LotusCore.Log(LotusCore.Level.Debug, $"autotest t={el:F1} avsync={_mpv.GetDouble("avsync"):F3} " +
                    $"delayed={_mpv.GetLong("vo-delayed-frame-count")} drop={_mpv.GetLong("frame-drop-count")} ab={_interp.AbOn} dfps={_mpv.GetDouble("display-fps"):F1} " +
                    $"speed={_mpv.GetDouble("audio-speed-correction"):F4} ws={Environment.WorkingSet / 1048576}MB");
            if (Environment.GetEnvironmentVariable("LOTUS_AUTOTEST_SEEKS") is not null)
            {
                string[] cmds = Environment.GetEnvironmentVariable("LOTUS_AUTOTEST_SEEKS") is { Length: > 1 } custom ? custom.Split(';') : ["seek 5", "seek -5", "seek 5", "seek 30", "seek -30", "seek 5 relative+exact", "seek -5 relative+exact", "seek 120 absolute"];
                if (_seekStep < cmds.Length && el > 6 + (double.TryParse(Environment.GetEnvironmentVariable("LOTUS_AUTOTEST_SEEKGAP"), System.Globalization.CultureInfo.InvariantCulture, out var gap) ? gap : 4) * _seekStep)
                {
                    _seekCmd = cmds[_seekStep++];
                    _seekClock.Restart();
                    LotusCore.Log(LotusCore.Level.Info, $"seek '{_seekCmd}' enviado; avsync antes {_mpv.GetDouble("avsync"):F3}; time-pos {_mpv.GetDouble("time-pos"):F2}");
                    _mpv.Command(_seekCmd.Split(' '));
                }
            }
            if (el >= _args.AutotestSeconds) FinishAutotest();
        }
    }

    private void ShowBar() => _lastMove = DateTime.UtcNow;

    private void ShowIdle(bool idle)
    {
        _idle = idle;
        EmptyState.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        Video.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        if (idle) { _bar.Hide(); Title = "KLSH Video Player"; }
        else { PlaceBar(); ShowBar(); }
    }

    // ------------------------------------------------------------------ arquivos
    private void LoadFiles(IEnumerable<string> paths)
    {
        if (_mpv is null) return;
        var list = paths.ToList();
        if (list.Any(p => !SubExts.Contains(Path.GetExtension(p)))) SaveResume();  // o video que sai guarda onde parou
        // um video so: a pasta vira playlist (proximo episodio); varios: so os escolhidos
        _mpv.SetString("autocreate-playlist", _args.AutotestSeconds == 0 && list.Count(p => !SubExts.Contains(Path.GetExtension(p))) == 1 ? "filter" : "no");
        bool first = true;
        foreach (var p in list)
        {
            if (SubExts.Contains(Path.GetExtension(p)))
            {
                _mpv.AddSubtitle(p);
                Toast("Legenda carregada");
                continue;
            }
            _mpv.Load(p, append: !first);
            if (first) _settings.LastFolder = Path.GetDirectoryName(p);
            first = false;
        }
        if (!first) _mpv.SetString("pause", "no");
    }

    private void OpenDialog()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Abrir vídeo",
            Multiselect = true,
            InitialDirectory = _settings.LastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Filter = "Vídeos|*.mkv;*.mp4;*.m4v;*.webm;*.avi;*.mov;*.wmv;*.ts;*.m2ts;*.mts;*.flv;*.mpg;*.mpeg;*.3gp;*.ogv|" +
                     "Legendas|*.srt;*.ass;*.ssa;*.vtt;*.sub;*.sup|Todos os arquivos|*.*",
        };
        if (dlg.ShowDialog(this) == true) LoadFiles(dlg.FileNames);
    }

    private void EmptyState_Click(object sender, MouseButtonEventArgs e) => OpenDialog();

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            LoadFiles(files);
            Activate();
        }
    }

    // ------------------------------------------------------------------ controles
    private void WireBar()
    {
        _bar.PlayPause += () => _mpv?.Command("cycle", "pause");
        _bar.Back += () => _mpv?.Command("seek", "-5", "exact");
        _bar.Forward += () => _mpv?.Command("seek", "5", "exact");
        _bar.ToggleMute += () => _mpv?.Command("cycle", "mute");
        _bar.ToggleFullscreen += () => SetFullscreen(!_fullscreen);
        _bar.CycleSub += () => _mpv?.Keypress("s");  // pela tecla o mpv mostra na tela qual legenda ficou
        _bar.CycleAudio += CycleAudio;
        _bar.ToggleInterp += ToggleInterpolation;
        _bar.OpenSettings += OpenSettings;
        _bar.SetInterp(_settings.InterpolationEnabled && _interp.Available, false, null);
        _bar.Open += OpenDialog;
        _bar.SeekTo += s => _mpv?.Command("seek", s.ToString(CultureInfo.InvariantCulture), "absolute");
        _bar.SeekPreview += s =>
        {
            if ((DateTime.UtcNow - _lastPreviewSeek).TotalMilliseconds < 80) return;  // no maximo ~12 buscas/s
            _lastPreviewSeek = DateTime.UtcNow;
            _mpv?.Command("seek", s.ToString(CultureInfo.InvariantCulture), "absolute+keyframes");
        };
        _bar.VolumeTo += v => _mpv?.SetDouble("volume", Math.Round(v));
    }

    private void PlaceBar()
    {
        if (_idle || !IsLoaded || WindowState == WindowState.Minimized) { if (_bar.IsVisible) _bar.Hide(); return; }
        // area do video em coordenadas de tela (DIPs)
        var topLeft = Video.PointToScreen(new Point(0, 0));
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is null) return;
        var m = src.CompositionTarget.TransformFromDevice;
        var p = m.Transform(topLeft);
        var w = Video.ActualWidth;
        var h = Math.Min(130, Video.ActualHeight);
        _bar.Left = p.X;
        _bar.Top = p.Y + Video.ActualHeight - h;
        _bar.Width = w;
        _bar.Height = h;
        if (!_bar.IsVisible) _bar.Show();
    }

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        LotusCore.Log(LotusCore.Level.Info, on ? "tela cheia: entrou" : "tela cheia: saiu");
        if (on)
        {
            _restoreState = WindowState;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;  // forca cobrir a barra de tarefas
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _restoreState;
        }
        _bar.SetFullscreen(on);
        PlaceBar();
        MatchRefresh();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11) { SetFullscreen(!_fullscreen); e.Handled = true; return; }
        // teclas com o foco no WPF vao para a mesma tabela de atalhos do mpv
        var name = MpvKeyName(e.Key == Key.System ? e.SystemKey : e.Key);
        if (name is null || _mpv is null) return;
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control)) name = "Ctrl+" + name;
        if (mods.HasFlag(ModifierKeys.Shift)) name = name.Length == 1 && char.IsLetter(name[0]) ? name.ToUpperInvariant() : "Shift+" + name;
        _mpv.Keypress(name);
        ShowBar();
        e.Handled = true;
    }

    private static string? MpvKeyName(Key k) => k switch
    {
        Key.Space => "SPACE", Key.Left => "LEFT", Key.Right => "RIGHT", Key.Up => "UP", Key.Down => "DOWN",
        Key.Enter => "ENTER", Key.Escape => "ESC", Key.Home => "HOME", Key.PageUp => "PGUP", Key.PageDown => "PGDWN",
        Key.Back => "BS", Key.OemPeriod => ".", Key.OemComma => ",", Key.OemOpenBrackets => "[", Key.Oem6 => "]",
        Key.F12 => "F12", Key.F1 => "F1",
        >= Key.A and <= Key.Z => ((char)('a' + (k - Key.A))).ToString(),
        _ => null,
    };

    private void Toast(string text) => _mpv?.ShowText(text, 1500);

    // ------------------------------------------------------------------ estado
    private void RestoreBounds_()
    {
        var s = _settings;
        Width = s.WindowWidth;
        Height = s.WindowHeight;
        if (double.IsFinite(s.WindowLeft) && double.IsFinite(s.WindowTop)
            && s.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
            && s.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WindowLeft;
            Top = s.WindowTop;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void SaveState()
    {
        _closing = true;
        if (_fullscreen) SetFullscreen(false);
        if (_args.AutotestSeconds > 0) return;  // teste nao mexe nos ajustes do usuario (mudo, volume, janela)
        var b = RestoreBounds;
        if (!b.IsEmpty)
        {
            _settings.WindowLeft = b.Left; _settings.WindowTop = b.Top;
            _settings.WindowWidth = b.Width; _settings.WindowHeight = b.Height;
        }
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        try { _settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LotusCore.Log(LotusCore.Level.Warn, $"nao salvou settings.json: {e.Message}");
        }
    }

    /// <summary>--autotest N: toca N segundos, grava as estatisticas de reproducao e fecha.</summary>
    private void FinishAutotest()
    {
        _autotestStart = null;
        var m = _mpv!;
        var stats = new Dictionary<string, object?>
        {
            ["file"] = m.GetString("path"),
            ["seconds"] = _args.AutotestSeconds,
            ["time_pos"] = m.GetDouble("time-pos"),
            ["frame_drop_count"] = m.GetLong("frame-drop-count"),
            ["decoder_frame_drop_count"] = m.GetLong("decoder-frame-drop-count"),
            ["vo_delayed_frame_count"] = m.GetLong("vo-delayed-frame-count"),
            ["mistimed_frame_count"] = m.GetLong("mistimed-frame-count"),
            ["avsync"] = m.GetDouble("avsync"),
            ["aid"] = m.GetString("aid"),
            ["total_avsync_change"] = m.GetDouble("total-avsync-change"),
            ["estimated_vf_fps"] = m.GetDouble("estimated-vf-fps"),
            ["display_fps"] = m.GetDouble("display-fps"),
            ["hwdec_current"] = m.GetString("hwdec-current"),
            // cor na saida do filtro: um HDR10 tem que sair pq/bt.2020, nao virar SDR
            ["vf_out"] = $"{m.GetString("video-out-params/pixelformat")} {m.GetString("video-out-params/primaries")} {m.GetString("video-out-params/gamma")}",
            ["working_set_mb"] = Environment.WorkingSet / 1048576,
            ["private_mb"] = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1048576,
            ["startup_to_file_loaded_ms"] = Math.Round(_startupMs),
        };
        var json = JsonSerializer.Serialize(stats, AutotestJson.Default.DictionaryStringObject);
        LotusCore.Log(LotusCore.Level.Info, "autotest " + json);
        File.WriteAllText(Path.Combine(Settings.Dir, "autotest.json"), json);
        Close();
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, object?>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(double))]
[System.Text.Json.Serialization.JsonSerializable(typeof(long))]
[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
[System.Text.Json.Serialization.JsonSourceGenerationOptions(NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals)]
internal sealed partial class AutotestJson : System.Text.Json.Serialization.JsonSerializerContext;
