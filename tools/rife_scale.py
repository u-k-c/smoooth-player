"""Gera a variante de meia escala de um RIFE v1 (4.25 lite) para acima de 1440p.

    python tools/rife_scale.py <rife_v4.25_lite.onnx>  ->  <onnx>_scale0.5.onnx

O "scale 0.5" do vs-mlrt so reduz as convolucoes; em 4K o que pesa sao os warps, Resize e transposicoes
em resolucao cheia (perfil do TensorRT: as convs sao ~15% do tempo). Esta variante e o mesmo modelo
cortado antes do warp final: devolve so o fluxo (4 canais) e a mascara (1, antes do sigmoid), na
resolucao da entrada. O lotus_interp roda ele em meia resolucao e faz o warp e a mistura em resolucao
cheia num kernel CUDA, direto no YUV. O nome da saida (lotus_flow_mask) e o que liga esse modo no plugin.
"""
import sys

import onnx
from onnx import helper

src = sys.argv[1]
m = onnx.load(src)
g = m.graph
byname = {n.name: n for n in g.node}
flow = byname["/Add_7"].output[0]           # fluxo final [1, 4, h, w]: (x, y) do quadro a, (x, y) do b
mask = byname["/Sigmoid"].input[0]          # mascara antes do sigmoid [1, 1, h, w]
assert byname["/Reshape_10"].input[0] == flow, "ultimo warp com formato inesperado"
g.node.append(helper.make_node("Concat", [flow, mask], ["lotus_flow_mask"], axis=1))
out = helper.make_tensor_value_info("lotus_flow_mask", onnx.TensorProto.FLOAT, [1, 5, "height", "width"])
del g.output[:]
g.output.append(out)

# tira o que nao chega mais na saida
need, keep = {"lotus_flow_mask"}, []
for n in reversed(g.node):
    if any(o in need for o in n.output):
        keep.append(n)
        need.update(n.input)
del g.node[:]
g.node.extend(reversed(keep))
inits = [i for i in g.initializer if i.name in need]
del g.initializer[:]
g.initializer.extend(inits)
onnx.checker.check_model(m)
dst = f"{src}_scale0.5.onnx"
onnx.save(m, dst)
print(dst)
