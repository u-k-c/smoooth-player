"""Benchmarker do Lotus: mede quantos quadros/s o RIFE sintetiza nesta GPU e ja deixa os engines
TensorRT compilados para 1080p e 4K (o primeiro video toca sem esperar a compilacao).

    python lotus_bench.py <bench.json> <lotus_interp.dll> <trt_dir> <models_dir>

Grava {"gpu": ..., "results": [{"model", "scale", "width", "height", "synth_fps"}]}.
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

CASES = [("4.6", 1.0, 1920, 1088), ("4.6", 0.5, 3840, 2176)]
FRAMES = 120
results = []
for model, scale, w, h in CASES:
    onnx = models / (f"rife_v{model}.onnx" if scale == 1 else f"rife_v{model}.onnx_scale{scale!r}.onnx")
    if not onnx.exists():
        continue
    # dois quadros diferentes alternados, para o RIFE ter o que interpolar
    a = core.std.BlankClip(width=w, height=h, format=vs.RGBH, length=1, color=[0.2, 0.4, 0.6])
    b = core.std.BlankClip(width=w, height=h, format=vs.RGBH, length=1, color=[0.6, 0.3, 0.1])
    src = core.std.Loop(core.std.Interleave([a, b]), times=FRAMES // 2 + 1)
    clip = core.lotus.RIFE(src, onnx=str(onnx), multi_num=2, multi_den=1, trt_dir=trt_dir, streams=2)
    clip.get_frame(1)  # compila/carrega o engine fora da medicao
    t = time.perf_counter()
    for _ in clip[: FRAMES * 2].frames(prefetch=6):
        pass
    synth = FRAMES / (time.perf_counter() - t)  # metade dos quadros de saida e sintetizada
    results.append({"model": model, "scale": scale, "width": w, "height": h, "synth_fps": round(synth, 1)})
    print(f"{model} scale {scale} {w}x{h}: {synth:.1f} quadros sintetizados/s", flush=True)

Path(out_path).write_text(json.dumps({"results": results}, indent=1), encoding="utf-8")
