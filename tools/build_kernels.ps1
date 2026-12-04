# Compila native\lotus_interp\lotus_kernels.cu para PTX e gera lotus_kernels_ptx.h (versionado).
# So precisa rodar quando o .cu muda; o CMake/CI usam o header pronto e nao precisam do nvcc.
#   powershell -File tools\build_kernels.ps1
# Precisa: third_party\cuda com cuda_nvcc + libnvvm + cuda_cccl (redist 13.2, baixados aqui) e o Visual Studio Build Tools.
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$dir = "$root\native\lotus_interp"
$cuda = "$root\third_party\cuda"
$base = "https://developer.download.nvidia.com/compute/cuda/redist"
$manifest = $null
foreach ($c in "cuda_nvcc", "libnvvm", "cuda_cccl") {
    $probe = @{ cuda_nvcc = "bin\nvcc.exe"; libnvvm = "nvvm\bin\cicc.exe"; cuda_cccl = "include\nv\target" }[$c]
    if (Test-Path "$cuda\$probe") { continue }
    if (-not $manifest) { $manifest = (Invoke-WebRequest "$base/redistrib_13.2.0.json").Content | ConvertFrom-Json }
    $zip = "$env:TEMP\$c.zip"
    Invoke-WebRequest "$base/$($manifest.$c.'windows-x86_64'.relative_path)" -OutFile $zip
    $x = "$env:TEMP\$c-redist"
    Expand-Archive $zip $x -Force
    Copy-Item "$((Get-ChildItem $x)[0].FullName)\*" $cuda -Recurse -Force
}
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"  # o vcvars chama o vswhere
$vs = & vswhere.exe -products * -latest -property installationPath
# compute_75: menor arquitetura do TensorRT 10 (RTX 20); o driver recompila o PTX para GPUs novas
cmd /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && `"$cuda\bin\nvcc.exe`" -ptx -arch=compute_75 -O3 -std=c++17 `"$dir\lotus_kernels.cu`" -o `"$dir\lotus_kernels.ptx`""
if ($LASTEXITCODE) { throw "nvcc falhou" }
$bytes = [IO.File]::ReadAllBytes("$dir\lotus_kernels.ptx") + [byte]0  # cuModuleLoadData quer o PTX terminado em 0
$sb = [Text.StringBuilder]::new("// gerado por tools/build_kernels.ps1 a partir de lotus_kernels.cu; nao editar`nstatic const unsigned char kLotusPtx[] = {")
for ($i = 0; $i -lt $bytes.Length; $i++) { if ($i % 24 -eq 0) { [void]$sb.Append("`n") }; [void]$sb.Append("$($bytes[$i]),") }
[void]$sb.Append("`n};`n")
Set-Content "$dir\lotus_kernels_ptx.h" $sb.ToString() -NoNewline
Remove-Item "$dir\lotus_kernels.ptx"
"lotus_kernels_ptx.h: $($bytes.Length) bytes de PTX"
