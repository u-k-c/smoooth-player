# Gera clipes sinteticos para teste de reproducao em samples\ (nao versionados).
# Nao substituem o kit real (anime, filme com grao...), servem para testes automaticos.
# Uso: .\tools\make_samples.ps1 [-Seconds 120]
param([int]$Seconds = 120)
$ErrorActionPreference = "Stop"
$out = Join-Path (Split-Path -Parent $PSScriptRoot) "samples"
New-Item -ItemType Directory -Force $out | Out-Null
$ff = "ffmpeg -hide_banner -loglevel error -y"
# beep de 1 kHz a cada segundo, alinhado com o flash branco do testsrc2: bom para conferir sincronia no olho
$beep = "sine=frequency=1000:sample_rate=48000,volume='if(lt(mod(t,1),0.1),0.25,0)':eval=frame"

$ass = Join-Path $out "legenda.ass"
@"
[Script Info]
ScriptType: v4.00+
PlayResX: 1920
PlayResY: 1080

[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, OutlineColour, BackColour, Bold, Outline, Shadow, Alignment, MarginV
Style: Default,Segoe UI,64,&H00FFFFFF,&H00000000,&H80000000,1,3,1,2,60

[Events]
Format: Layer, Start, End, Style, Text
"@ | Set-Content $ass -Encoding utf8
0..($Seconds / 5 - 1) | ForEach-Object {
  $a = [TimeSpan]::FromSeconds($_ * 5); $b = [TimeSpan]::FromSeconds($_ * 5 + 4)
  "Dialogue: 0,{0:h\:mm\:ss}.00,{1:h\:mm\:ss}.00,Default,Legenda de teste {2} - acentuação ok" -f $a, $b, ($_ + 1)
} | Add-Content $ass -Encoding utf8

$jobs = @(
  @{ n = "1080p23976_h264_aac_ass.mkv"; v = "testsrc2=size=1920x1080:rate=24000/1001"; enc = "-c:v libx264 -preset veryfast -crf 20"; sub = $true },
  @{ n = "1080p5994_h264.mp4";         v = "testsrc2=size=1920x1080:rate=60000/1001"; enc = "-c:v libx264 -preset veryfast -crf 22" },
  @{ n = "2160p24_hevc10.mkv";         v = "testsrc2=size=3840x2160:rate=24";         enc = "-c:v hevc_nvenc -preset p4 -profile:v main10 -pix_fmt p010le -b:v 25M" },
  @{ n = "720p30_vp9_opus.webm";       v = "testsrc2=size=1280x720:rate=30";          enc = "-c:v libvpx-vp9 -deadline realtime -cpu-used 8 -b:v 3M -c:a libopus" }
)
foreach ($j in $jobs) {
  $dst = Join-Path $out $j.n
  if (Test-Path $dst) { continue }
  $subIn = if ($j.sub) { "-i `"$ass`" -map 0:v -map 1:a -map 2:s -c:s ass -metadata:s:s:0 language=por" } else { "" }
  $aenc = if ($j.enc -match "libopus") { "" } else { "-c:a aac -b:a 160k" }
  $cmd = "$ff -f lavfi -i `"$($j.v)`" -f lavfi -i `"$beep`" $subIn -t $Seconds $($j.enc) $aenc -pix_fmt yuv420p `"$dst`""
  if ($j.enc -match "p010le") { $cmd = $cmd -replace "-pix_fmt yuv420p", "" }
  Write-Host "gerando $($j.n)"
  Invoke-Expression $cmd
}
Get-ChildItem $out -File | Select-Object Name, @{n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
