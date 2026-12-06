# Licencas: o que vai no instalador

Regra do projeto: **nada GPL no que distribuimos**. LGPL so como DLL separada (o usuario pode trocar).
Ultima revisao: 2026-12-04 (fase 2).

## Vai junto com o app

| Componente | Licenca | Como usamos | Obrigacoes | Status |
|---|---|---|---|---|
| Lotus.Player, lotus_core, lotus_interp | nossa | codigo proprio | - | ok |
| .NET 10 runtime (self-contained) | MIT | embutido no publish | aviso de copyright | ok |
| libmpv-2.dll (build LGPL do zhongfly/mpv-winbuild, inclui FFmpeg LGPL) | LGPL-2.1+ | DLL dinamica, carregada por P/Invoke | texto da LGPL + aviso no "Sobre"; apontar o codigo-fonte exato (tag do build); DLL substituivel | ok (build LGPL, sem `--enable-gpl`) |
| VapourSynth (vsscript.dll, core) | LGPL-2.1+ | DLLs dinamicas | texto da LGPL + aviso; DLLs substituiveis | ok |
| VapourSynth4.h | LGPL-2.1+ | so header, compilado no lotus_interp | nenhuma alem do aviso (header de interface) | ok |
| Python (embutido, exigido pelo VSScript) | PSF-2.0 | DLL + stdlib | aviso de copyright e licenca | ok |
| TensorRT runtime (nvinfer_lean_10, nvinfer_10, nvonnxparser_10, builder resources) | NVIDIA TensorRT SLA | DLLs dinamicas, carregadas pelo lotus_interp | redistribuir so os arquivos que a SLA lista como redistribuiveis, sem modificar; aviso da NVIDIA | **conferir a lista de redistribuiveis da 10.16 antes da fase 5** |
| Headers do TensorRT (NVIDIA/TensorRT OSS) | Apache-2.0 | so para compilar | aviso + NOTICE | ok |
| CUDA cudart (linkado estatico no lotus_interp) | CUDA EULA, Anexo A (redistribuivel) | lib estatica | aviso da NVIDIA | ok |
| Driver NVIDIA (nvcuda.dll) | - | do sistema, nao distribuimos | - | ok |
| Modelos RIFE 4.x (Practical-RIFE, hzwer) em ONNX | MIT | arquivos .onnx | aviso de copyright | exportados por nos (`tools/export_onnx.py`) dos pesos oficiais, conferidos por SHA-256; textos em `models/LICENSE-*.txt`. Ressalva: o espelho do lite e do 4.25 nao e o Google Drive do autor (mesmo arquivo, mesmo hash) |

## So no prototipo (nao vai no instalador)

| Componente | Licenca | Onde |
|---|---|---|
| vs-mlrt (vsmlrt.py, vstrt.dll) | **GPL-3.0** | `prototype/` (bench e comparacao). O app nao importa mais: usa o lotus_interp |
| numpy, onnx | BSD-3 / Apache-2.0 | `prototype/` |
| mpv.exe (winget) | GPL/LGPL | `prototype/run.ps1` |

## Pendencias

1. Fase 5 (instalador): copiar so os redistribuiveis do TensorRT, juntar os textos (LGPL-2.1, PSF, MIT, Apache-2.0 + NOTICE, avisos NVIDIA) em `licenses/` e mostrar no "Sobre".
2. ~~Trocar os ONNX do vs-mlrt pelos exportados por nos~~ feito (`tools/export_onnx.py`, 4.25 e 4.25 lite). Falta o 4.6 do prototipo (saiu da lista oficial; nao entra no app) e, na fase 5, copiar os dois LICENSE de `models/` para `licenses/`.
3. Fixar no README de `third_party/` a URL do codigo-fonte do build do libmpv usado.
