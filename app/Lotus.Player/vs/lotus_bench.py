"""Benchmarker do Lotus: mede quantos quadros/s o RIFE sintetiza nesta GPU (modelo padrao, 4.25 completo e
meia escala do 4K) e deixa compilados os engines TensorRT das resolucoes comuns: o primeiro video de cada
uma toca sem esperar ~1 min de compilacao.

    python lotus_bench.py <bench.json> <lotus_interp.dll> <trt_dir> <models_dir>

Grava {"results": [{"model", "scale", "width", "height", "synth_fps"}], "complete"} depois de cada caso (se o
app cancelar no meio, o que ja mediu fica); o app acrescenta "gpu".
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

# modelo, scale, tamanho, alinhamento (128 no 4.25+, dividido pelo scale), mede? - o primeiro e o
# Interpolation.DefaultModel, que o Planner usa como base; os sem medida so compilam o engine
CASES = [
    ("4.25_lite", 1.0, 1920, 1080, 128, True),
    ("4.25", 1.0, 1920, 1080, 128, True),
    ("4.25_lite", 0.5, 3840, 2160, 256, True),
    ("4.25_lite", 1.0, 1280, 720, 128, False),
    ("4.25", 1.0, 1280, 720, 128, False),
]
FRAMES = 120
results = []


def save(complete):
    Path(out_path).write_text(json.dumps({"results": results, "complete": complete}, indent=1), encoding="utf-8")


for model, scale, w, h, align, measure in CASES:
    onnx = models / (f"rife_v{model}.onnx" if scale == 1 else f"rife_v{model}.onnx_scale{scale!r}.onnx")
    if not onnx.exists():
        continue
    # dois quadros diferentes alternados, para o RIFE ter o que interpolar
    a = core.std.BlankClip(width=w, height=h, format=vs.YUV420P10, length=1, color=[400, 500, 600])
    b = core.std.BlankClip(width=w, height=h, format=vs.YUV420P10, length=1, color=[600, 520, 480])
    src = core.std.Loop(core.std.Interleave([a, b]), times=FRAMES + 1)
    clip = core.lotus.RIFE(src, onnx=str(onnx), multi_num=2, multi_den=1, trt_dir=trt_dir, streams=2, matrix=1, align=align,
                           scene_detect=0)  # as cores diferentes pareceriam corte, e o RIFE nem rodaria
    clip.get_frame(1)  # compila/carrega o engine fora da medicao
    if not measure:
        print(f"{model} {w}x{h}: engine pronto", flush=True)
        continue
    # a melhor de duas passadas (trechos diferentes, sem cache): uma so variava 20% com a placa acordando, e um
    # numero baixo desliga a interpolacao em 1440p
    synth = 0
    for first in (0, FRAMES * 2):
        t = time.perf_counter()
        for _ in clip[first : first + FRAMES * 2].frames(prefetch=6):
            pass
        synth = max(synth, FRAMES / (time.perf_counter() - t))  # metade dos quadros de saida e sintetizada
    results.append({"model": model, "scale": scale, "width": w, "height": h, "synth_fps": round(synth, 1)})
    print(f"{model} {w}x{h}: {synth:.1f} quadros sintetizados/s", flush=True)
    save(False)

save(True)