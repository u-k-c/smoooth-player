# Lotus - filtro de interpolacao carregado pelo libmpv (vf=vapoursynth).
# Parametros vem de %LOCALAPPDATA%\Lotus\interp.json, gravado pelo app antes de ligar o filtro
# (o Python do VSScript e iniciado uma vez por processo, entao variaveis de ambiente nao servem).
# Variaveis injetadas pelo mpv: video_in, container_fps, display_fps.
#
# Backend atual: vs-mlrt (TensorRT). Sera trocado pelo plugin proprio lotus_interp (fase 2).

import json
import os
from fractions import Fraction
from pathlib import Path

import vapoursynth as vs
from vsmlrt import RIFE, RIFEModel, Backend

core = vs.core
# o padrao do VapourSynth e cache de ate 4 GB; para tocar em tempo real poucos quadros bastam
core.max_cache_size = int(os.environ.get("LOTUS_VS_CACHE_MB", "768"))

MODELS = {
    "4.6": RIFEModel.v4_6,
    "4.22": RIFEModel.v4_22,
    "4.22_lite": RIFEModel.v4_22_lite,
    "4.25": RIFEModel.v4_25,
    "4.25_lite": RIFEModel.v4_25_lite,
    "4.26": RIFEModel.v4_26,
}

cfg = {"model": "4.6", "scale": 1.0, "fps": 60, "scene_detect": True, "streams": 2}
try:
    cfg.update(json.loads((Path(os.environ["LOCALAPPDATA"]) / "Lotus" / "interp.json").read_text(encoding="utf-8")))
except Exception:
    pass

model_name = cfg["model"] if cfg["model"] in MODELS else "4.6"
scale = float(cfg["scale"])
clip = video_in  # noqa: F821

try:
    src_fps = Fraction(container_fps).limit_denominator(1001)  # noqa: F821
except Exception:
    src_fps = Fraction(0)
if src_fps <= 0:
    src_fps = Fraction(24000, 1001)

target = Fraction(int(cfg["fps"]))
if src_fps.denominator == 1001:
    target *= Fraction(1000, 1001)  # 23.976 -> 59.94, sem quadro duplicado a cada 1000

multi = target / src_fps
if multi <= 1:
    clip.set_output()
else:
    if multi.denominator == 1:
        multi = int(multi)
    clip = core.std.AssumeFPS(clip, fpsnum=src_fps.numerator, fpsden=src_fps.denominator)

    matrix = "709" if clip.height >= 720 else "170m"
    w, h = clip.width, clip.height
    rgb = core.resize.Bicubic(clip, format=vs.RGBH, matrix_in_s=matrix, range_in_s="limited")

    # RIFE exige dimensoes multiplas de 32 (128 no 4.25+), divididas pelo scale
    major, minor = (int(x) for x in model_name.split("_")[0].split(".")[:2])
    mult = int((128 if (major, minor) >= (4, 25) else 32) / scale)
    pad_w, pad_h = (mult - w % mult) % mult, (mult - h % mult) % mult
    if pad_w or pad_h:
        rgb = core.std.AddBorders(rgb, right=pad_w, bottom=pad_h)

    if cfg.get("scene_detect") and hasattr(core, "misc"):
        sc = core.misc.SCDetect(core.resize.Bicubic(rgb, format=vs.GRAY8, matrix_s=matrix), threshold=0.12)
        rgb = core.std.CopyFrameProps(rgb, sc, props=["_SceneChangeNext", "_SceneChangePrev"])

    out = RIFE(
        rgb, multi=multi, scale=scale, model=MODELS[model_name],
        backend=Backend.TRT(fp16=True, output_format=1, use_cuda_graph=True,
                            num_streams=int(cfg.get("streams", 2)), static_shape=True),
        video_player=True,
    )
    if pad_w or pad_h:
        out = core.std.Crop(out, right=pad_w, bottom=pad_h)
    out = core.resize.Bicubic(out, format=vs.YUV420P10, matrix_s=matrix, range_s="limited")

    # A/B sem reinicio: "plain" repete os quadros originais no mesmo fps de saida; a cada quadro um byte
    # em memoria compartilhada (o app escreve) escolhe qual sai. Desligado, o RIFE nem e chamado.
    flag_name = cfg.get("ab_flag")
    if flag_name:
        import mmap
        flag = mmap.mmap(-1, 1, tagname=flag_name)
        m = Fraction(multi)
        plain = core.std.Interleave([core.resize.Bicubic(clip, format=vs.YUV420P10)] * m.numerator)
        if m.denominator > 1:
            plain = core.std.SelectEvery(plain, cycle=m.denominator, offsets=[0])
        if plain.num_frames < out.num_frames:
            plain = plain + plain[-1] * (out.num_frames - plain.num_frames)
        plain = core.std.AssumeFPS(plain[:out.num_frames], src=out)
        interp = out
        out = core.std.FrameEval(interp, lambda n: interp if flag[0] else plain)
    out.set_output()
