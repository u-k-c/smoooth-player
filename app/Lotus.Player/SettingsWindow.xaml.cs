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
    }

    /// <summary>Desenha a janela num PNG sem abrir nada na tela (Lotus.Player.exe --render-settings arquivo.png).</summary>
    public static int RenderPreview(string path)
    {
        var w = new SettingsWindow(new Settings { InterpTargetFps = 0 },
            "NVIDIA GeForce RTX 5060 Ti · em uso agora: 3%\nCapacidade medida: 1080p 65 quadros/s · 4K 26 quadros/s\n" +
            "Agora: RIFE 4.6, 1920x1080 23.976 → 72 fps em 144 Hz");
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