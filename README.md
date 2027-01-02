# KLSH Video Player - player com interpolação de quadros em tempo real

Player para Windows com GPU NVIDIA que gera quadros intermediários (RIFE em TensorRT) enquanto o vídeo
toca. O app se chama **Lotus** no código e no instalador.

## Estado (dez/2026)

Beta 0.1.0 instalável, em uso no PC de referência (RTX 5060 Ti).

- Player WPF + libmpv, decodificação na GPU, legendas, playlist da pasta e retomada de onde parou.
- Plugin próprio `lotus_interp` (RIFE 4.25 e 4.25 lite), sem componentes GPL.
- Escolha automática de fps, modelo e escala por vídeo, com presets Qualidade, Equilibrado e Economia.
- Em 1080p o Equilibrado prefere o modelo completo a 2x (24 para 48 fps); acima de 1440p, fluxo em meia
  resolução e no máximo 2x.
- Detecção de corte de cena, tratamento de movimento extremo e de tarjas pretas.
- Opcional (desligado por padrão): em tela cheia, o monitor pode ir para um múltiplo exato do fps do vídeo; a tela pisca ao entrar e sair.

O que falta está no [ROADMAP](ROADMAP.md).

## Estrutura

```
app/            o player (C#/.NET 10 + WPF) e os scripts VapourSynth em Lotus.Player/vs
native/         lotus_core (versão e logs) e lotus_interp (RIFE em TensorRT, kernels CUDA)
tools/          exportar ONNX, montar runtime e instalador, baixar dependências, conferências
installer/      script do Inno Setup
models/         licenças dos pesos RIFE (os ONNX não vão no git)
third_party/    dependências com versão fixa (baixadas pelos scripts)
docs/           decisões de arquitetura (adr/), licenças e o estudo inicial
prototype/      protótipo da fase 0 (mpv + vs-mlrt), mantido para comparação
samples/        clipes de teste (fora do git)
```

## Por onde começar

- Compilar e usar o player: [app/README.md](app/README.md)
- Gerar o instalador: `powershell -File tools\build_installer.ps1`
- Licenças do que é distribuído: [docs/licencas.md](docs/licencas.md)
