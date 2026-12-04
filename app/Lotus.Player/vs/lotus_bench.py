"""Benchmarker do Lotus: mede quantos quadros/s o RIFE padrao sintetiza nesta GPU e ja deixa o engine
TensorRT de 1080p compilado (o primeiro video toca sem esperar a compilacao).

    python lotus_bench.py <bench.json> <lotus_interp.dll> <trt_dir> <models_dir>

Grava {"results": [{"model", "scale", "width", "height", "synth_fps"}]}; o app acrescenta "gpu".
Entrada em YUV420P10, como no player: mede o caminho real (conversao de cor na GPU) e compila o mesmo engine.
"""
import json
import sys
import time
from pathlib import Path

import vapoursynth as vs

out_path, plugin, trt_dir, models = sys.argv[1], sys.argv[2], sys.argv[3], Path(sys.argv[4])
core = vs.core
core.max_cache_size = 1024
core.std.LoadPlugin(plugin)

# modelo, scale, tamanho, alinhamento (4.25+ pede multiplo de 128) - igual ao Interpolation.DefaultModel
CASES = [("4.25_lite", 1.0, 1920, 1080, 128)]
FRAMES = 120
results = []
for model, scale, w, h, align in CASES:
    onnx = models / f"rife_v{model}.onnx"
    if not onnx.exists():
        continue
    # dois quadros diferentes alternados, para o RIFE ter o que interpolar
    a = core.std.BlankClip(width=w, height=h, format=vs.YUV420P10, length=1, color=[400, 500, 600])
    b = core.std.BlankClip(width=w, height=h, format=vs.YUV420P10, length=1, color=[600, 520, 480])
    src = core.std.Loop(core.std.Interleave([a, b]), times=FRAMES // 2 + 1)
    clip = core.lotus.RIFE(src, onnx=str(onnx), multi_num=2, multi_den=1, trt_dir=trt_dir, streams=2, matrix=1, align=align)
    clip.get_frame(1)  # compila/carrega o engine fora da medicao
    t = time.perf_counter()
    for _ in clip[: FRAMES * 2].frames(prefetch=6):
        pass
    synth = FRAMES / (time.perf_counter() - t)  # metade dos quadros de saida e sintetizada
    results.append({"model": model, "scale": scale, "width": w, "height": h, "synth_fps": round(synth, 1)})
    print(f"{model} {w}x{h}: {synth:.1f} quadros sintetizados/s", flush=True)

Path(out_path).write_text(json.dumps({"results": results}, indent=1), encoding="utf-8")