# ADR 0003 - Como o runtime de interpolacao chega ao usuario

Status: proposto (2026-12-04). Decisao final depois da medida do TensorRT-RTX (abaixo).

## Contexto
Hoje o app usa o que o prototipo instalou: Python + VapourSynth no venv e as DLLs do TensorRT do vs-mlrt.
O produto precisa de um runtime proprio. O peso real dele, medido no PC de referencia:

| Peca | Tamanho | Precisa para |
|---|---|---|
| nvinfer_lean_10 | 35 MB | tocar (engine ja compilado) |
| nvinfer_10 + nvonnxparser_10 | 361 MB | compilar engine |
| nvinfer_builder_resource_sm75..sm120 + ptx | ~1,8 GB (so a da sua GPU: 110-430 MB) | compilar engine |
| tensorrt_rtx_1_4 + parser | ~194 MB | alternativa: TensorRT for RTX (compila no PC em segundos) |
| Python embutido + VapourSynth | ~40 MB | filtro do mpv |
| Modelos RIFE (4.6, 4.6 scale 0.5, 4.25) | ~40 MB | - |

## Opcoes
1. **TensorRT classico, download no primeiro uso, so a resource da GPU detectada** (NVML -> compute
   capability -> `nvinfer_builder_resource_smXX_10.dll`). Download ~450-850 MB, uma vez. Depois que os
   engines estao prontos, o app so carrega o lean (ja medido: -600 MB de RAM em relacao ao completo).
2. **TensorRT for RTX**: runtime de ~200 MB para todas as RTX, engine compilado no PC em segundos.
   Exige ONNX em fp16 (rede strongly typed); desempenho e RAM ainda nao medidos.
3. Engines pre-compilados no servidor por GPU+driver: descartado. Uma matriz enorme, e quebra a cada driver.

## Recomendacao
Opcao 1 agora, porque e o caminho ja medido: bit a bit igual ao vs-mlrt e 18% mais rapido. Medir a opcao 2
com a GPU livre (precisa converter o ONNX para fp16) e trocar se ela empatar em fps: o download cai para
~250 MB e o primeiro video abre sem esperar a compilacao.

## Consequencias
- Meta: instalador pequeno (app + libmpv, ~60 MB) e runtime no primeiro uso, com progresso na UI.
- Beta (2026-12-04): `tools/build_installer.ps1` poe o runtime dentro do instalador (743 MB, resources sm86/sm89/sm120),
  ate o download no primeiro uso existir.
- `tools/build_runtime.ps1` monta a pasta `runtime\` (python, vapoursynth, trt, models) a partir de fontes
  fixadas; o app procura `runtime\` ao lado do exe antes do VSSCRIPT_PATH do desenvolvedor.
