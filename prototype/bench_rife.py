"""
Smoooth - benchmark offline do RIFE (vs-mlrt + TensorRT).

Mede quantos quadros de SAIDA por segundo a GPU consegue gerar, sem player no
meio. Esse e o numero que decide a viabilidade: para tocar 24->60 em tempo real
voce precisa de >= 60 fps aqui, e de preferencia >= 80 (30% de folga para
decodificacao, conversao de cor, apresentacao e picos).

Uso (no venv/portable do VapourSynth):
    python bench_rife.py VIDEO.mkv
    python bench_rife.py VIDEO.mkv --height 2160 --scale 0.5
    python bench_rife.py VIDEO.mkv --models 4.6 4.22_lite 4.25_lite --target 60 120
    python bench_rife.py --synthetic --height 1080      # sem arquivo de video

A 1a execucao de cada combinacao modelo/resolucao CONSTROI o engine TensorRT
(pode levar de 2 a 10 min). As seguintes reaproveitam o cache. Rode o benchmark
antes de abrir o player, para o mpv nao ficar "travado" construindo o engine.
"""

import argparse
import subprocess
import sys
import time
from fractions import Fraction

import vapoursynth as vs
from vsmlrt import RIFE, RIFEModel, Backend

core = vs.core

MODELS = {
    "4.6": RIFEModel.v4_6,
    "4.22": RIFEModel.v4_22,
    "4.22_lite": RIFEModel.v4_22_lite,
    "4.25": RIFEModel.v4_25,
    "4.25_lite": RIFEModel.v4_25_lite,
    "4.26": RIFEModel.v4_26,
}


def load_source(path: str | None, height: int, frames: int) -> vs.VideoNode:
    if path is None:
        # quadros sinteticos (o custo do RIFE independe do conteudo; serve so p/ throughput)
        w = height * 16 // 9
        parts = [core.std.BlankClip(width=w, height=height, format=vs.YUV420P8, length=1,
                                    fpsnum=24000, fpsden=1001, color=[16 + 25 * i, 128, 128])
                 for i in range(8)]
        return core.std.Loop(core.std.Splice(parts), times=frames // 8 + 1)[:frames]
    if hasattr(core, "bs"):
        src = core.bs.VideoSource(path)
    elif hasattr(core, "lsmas"):
        src = core.lsmas.LWLibavSource(path)
    elif hasattr(core, "ffms2"):
        src = core.ffms2.Source(path)
    else:
        sys.exit("Nenhum plugin de leitura encontrado. Instale BestSource (bs), L-SMASH (lsmas) ou ffms2.")
    if src.height != height:
        w = round(src.width * height / src.height / 2) * 2
        src = core.resize.Bicubic(src, width=w, height=height)
    start = min(src.num_frames // 4, max(0, src.num_frames - frames - 1))
    return src[start:start + frames]


def align_for(model: str) -> int:
    """RIFE 4.25+ exige dimensoes multiplas de 128; os anteriores, de 32."""
    major, minor = (int(x) for x in model.split("_")[0].split(".")[:2])
    return 128 if (major, minor) >= (4, 25) else 32


def to_rgbh(clip: vs.VideoNode, scale: float, model: str = "4.6") -> vs.VideoNode:
    matrix = "709" if clip.height >= 720 else "170m"
    rgb = core.resize.Bicubic(clip, format=vs.RGBH, matrix_in_s=matrix, range_in_s="limited")
    mult = int(align_for(model) / scale)
    pw, ph = (mult - rgb.width % mult) % mult, (mult - rgb.height % mult) % mult
    if pw or ph:
        rgb = core.std.AddBorders(rgb, right=pw, bottom=ph)
    return rgb


def run(clip: vs.VideoNode, model: str, target: int, scale: float, streams: int) -> float:
    src_fps = clip.fps if clip.fps > 0 else Fraction(24000, 1001)
    tgt = Fraction(target) * (Fraction(1000, 1001) if src_fps.denominator == 1001 else 1)
    multi = tgt / src_fps
    multi = int(multi) if multi.denominator == 1 else multi
    out = RIFE(
        to_rgbh(clip, scale, model), multi=multi, scale=scale, model=MODELS[model],
        backend=Backend.TRT(fp16=True, output_format=1, use_cuda_graph=True,
                            num_streams=streams, static_shape=True),
        video_player=True,
    )
    # aquece (constroi/carrega o engine) fora da medicao
    out.get_frame(0)
    n = out.num_frames
    t0 = time.perf_counter()
    for _ in out.frames(close=True):
        pass
    dt = time.perf_counter() - t0
    return n / dt


def gpu_info() -> str:
    try:
        q = "name,driver_version,memory.used,memory.total,temperature.gpu,clocks.gr"
        return subprocess.check_output(
            ["nvidia-smi", f"--query-gpu={q}", "--format=csv,noheader"], text=True).strip()
    except Exception:
        return "nvidia-smi indisponivel"


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("video", nargs="?")
    ap.add_argument("--synthetic", action="store_true")
    ap.add_argument("--height", type=int, default=1080)
    ap.add_argument("--frames", type=int, default=480, help="quadros de ENTRADA medidos")
    ap.add_argument("--models", nargs="+", default=["4.6", "4.25_lite", "4.22_lite"])
    ap.add_argument("--target", nargs="+", type=int, default=[60])
    ap.add_argument("--scale", type=float, default=1.0)
    ap.add_argument("--streams", type=int, default=2)
    a = ap.parse_args()
    if not a.video and not a.synthetic:
        ap.error("informe um VIDEO ou use --synthetic")

    print(f"VapourSynth {core.core_version.release_major} | GPU: {gpu_info()}")
    src = load_source(None if a.synthetic else a.video, a.height, a.frames)
    print(f"Fonte: {src.width}x{src.height} @ {float(src.fps):.3f} fps, {src.num_frames} quadros\n")
    print(f"{'modelo':<11}{'alvo':>6}{'fps medido':>13}{'folga':>9}  veredito")
    for m in a.models:
        for t in a.target:
            try:
                fps = run(src, m, t, a.scale, a.streams)
            except Exception as e:  # noqa: BLE001
                print(f"{m:<11}{t:>6}{'erro':>13}           {e}")
                continue
            ratio = fps / t
            verdict = "OK" if ratio >= 1.3 else ("no limite" if ratio >= 1.0 else "NAO cabe")
            print(f"{m:<11}{t:>6}{fps:>13.1f}{ratio:>8.2f}x  {verdict}")
    print(f"\nGPU depois: {gpu_info()}")


if __name__ == "__main__":
    main()
