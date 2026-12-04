# Baixa o minimo para compilar o plugin lotus_interp: headers do TensorRT (repo OSS, Apache-2.0),
# header da API4 do VapourSynth (LGPL-2.1) e cudart do CUDA (redist). As DLLs de runtime NAO vem daqui: o app usa as do TensorRT instalado.
# Uso: powershell -File tools\fetch_sdk.ps1
$ErrorActionPreference = "Stop"
$root = Join-Path $PSScriptRoot "..\third_party" | Resolve-Path
$trtTag = "v10.16"
$cudaVer = "13.2.51"

$trt = Join-Path $root "tensorrt\include"
if (-not (Test-Path "$trt\NvInfer.h")) {
    New-Item -ItemType Directory -Force $trt | Out-Null
    $names = "NvInfer.h","NvInferImpl.h","NvInferLegacyDims.h","NvInferRuntime.h","NvInferRuntimeBase.h",
             "NvInferRuntimeCommon.h","NvInferRuntimePlugin.h","NvInferPluginBase.h","NvInferVersion.h",
             "NvOnnxConfig.h","NvOnnxParser.h"
    foreach ($n in $names) {
        Invoke-WebRequest "https://raw.githubusercontent.com/NVIDIA/TensorRT/$trtTag/include/$n" -OutFile "$trt\$n"
    }
}

$vs = Join-Path $root "vapoursynth\include"
if (-not (Test-Path "$vs\VapourSynth4.h")) {
    New-Item -ItemType Directory -Force $vs | Out-Null
    Invoke-WebRequest "https://raw.githubusercontent.com/vapoursynth/vapoursynth/R79/include/VapourSynth4.h" -OutFile "$vs\VapourSynth4.h"
}

$cuda = Join-Path $root "cuda"
if (-not (Test-Path "$cuda\include\cuda_runtime.h")) {
    $tmp = Join-Path $env:TEMP "lotus-sdk"
    New-Item -ItemType Directory -Force $tmp, $cuda | Out-Null
    foreach ($c in "cuda_cudart","cuda_crt") {
        $zip = "$tmp\$c.zip"
        Invoke-WebRequest "https://developer.download.nvidia.com/compute/cuda/redist/$c/windows-x86_64/$c-windows-x86_64-$cudaVer-archive.zip" -OutFile $zip
        Expand-Archive $zip -DestinationPath $tmp -Force
        Copy-Item "$tmp\$c-windows-x86_64-$cudaVer-archive\*" $cuda -Recurse -Force
    }
}
Write-Host "SDK pronto em $root"
