# ADR 0001 - Player proprio sobre libmpv + VapourSynth, RIFE em TensorRT

Status: aceito e implementado (proposto em 2026-12-04)

## Decisao
O MVP e um player proprio (WPF + libmpv em build LGPL) que interpola com um filtro
VapourSynth rodando RIFE 4.x em TensorRT. Nao fazemos plugin para players de terceiros
nem overlay de captura no MVP.

## Por que
- Caminho ja provado em producao (e como o SVP faz RIFE), entao o risco tecnico vem do
  desempenho, que a fase 0 mede, e nao da integracao.
- Controle total de frame pacing, audio e UI, que um plugin nao da.
- Captura de janela fica para depois: latencia maior.

## Consequencias
- Copy-back GPU->CPU->GPU no MVP; aceitavel em 1080p, gargalo em 4K (fase 4 resolve com zero-copy).
- vs-mlrt (GPL-3.0) so no prototipo; o produto usa plugin proprio (native/lotus_interp).
