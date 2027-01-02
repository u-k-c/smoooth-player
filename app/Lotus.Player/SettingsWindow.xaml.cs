using System.Windows;
using System.Windows.Controls.Primitives;

namespace Lotus.Player;

/// <summary>Configuracoes de interpolacao. Cada mudanca vale na hora (Changed) e fica no settings.json.</summary>
public partial class SettingsWindow : Window
{
    private static readonly int[] FpsOptions = [0, 48, 60, 72, 90, 120, 144];
    private readonly Settings _s;
    public event Action? Changed;

    public SettingsWindow(Settings s, string status)
    {
        _s = s;
        InitializeComponent();
        SourceInitialized += (_, _) => Native.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        StatusText.Text = status;
        VersionText.Text = "v" + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");

        EnabledChip.IsChecked = s.InterpolationEnabled;
        EnabledChip.Content = s.InterpolationEnabled ? "Ligada" : "Desligada";
        EnabledChip.Click += (_, _) =>
        {
            _s.InterpolationEnabled = EnabledChip.IsChecked == true;
            EnabledChip.Content = _s.InterpolationEnabled ? "Ligada" : "Desligada";
            Changed?.Invoke();
        };

        foreach (var (card, preset) in new[] { (QualityCard, Presets.Quality), (BalancedCard, Presets.Balanced), (EconomyCard, Presets.Economy) })
        {
            card.IsChecked = s.InterpPreset == preset;
            card.Checked += (_, _) => { _s.InterpPreset = preset; Changed?.Invoke(); };
        }

        var chips = new List<ToggleButton>();
        foreach (var fps in FpsOptions)
        {
            var chip = new ToggleButton
            {
                Style = (Style)FindResource("Chip"),
                Content = fps == 0 ? "Automático" : $"{fps}",
                IsChecked = s.InterpTargetFps == fps,
                ToolTip = fps == 0 ? "Escolhe pelo Hz do monitor e pela GPU" : "Fixo: ignora o limite da GPU",
            };
            chip.Click += (_, _) =>
            {
                foreach (var c in chips) c.IsChecked = c == chip;  // um so marcado, como radio
                _s.InterpTargetFps = fps;
                Changed?.Invoke();
            };
            chips.Add(chip);
            FpsChips.Children.Add(chip);
        }

        HzChip.IsChecked = s.MatchRefreshHz;
        HzChip.Content = s.MatchRefreshHz ? "Ligado" : "Desligado";
        HzChip.Click += (_, _) =>
        {
            _s.MatchRefreshHz = HzChip.IsChecked == true;
            HzChip.Content = _s.MatchRefreshHz ? "Ligado" : "Desligado";
            Changed?.Invoke();
        };

        ShowDefault();
        Activated += (_, _) => ShowDefault();  // volta das Configuracoes do Windows ja atualizado
        DefaultChip.Click += (_, _) =>
        {
            DefaultChip.IsChecked = false;
            // o Windows 10/11 nao deixa app nenhum virar padrao sozinho: abre a pagina do app (registrado como "Lotus") em Aplicativos padrao
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=Lotus") { UseShellExecute = true });
        };
    }

    private void ShowDefault()
    {
        bool isDefault = IsDefaultPlayer();
        DefaultText.Text = isDefault ? "O KLSH Video Player abre seus vídeos com dois cliques." : "Abra vídeos com dois cliques direto no KLSH Video Player.";
        DefaultChip.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>O Lotus esta escolhido pelo usuario para .mkv e .mp4 (UserChoice do Explorer).</summary>
    public static bool IsDefaultPlayer() => new[] { ".mkv", ".mp4" }.All(ext =>
        Microsoft.Win32.Registry.GetValue($@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoice", "ProgId", null) is "Lotus.Video");

    /// <summary>Desenha a janela num PNG sem abrir nada na tela (Lotus.Player.exe --render-settings arquivo.png).</summary>
    public static int RenderPreview(string path)
    {
        var w = new SettingsWindow(new Settings { InterpTargetFps = 0 },
            "NVIDIA GeForce RTX 5060 Ti · em uso agora: 3%\nCapacidade medida: 1080p 65 quadros/s · 4K 26 quadros/s\n" +
            "Agora: RIFE 4.25_lite, 1920x1080 23.976 → 72 fps em 144 Hz");
        var content = (UIElement)w.Content;
        w.Content = null;
        var root = new System.Windows.Controls.Border { Background = (System.Windows.Media.Brush)w.Background, Child = content, Width = w.Width, Resources = w.Resources };
        root.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, w.Foreground);
        root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, w.FontFamily);
        root.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, w.FontSize);
        root.Measure(new Size(w.Width, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        root.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(root.ActualWidth * 2), (int)(root.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(path);
        png.Save(fs);
        return 0;
    }
}