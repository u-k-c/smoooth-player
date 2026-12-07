# Lotus - filtro de interpolacao carregado pelo libmpv (vf=vapoursynth).
# Parametros vem de %LOCALAPPDATA%\Lotus\interp.json, gravado pelo app antes de ligar o filtro
# (o Python do VSScript e iniciado uma vez por processo, entao variaveis de ambiente nao servem).
# Variaveis injetadas pelo mpv: video_in, container_fps, display_fps.
#
# Backend: plugin proprio lotus_interp (C++/TensorRT). O A/B (liga/desliga sem reiniciar) e feito
# dentro do plugin, lendo o byte de memoria compartilhada que o app escreve.

import json
import os
from fractions import Fraction
from pathlib import Path

import vapoursynth as vs

core = vs.core
# o padrao do VapourSynth e cache de ate 4 GB. Pouco cache quebra a reproducao: o VS descarta quadros
# de origem que ainda serao pedidos, e o mpv ja nao os tem (medido: 256 MB perde ~50 quadros/s; 768 MB
# desaba depois de ~2 min; 1024 MB fica limpo). Em 4K cada quadro RGBH tem 50 MB: 1 GB toca a 70% da
# velocidade, 2 GB fica limpo (medido 2026-12-04). Ajustado pela resolucao logo abaixo.
cache_mb = os.environ.get("LOTUS_VS_CACHE_MB")

cfg = {"model": "4.6", "scale": 1.0, "fps": 60, "scene_detect": True, "streams": 2}
try:
    cfg.update(json.loads((Path(os.environ["LOCALAPPDATA"]) / "Lotus" / "interp.json").read_text(encoding="utf-8")))
except Exception:
    pass

models = Path(cfg.get("models_dir") or Path(vs.__file__).parent / "plugins" / "models" / "rife")
model_name = cfg["model"]
scale = float(cfg["scale"])
onnx = models / (f"rife_v{model_name}.onnx" if scale == 1 else f"rife_v{model_name}.onnx_scale{scale!r}.onnx")
clip = video_in  # noqa: F821
core.max_cache_size = int(cache_mb) if cache_mb else 1024 * max(1, round(clip.width * clip.height / (1920 * 1080 * 2)))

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
# fracao simples (2, 5/2, 12/5): um 599/300 vindo de fps medio faria todo quadro ser sintetizado, o dobro de trabalho.
# Sem fracao simples por perto e fps variavel: o multiplicador inteiro acompanha o ritmo real de cada trecho
simple = multi.limit_denominator(5)
multi = simple if abs(simple - multi) < multi / 200 else Fraction(max(2, round(multi)))
if not onnx.exists():
    raise vs.Error(f"lotus: modelo nao encontrado: {onnx}")
if multi <= 1:
    clip.set_output()
else:
    core.std.LoadPlugin(cfg["plugin"])
    # sem AssumeFPS: ele trocava a duracao de cada quadro pela media, e video de fps variavel perdia a sincronia com o audio

    # o mpv nao marca _Matrix. Ida e volta usam a mesma matriz, entao a cor de saida nao muda; a matriz so
    # afeta o RGB que o RIFE ve (HDR BT.2020 visto como 709: diferenca pequena para estimar movimento)
    matrix = "709" if clip.height >= 720 else "170m"
    w, h = clip.width, clip.height

    # RIFE exige dimensoes multiplas de 32 (128 no 4.25+), divididas pelo scale
    major, minor = (int(x) for x in model_name.split("_")[0].split(".")[:2])
    mult = int((128 if (major, minor) >= (4, 25) else 32) / scale)

    # YUV 4:2:0 (o normal no mpv): conversao de cor e pad na GPU, dentro do plugin. 4K na CPU nao dava tempo.
    f = clip.format
    gpu_color = f.color_family == vs.YUV and f.sample_type == vs.INTEGER and f.subsampling_w == 1 and f.subsampling_h == 1
    if gpu_color:
        rgb = clip
        pad_w = pad_h = 0
    else:
        rgb = core.resize.Bicubic(clip, format=vs.RGBH, matrix_in_s=matrix, range_in_s="limited")
        pad_w, pad_h = (mult - w % mult) % mult, (mult - h % mult) % mult
        if pad_w or pad_h:
            rgb = core.std.AddBorders(rgb, right=pad_w, bottom=pad_h)

    # cortes de cena: quem detecta e o plugin (o SCDetect e do miscfilters, que o runtime nao traz)
    args = {"matrix": {"2020ncl": 9, "709": 1, "170m": 6}[matrix], "align": mult} if gpu_color else {}
    args["scene_detect"] = int(bool(cfg.get("scene_detect", True)))
    if cfg.get("ab_flag"):
        args["ab_flag"] = cfg["ab_flag"]
    if cfg.get("trt_dir"):
        args["trt_dir"] = cfg["trt_dir"]
    out = core.lotus.RIFE(rgb, onnx=str(onnx), multi_num=multi.numerator, multi_den=multi.denominator,
                          streams=int(cfg.get("streams", 2)), **args)
    if gpu_color:
        out.set_output()
    else:
        if pad_w or pad_h:
            out = core.std.Crop(out, right=pad_w, bottom=pad_h)
        core.resize.Bicubic(out, format=vs.YUV420P10, matrix_s=matrix, range_s="limited").set_output()
