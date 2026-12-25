<#
.SYNOPSIS
    Compila la biblioteca nativa de LaminaPDF para Windows x64 y la deja en src\Scrinium.Ocr\LaminaPdf\runtimes\win-x64\native.

.DESCRIPTION
    Descarga el commit fijado, aplica los parches de src\Scrinium.Ocr\LaminaPdf\*.patch, compila con Visual Studio y pasa las pruebas de LaminaPDF.
    Los enlaces de .NET (los .cs de esa carpeta) son los del mismo commit: al cambiar de version se copian otra vez.
    En el Mac y en Linux: tools/build-laminapdf.sh.

.PARAMETER Nasm
    Ruta de nasm.exe (da a libjpeg-turbo su codigo SIMD). Por defecto, el del PATH o el de winget.
#>
[CmdletBinding()]
param([string]$Nasm, [string]$WorkDir = (Join-Path $env:TEMP 'scrinium-laminapdf'))

$ErrorActionPreference = 'Stop'
$binding = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Scrinium.Ocr\LaminaPdf'
$commit = (Get-Content (Join-Path $binding 'COMMIT') -TotalCount 1).Trim()

if (-not $Nasm) {
    $Nasm = @((Get-Command nasm.exe -ErrorAction SilentlyContinue).Source, "$env:LOCALAPPDATA\bin\NASM\nasm.exe") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $Nasm) { throw 'Falta NASM: winget install --id NASM.NASM --exact' }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'No encuentro Visual Studio con C++.' }

$source = Join-Path $WorkDir 'src'
if (Test-Path $WorkDir) { Remove-Item -Recurse -Force $WorkDir }
New-Item -ItemType Directory -Force $WorkDir | Out-Null
& git clone --quiet https://github.com/SecureCMD/laminapdf $source
if ($LASTEXITCODE -ne 0) { throw 'No se pudo descargar LaminaPDF.' }
& git -C $source -c advice.detachedHead=false checkout --quiet $commit
if ($LASTEXITCODE -ne 0) { throw "No encuentro el commit $commit." }
Get-ChildItem $binding -Filter *.patch | ForEach-Object {
    & git -C $source apply --ignore-whitespace $_.FullName
    if ($LASTEXITCODE -ne 0) { throw "No se pudo aplicar $($_.Name)." }
}

# Static C++ runtime (the 14.44 one Scrinium ships for Whisper is older than the compiler's) over the C runtime of Windows, which libjpeg-turbo,
# built apart by LaminaPDF, asks for: Microsoft's "hybrid CRT"
$link = '/NODEFAULTLIB:libucrt.lib /DEFAULTLIB:ucrt.lib /NODEFAULTLIB:msvcrt.lib'
$cmake = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake'
$script = Join-Path $WorkDir 'build.cmd'
@"
@echo off
call "$vs\VC\Auxiliary\Build\vcvars64.bat" >nul 2>nul
set "PATH=$cmake\CMake\bin;$cmake\Ninja;%PATH%"
cd /d "$source"
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded "-DCMAKE_SHARED_LINKER_FLAGS=$link" "-DCMAKE_EXE_LINKER_FLAGS=$link" -DLAMINA_INSTALL=OFF "-DCMAKE_ASM_NASM_COMPILER=$($Nasm -replace '\\', '/')" || exit /b 1
cmake --build build || exit /b 1
ctest --test-dir build --output-on-failure || exit /b 1
"@ | Set-Content -Encoding ascii $script
& cmd.exe /c $script
if ($LASTEXITCODE -ne 0) { throw 'La compilacion o las pruebas de LaminaPDF fallaron.' }

$target = Join-Path $binding 'runtimes\win-x64\native'
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item (Join-Path $source 'build\bin\laminapdf.dll') $target -Force
Get-Item (Join-Path $target 'laminapdf.dll') | Select-Object FullName, Length
