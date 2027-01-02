using System.IO;
using System.Text.Json;
using Lotus.Player.Interop;

namespace Lotus.Player;

/// <summary>O que o Planner decidiu para um video.</summary>
public sealed record InterpPlan(bool On, string Model, double Scale, int Fps, string Reason);

/// <summary>
/// Interpolacao via filtro VapourSynth no libmpv. Acha o runtime (Python + VapourSynth + backend RIFE),
/// escolhe fps/modelo/escala por video e monta o filtro.
/// </summary>
public sealed class Interpolation
{
    public const string FilterLabel = "@lotus";
    public string? RuntimeError { get; }
    public bool Available => RuntimeError is null;
    private readonly string _script;
    public string Plugin { get; } = Path.Combine(AppContext.BaseDirectory, "lotus_interp.dll");
    public string TrtDir => _trtDir;
    public string ModelsDir { get; private set; } = "";
    public string? PythonExe { get; private set; }
    private string _trtDir = "";

    // byte em memoria compartilhada lido pelo .vpy a cada quadro: 1 = interpolado, 0 = original (A/B instantaneo)
    private readonly string _abName = $"Local\\LotusInterp_{Environment.ProcessId}";
    private readonly System.IO.MemoryMappedFiles.MemoryMappedFile _abMap;
    private readonly System.IO.MemoryMappedFiles.MemoryMappedViewAccessor _ab;

    /// <summary>Liga/desliga o RIFE no filtro ja carregado, sem reiniciar nada.</summary>
    public bool AbOn
    {
        get => _ab.ReadByte(0) != 0;
        set => _ab.Write(0, (byte)(value ? 1 : 0));
    }

    public Interpolation(Settings s)
    {
        _abMap = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(_abName, 1);
        _ab = _abMap.CreateViewAccessor(0, 1);
        AbOn = true;
        _script = Path.Combine(AppContext.BaseDirectory, "vs", "lotus_rife.vpy");
        PruneEngines();
        RuntimeError = PrepareRuntime(s, out _trtDir, out var models) ?? (File.Exists(Plugin) ? null : "lotus_interp.dll ausente");
        ModelsDir = models;
        if (Available)
        {
            PythonExe = Environment.GetEnvironmentVariable("PATH")!.Split(';')
                .Select(d => Path.Combine(d, "python.exe")).FirstOrDefault(File.Exists);
        }
        LotusCore.Log(Available ? LotusCore.Level.Info : LotusCore.Level.Warn,
            Available ? "interpolacao: runtime VapourSynth ok" : $"interpolacao indisponivel: {RuntimeError}");
    }

    /// <summary>
    /// Acha o runtime (runtime\ ao lado do exe, montado por tools\build_runtime.ps1; senao o VapourSynth do
    /// desenvolvedor em VSSCRIPT_PATH) e coloca Python/VapourSynth no PATH antes de o mpv carregar o VSScript.
    /// </summary>
    private static string? PrepareRuntime(Settings s, out string trtDir, out string modelsDir)
    {
        var paths = new List<string>();
        string vsscript;
        var rt = Path.Combine(AppContext.BaseDirectory, "runtime");
        var rtVs = Path.Combine(rt, "python", "Lib", "site-packages", "vapoursynth");
        if (File.Exists(Path.Combine(rtVs, "vsscript.dll")))
        {
            vsscript = Path.Combine(rtVs, "vsscript.dll");
            trtDir = Path.Combine(rt, "trt");
            modelsDir = Path.Combine(rt, "models", "rife");
            paths.Add(rtVs);
            paths.Add(Path.Combine(rt, "python"));
        }
        else
        {
            vsscript = s.VsScriptPath ?? "";
            if (vsscript.Length == 0) vsscript = Environment.GetEnvironmentVariable("VSSCRIPT_PATH") ?? "";
            // processo aberto antes do "vapoursynth register-install" nao herdou a variavel: le do registro do usuario
            if (vsscript.Length == 0) vsscript = Environment.GetEnvironmentVariable("VSSCRIPT_PATH", EnvironmentVariableTarget.User) ?? "";
            trtDir = modelsDir = "";
            if (!File.Exists(vsscript)) return "runtime de interpolação não instalado";
            var vsDir = Path.GetDirectoryName(vsscript)!;
            // desenvolvimento: DLLs do TensorRT e modelos que o vs-mlrt do prototipo instalou
            trtDir = Path.Combine(vsDir, "plugins", "vsmlrt-cuda");
            modelsDir = Path.Combine(vsDir, "plugins", "models", "rife");
            paths.Add(vsDir);
            // pip/venv: ...\.venv\Lib\site-packages\vapoursynth\vsscript.dll
            var venv = Path.GetFullPath(Path.Combine(vsDir, "..", "..", ".."));
            var cfg = Path.Combine(venv, "pyvenv.cfg");
            if (File.Exists(cfg))
            {
                paths.Add(Path.Combine(venv, "Scripts"));
                var home = File.ReadLines(cfg).Select(l => l.Split('=', 2)).FirstOrDefault(p => p[0].Trim() == "home");
                if (home is not null) paths.Add(home[1].Trim());
            }
        }
        if (!File.Exists(Path.Combine(trtDir, "nvinfer_lean_10.dll"))) return "runtime TensorRT não instalado";
        if (!File.Exists(Path.Combine(modelsDir, $"rife_v{DefaultModel}.onnx"))) return "modelos RIFE não instalados";
        Environment.SetEnvironmentVariable("VSSCRIPT_PATH", vsscript);
        Environment.SetEnvironmentVariable("PATH", string.Join(';', paths) + ";" + Environment.GetEnvironmentVariable("PATH"));
        return null;
    }

    /// <summary>
    /// Modelo padrao. Os RIFE 4.4 a 4.6 (o padrao antigo, unico com scale 0.5) saem corrompidos no TensorRT
    /// 10.16 numa RTX 5060 Ti (listras no quadro gerado, igual no vs-mlrt e em fp32; medido 2026-12-04).
    /// Do 4.7 em diante saem certos; o 4.25 lite e o mais rapido deles (67 quadros/s em 1080p).
    /// </summary>
    public const string DefaultModel = "4.25_lite";

    /// <summary>
    /// Capacidade de sintese (quadros gerados/s) do modelo padrao: a medida pelo Benchmarker nesta maquina, ou
    /// a da RTX 5060 Ti (1080p ~65/s). Escala pelo numero de pixels.
    /// </summary>
    public static double SynthCapacity(int width, int height)
    {
        double px = Math.Max(1, (double)width * height);
        if (Benchmarker.Measured() is { } m) return m.SynthFps * m.Pixels / px;
        return 65 * (1920.0 * 1080 / px);
    }

    /// <summary>Quadros que o RIFE precisa gerar por segundo (os que coincidem com originais saem de graca).</summary>
    public static double SynthNeeded(double src, double tgt)
    {
        // multiplicador como fracao pequena (23.976 -> 72 vira 3/1: o .vpy aplica o 1000/1001 no alvo)
        double r = tgt / src;
        for (int den = 1; den <= 10; den++)
        {
            double num = Math.Round(r * den);
            if (Math.Abs(r * den - num) < 0.01 * den)
                return tgt - tgt / (num / Gcd((long)num, den));
        }
        return tgt;  // multiplicador "torto": quase todo quadro e sintetizado
    }

    private static long Gcd(long a, long b) => b == 0 ? Math.Abs(a) : Gcd(b, a % b);

    // o bench mede o RIFE sozinho; tocando, a mesma GPU ainda decodifica, converte cor, desenha e divide a placa com o
    // resto do PC. Com 1.1 o Superman 1924x1040 (cap 53, pedia 48) escolheu 60 fps e perdeu ~150 quadros nos primeiros
    // 20 s (2026-12-31); com 1.25 cai em 4.25 a 48 fps, que toca limpo. O Governor ainda corrige em tempo real.
    public const double Headroom = 1.25;

    public const double MaxMultiplier = 3;

    // RIFE 4.25 rende ~68% do 4.25 lite (46 contra 67 quadros/s em 1080p, 2026-12-04)
    // ponytail: fator fixo; o Benchmarker pode medir o 4.25 quando o preset Qualidade for o mais usado
    public const double HeavyModelCost = 0.65;
    private static double HeavyCost => Benchmarker.Ratio("4.25", 1.0) ?? HeavyModelCost;

    // modelo de meia escala rende ~3x o cheio no mesmo video (4K: 50 contra 16,7 quadros/s, 2026-12-04)
    public const double HalfScaleGain = 2.9;
    private static double HalfGain => Benchmarker.Ratio(DefaultModel, 0.5) ?? HalfScaleGain;

    /// <summary>
    /// Escolhe o fps alvo: primeiro os que encaixam no Hz do monitor (144 Hz -> 72, 120 Hz -> 60...),
    /// do maior para o menor, que a GPU aguenta com folga; senao 60 ou 48; senao desliga.
    /// </summary>
    public static InterpPlan Plan(Settings s, double srcFps, int width, int height, double displayFps)
    {
        if (height <= 0) return new(false, "", 0, 0, "sem vídeo");
        if (!double.IsFinite(srcFps) || srcFps <= 0) srcFps = 23.976;
        if (srcFps >= 47) return new(false, "", 0, 0, $"vídeo já tem {srcFps:0.#} fps");
        if (!double.IsFinite(displayFps) || displayFps < 30) displayFps = 60;
        // acima de 1440p o fluxo sai em meia resolucao (tools/export_onnx.py --flow-only), que so existe para o modelo padrao
        bool half = (long)width * height > 2560L * 1440;
        bool autoModel = half || s.InterpModel is not { Length: > 0 } or "auto" or "4.4" or "4.5" or "4.6";
        var model = autoModel ? DefaultModel : s.InterpModel!;
        double scale = half ? 0.5 : 1.0;
        double cap = SynthCapacity(width, height) * (half ? HalfGain : 1);

        IEnumerable<int> candidates;
        HashSet<int> cleanSet = [];
        // 4K: o RIFE em meia resolucao aguenta 2x (48 fps); 2,5x e 3x (60/72) perdem quadros e o video fica travado, mesmo com o fps fixo
        // ponytail: teto fixo ate o caminho de 4K ganhar folga (issue #20)
        // media fora das taxas de cinema/TV = fps variavel (celular, gravacao de tela): so 2x, que acompanha o ritmo real. A media
        // esconde trechos mais rapidos, e um multiplicador quebrado sobre ela pedia mais quadros do que a GPU faz (perdia o audio)
        bool variable = !new[] { 12, 15, 20, 23.976, 24, 25, 29.97, 30 }.Any(r => Math.Abs(srcFps - r) < 0.05);
        if (variable) candidates = [(int)Math.Round(srcFps * 2)];
        else if (s.InterpTargetFps > 0) candidates = [half ? Math.Min(s.InterpTargetFps, (int)Math.Round(srcFps * 2)) : s.InterpTargetFps];
        else
        {
            // ate 3x: acima disso quase todo quadro e inventado e os artefatos do RIFE aparecem
            // (24 -> 100 fps em 300 Hz: 96% sintetizados, medido em 2026-12-04)
            // 4K: so 2x (a medida sozinha diz que 3x cabe, mas tocando o video ele perde quadros)
            double max = srcFps * (half ? 2 : MaxMultiplier) + 0.5;
            var clean = Enumerable.Range(1, 6).Select(k => (int)Math.Round(displayFps / k))
                .Where(t => t >= 48 && t <= max).OrderByDescending(t => t);
            // Economia: o menor fps de cadencia limpa (menos GPU e energia)
            if (s.InterpPreset == Presets.Economy) clean = clean.OrderBy(t => t);
            // o mpv sincroniza sempre pelo audio (MpvPlayer): acima de 200 Hz qualquer fps cai certo no vsync
            int[] extra = displayFps > 200 ? [72, 60, 48] : [60, 48];
            cleanSet = [.. clean];
            candidates = clean.Concat(extra.Where(t => t <= displayFps + 1 && t <= max)).Distinct();
            // multiplicador inteiro primeiro: 30 fps vai a 60 (um original a cada dois), nao a 75 (2,5x, quase tudo inventado)
            bool Whole(int t) => Math.Abs(t / srcFps - Math.Round(t / srcFps)) < 0.01;
            if (displayFps > 200 && s.InterpPreset != Presets.Economy)
                candidates = candidates.OrderByDescending(Whole).ThenByDescending(t => t);
        }
        // o 4.25 completo erra bem menos que o lite em movimento rapido com objeto na frente (rasgos de silhueta, medido
        // em quadros reais): Qualidade baixa o fps ate caber nele. Equilibrado tambem o usa a 2x (24 -> 48) quando o
        // fps cai limpo no monitor, em vez do lite a 3x (2026-12-06: 48 fps mais limpo que 72 com artefato)
        bool canHeavy = autoModel && !half && s.InterpPreset != Presets.Economy;
        bool quality = s.InterpPreset == Presets.Quality;
        var list = candidates.ToList();
        // heavyOnly: so o 4.25; twoX: so fps ate 2x que caem limpos no monitor
        InterpPlan? Search(bool heavyOnly, bool twoX)
        {
            foreach (var fps in list)
            {
                if (fps < srcFps * 1.5) continue;  // ganho pequeno demais
                if (twoX && s.InterpTargetFps == 0 && (fps > srcFps * 2 + 0.5 || !(displayFps > 200 || cleanSet.Contains(fps)))) continue;
                // fps variavel: a media esconde os trechos a 30 fps, conta com eles
                double need = (variable ? Math.Max(30, srcFps) : SynthNeeded(srcFps, fps)) * Headroom;
                bool heavy = canHeavy && cap * HeavyCost >= need;
                if (heavyOnly && !heavy && s.InterpTargetFps == 0) continue;
                if (cap < need && s.InterpTargetFps == 0) continue;
                return new(true, heavy ? "4.25" : model, scale, fps, $"{width}x{height} {srcFps:0.###} → {fps} fps em {displayFps:0} Hz");
            }
            return null;
        }
        if (canHeavy && quality && Search(true, false) is { } qp) return qp;
        var first = Search(false, false);
        // Equilibrado: se o lite escolhido (3x) nao deixa o 4.25 caber, o 4.25 a 2x
        if (canHeavy && !quality && first is { Model: not "4.25" } && Search(true, true) is { } h2) return h2;
        if (first is { } f) return f;
        return new(false, "", 0, 0, "a GPU não dá conta desta resolução");
    }

    /// <summary>Checagem rapida do Planner: Lotus.Player.exe --selftest (sai com codigo 0 se passar).</summary>
    /// <summary>
    /// Hz para casar com o fps na tela cheia, ou null para nao mexer. 48 fps em 300 Hz sao 6,25 atualizacoes por quadro
    /// (quadros de 20, 20, 20, 23 ms: microtremido nas panoramicas); em 144 Hz sao 3 exatas. So troca para ate 200 Hz,
    /// onde a cadencia cai exata no vsync.
    /// </summary>
    public static int? MatchHz(double fps, int current, IEnumerable<int> modes)
    {
        if (!double.IsFinite(fps) || fps <= 0) return null;
        bool Fits(int hz) { double r = hz / fps, n = Math.Round(r); return n >= 1 && Math.Abs(r - n) / r < 0.006; }
        if (Fits(current)) return null;
        int best = modes.Where(h => h <= 200 && Fits(h)).DefaultIfEmpty(0).Max();
        return best > 0 ? best : null;
    }

    public static int SelfTest()
    {
        int[] hz = [50, 59, 60, 119, 120, 144, 240, 270, 300];
        foreach (var (fps, cur, want) in new (double, int, int?)[] {
            (48, 300, 144), (47.952, 300, 144), (23.976, 300, 144), (60, 300, null), (60, 144, 120), (48, 144, null),
            (59.94, 144, 120), (50, 144, 50), (72, 300, 144), (double.NaN, 300, null) })
            if (MatchHz(fps, cur, hz) != want) throw new Exception($"MatchHz({fps}, {cur}) = {MatchHz(fps, cur, hz)}, esperava {want}");

        var s = new Settings();
        void Expect(InterpPlan p, bool on, int fps, double scale = 1.0)
        {
            if (p.On != on || (on && (p.Fps != fps || p.Scale != scale)))
                throw new Exception($"Planner: esperado on={on} fps={fps} scale={scale}, veio {p}");
        }
        Expect(Plan(s, 23.976, 1920, 1080, 144), true, 48);           // 144 Hz: 3 vsyncs por quadro, 4.25 a 2x (o lite a 3x nao e mais o padrao)
        Expect(Plan(s, 23.976, 1920, 1080, 60), true, 60);            // 60 Hz: 2.5x
        Expect(Plan(s, 23.976, 1920, 1080, 120), true, 60);           // 120 Hz: 5x nao cabe, 60 encaixa (2x)
        Expect(Plan(s, 23.976, 3840, 2160, 60), true, 48, 0.5);       // 4K: meia escala; 60 (2.5x) gera 48/s, nao cabe
        Expect(Plan(s, 23.976, 3840, 2160, 144), true, 48, 0.5);      // 144 Hz: 72 nao cabe, 48 encaixa (3 vsyncs)
        Expect(Plan(s, 23.976, 2560, 1440, 60), true, 48);            // 1440p ainda no modelo cheio
        Expect(Plan(s, 23.976, 1080, 1920, 60), true, 60);            // video em pe: 1080p, nao 4K
        Expect(Plan(s, 23.976, 3840, 1400, 60), true, 48, 0.5);       // 4K cortado: pelos pixels, meia escala
        Expect(Plan(new Settings { InterpTargetFps = 60 }, 23.976, 3840, 2160, 60), true, 48, 0.5);  // 4K: fps fixo acima de 2x sobe so ate 2x
        Expect(Plan(new Settings { InterpTargetFps = 72 }, 23.976, 1920, 1080, 144), true, 72);
        if (Plan(new Settings { InterpPreset = Presets.Quality, InterpModel = "4.25" }, 23.976, 3840, 2160, 60).Model != DefaultModel)
            throw new Exception("4K so tem meia escala do modelo padrao");
        if (Plan(new Settings { InterpModel = "4.6" }, 23.976, 1920, 1080, 60).Model != DefaultModel)
            throw new Exception("4.6 salvo nas configuracoes tem que virar o padrao (sai corrompido)");
        Expect(Plan(s, 59.94, 1920, 1080, 144), false, 0);            // ja e fluido
        Expect(Plan(s, 23.976, 1280, 720, 144), true, 72);            // 720p sobra GPU, mas no maximo 3x
        Expect(Plan(s, 24, 1280, 720, 300), true, 72);                // 300 Hz: nao 100 (4,2x)
        Expect(Plan(s, 23.976, 1920, 1080, 300), true, 48);           // 300 Hz: 48 fps com o 4.25
        Expect(Plan(s, 30, 1280, 720, 300), true, 60);                // 30 fps: 2x exato, nao 75
        Expect(Plan(s, 22.538, 1920, 1080, 300), true, 45);           // fps variavel: 2x
        Expect(Plan(s, 24, 3840, 2160, 300), true, 48, 0.5);          // 4K em 300 Hz: 2x, nao 72
        var eco = new Settings { InterpPreset = Presets.Economy };
        Expect(Plan(eco, 23.976, 1920, 1080, 144), true, 48);         // Economia: 2x
        if (Plan(s, 23.976, 1920, 1080, 144) is not { Model: "4.25", Fps: 48 }) throw new Exception("Equilibrado: 1080p 72 fps nao cabe no 4.25, ai 4.25 a 48");
        if (Plan(s, 23.976, 1920, 1080, 60) is not { Model: DefaultModel, Fps: 60 }) throw new Exception("Equilibrado: 60 Hz fica em 60 fps (48 nao cai limpo)");
        if (Plan(s, 24, 1280, 720, 300) is not { Model: "4.25", Fps: 72 }) throw new Exception("Equilibrado: 720p 72 fps cabe no 4.25");
        var q = new Settings { InterpPreset = Presets.Quality };
        if (Plan(q, 23.976, 1920, 1080, 144) is not { Model: "4.25", Fps: 48 }) throw new Exception("Qualidade: 1080p devia baixar para 48 no 4.25");
        if (Plan(q, 23.976, 1280, 720, 60) is not { Model: "4.25", Fps: 60 }) throw new Exception("Qualidade: 720p devia usar 4.25");
        if (Plan(eco, 23.976, 1280, 720, 144).Model != DefaultModel) throw new Exception("Economia fica no lite");
        if (Math.Abs(SynthNeeded(24, 72) - 48) > 1e-9 || Math.Abs(SynthNeeded(24, 60) - 48) > 1e-9)
            throw new Exception("SynthNeeded");
        Governor.SelfTest();
        return 0;
    }

    private string WarmFile => Path.Combine(Settings.Dir, "warm.txt");

    /// <summary>Apaga engines TensorRT sem uso ha 30 dias (versoes antigas do plugin, tamanhos raros): cada um tem dezenas de MB
    /// e nada os removia. O plugin renova a data do engine a cada uso.</summary>
    private void PruneEngines()
    {
        var dir = new DirectoryInfo(Path.Combine(Settings.Dir, "engines"));
        if (!dir.Exists) return;
        foreach (var f in dir.GetFiles("*.plan").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30)))
            try
            {
                f.Delete();
                File.Delete(WarmFile);  // o proximo video confirma o engine fora do mpv, sem travar
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string WarmKey(InterpPlan p, int w, int h)
    {
        var onnx = Path.Combine(ModelsDir, p.Scale == 1 ? $"rife_v{p.Model}.onnx" : $"rife_v{p.Model}.onnx_scale{p.Scale}.onnx");
        return $"{p.Model}|{p.Scale}|{w}x{h}|{File.GetLastWriteTimeUtc(onnx).Ticks}|{Plugin}|{File.GetLastWriteTimeUtc(Plugin).Ticks}";
    }

    /// <summary>Engine deste modelo/tamanho ainda nao foi confirmado como pronto: compilar no filtro travaria o mpv.</summary>
    public bool NeedsWarm(InterpPlan p, int w, int h) =>
        PythonExe is not null && !(File.Exists(WarmFile) && File.ReadLines(WarmFile).Contains(WarmKey(p, w, h)));

    /// <summary>Compila/carrega o engine num processo a parte (vs\lotus_warm.py), sem bloquear o player. Devolve se deu certo.</summary>
    public async Task<bool> WarmAsync(InterpPlan p, int w, int h)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(PythonExe!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in new[] { "-I", Path.Combine(AppContext.BaseDirectory, "vs", "lotus_warm.py"), Path.Combine(Settings.Dir, "interp.json"), w.ToString(), h.ToString() })
            psi.ArgumentList.Add(a);
        try
        {
            using var proc = System.Diagnostics.Process.Start(psi)!;
            try { proc.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { }
            var err = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0)
            {
                LotusCore.Log(LotusCore.Level.Warn, $"preparo do engine falhou ({proc.ExitCode}): {(await err).Trim()}");
                return false;
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            LotusCore.Log(LotusCore.Level.Warn, $"preparo do engine: {e.Message}");
            return false;
        }
        File.AppendAllLines(WarmFile, [WarmKey(p, w, h)]);
        return true;
    }

    /// <summary>Grava os parametros que o .vpy le e devolve a string do filtro para "vf add".</summary>
    public string Filter(InterpPlan p)
    {
        var json = JsonSerializer.Serialize(new InterpConfig(p.Model, p.Scale, p.Fps, true, Env("LOTUS_STREAMS", 2), _abName, Plugin, _trtDir, ModelsDir), InterpJson.Default.InterpConfig);
        Directory.CreateDirectory(Settings.Dir);
        File.WriteAllText(Path.Combine(Settings.Dir, "interp.json"), json);
        // %N% = string de N bytes sem escape: o caminho pode ter ':' e '\'
        int n = System.Text.Encoding.UTF8.GetByteCount(_script);
        return $"{FilterLabel}:vapoursynth=file=%{n}%{_script}:buffered-frames=8:concurrent-frames={Env("LOTUS_VS_CONCURRENT", p.Scale < 1 ? 8 : 4)}";
    }

    private static int Env(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;
}

public sealed record InterpConfig(string model, double scale, int fps, bool scene_detect, int streams, string ab_flag,
    string plugin, string trt_dir, string models_dir);

[System.Text.Json.Serialization.JsonSerializable(typeof(InterpConfig))]
internal sealed partial class InterpJson : System.Text.Json.Serialization.JsonSerializerContext;
