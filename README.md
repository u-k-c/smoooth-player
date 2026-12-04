# Smoooth (Lotus Dev) - player com interpolação de quadros em tempo real

Estado: fase 0 (prova de viabilidade). Estudo de arquitetura completo no artifact
"Smoooth arquitetura" publicado no projeto.

```
smoooth/
├─ README.md
├─ docs/
│  └─ adr/                    decisões de arquitetura (uma por arquivo)
├─ prototype/                 FASE 0: mpv + VapourSynth + vs-mlrt (RIFE/TensorRT)
│  ├─ SETUP.md                passo a passo de instalação, medição e critérios
│  ├─ bench_rife.py           benchmark offline: fps de saída por modelo/resolução
│  ├─ autotune.py             detecta o PC, mede e grava o perfil automático
│  ├─ run.ps1                 abre um vídeo no mpv interpolado (F1 = A/B)
│  ├─ check_env.ps1           diagnóstico de driver, VS, plugins
│  └─ mpv/
│     ├─ mpv.conf             config isolada do mpv para o protótipo
│     ├─ input.conf           atalhos (F1, i)
│     └─ rife_mpv.vpy         o filtro: YUV→RGBH → RIFE TRT → YUV, fps fracionário
├─ app/                       FASE 1+: UI em C#/.NET 10 + WPF hospedando libmpv
├─ native/
│  ├─ lotus_interp/           FASE 2+: plugin próprio (RIFE em TensorRT), depois zero-copy
│  └─ lotus_adapt/            FASE 2-3: HwProbe, Benchmarker, Planner, Governor (motor adaptativo)
├─ models/                    ONNX exportados por você + licenças
├─ tools/                     export ONNX, bench de regressão
├─ third_party/               dependências com versão fixa + licenças
├─ installer/                 MSIX / Inno Setup
└─ samples/                   kit fixo de clipes de teste (fora do git)
```

Comece por `prototype/SETUP.md`. O plano de construção está em `ROADMAP.md`.
