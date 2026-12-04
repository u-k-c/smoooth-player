# Smoooth - prototipo fase 0
# Script VapourSynth carregado pelo mpv (vf=vapoursynth) que interpola o video
# com RIFE 4.x via vs-mlrt (TensorRT) ate o fps alvo, em tempo real.
#
# Variaveis de ambiente (o run.ps1 define):
#   SMOOOTH_FPS    alvo de saida: 60 (padrao), 120, 144 ou "display" (usa o Hz do monitor)
#   SMOOOTH_MODEL  modelo RIFE: 4.6 (padrao; 86 fps em 1080p na 5060 Ti), 4.25_lite, 4.22_lite, 4.25, 4.26 ...
#   SMOOOTH_SCALE  escala do fluxo optico: 1.0 (1080p) ou 0.5 (recomendado para 4K)
#   SMOOOTH_SC     1 = deteccao de cena (precisa do plugin misc), 0 = desliga
#   SMOOOTH_AUTO   1 = ignora os tres primeiros e usa o perfil do autotune.py
#
# Variaveis injetadas pelo mpv: video_in, container_fps, display_fps.

import os
from fractions import Fraction

import vapoursynth as vs
import vsmlrt
from vsmlrt import RIFE, RIFEModel, Backend

core = vs.core

# ---------------------------------------------------------------- parametros
MODELS = {
    "4.6": RIFEModel.v4_6,
    "4.22": RIFEModel.v4_22,
    "4.22_lite": RIFEModel.v4_22_lite,
    "4.25": RIFEModel.v4_25,
    "4.25_lite": RIFEModel.v4_25_lite,
    "4.26": RIFEModel.v4_26,
}
model_name = os.environ.get("SMOOOTH_MODEL", "4.6")
if model_name not in MODELS:
    model_name = "4.6"
model = MODELS[model_name]
scale = float(os.environ.get("SMOOOTH_SCALE", "1.0"))
use_sc = os.environ.get("SMOOOTH_SC", "1") == "1"
fps_env = os.environ.get("SMOOOTH_FPS", "60")

clip = video_in  # noqa: F821  (definido pelo mpv)

# Modo automatico: usa o perfil gerado pelo autotune.py para a resolucao mais proxima
if os.environ.get("SMOOOTH_AUTO") == "1":
    import json
    from pathlib import Path
    prof = Path(os.environ.get("LOCALAPPDATA", Path.home())) / "Smoooth" / "profile.json"
    try:
        by_h = json.loads(prof.read_text(encoding="utf-8"))["by_height"]
        h_key = min(by_h, key=lambda k: abs(int(k) - clip.height))
        pick = by_h[h_key]["choice"]
        if pick.get("model") in MODELS:
            model_name = pick["model"]
            model = MODELS[model_name]
            scale = float(pick["scale"])
            fps_env = str(pick["fps"])
        else:
            fps_env = "0"  # nada cabe: toca sem interpolar
    except Exception:
        pass  # sem perfil: segue com os padroes

# fps de origem: o mpv passa container_fps; se vier vazio, assume 23.976
try:
    src_fps = Fraction(container_fps).limit_denominator(1001)  # noqa: F821
except Exception:
    src_fps = Fraction(0)
if src_fps <= 0:
    src_fps = Fraction(24000, 1001)

# fps alvo; conteudo NTSC (x/1001) vai para 59.94 em vez de 60
if fps_env == "display":
    try:
        target = Fraction(round(float(display_fps)))  # noqa: F821
    except Exception:
        target = Fraction(60)
else:
    target = Fraction(int(fps_env)) if int(fps_env) > 0 else Fraction(0)
if src_fps.denominator == 1001:
    target = target * Fraction(1000, 1001)

multi = target / src_fps
if multi <= 1:
    # video ja esta no fps alvo ou acima: nao interpola
    clip.set_output()
else:
    if multi.denominator == 1:
        multi = int(multi)

    clip = core.std.AssumeFPS(clip, fpsnum=src_fps.numerator, fpsden=src_fps.denominator)

    # ------------------------------------------------ YUV -> RGB half float
    matrix = "709" if clip.height >= 720 else "170m"
    w, h = clip.width, clip.height
    rgb = core.resize.Bicubic(clip, format=vs.RGBH, matrix_in_s=matrix, range_in_s="limited")

    # RIFE exige dimensoes multiplas de 32 (128 no 4.25+), divididas pelo scale: pad e depois crop
    major, minor = (int(x) for x in model_name.split("_")[0].split(".")[:2])
    mult = int((128 if (major, minor) >= (4, 25) else 32) / scale)
    pad_w = (mult - w % mult) % mult
    pad_h = (mult - h % mult) % mult
    if pad_w or pad_h:
        rgb = core.std.AddBorders(rgb, right=pad_w, bottom=pad_h)

    # ------------------------------------------------ deteccao de cena
    if use_sc and hasattr(core, "misc"):
        sc_src = core.resize.Bicubic(rgb, format=vs.GRAY8, matrix_s=matrix)
        sc_src = core.misc.SCDetect(sc_src, threshold=0.12)
        rgb = core.std.CopyFrameProps(rgb, sc_src, props=["_SceneChangeNext", "_SceneChangePrev"])

    # ------------------------------------------------ interpolacao
    backend = Backend.TRT(
        fp16=True,
        output_format=1,      # saida fp16, evita conversao extra
        use_cuda_graph=True,
        num_streams=2,        # suba para 3-4 se a GPU nao estiver a ~95%
        static_shape=True,
    )
    out = RIFE(
        rgb,
        multi=multi,
        scale=scale,
        model=model,
        backend=backend,
        video_player=True,    # caminho otimizado p/ player e multi fracionario (ex.: 5/2)
    )

    if pad_w or pad_h:
        out = core.std.Crop(out, right=pad_w, bottom=pad_h)

    # ------------------------------------------------ RGB -> YUV 10 bit para o mpv
    out = core.resize.Bicubic(out, format=vs.YUV420P10, matrix_s=matrix, range_s="limited")
    out.set_output()
