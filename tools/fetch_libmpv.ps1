# Baixa o libmpv (build LGPL, versao fixada) para third_party\libmpv\.
# Uso: .\tools\fetch_libmpv.ps1
$ErrorActionPreference = "Stop"
$tag  = "2026-12-03-6a98198312"
$file = "mpv-dev-lgpl-x86_64-20261203-git-6a98198312.7z"
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root "third_party\libmpv"
if (Test-Path "$dest\libmpv-2.dll") { Write-Host "libmpv ja esta em $dest"; exit 0 }
New-Item -ItemType Directory -Force $dest | Out-Null
$tmp = Join-Path $env:TEMP "lotus-libmpv"
New-Item -ItemType Directory -Force $tmp | Out-Null
$sevenZip = (Get-Command 7z -ErrorAction SilentlyContinue).Source
if (-not $sevenZip) {
  $sevenZip = Join-Path $tmp "7zr.exe"
  Invoke-WebRequest https://www.7-zip.org/a/7zr.exe -OutFile $sevenZip
}
Invoke-WebRequest "https://github.com/zhongfly/mpv-winbuild/releases/download/$tag/$file" -OutFile "$tmp\$file"
& $sevenZip x -y "-o$dest" "$tmp\$file" | Out-Null
Write-Host "libmpv extraido em $dest"
