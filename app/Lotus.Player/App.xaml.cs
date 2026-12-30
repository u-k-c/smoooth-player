using System.IO;
using System.Windows;
using Lotus.Player.Interop;

namespace Lotus.Player;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Directory.CreateDirectory(Path.Combine(Settings.Dir, "logs"));
        var log = Path.Combine(Settings.Dir, "logs", "lotus.log");
        if (new FileInfo(log) is { Exists: true, Length: > 5_000_000 })
            try { File.Move(log, log + ".old", overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }  // outra janela aberta
        LotusCore.Open(log);
        LotusCore.Log(LotusCore.Level.Info, $"Lotus.Player {typeof(App).Assembly.GetName().Version} | lotus_core {LotusCore.Version} | .NET {Environment.Version}");
        DispatcherUnhandledException += (_, ex) =>
        {
            LotusCore.Log(LotusCore.Level.Error, ex.Exception.ToString());
            MessageBox.Show(ex.Exception.Message, "KLSH Video Player", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        if (e.Args is ["--selftest"])
        {
            try { Shutdown(Interpolation.SelfTest()); }
            catch (Exception ex) { LotusCore.Log(LotusCore.Level.Error, ex.ToString()); Shutdown(1); }  // sem caixa de dialogo
            return;
        }
        if (e.Args is ["--render-settings", var png]) { Shutdown(SettingsWindow.RenderPreview(png)); return; }
        base.OnStartup(e);
        var args = StartupArgs.Parse(e.Args);
        // uma janela so: dois players com RIFE disputariam a GPU. O segundo passa os arquivos e sai.
        if (args.AutotestSeconds == 0)
        {
            _single = new Mutex(true, @"Local\Lotus.Player", out bool first);
            if (!first && SendToRunning(args.Files)) { Shutdown(0); return; }
        }
        var win = new MainWindow(args);
        win.Show();
        if (_single is not null) new Thread(() => Listen(win)) { IsBackground = true, Name = "abrir-com" }.Start();
    }

    private Mutex? _single;
    private static string PipeName => "Lotus.Player." + Environment.UserName;

    private static bool SendToRunning(string[] files)
    {
        try
        {
            AllowSetForegroundWindow(-1);  // deixa a janela existente vir para frente
            using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", PipeName, System.IO.Pipes.PipeDirection.Out);
            pipe.Connect(2000);
            using var w = new StreamWriter(pipe);
            w.Write(string.Join('\n', files.Select(Path.GetFullPath)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            LotusCore.Log(LotusCore.Level.Warn, $"instancia aberta nao respondeu: {ex.Message}");
            return false;
        }
    }

    private static void Listen(MainWindow win)
    {
        while (true)
        {
            try
            {
                using var pipe = new System.IO.Pipes.NamedPipeServerStream(PipeName, System.IO.Pipes.PipeDirection.In);
                pipe.WaitForConnection();
                var files = new StreamReader(pipe).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
                win.Dispatcher.BeginInvoke(() => win.OpenFromOtherInstance(files));
            }
            catch (IOException ex) { LotusCore.Log(LotusCore.Level.Warn, $"abrir-com: {ex.Message}"); Thread.Sleep(500); }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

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
