"""Confere a deteccao de corte do lotus_interp: no corte o quadro gerado repete o de origem, em movimento nao.

    python tools/check_cut.py <lotus_interp.dll> <pasta do runtime com models/ e trt/>
"""
import sys
from pathlib import Path

import numpy as np
import vapoursynth as vs

W, H, N, CUT = 1920, 1080, 10, 5  # corte entre os quadros 4 e 5
core = vs.core
dll, runtime = sys.argv[1], Path(sys.argv[2])
core.std.LoadPlugin(dll)
noise = np.random.default_rng(1).integers(-20, 20, (H // 8, W // 8)).repeat(8, 0).repeat(8, 1)


def draw(n, f):
    o = f.copy()
    base = (60 if n < CUT else 170) + noise
    np.asarray(o[0])[:] = np.roll(base, 12 * n, 1).astype(np.uint8)  # panoramica de 12 px por quadro
    np.asarray(o[1])[:] = 128
    np.asarray(o[2])[:] = 128
    return o


blank = core.std.BlankClip(width=W, height=H, format=vs.YUV420P8, length=N)
src = core.std.ModifyFrame(blank, blank, draw)
out = core.lotus.RIFE(src, onnx=str(runtime / "models/rife/rife_v4.25.onnx"), multi_num=2, multi_den=1,
                      trt_dir=str(runtime / "trt"), matrix=1, align=128)
y = lambda clip, n: np.asarray(clip.get_frame(n)[0]).astype(int)
for k in range(N - 1):
    repeated = np.abs(y(out, 2 * k + 1) - y(src, k)).mean() < 0.5
    assert repeated == (k == CUT - 1), f"par {k}: {'repetiu' if repeated else 'interpolou'}"
print("ok")
