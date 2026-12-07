# app/ - o player

C# / .NET 10 + WPF. O vídeo é desenhado pelo libmpv (build LGPL) numa janela Win32
filha (`VideoHost`, opção `wid`), com `vo=gpu-next` em D3D11 e decodificação na GPU
(`hwdec=auto-safe`, zero-copy d3d11va). A barra de controles é uma janela própria
sobre o vídeo, porque o HwndHost cobre o WPF. Logs e versão vêm do `lotus_core.dll`.

## Compilar e rodar

```powershell
.\tools\fetch_libmpv.ps1                                   # libmpv-2.dll em third_party\libmpv
cmake -S native -B native\build -A x64; cmake --build native\build --config Release
dotnet run --project app\Lotus.Player -c Release -- C:\videos\teste.mkv
```

## Atalhos

| Tecla | Ação |
|---|---|
| Espaço, K, clique | tocar / pausar |
| ← → | 5 s (Shift: 1 s, Ctrl: 30 s) |
| J / L | -10 s / +10 s |
| ↑ ↓, roda do mouse | volume |
| M | mudo |
| F, Enter, F11, duplo clique | tela cheia (Esc sai) |
| S / Shift+S, V | próxima / anterior legenda, mostrar ou ocultar |
| A | faixa de áudio |
| . , | quadro a quadro |
| [ ] Backspace | velocidade |
| Ctrl+O, O | abrir |
| I | estatísticas |
| F12 | captura de tela (vai para a Área de Trabalho) |
| PgUp / PgDn | anterior / próximo da lista |
| Home | voltar ao início |
| F1, T | ligar / desligar a interpolação (comparação A/B) |
| P | configurações |

Arraste vídeos (vira lista de reprodução) ou legendas (.srt, .ass...) para a janela. Abrindo um vídeo só, a
pasta vira a lista (próximo episódio), e cada arquivo retoma de onde parou.

## Interpolação

Precisa do runtime (Python, VapourSynth, TensorRT e modelos). O instalador já traz; em desenvolvimento,
monte com `tools\build_runtime.ps1`. O Planner escolhe fps, modelo e escala por vídeo (vídeos de 47 fps ou
mais tocam sem interpolação) e o Governor reduz o fps ou pausa quando outro programa ocupa a GPU.
Checagem do Planner e do Governor: `Lotus.Player.exe --selftest`.

## Dados do usuário

`%LOCALAPPDATA%\Lotus\settings.json` (volume, janela, última pasta, `HwDec`, idiomas
de áudio e legenda, interpolação, preset, fps alvo e ajuste de Hz) e `%LOCALAPPDATA%\Lotus\logs\lotus.log`.

## Teste automatizado de reprodução

```powershell
Lotus.Player.exe --autotest 45 C:\videos\teste.mkv
```

Toca 45 s, grava `%LOCALAPPDATA%\Lotus\autotest.json` (quadros perdidos, atrasados,
avsync, hwdec, memória, tempo até abrir) e fecha. Clipes sintéticos:
`tools\make_samples.ps1`.
