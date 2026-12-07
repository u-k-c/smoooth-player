# tools/ - scripts de apoio

| Script | Faz |
|---|---|
| fetch_libmpv.ps1, fetch_sdk.ps1 | baixam o libmpv e os headers para compilar |
| export_onnx.py | RIFE PyTorch -> ONNX, dos pesos oficiais |
| check_export_onnx.py, check_cut.py | conferem o ONNX contra o PyTorch e a deteccao de corte |
| build_kernels.ps1 | recompila os kernels CUDA (so quando o .cu muda) |
| build_runtime.ps1, build_installer.ps1 | montam o runtime e o instalador |
| make_samples.ps1 | gera clipes sinteticos de teste |
