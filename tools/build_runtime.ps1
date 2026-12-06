# Monta runtime\ ao lado do app: Python embutido + VapourSynth + TensorRT + modelos RIFE.
# E o que o instalador (ou o download no primeiro uso) entrega; ver docs/adr/0003.
#
#   powershell -File tools\build_runtime.ps1 [-Out <pasta>] [-TrtSource <pasta com as DLLs>] [-Arch sm120]
#
# ponytail: TrtSource vem da instalacao do vs-mlrt do prototipo; na fase 5 vem do zip da NVIDIA.
# Os modelos saem de tools/export_onnx.py: o python do PATH precisa de torch e onnx (ver o cabecalho dele).
param(
    [string]$Out = (Join-Path $PSScriptRoot "..\app\Lotus.Player\bin\Release\net10.0-windows\win-x64\runtime"),
    [string]$TrtSource = (Join-Path $PSScriptRoot "..\prototype\.venv\Lib\site-packages\vapoursynth\plugins\vsmlrt-cuda"),
    [string]$Arch = ""
)
$ErrorActionPreference = "Stop"
$pyVer = "3.14.7"
$vsVer = "79"
$tmp = Join-Path $env:TEMP "lotus-runtime"
New-Item -ItemType Directory -Force $tmp, $Out | Out-Null

# 1) Python embutido (sem instalador, sem registro)
$py = Join-Path $Out "python"
if (-not (Test-Path "$py\python.exe")) {
    $zip = "$tmp\python-$pyVer-embed-amd64.zip"
    if (-not (Test-Path $zip)) { Invoke-WebRequest "https://www.python.org/ftp/python/$pyVer/python-$pyVer-embed-amd64.zip" -OutFile $zip }
    Expand-Archive $zip $py -Force
}

# 2) VapourSynth (wheel oficial, so o pacote; sem .pdb e sem plugins de terceiros)
# fica em Lib\site-packages: e onde o vsscript.dll procura o python.exe/python3.dll sem precisar de configuracao
$vsDir = "$py\Lib\site-packages\vapoursynth"
if (-not (Test-Path "$vsDir\vsscript.dll")) {
    $whl = Get-ChildItem $tmp -Filter "vapoursynth-$vsVer-*.whl" | Select -First 1
    if (-not $whl) {
        python -m pip download "vapoursynth==$vsVer" --no-deps --only-binary ":all:" --python-version 3.14 --platform win_amd64 -d $tmp | Out-Null
        $whl = Get-ChildItem $tmp -Filter "vapoursynth-$vsVer-*.whl" | Select -First 1
    }
    $x = "$tmp\vs-wheel"
    Remove-Item $x -Recurse -Force -ErrorAction SilentlyContinue
    Copy-Item $whl.FullName "$($whl.FullName).zip" -Force   # wheel = zip, mas o Expand-Archive so aceita a extensao .zip
    Expand-Archive "$($whl.FullName).zip" $x -Force
    New-Item -ItemType Directory -Force "$py\Lib\site-packages" | Out-Null
    Copy-Item "$x\vapoursynth" "$py\Lib\site-packages" -Recurse -Force
    Get-ChildItem $vsDir -Recurse -Include *.pdb, *.pyi | Remove-Item
    Remove-Item "$vsDir\include", "$vsDir\pkgconfig" -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force "$vsDir\plugins" | Out-Null
    $pth = Get-ChildItem $py -Filter "python*._pth" | Select -First 1
    if (-not (Select-String -Path $pth.FullName -SimpleMatch "Lib\site-packages" -Quiet)) { Add-Content $pth.FullName "Lib\site-packages" }
}

# 3) TensorRT: lean (tocar) + completo/parser/resource da GPU (compilar o engine na primeira vez)
if (-not $Arch) {
    $cc = (nvidia-smi --query-gpu=compute_cap --format=csv,noheader | Select -First 1).Trim()
    $Arch = "sm" + $cc.Replace(".", "")
}
$trt = Join-Path $Out "trt"
New-Item -ItemType Directory -Force $trt | Out-Null
# -Arch aceita lista ("sm86,sm89,sm120") para um instalador que sirva RTX 30/40/50
$dlls = @("nvinfer_lean_10.dll", "nvinfer_10.dll", "nvonnxparser_10.dll") + ($Arch.Split(',') | % { "nvinfer_builder_resource_$($_.Trim())_10.dll" })
foreach ($dll in $dlls) {
    if (-not (Test-Path "$TrtSource\$dll")) { throw "falta $dll em $TrtSource (GPU $Arch sem suporte nesta versao?)" }
    Copy-Item "$TrtSource\$dll" $trt -Force
}

# 4) Modelos RIFE exportados dos pesos oficiais (Practical-RIFE, MIT): 4.25 lite padrao, 4.25 do preset Qualidade e a
#    variante de fluxo (--flow-only) para acima de 1440p. O 4.6 saiu: gera quadros corrompidos no TensorRT 10.16
#    (ver Interpolation.DefaultModel). Os pesos baixados ficam em $tmp.
$m = Join-Path $Out "models\rife"
New-Item -ItemType Directory -Force $m | Out-Null
$exp = Join-Path $PSScriptRoot "export_onnx.py"
Push-Location $tmp
try {
    foreach ($a in @(@("4.25_lite"), @("4.25"), @("4.25_lite", "--flow-only"))) {
        python $exp @a -o $m | Out-Null
        if ($LASTEXITCODE) { throw "export_onnx.py $a falhou" }
    }
} finally { Pop-Location }

$mb = [int]((Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)
Write-Host "runtime pronto em $Out ($mb MB)"
