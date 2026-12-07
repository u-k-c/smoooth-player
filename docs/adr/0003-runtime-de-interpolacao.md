# ADR 0003 - Como o runtime de interpolacao chega ao usuario

Status: aceito (2026-12-04): opcao 1. O TensorRT-RTX foi medido e perdeu (abaixo).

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

Os modelos 4.6 da tabela eram os da epoca da medida; hoje o app usa o 4.25 e o 4.25 lite.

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

## Medida do TensorRT-RTX (2026-12-04)
RTX 5060 Ti, 1080p 2,5x, 2 streams, ONNX 4.6 convertido para fp16 (onnxconverter-common), rodadas
intercaladas com a mesma carga externa na GPU (`prototype/test_lotus_interp.py rtx|lotus`):

| | TensorRT-RTX (vs-mlrt) | lotus_interp (TRT lean) |
|---|---|---|
| Saida | 88,0-88,3 fps | **96,7-97,5 fps** |
| Working set | 2,2 GB | **0,68 GB** |

O RTX e 9% mais lento e usa 1,5 GB a mais de RAM. O download menor nao paga isso.

## Consequencias
- Meta: instalador pequeno (app + libmpv, ~60 MB) e runtime no primeiro uso, com progresso na UI.
- Beta (2026-12-04): `tools/build_installer.ps1` poe o runtime dentro do instalador (743 MB, resources sm86/sm89/sm120),
  ate o download no primeiro uso existir.
- `tools/build_runtime.ps1` monta a pasta `runtime\` (python, vapoursynth, trt, models) a partir de fontes
  fixadas; o app procura `runtime\` ao lado do exe antes do VSSCRIPT_PATH do desenvolvedor.
