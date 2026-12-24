# Builds the installer and the update files of one version into dist\releases. Nothing goes online.
#   powershell -ExecutionPolicy Bypass -File Tools\release.ps1 -Version 1.0.1
param([Parameter(Mandatory)][string]$Version, [string]$Out, [string]$Id = 'PackSwitch', [string]$Notes)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (-not $Out) { $Out = Join-Path $root 'dist\releases' }
$build = Join-Path $env:TEMP "PackSwitch-build-$Version"
if (Test-Path $build) { Remove-Item $build -Recurse -Force }
Push-Location $root
try {
    dotnet publish App/App.csproj -c Release -r win-x64 --self-contained -p:Version=$Version -p:DebugType=none -o $build -nologo -v q
    if ($LASTEXITCODE) { throw 'publish failed' }
    dotnet tool restore | Out-Null
    $more = if ($Notes) { @('--releaseNotes', $Notes) } else { @() }
    dotnet vpk pack --packId $Id --packTitle $Id --packAuthors PackSwitch --packVersion $Version --packDir $build --mainExe PackSwitch.exe --icon App/app.ico --outputDir $Out @more
    if ($LASTEXITCODE) { throw 'pack failed' }
} finally { Pop-Location; if (Test-Path $build) { Remove-Item $build -Recurse -Force } }
