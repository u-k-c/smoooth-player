# Gera out\installer\KLSH-Video-Player-<versao>-setup.exe: app self-contained + libmpv + lotus_core/lotus_interp + runtime.
#   powershell -File tools\build_installer.ps1 [-Arch sm86,sm89,sm120]
# Precisa: native\build (CMake), third_party\libmpv (fetch_libmpv.ps1), Inno Setup 6 (winget JRSoftware.InnoSetup).
param([string]$Arch = "sm86,sm89,sm120")  # RTX 30, 40 e 50
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$pub = Join-Path $root "out\publish"
Remove-Item $pub -Recurse -Force -ErrorAction SilentlyContinue

dotnet publish "$root\app\Lotus.Player\Lotus.Player.csproj" -c Release -r win-x64 --self-contained true -o $pub
if ($LASTEXITCODE) { throw "dotnet publish falhou" }
foreach ($f in "lotus_interp.dll", "lotus_core.dll", "libmpv-2.dll") {
    if (-not (Test-Path "$pub\$f")) { throw "falta $f no publish (compile native\ e rode fetch_libmpv.ps1)" }
}
& "$PSScriptRoot\build_runtime.ps1" -Out "$pub\runtime" -Arch $Arch

$version = ([xml](Get-Content "$root\app\Lotus.Player\Lotus.Player.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select -First 1
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select -First 1
if (-not $iscc) { throw "Inno Setup 6 nao encontrado (winget install JRSoftware.InnoSetup)" }
& $iscc "/DSrc=$pub" "/DVersion=$version" "$root\installer\lotus.iss"
if ($LASTEXITCODE) { throw "ISCC falhou" }
Get-ChildItem "$root\out\installer" -Filter *.exe | ForEach-Object { "{0} ({1:N0} MB)" -f $_.FullName, ($_.Length / 1MB) }
