# Smoooth - roda o prototipo: mpv + VapourSynth + RIFE (TensorRT)
# Uso:  .\run.ps1 C:\videos\teste.mkv -Auto              (usa o perfil do autotune.py)
#       .\run.ps1 C:\videos\teste.mkv [-Fps 60|120|144|display] [-Model 4.22_lite] [-Scale 1.0]
param(
  [Parameter(Mandatory=$true)][string]$Video,
  [switch]$Auto,
  [string]$Fps = "60",
  [string]$Model = "4.22_lite",
  [string]$Scale = "1.0",
  [string]$Mpv = "mpv.exe"
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$env:SMOOOTH_AUTO = if ($Auto) { "1" } else { "0" }
$env:SMOOOTH_FPS = $Fps
$env:SMOOOTH_MODEL = $Model
$env:SMOOOTH_SCALE = $Scale
if ($Auto) {
  Write-Host "Smoooth PoC (auto): perfil em $env:LOCALAPPDATA\Smoooth\profile.json"
} else {
  Write-Host "Smoooth PoC: $Video -> $Fps fps, RIFE $Model, scale $Scale"
}
Write-Host "F1 liga/desliga a interpolacao, i mostra estatisticas."
& $Mpv --config-dir="$here\mpv" "$Video"
