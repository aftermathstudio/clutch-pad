# Runs the tests and makes the release files:
#   dist\ClutchPad.exe                   Windows
#   dist\ClutchPad-linux-x64.tar.gz      Linux (64-bit), with install.sh
# and the SHA-256 of each.
$ErrorActionPreference = 'Stop'
$dist = "$PSScriptRoot\dist"

dotnet test "$PSScriptRoot\tests\ClutchPad.Tests"
if ($LASTEXITCODE) { exit 1 }

dotnet publish "$PSScriptRoot\src\ClutchPad" -c Release -o $dist
if ($LASTEXITCODE) { exit 1 }
Remove-Item "$dist\*.pdb" -ErrorAction SilentlyContinue # SkiaSharp brings a debug file that nobody needs
$hash = (Get-FileHash "$dist\ClutchPad.exe" -Algorithm SHA256).Hash.ToLower()
"$hash  ClutchPad.exe" | Out-File "$dist\ClutchPad.exe.sha256" -Encoding ascii

# Linux: the program, the installer, the icon and a short read-me in one folder, packed.
$stage = "$dist\linux\clutch-pad"
if (Test-Path "$dist\linux") { Remove-Item "$dist\linux" -Recurse -Force }
dotnet publish "$PSScriptRoot\src\ClutchPad.Linux" -c Release -o $stage
if ($LASTEXITCODE) { exit 1 }
Copy-Item "$PSScriptRoot\packaging\linux\*" $stage
# Packed by a small tool, so that the program and the installer are executable when unpacked.
dotnet run --project "$PSScriptRoot\tools\Pack" -- $stage "$dist\ClutchPad-linux-x64.tar.gz"
if ($LASTEXITCODE) { exit 1 }
$hash = (Get-FileHash "$dist\ClutchPad-linux-x64.tar.gz" -Algorithm SHA256).Hash.ToLower()
"$hash  ClutchPad-linux-x64.tar.gz" | Out-File "$dist\ClutchPad-linux-x64.tar.gz.sha256" -Encoding ascii

Write-Host "Done: dist\ClutchPad.exe and dist\ClutchPad-linux-x64.tar.gz"
