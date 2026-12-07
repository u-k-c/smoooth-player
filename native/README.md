# native/ - nucleo C++
lotus_interp: plugin VapourSynth proprio que roda o RIFE em TensorRT
(substitui o vs-mlrt, que e GPL-3.0), com caminho YUV na GPU em kernels CUDA
(`lotus_kernels.cu`). lotus_core: versao e logs. Falta o pipeline zero-copy D3D11 <-> CUDA.
Build: `tools\fetch_sdk.ps1`, depois CMake + MSVC, C++20.
