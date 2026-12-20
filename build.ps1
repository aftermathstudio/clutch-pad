# Runs the tests and makes the release file: dist\ClutchPad.exe and its SHA-256.
$ErrorActionPreference = 'Stop'
dotnet test "$PSScriptRoot\tests\ClutchPad.Tests"
if ($LASTEXITCODE) { exit 1 }
dotnet publish "$PSScriptRoot\src\ClutchPad" -c Release -o "$PSScriptRoot\dist"
if ($LASTEXITCODE) { exit 1 }
$hash = (Get-FileHash "$PSScriptRoot\dist\ClutchPad.exe" -Algorithm SHA256).Hash.ToLower()
"$hash  ClutchPad.exe" | Out-File "$PSScriptRoot\dist\ClutchPad.exe.sha256" -Encoding ascii
Write-Host "Done: dist\ClutchPad.exe"
