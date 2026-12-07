"""Compila (ou carrega) o engine TensorRT de um video antes de o filtro entrar no mpv.

    python lotus_warm.py <interp.json> <largura> <altura>

O mpv bloqueia ate o filtro VapourSynth ficar pronto: engine novo (~1 min) deixava a janela "nao esta respondendo" e o
video preto. Aqui o engine e compilado num processo a parte, com o video tocando normal; o filtro entra depois, com o
engine ja em cache. Le o mesmo interp.json do lotus_rife.vpy e usa o mesmo modelo/alinhamento.
"""
import json
import sys
from pathlib import Path

import vapoursynth as vs

cfg = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
w, h = int(sys.argv[2]), int(sys.argv[3])
model, scale = cfg["model"], float(cfg["scale"])
onnx = Path(cfg["models_dir"]) / (f"rife_v{model}.onnx" if scale == 1 else f"rife_v{model}.onnx_scale{scale!r}.onnx")
major, minor = (int(x) for x in model.split("_")[0].split(".")[:2])
align = int((128 if (major, minor) >= (4, 25) else 32) / scale)

core = vs.core
core.max_cache_size = 512
core.std.LoadPlugin(cfg["plugin"])
a = core.std.BlankClip(width=w, height=h, format=vs.YUV420P8, length=1, color=[100, 120, 140])
b = core.std.BlankClip(width=w, height=h, format=vs.YUV420P8, length=1, color=[140, 130, 120])
clip = core.lotus.RIFE(core.std.Interleave([a, b]), onnx=str(onnx), multi_num=2, multi_den=1, trt_dir=cfg["trt_dir"],
                       streams=int(cfg.get("streams", 2)), matrix=1, align=align, scene_detect=0)  # as cores diferentes pareceriam corte
clip.get_frame(1)
print("engine pronto", flush=True)
