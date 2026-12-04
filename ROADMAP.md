# ROADMAP - passos para construir o app

Regra de trabalho: cada fase tem um **gate** (critério medido). Só avança quando o gate passa.
Dev PC de referência: Win11, Ryzen 7 9800X3D, RTX 5060 Ti 16 GB, 32 GB. Escopo do MVP: Windows, NVIDIA primeiro, SDR primeiro.

## Fase 0 - Prova de viabilidade (1-2 semanas)
Objetivo: provar que RIFE em TensorRT dá tempo real no seu PC antes de escrever o app.
- Depois: ajustar os scripts conforme os erros que aparecerem; montar `samples/` (lista de clipes, sem versionar vídeo).
- **Gate:** 1080p 24->60 com RIFE >= 80 fps de saída no benchmark e 0 quadros perdidos em 10 min de reprodução; A/B visual (F1) aprovado por você.
- Se falhar: modelo menor (RIFE v4.6 lite), escala 0.5 no fluxo, ou fallback NVIDIA Optical Flow (FRUC).

## Fase 1 - Esqueleto do app (4-5 semanas)
- Solução .NET 10 + WPF (`app/`), CMake + MSVC C++20 (`native/`), CI GitHub Actions (build Windows, sem GPU).
- Janela com libmpv (build LGPL) num HwndHost: abrir arquivo, play/pause/seek, volume, legendas, tela cheia, arrastar e soltar.
- Núcleo nativo vazio exposto por P/Invoke (`lotus_core.dll`) com versão e logs.
- Config e perfil do usuário em `%LOCALAPPDATA%`.
- **Gate:** reproduz os clipes do kit de testes sem interpolação, sem travar, com sincronismo de áudio.

## Fase 2 - Interpolação integrada (6-8 semanas)
- Plugin VapourSynth próprio `lotus_interp` (C++, TensorRT, RIFE 4.x) substituindo o vs-mlrt (GPL).
- `tools/export_onnx.py` (Practical-RIFE, MIT -> ONNX) e cache de engines por GPU+driver+versão.
- Integração libmpv + VapourSynth no app, com chave liga/desliga e A/B.
- HwProbe (DXGI, NVML, Hz do monitor, VRR, bateria).
- **Gate:** 1080p 24->60 estável por 30 min; troca liga/desliga sem engasgo; zero GPL no binário (auditoria em `docs/licencas.md`).

## Fase 3 - Motor adaptativo e produto usável (6-8 semanas)
- Benchmarker (mede por modelo/escala/resolução em segundo plano), Planner (escolhe fps alvo, modelo, escala por vídeo), Governor (sobe/desce qualidade em tempo real sem travar).
- UI de configurações: presets (Qualidade / Equilibrado / Economia), indicador de desempenho.
- Instalador (MSIX ou Inno Setup) com download do runtime TensorRT e modelos no primeiro uso.
- Telemetria opcional de crash (opt-in).
- **Gate:** em 3 PCs diferentes (o seu mais 2 de beta testers) o app escolhe sozinho uma configuração que roda sem perdas.

## Fase 4 - Desempenho e plataformas (6-8 semanas)
- Pipeline zero-copy D3D11 <-> CUDA para 4K.
- Fallbacks: NVIDIA Optical Flow, AMD/Intel (ncnn-Vulkan ou AMF), CPU nunca.
- HDR10, VFR, detecção de cortes de cena.
- **Gate:** 4K 24->60 estável na 5060 Ti; AMD ou Intel rodando 1080p com o fallback.

## Fase 5 - Lançamento (4 semanas)
- Atualizador automático e documentação.

## Riscos
- **Licenças:** vs-mlrt é GPL-3.0, só no protótipo. Nada GPL linkado no binário vendido. libmpv em build LGPL.
- **Sem GPU no CI:** todo teste de desempenho depende de você rodar e devolver números.
- **Modelos RIFE:** conferir a licença de cada peso antes de distribuir.
- **TensorRT:** redistribuição exige aceitar a licença da NVIDIA; engines não vão no git.
