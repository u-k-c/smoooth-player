using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lotus.Player;

/// <summary>Config do usuario em %LOCALAPPDATA%\Lotus\settings.json.</summary>
public sealed class Settings
{
    public double Volume { get; set; } = 100;
    public bool Muted { get; set; }
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 760;
    public bool WindowMaximized { get; set; }
    public string? LastFolder { get; set; }
    /// <summary>Opcao "hwdec" do mpv. auto-safe = decodificacao na GPU quando seguro.</summary>
    public string HwDec { get; set; } = "auto-safe";
    public string SubtitleLanguages { get; set; } = "pt-BR,pt,por,en,eng";
    public string AudioLanguages { get; set; } = "pt-BR,pt,por,ja,jpn,en,eng";

    // ---- interpolacao
    public bool InterpolationEnabled { get; set; } = true;
    /// <summary>
    /// Em tela cheia, troca o Hz do monitor para um multiplo exato do fps do video. Desligado por padrao: a troca
    /// apaga a tela ~1 s ao entrar e ao sair (relato de 2027-01-02) e, com o ritmo pelo audio, o ganho e minimo.
    /// Nome novo de proposito: o "MatchRefresh": true que ficou salvo nos ajustes antigos nao vale mais.
    /// </summary>
    public bool MatchRefreshHz { get; set; }
    /// <summary>"auto" ou um modelo RIFE (4.6, 4.25_lite...).</summary>
    public string InterpModel { get; set; } = "auto";
    /// <summary>0 = automatico (60, ou 48 em 4K).</summary>
    public int InterpTargetFps { get; set; }
    public string InterpPreset { get; set; } = Presets.Balanced;
    /// <summary>Caminho do vsscript.dll. Vazio = usa a variavel VSSCRIPT_PATH.</summary>
    public string? VsScriptPath { get; set; }

    public static string Dir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lotus");
    private static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.Settings) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Interop.LotusCore.Log(Interop.LotusCore.Level.Warn, $"settings.json ignorado: {e.Message}");
        }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = FilePath + ".tmp";  // grava e troca: nunca deixa o arquivo pela metade
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, SettingsJson.Default.Settings));
        File.Move(tmp, FilePath, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

/// <summary>Presets de interpolacao (valores gravados no settings.json).</summary>
public static class Presets
{
    public const string Quality = "qualidade", Balanced = "equilibrado", Economy = "economia";
}
