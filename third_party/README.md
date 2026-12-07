# third_party/ - dependencias e LICENCAS
Uma pasta por dependencia com versao fixada e o texto da licenca.
Regra: nada GPL linkado no binario vendido. Planilha de licencas em docs/licencas.md.

| Dependencia | Versao | Licenca | Como obter |
|---|---|---|---|
| libmpv (build LGPL de zhongfly/mpv-winbuild) | 2026-12-03-6a98198312 | LGPL-2.1+ | `tools\fetch_libmpv.ps1` (nao versionado) |
| Headers do TensorRT (repo OSS NVIDIA/TensorRT) | v10.16 | Apache-2.0 | `tools\fetch_sdk.ps1` (so para compilar) |
| CUDA cudart / crt (redist) | 13.2.51 | NVIDIA CUDA EULA (redistribuivel) | `tools\fetch_sdk.ps1`; cudart_static linkado no lotus_interp |
| CUDA nvcc / libnvvm / cccl (redist) | 13.2 | NVIDIA CUDA EULA | so desenvolvimento: `tools\build_kernels.ps1` gera o PTX versionado em `lotus_kernels_ptx.h`; nada disso vai no instalador |
| VapourSynth4.h | R79 | LGPL-2.1+ | `tools\fetch_sdk.ps1` (so header) |
| Runtime TensorRT (nvinfer_lean_10, nvinfer_10, nvonnxparser_10) | 10.16 | NVIDIA TensorRT SLA (runtime redistribuivel) | `tools\build_runtime.ps1` copia do TensorRT instalado; o instalador inclui as DLLs |
| Modelos RIFE (Practical-RIFE, ONNX) | 4.25 e 4.25 lite | MIT | `tools/export_onnx.py` gera a partir dos pesos oficiais |
