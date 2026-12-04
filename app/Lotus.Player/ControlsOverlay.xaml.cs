using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media.Animation;

namespace Lotus.Player;

/// <summary>Barra de controles. Nao tem logica de player: so expoe eventos e recebe estado.</summary>
public partial class ControlsOverlay : Window
{
    public event Action? PlayPause, Back, Forward, ToggleMute, ToggleFullscreen, CycleSub, CycleAudio, Open, ToggleInterp, OpenSettings;
    public event Action<double>? SeekTo, SeekPreview, VolumeTo;

    private bool _dragging, _settingFromPlayer;
    private double _duration;
    public bool IsInteracting => _dragging || IsMouseOver;

    public ControlsOverlay()
    {
        InitializeComponent();
        PlayBtn.Click += (_, _) => PlayPause?.Invoke();
        BackBtn.Click += (_, _) => Back?.Invoke();
        FwdBtn.Click += (_, _) => Forward?.Invoke();
        MuteBtn.Click += (_, _) => ToggleMute?.Invoke();
        FullBtn.Click += (_, _) => ToggleFullscreen?.Invoke();
        SubBtn.Click += (_, _) => CycleSub?.Invoke();
        AudioBtn.Click += (_, _) => CycleAudio?.Invoke();
        OpenBtn.Click += (_, _) => Open?.Invoke();
        InterpBtn.Click += (_, _) => ToggleInterp?.Invoke();
        SettingsBtn.Click += (_, _) => OpenSettings?.Invoke();

        Seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _dragging = true));
        Seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _dragging = false;
            SeekTo?.Invoke(Seek.Value);
        }));
        Seek.ValueChanged += (_, e) =>
        {
            if (_settingFromPlayer) return;
            PosText.Text = Format(e.NewValue);
            if (_dragging) SeekPreview?.Invoke(e.NewValue);  // arrastando: busca rapida por keyframe
            else SeekTo?.Invoke(e.NewValue);                 // clique no trilho
        };
        Volume.ValueChanged += (_, e) =>
        {
            VolText.Text = ((int)e.NewValue).ToString();
            if (!_settingFromPlayer) VolumeTo?.Invoke(e.NewValue);
        };
        SourceInitialized += (_, _) =>
        {
            // WS_EX_NOACTIVATE: clicar na barra nao rouba o foco da janela principal
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowLongPtrW(h, -20, Native.GetWindowLongPtrW(h, -20) | 0x08000000);
        };
    }

    public void SetPaused(bool paused) => PlayBtn.Content = paused ? "\uE768" : "\uE769";
    private static readonly System.Windows.Media.Brush Dim = Freeze(new System.Windows.Media.SolidColorBrush(
        System.Windows.Media.Color.FromArgb(0x40, 255, 255, 255)));

    private static System.Windows.Media.Brush Freeze(System.Windows.Media.SolidColorBrush b) { b.Freeze(); return b; }

    private static readonly System.Windows.Media.Brush Busy = Freeze(new System.Windows.Media.SolidColorBrush(
        System.Windows.Media.Color.FromRgb(0xF5, 0xA6, 0x23)));
    private const string InterpTip = "Interpolação de quadros (F1 / T)";

    /// <summary>Pilula "Suave": apagada (desligada), contorno (preparando), cheia (ativa, mostra o fps),
    /// contorno ambar (pausada pelo Governor: GPU ocupada).</summary>
    public void SetInterp(bool enabled, bool live, int? fps, bool busy = false)
    {
        var accent = (System.Windows.Media.Brush)FindResource("Accent");
        InterpPill.Background = live ? accent : System.Windows.Media.Brushes.Transparent;
        InterpPill.BorderBrush = busy ? Busy : enabled ? accent : Dim;
        InterpPill.Opacity = enabled ? 1 : 0.6;
        InterpText.Text = busy ? "GPU ocupada" : !enabled ? "Suave off" : fps is { } f ? $"{f} fps" : "Suave";
        if (!enabled) InterpBtn.ToolTip = InterpTip;
    }

    /// <summary>Desempenho ao vivo no tooltip da pilula (fps entregue e quadros perdidos).</summary>
    public void SetPerf(string? perf) => InterpBtn.ToolTip = perf is null ? InterpTip : $"{InterpTip}\n{perf}";

    public void SetFullscreen(bool full) => FullBtn.Content = full ? "\uE73F" : "\uE740";
    public void SetTitle(string? title) => TitleText.Text = title ?? "";

    public void SetMuted(bool muted) => MuteBtn.Content = muted ? "\uE74F" : "\uE767";

    public void SetVolume(double v)
    {
        _settingFromPlayer = true;
        Volume.Value = v;
        VolText.Text = ((int)v).ToString();
        _settingFromPlayer = false;
    }

    public void SetDuration(double d)
    {
        _duration = double.IsFinite(d) && d > 0 ? d : 0;
        _settingFromPlayer = true;
        Seek.Maximum = Math.Max(_duration, 1);
        _settingFromPlayer = false;
        DurText.Text = Format(_duration);
    }

    public void SetPosition(double pos)
    {
        if (_dragging || !double.IsFinite(pos)) return;
        _settingFromPlayer = true;
        Seek.Value = pos;
        _settingFromPlayer = false;
        PosText.Text = Format(pos);
    }

    private bool _shown = true;

    public void Reveal(bool show)
    {
        if (show == _shown) return;
        _shown = show;
        Bar.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 120 : 350)));
        Bar.IsHitTestVisible = show;
    }

    public static string Format(double s)
    {
        if (!double.IsFinite(s) || s < 0) s = 0;
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
