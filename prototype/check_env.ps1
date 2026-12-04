# Smoooth - confere o ambiente do prototipo
Write-Host "== GPU / driver"; nvidia-smi --query-gpu=name,driver_version,memory.total,pcie.link.gen.max,pcie.link.width.max --format=csv
Write-Host "`n== mpv"; try { (mpv --version | Select-Object -First 3) } catch { Write-Host "mpv nao encontrado no PATH" }
Write-Host "`n== Python / VapourSynth / vs-mlrt"
python -c "import sys,vapoursynth as vs;print(sys.version);c=vs.core;print('VS',c.core_version);print('plugins:',sorted(p.namespace for p in c.plugins()))"
python -c "import vsmlrt;print('vsmlrt.py',vsmlrt.__version__)"
python -c "import vapoursynth as vs;c=vs.core;print('trt:',hasattr(c,'trt'),'| misc:',hasattr(c,'misc'),'| bs:',hasattr(c,'bs'))"
