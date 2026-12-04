"""Confere o plugin lotus_interp contra o vs-mlrt e mede fps/memoria.

    python test_lotus_interp.py lotus|mlrt|rtx|compare [W H MULTI]

lotus/mlrt: renderiza 240 quadros com um backend e imprime fps e memoria do processo.
compare: diferenca media por quadro entre os dois (deve ficar perto de 0; fp16 nao e bit a bit).
"""
import ctypes
import os
import ctypes.wintypes as wt
import sys
import time
from fractions import Fraction
from pathlib import Path

import numpy as np
import vapoursynth as vs

core = vs.core
ROOT = Path(__file__).resolve().parent.parent
PLUGINS = Path(vs.__file__).parent / "plugins"
mode = sys.argv[1]
W, H = (int(sys.argv[2]), int(sys.argv[3])) if len(sys.argv) > 3 else (1920, 1152)  # 4.25: multiplo de 128
MULTI = Fraction(sys.argv[4]) if len(sys.argv) > 4 else Fraction(5, 2)
N = 240
MODEL = os.environ.get("LOTUS_TEST_MODEL", "4.25_lite")

# padrao em movimento (sem precisar de filtro de leitura de video)
yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)


def draw(n, f):
    out = f.copy()
    for p in range(3):
        v = 0.5 + 0.5 * np.sin((xx - 6 * n) * 0.013 * (p + 1)) * np.cos((yy - 4 * n) * 0.011)
        np.asarray(out[p])[:] = v.astype(np.float16)
    return out


# 8 quadros gerados uma vez e repetidos: o gerador em numpy nao pode limitar o fps medido
blank = core.std.BlankClip(width=W, height=H, format=vs.RGBH, length=8, fpsnum=24000, fpsden=1001)
src = core.std.Loop(core.std.ModifyFrame(blank, blank, draw), times=N // 8)


def lotus():
    core.std.LoadPlugin(str(ROOT / "native" / "build" / "Release" / "lotus_interp.dll"))
    return core.lotus.RIFE(src, onnx=str(PLUGINS / "models" / "rife" / f"rife_v{MODEL}.onnx"),
                           multi_num=MULTI.numerator, multi_den=MULTI.denominator,
                           trt_dir=str(PLUGINS / "vsmlrt-cuda"), streams=2)


def mlrt(rtx=False):
    from vsmlrt import RIFE, RIFEModel, Backend
    m = int(MULTI) if MULTI.denominator == 1 else MULTI
    backend = (Backend.TRT_RTX(fp16=True, num_streams=2, use_cuda_graph=True) if rtx else
               Backend.TRT(fp16=True, output_format=1, num_streams=2, static_shape=True))
    return RIFE(src, multi=m, model=getattr(RIFEModel, "v" + MODEL.replace(".", "_")), video_player=True, backend=backend)


class PMC(ctypes.Structure):
    _fields_ = [("cb", wt.DWORD), ("PageFaultCount", wt.DWORD)] + [(n, ctypes.c_size_t) for n in (
        "PeakWorkingSetSize", "WorkingSetSize", "QuotaPeakPagedPoolUsage", "QuotaPagedPoolUsage",
        "QuotaPeakNonPagedPoolUsage", "QuotaNonPagedPoolUsage", "PagefileUsage", "PeakPagefileUsage", "PrivateUsage")]


def mem():
    c = PMC(cb=ctypes.sizeof(PMC))
    ctypes.windll.psapi.GetProcessMemoryInfo(ctypes.c_void_p(-1), ctypes.byref(c), c.cb)  # -1 = processo atual
    return f"ws={c.WorkingSetSize >> 20} MB pico={c.PeakWorkingSetSize >> 20} MB privada={c.PrivateUsage >> 20} MB"


if mode == "compare":
    a, b = lotus(), mlrt()
    assert a.num_frames == b.num_frames and a.fps == b.fps, (a, b)
    diffs = [core.std.PlaneStats(a, b, plane=p) for p in range(3)]
    worst = 0.0
    for n in range(0, 60):
        d = max(c.get_frame(n).props["PlaneStatsDiff"] for c in diffs)
        worst = max(worst, d)
    print(f"maior diferenca media por quadro: {worst:.7f} (0..1)")
    # sanidade: o quadro interpolado 1 (t=0.4) tem que diferir do original 0
    moved = core.std.PlaneStats(a[1], core.std.AssumeFPS(src[0], src=a), plane=0).get_frame(0).props["PlaneStatsDiff"]
    print(f"interpolado vs original: {moved:.5f}")
    assert moved > 0.005, "o plugin nao interpolou"
    # o quadro do meio tem que ter o brilho dos vizinhos: o RIFE 4.6 no TensorRT 10.16 (RTX 50) saia escuro e listrado
    avg = lambda c: c.get_frame(0).props["PlaneStatsAverage"]
    mid = avg(core.std.PlaneStats(a[1], plane=0))
    nb = (avg(core.std.PlaneStats(src[0], plane=0)) + avg(core.std.PlaneStats(src[1], plane=0))) / 2
    print(f"brilho interpolado {mid:.4f} vs vizinhos {nb:.4f}")
    assert abs(mid - nb) < 0.005, "quadro interpolado corrompido"  # 4.6: 0,016; 4.25 lite: 0,0001
    assert worst < 0.01, "saidas divergem"
    print("OK")
else:
    clip = lotus() if mode == "lotus" else mlrt(rtx=mode == "rtx")
    clip.get_frame(0)  # engine pronto
    t = time.perf_counter()
    for f in clip.frames(prefetch=6):
        pass
    dt = time.perf_counter() - t
    print(f"{mode} {W}x{H} x{MULTI}: {clip.num_frames / dt:.1f} fps saida | {mem()}")
