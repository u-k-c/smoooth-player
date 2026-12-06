# models/ - licencas dos pesos RIFE

Os ONNX nao ficam no git: `python tools/export_onnx.py 4.25` (ou `4.25_lite`, com `--flow-only` para a variante de 4K)
baixa o `flownet.pkl` oficial do Practical-RIFE, confere o SHA-256 e gera o ONNX no formato do `lotus_interp`.
`tools/build_runtime.ps1` faz isso para o instalador. Engines TensorRT (`.engine`/`.plan`) tambem nao entram no git:
sao especificos de GPU, driver e resolucao e vao para o cache do usuario.

- `LICENSE-Practical-RIFE.txt`: pesos e arquitetura (hzwer, MIT). Vai no "Sobre" e em `licenses/` do instalador.
- `LICENSE-vs-rife.txt`: a organizacao do grafo (grade e divisor como entrada, versoes 4.25) segue o vs-rife (HolyWu, MIT).
