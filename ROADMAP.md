# ROADMAP - passos para construir o app

Regra de trabalho: cada fase tem um **gate** (critério medido).
PC de referência: Win11, Ryzen 7 9800X3D, RTX 5060 Ti 16 GB, 32 GB. Escopo do MVP: Windows, NVIDIA primeiro, SDR primeiro.
O CI compila mas não tem GPU: desempenho e qualidade visual se medem no PC de referência.

Atualizado em 2026-12-07.

## Fase 0 - Prova de viabilidade: concluída
- RIFE em TensorRT em tempo real em 1080p no PC de referência (protótipo em `prototype/`).
- Os modelos RIFE 4.4 a 4.6 saem corrompidos no TensorRT 10.16 nesta GPU; o app usa o 4.25 e o 4.25 lite.

## Fase 1 - Esqueleto do app: concluída
- .NET 10 + WPF, libmpv (LGPL), `lotus_core.dll`, configurações em `%LOCALAPPDATA%\Lotus`, CI no GitHub Actions.

## Fase 2 - Interpolação integrada: concluída
- Plugin próprio `lotus_interp` no lugar do vs-mlrt, ONNX exportado por `tools/export_onnx.py`, cache de engines,
  liga/desliga instantâneo (A/B) e detecção de hardware.
- Engine com FP16 só nas convoluções (o engine todo em FP16 gerava manchas).

## Fase 3 - Motor adaptativo e produto usável: em andamento
- [x] Benchmarker, Planner e Governor (reduz o fps e depois pausa quando a GPU está ocupada)
- [x] Tela de configurações com os presets Qualidade, Equilibrado e Economia
- [x] Instalador Inno Setup por usuário, com o runtime dentro (RTX 30, 40 e 50)
- [ ] Baixar o runtime no primeiro uso, para o instalador ficar pequeno
- [ ] Telemetria opcional de crash (opt-in)
- [ ] **Gate:** em 3 PCs diferentes o app escolhe sozinho uma configuração sem perdas

## Fase 4 - Desempenho e plataformas: parcial
- [x] 4K com fluxo em meia resolução (limitado a 2x, 24 para 48 fps)
- [x] Detecção de cortes de cena e HDR10
- [ ] VFR sem perder o sincronismo: correção na branch `auditoria-player`, ainda fora da `main`
- [ ] Pipeline zero-copy D3D11 <-> CUDA para 4K a 60 fps
- [ ] Fallbacks para AMD/Intel e NVIDIA Optical Flow
- [ ] **Gate:** 4K 24->60 estável na 5060 Ti; AMD ou Intel rodando 1080p

## Fase 5 - Lançamento: não iniciada
- Atualizador automático e documentação.
- Conferir a lista de arquivos redistribuíveis do TensorRT (ver `docs/licencas.md`).

## Pendências conhecidas
- Juntar na `main` a branch `auditoria-player` (fps variável, medição da GPU, troca de arquivo e áudio).
- Engasgo de áudio logo depois de trocar de arquivo.
- Cerca de 2,5 GB de memória privada em 1080p.
- Pás de helicóptero e movimentos parecidos ainda borram.

## Riscos
- **Licenças:** vs-mlrt é GPL-3.0, só no protótipo. Nada GPL no que é distribuído; libmpv em build LGPL.
- **Modelos RIFE:** conferir a licença de cada peso antes de distribuir.
- **TensorRT:** redistribuição segue a licença da NVIDIA; engines não vão no git.
