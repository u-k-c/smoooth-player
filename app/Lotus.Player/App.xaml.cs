using System.IO;
using System.Windows;
using Lotus.Player.Interop;

namespace Lotus.Player;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Directory.CreateDirectory(Path.Combine(Settings.Dir, "logs"));
        LotusCore.Open(Path.Combine(Settings.Dir, "logs", "lotus.log"));
        LotusCore.Log(LotusCore.Level.Info, $"Lotus.Player {typeof(App).Assembly.GetName().Version} | lotus_core {LotusCore.Version} | .NET {Environment.Version}");
        DispatcherUnhandledException += (_, ex) =>
        {
            LotusCore.Log(LotusCore.Level.Error, ex.Exception.ToString());
            MessageBox.Show(ex.Exception.Message, "Lotus", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        if (e.Args is ["--selftest"]) { Shutdown(Interpolation.SelfTest()); return; }
        if (e.Args is ["--render-settings", var png]) { Shutdown(SettingsWindow.RenderPreview(png)); return; }
        base.OnStartup(e);
        new MainWindow(StartupArgs.Parse(e.Args)).Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        LotusCore.Log(LotusCore.Level.Info, "saindo");
        LotusCore.Close();
        base.OnExit(e);
    }
}

/// <summary>Arquivos para tocar e, para teste automatizado, "--autotest SEGUNDOS".</summary>
public sealed record StartupArgs(string[] Files, double AutotestSeconds)
{
    public static StartupArgs Parse(string[] args)
    {
        var files = new List<string>();
        double autotest = 0;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--autotest" && i + 1 < args.Length && double.TryParse(args[i + 1],
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s))
            {
                autotest = s;
                i++;
            }
            else files.Add(args[i]);
        }
        return new(files.ToArray(), autotest);
    }
}
