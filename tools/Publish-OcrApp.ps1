<#
.SYNOPSIS
    Compila la aplicacion de OCR (src\Scrinium.Ocr.App) en Release y hace su instalador para Windows x64 y/o ARM64.

.DESCRIPTION
    El nombre y la version salen de src\Scrinium.Ocr.App\AppName.props. Deja dist\<nombre>-<version>-win-<arq>-setup.exe (installer\OcrApp.iss, Inno Setup 6).
    Como Scrinium, depende del Windows Desktop Runtime 10, que el instalador descarga si falta.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\Publish-OcrApp.ps1 -Arquitectura x64
#>
[CmdletBinding()]
param([ValidateSet('x64', 'arm64', 'todas')][string]$Arquitectura = 'todas')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'src\Scrinium.Ocr.App'
$dist = Join-Path $root 'dist'
$about = ([xml](Get-Content -Raw -Encoding UTF8 (Join-Path $source 'AppName.props'))).Project.PropertyGroup
$name = $about.OcrAppName
$version = $about.OcrAppVersion
if ($name -notmatch '^[A-Za-z0-9]+$' -or -not $version) { throw "AppName.props: el nombre solo puede llevar letras sin acento y cifras, y hace falta la version ($name $version)." }

$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'No encuentro Inno Setup 6 (winget install JRSoftware.InnoSetup).' }

function Get-PeMachine([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    switch ([BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 0x3C) + 4)) { 0x8664 { 'x64' } 0xAA64 { 'arm64' } default { 'otro' } }
}

foreach ($arch in $(if ($Arquitectura -eq 'todas') { @('x64', 'arm64') } else { @($Arquitectura) })) {
    Write-Host "== $name $version ($arch)" -ForegroundColor Cyan
    $stage = Join-Path $dist "stage\$arch\OcrApp"
    if (Test-Path $stage) { [IO.Directory]::Delete($stage, $true) }
    # Its own artifacts folder: bin and obj are the same for both architectures, and an assembly left by the other one cannot be loaded
    $build = Join-Path $dist "build\ocr-$arch"
    if (Test-Path $build) { [IO.Directory]::Delete($build, $true) }
    & dotnet publish (Join-Path $source 'Scrinium.Ocr.App.csproj') -c Release -f net10.0-windows10.0.19041.0 -r "win-$arch" --self-contained false --nologo -v q -p:DebugType=none -p:DebugSymbols=false --artifacts-path $build -o $stage
    if ($LASTEXITCODE -ne 0) { throw "La compilacion $arch fallo." }
    Get-ChildItem $stage -Recurse -File | Where-Object { $_.Extension -in '.pdb', '.xml' } | ForEach-Object { [IO.File]::Delete($_.FullName) }
    # LaminaPDF comes for every system
    Get-ChildItem (Join-Path $stage 'runtimes') -Directory | Where-Object { $_.Name -ne "win-$arch" } | ForEach-Object { [IO.Directory]::Delete($_.FullName, $true) }
    foreach ($native in "$name.exe", 'libSkiaSharp.dll', 'libHarfBuzzSharp.dll') {
        if ((Get-PeMachine (Join-Path $stage $native)) -ne $arch) { throw "$native no es $arch." }
    }
    & $iscc /Q "/DAppName=$name" "/DAppVersion=$version" "/DArch=$arch" "/DSourceDir=$stage" "/O$dist" (Join-Path $root 'installer\OcrApp.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup fallo.' }
}
Get-ChildItem $dist -Filter "$name-$version-*" | Select-Object Name, @{ N = 'MB'; E = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
