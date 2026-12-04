"""
Smoooth - autotune da fase 0: detecta o PC, mede e grava um perfil automatico.

E a versao em miniatura do "motor adaptativo" do produto:
  1. Detecta GPU (fabricante, VRAM, compute capability/tensor cores), driver,
     link PCIe, Hz do monitor e se esta na bateria.
  2. Mede a CAPACIDADE de sintese (quadros interpolados/s) de cada candidato
     (modelo x scale) na resolucao pedida. O custo por quadro sintetizado e
     ~constante, entao uma medida por candidato serve para todos os alvos de fps.
  3. Escolhe, para cada resolucao, o melhor par (fps alvo, modelo, scale) que
     cabe com folga, e grava em %LOCALAPPDATA%\\Smoooth\\profile.json.
O rife_mpv.vpy le esse perfil quando voce nao forca SMOOOTH_MODEL/FPS/SCALE.

Uso:
    python autotune.py VIDEO_1080p.mkv                 # perfil para 1080p
    python autotune.py VIDEO.mkv --heights 1080 2160   # 1080p e 4K
    python autotune.py --synthetic --heights 1080 1440 2160
    python autotune.py --dry-run                       # so mostra o hardware
"""

import argparse
import ctypes
import json
import os
import subprocess
import sys
import time
from fractions import Fraction
from pathlib import Path

PROFILE = Path(os.environ.get("LOCALAPPDATA", Path.home())) / "Smoooth" / "profile.json"

# Candidatos do melhor para o mais leve. "q" = nota de qualidade relativa (heuristica,
# ajuste depois de comparar no olho). scale 0.5 = fluxo optico em meia resolucao.
CANDIDATES = [
    {"model": "4.25", "scale": 1.0, "q": 100},
    {"model": "4.6", "scale": 1.0, "q": 92},
    {"model": "4.25_lite", "scale": 1.0, "q": 90},
    {"model": "4.22_lite", "scale": 1.0, "q": 88},
    {"model": "4.6", "scale": 0.5, "q": 75},  # 4.22_lite/4.25_lite nao aceitam scale 0.5
]
HEADROOM = 1.3        # capacidade precisa ser >= 1.3x a demanda
VRAM_RESERVE_MB = 1500  # deixa espaco para o navegador/jogo/compositor


# ------------------------------------------------------------------ hardware
def nvidia() -> dict | None:
    q = "name,driver_version,memory.total,memory.used,compute_cap,pcie.link.gen.max,pcie.link.width.max,power.limit"
    try:
        out = subprocess.check_output(
            ["nvidia-smi", f"--query-gpu={q}", "--format=csv,noheader,nounits"], text=True)
    except Exception:
        return None
    f = [x.strip() for x in out.splitlines()[0].split(",")]
    cc = float(f[4]) if f[4] not in ("", "[N/A]") else 0.0
    return {
        "vendor": "nvidia", "name": f[0], "driver": f[1],
        "vram_mb": int(float(f[2])), "vram_used_mb": int(float(f[3])),
        "compute_cap": cc,
        "tensor_cores": cc >= 7.0 and "GTX 16" not in f[0],  # Turing GTX 16xx nao tem
        "pcie": f"Gen{f[5]} x{f[6]}", "power_limit_w": f[7],
    }


def display_hz() -> int:
    if sys.platform != "win32":
        return 60

    class DEVMODEW(ctypes.Structure):
        _fields_ = [("dmDeviceName", ctypes.c_wchar * 32), ("dmSpecVersion", ctypes.c_ushort),
                    ("dmDriverVersion", ctypes.c_ushort), ("dmSize", ctypes.c_ushort),
                    ("dmDriverExtra", ctypes.c_ushort), ("dmFields", ctypes.c_ulong),
                    ("_union", ctypes.c_byte * 16), ("dmColor", ctypes.c_short),
                    ("dmDuplex", ctypes.c_short), ("dmYResolution", ctypes.c_short),
                    ("dmTTOption", ctypes.c_short), ("dmCollate", ctypes.c_short),
                    ("dmFormName", ctypes.c_wchar * 32), ("dmLogPixels", ctypes.c_ushort),
                    ("dmBitsPerPel", ctypes.c_ulong), ("dmPelsWidth", ctypes.c_ulong),
                    ("dmPelsHeight", ctypes.c_ulong), ("dmDisplayFlags", ctypes.c_ulong),
                    ("dmDisplayFrequency", ctypes.c_ulong)]
    dm = DEVMODEW()
    dm.dmSize = ctypes.sizeof(DEVMODEW)
    if ctypes.windll.user32.EnumDisplaySettingsW(None, -1, ctypes.byref(dm)):  # ENUM_CURRENT_SETTINGS
        return int(dm.dmDisplayFrequency) or 60
    return 60


def on_battery() -> bool:
    if sys.platform != "win32":
        return False

    class SPS(ctypes.Structure):
        _fields_ = [("ACLineStatus", ctypes.c_byte), ("BatteryFlag", ctypes.c_byte),
                    ("BatteryLifePercent", ctypes.c_byte), ("SystemStatusFlag", ctypes.c_byte),
                    ("BatteryLifeTime", ctypes.c_ulong), ("BatteryFullLifeTime", ctypes.c_ulong)]
    s = SPS()
    return bool(ctypes.windll.kernel32.GetSystemPowerStatus(ctypes.byref(s))) and s.ACLineStatus == 0


# ------------------------------------------------------------------ decisao
def synth_per_second(src: Fraction, tgt: Fraction) -> float:
    """Quadros que o RIFE precisa GERAR por segundo (os coincidentes com originais saem gratis)."""
    m = tgt / src
    return float(tgt - tgt / m.numerator)


def targets_for(hz: int) -> list[int]:
    """Alvos de fps com cadencia limpa no monitor: Hz, Hz/2, Hz/3... ate 48, mais 60 se couber."""
    t = sorted({round(hz / k) for k in range(1, 7) if 48 <= hz / k <= 144} | ({60} if hz >= 60 else set()),
               reverse=True)
    return t


def choose(capacity: dict, hz: int, vram_ok: dict, src=Fraction(24000, 1001),
           prefer: str = "fluidez") -> dict:
    """prefer="fluidez": maior fps alvo que cabe, e dentro dele a melhor qualidade.
    prefer="qualidade": melhor modelo que segura pelo menos 60 (ou Hz/2), depois o maior fps."""
    if prefer == "qualidade":
        floor = min(60, max(targets_for(hz)))
        for c in sorted(CANDIDATES, key=lambda c: -c["q"]):
            for tgt in targets_for(hz):
                if tgt < floor:
                    continue
                need = synth_per_second(src, Fraction(tgt) * Fraction(1000, 1001))
                if capacity.get(key(c), 0) >= need * HEADROOM and vram_ok.get(key(c), True):
                    return {**c, "fps": tgt, "need_synth": round(need, 1),
                            "capacity": round(capacity[key(c)], 1)}
    for tgt in targets_for(hz):
        need = synth_per_second(src, Fraction(tgt) * Fraction(1000, 1001))
        ok = [c for c in CANDIDATES
              if capacity.get(key(c), 0) >= need * HEADROOM and vram_ok.get(key(c), True)]
        if ok:
            best = max(ok, key=lambda c: c["q"])
            return {**best, "fps": tgt, "need_synth": round(need, 1),
                    "capacity": round(capacity[key(best)], 1)}
    return {"model": None, "fps": None, "note": "nada cabe: usar tier leve (FRUC) ou desligar"}


def key(c: dict) -> str:
    return f'{c["model"]}@{c["scale"]}'


# ------------------------------------------------------------------ medicao
def measure(src_clip, cand: dict, frames: int) -> tuple[float, int]:
    """Capacidade de sintese (quadros gerados/s) a 2x e pico de VRAM usado (MB)."""
    import vapoursynth as vs  # noqa: F401
    from bench_rife import run
    clip = src_clip[:frames]
    fps_out = run(clip, cand["model"], target=48, scale=cand["scale"], streams=2)  # 24->48 = 2x
    g = nvidia() or {}
    # a 2x metade da saida e sintetizada; originais custam pouco mas nao zero -> conservador
    return fps_out / 2, g.get("vram_used_mb", 0)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("video", nargs="?")
    ap.add_argument("--synthetic", action="store_true")
    ap.add_argument("--heights", nargs="+", type=int, default=[1080])
    ap.add_argument("--frames", type=int, default=240)
    ap.add_argument("--prefer", choices=["fluidez", "qualidade"], default="fluidez")
    ap.add_argument("--dry-run", action="store_true")
    a = ap.parse_args()

    gpu = nvidia()
    hz = display_hz()
    batt = on_battery()
    print("Hardware detectado:")
    print(json.dumps({"gpu": gpu, "display_hz": hz, "on_battery": batt}, indent=2, ensure_ascii=False))
    if gpu is None:
        sys.exit("Sem GPU NVIDIA: o prototipo so tem o backend TensorRT. O produto usaria ncnn/Vulkan ou AMF aqui.")
    if not gpu["tensor_cores"]:
        print("Aviso: sem tensor cores; o produto escolheria FRUC/ncnn. Medindo mesmo assim.")
    if batt:
        print("Aviso: na bateria. O produto limitaria o alvo a 60 fps e usaria o modelo lite.")
    print(f"Alvos com cadencia limpa para {hz} Hz: {targets_for(hz)}")
    if a.dry_run:
        return
    if not a.video and not a.synthetic:
        ap.error("informe um VIDEO ou use --synthetic")

    from bench_rife import load_source
    profile = {"created": time.strftime("%Y-%m-%d %H:%M"), "gpu": gpu, "display_hz": hz, "by_height": {}}
    budget = gpu["vram_mb"] - VRAM_RESERVE_MB
    for h in a.heights:
        print(f"\n== {h}p")
        src = load_source(None if a.synthetic else a.video, h, a.frames)
        cap, vram_ok = {}, {}
        for c in CANDIDATES:
            if h <= 1080 and c["scale"] < 1.0:
                continue  # scale 0.5 em 1080p perde qualidade sem necessidade
            try:
                s, vram = measure(src, c, a.frames)
            except Exception as e:  # noqa: BLE001
                print(f"  {key(c):<16} erro: {e}")
                continue
            cap[key(c)], vram_ok[key(c)] = s, vram <= budget
            print(f"  {key(c):<16} {s:7.1f} quadros sintetizados/s   VRAM {vram} MB")
        pick = choose(cap, hz, vram_ok, prefer=a.prefer)
        if batt and pick.get("fps"):
            pick["fps"] = min(pick["fps"], 60)
        profile["by_height"][str(h)] = {"choice": pick, "capacity": cap}
        print(f"  -> escolha: {pick}")

    PROFILE.parent.mkdir(parents=True, exist_ok=True)
    PROFILE.write_text(json.dumps(profile, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"\nPerfil gravado em {PROFILE}")
    print("Agora rode .\\run.ps1 VIDEO -Auto  (usa o perfil em vez de parametros fixos)")


if __name__ == "__main__":
    main()
