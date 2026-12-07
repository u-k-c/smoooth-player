using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Lotus.Player.Interop;

namespace Lotus.Player;

/// <summary>
/// Mede a capacidade do RIFE nesta GPU em segundo plano (vs\lotus_bench.py) e guarda em bench.json.
/// De quebra deixa os engines TensorRT de 1080p e 4K compilados, entao o primeiro video nao espera ~1 min.
/// Roda so com o player parado e a GPU livre (outro programa usando a placa estragaria a medida).
/// </summary>
public static class Benchmarker
{
    public sealed record Result(string model, double scale, int width, int height, double synth_fps);
    public sealed record File(string gpu, Result[] results, bool complete = false);
    public readonly record struct Capacity(double SynthFps, double Pixels);

    private static string PathJson => Path.Combine(Settings.Dir, "bench.json");
    private static File? _data;
    private static Process? _proc;

    /// <summary>Capacidade medida para o modelo 4.6 nessa escala, ou null (usa a calibracao de fabrica).</summary>
    public static Capacity? Measured() =>
        _data?.results.FirstOrDefault(r => r.model == Interpolation.DefaultModel && r.scale == 1.0) is { } r
            ? new Capacity(r.synth_fps, (double)r.width * r.height) : null;

    /// <summary>Quanto o modelo/escala rende em relacao ao padrao, por pixel (4.25 ~0,65; meia escala ~3), ou null.</summary>
    public static double? Ratio(string model, double scale)
    {
        var r = _data?.results.FirstOrDefault(r => r.model == model && r.scale == scale);
        return r is not null && Measured() is { } b ? r.synth_fps * r.width * r.height / (b.SynthFps * b.Pixels) : null;
    }

    public static void Load()
    {
        try { _data = JsonSerializer.Deserialize(System.IO.File.ReadAllText(PathJson), BenchJson.Default.File); }
        catch (Exception e) when (e is IOException or JsonException) { _data = null; }
    }

    public static bool Running => _proc is { HasExited: false };

    /// <summary>Comeca a medir se ainda nao ha medida para esta GPU e ela esta livre. Devolve se comecou.</summary>
    public static bool StartIfNeeded(Interpolation interp)
    {
        if (Running || !interp.Available || interp.PythonExe is null) return false;
        if (HwProbe.NvidiaLoad() is not { } gpu) return false;
        if (_data is { } d && d.gpu == gpu.Name && d.complete
            && System.IO.File.GetLastWriteTimeUtc(PathJson) > System.IO.File.GetLastWriteTimeUtc(interp.Plugin)) return false;
        int maxUtil = int.TryParse(Environment.GetEnvironmentVariable("LOTUS_BENCH_MAX_UTIL"), out var v) ? v : 15;
        if (gpu.Util > maxUtil)
        {
            LotusCore.Log(LotusCore.Level.Info, $"benchmark adiado: GPU em uso ({gpu.Util}%)");
            return false;
        }

        var tmp = PathJson + ".tmp";
        var psi = new ProcessStartInfo(interp.PythonExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-I", Path.Combine(AppContext.BaseDirectory, "vs", "lotus_bench.py"), tmp, interp.Plugin, interp.TrtDir, interp.ModelsDir })
            psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { }
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        p.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 } l) LotusCore.Log(LotusCore.Level.Info, $"benchmark: {l}"); };
        p.BeginOutputReadLine();
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => Finish(p, tmp, gpu.Name);
        _proc = p;
        LotusCore.Log(LotusCore.Level.Info, $"benchmark: medindo {gpu.Name}");
        return true;
    }

    /// <summary>O usuario abriu um video: a medida ia disputar a GPU com ele.</summary>
    public static void Cancel()
    {
        if (!Running) return;
        try { _proc!.Kill(); } catch (InvalidOperationException) { }
        LotusCore.Log(LotusCore.Level.Info, "benchmark cancelado (video aberto); tenta de novo depois");
    }

    private static void Finish(Process p, string tmp, string gpu)
    {
        try
        {
            // cancelado no meio (video aberto) fica com o que ja mediu; "complete" diz se falta algo
            if (!System.IO.File.Exists(tmp)) return;
            var raw = JsonSerializer.Deserialize(System.IO.File.ReadAllText(tmp), BenchJson.Default.File);
            if (raw is null || raw.results.Length == 0) return;
            var data = raw with { gpu = gpu };
            System.IO.File.WriteAllText(PathJson, JsonSerializer.Serialize(data, BenchJson.Default.File));
            _data = data;
            LotusCore.Log(LotusCore.Level.Info, "benchmark concluido: " +
                string.Join(", ", data.results.Select(r => $"{r.width}x{r.height} scale {r.scale}: {r.synth_fps}/s")));
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            LotusCore.Log(LotusCore.Level.Warn, $"benchmark: {e.Message}");
        }
        finally
        {
            try { System.IO.File.Delete(tmp); } catch (IOException) { }
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Benchmarker.File))]
internal sealed partial class BenchJson : System.Text.Json.Serialization.JsonSerializerContext;
