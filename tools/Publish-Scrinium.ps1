<#
.SYNOPSIS
    Compila Anaquel en Release y prepara su distribucion para Windows x64 y/o ARM64: carpeta limpia e instalador (no hay version portable).

.DESCRIPTION
    Para cada arquitectura pedida:
    1. Compila src\Anaquel.App en Release con ese PlatformTarget (a dist\build\<arq>, sin tocar bin\).
    2. Copia a dist\stage\<arq>\Anaquel solo lo necesario: sin .pdb ni XML y solo los motores nativos de Whisper de esa
       arquitectura (x64: win-x64 y vulkan\win-x64; ARM64: win-arm64, que va por CPU porque no hay motor Vulkan para ARM).
    3. Si encuentra ISCC.exe (Inno Setup 6), genera dist\Anaquel-<version>-win-<arq>-setup.exe con installer\Scrinium.iss.

    La version sale de <Version> en src\Anaquel.App\Anaquel.App.csproj.

    La aplicacion es net10.0-windows y depende del runtime (no se incluye): el instalador comprueba el Windows Desktop Runtime 10 de la
    arquitectura del paquete y lo descarga si falta. Desde un equipo x64 se compila el paquete ARM64 sin problema, pero no se puede ejecutar
    aqui: probarlo en un equipo ARM64 (p. ej. Surface Pro 11).

.PARAMETER Arquitectura
    x64, arm64 o todas (por defecto).

.PARAMETER SinInstalador
    No genera el instalador aunque Inno Setup este instalado.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\Publish-Scrinium.ps1
    powershell -ExecutionPolicy Bypass -File .\tools\Publish-Scrinium.ps1 -Arquitectura arm64
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64', 'todas')][string]$Arquitectura = 'todas',
    [switch]$SinInstalador,
    [switch]$Prueba
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\Anaquel.App\Anaquel.App.csproj'
$dist = Join-Path $root 'dist'

function Write-Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }

# Tipo de maquina del ejecutable (cabecera PE): comprueba que cada paquete es de su arquitectura
function Get-PeMachine([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $pe = [BitConverter]::ToInt32($bytes, 0x3C)
    switch ([BitConverter]::ToUInt16($bytes, $pe + 4)) { 0x8664 { 'x64' } 0xAA64 { 'arm64' } 0x14C { 'x86' } 0 { 'anycpu' } default { 'otro' } }
}

# Our own assemblies must be of the package's architecture or architecture-neutral (managed AnyCPU reads as x86): one of the other kind
# cannot be loaded, and .NET reports it as a missing file
function Assert-OwnAssemblies([string]$folder, [string]$arch) {
    $wrong = Get-ChildItem $folder -File | Where-Object { $_.Name -match '^(Scrinium|Anaquel|scrinium-server)[^\\]*\.(dll|exe)$' } |
        Where-Object { (Get-PeMachine $_.FullName) -notin @($arch, 'x86', 'anycpu') }
    if ($wrong) { throw "En $folder hay ensamblados que no son ${arch}: $(($wrong | ForEach-Object Name) -join ', ')" }
}

$version = ([xml](Get-Content -Raw -Encoding UTF8 $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'No encuentro <Version> en Anaquel.App.csproj.' }
Write-Host "Scrinium $version"

$iscc = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

$architectures = if ($Arquitectura -eq 'todas') { @('x64', 'arm64') } else { @($Arquitectura) }
New-Item -ItemType Directory -Force $dist | Out-Null

foreach ($arch in $architectures) {
    $build = Join-Path $dist "build\$arch"
    $stage = Join-Path $dist "stage\$arch\Scrinium"

    Write-Step "[$arch] Compilando en Release"
    if (Test-Path $build) { [IO.Directory]::Delete($build, $true) }
    # --no-incremental: x64 y ARM64 comparten obj\ y no se pueden mezclar. -r da el ejecutable (apphost) de esa arquitectura; sin runtime incluido
    & dotnet build $project -c Release --no-incremental --nologo -v q -r "win-$arch" --no-self-contained "-p:PlatformTarget=$arch" -o $build
    if ($LASTEXITCODE -ne 0) { throw "La compilacion $arch fallo." }

    Write-Step "[$arch] Preparando la carpeta de distribucion"
    if (Test-Path $stage) { [IO.Directory]::Delete($stage, $true) }
    New-Item -ItemType Directory -Force $stage | Out-Null

    $keepRuntimes = if ($arch -eq 'arm64') { @('win-arm64') } else { @('win-x64', 'vulkan\win-x64') }
    Get-ChildItem $build -Recurse -File | ForEach-Object {
        $relative = $_.FullName.Substring($build.Length).TrimStart('\')
        if ($_.Extension -in '.pdb', '.xml') { return }
        if ($relative -like '*.exe.WebView2\*') { return }
        if ($relative -eq 'ggml-metal.metal') { return }
        if ($relative -like 'runtimes\*') {
            $inside = $relative.Substring('runtimes\'.Length)
            $keep = $false
            foreach ($k in $keepRuntimes) { if ($inside -like "$k\*") { $keep = $true } }
            if (-not $keep) { return }
        }
        $target = Join-Path $stage $relative
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $_.FullName $target
    }
    New-Item -ItemType Directory -Force (Join-Path $stage 'tools') | Out-Null
    Copy-Item (Join-Path $root 'tools\Install-AudioTools.ps1') (Join-Path $stage 'tools\Install-AudioTools.ps1') -Force
    Copy-Item (Join-Path $root 'extension') (Join-Path $stage 'extension') -Recurse -Force # browser extension (load unpacked in Edge/Chrome)

    $audioNote = if ($arch -eq 'arm64') {
        "En ARM64 Whisper va por CPU (no hay motor de GPU) y ffmpeg/deep-filter son x64, que Windows ejecuta emulados."
    } else { "Whisper usa la GPU por Vulkan si hay una; si no, la CPU." }
@"
Scrinium $version ($arch)

Requisitos: Windows 10 22H2 o Windows 11 ($arch), con el Windows Desktop Runtime de .NET 10 y el runtime de WebView2 (el instalador
descarga los que falten). Los datos (configuracion, indices, registro, claves) se guardan en %LOCALAPPDATA%\Scrinium.

Audio: ffmpeg, deep-filter y el modelo de Whisper no se incluyen. Se descargan desde Configuracion > Audio >
"Descargar herramientas...". $audioNote

El ejecutable no esta firmado: si Windows lo bloquea, en Propiedades del zip marca "Desbloquear" antes de extraerlo.
"@ | Set-Content -Encoding UTF8 (Join-Path $stage 'LEEME.txt')

    $machine = Get-PeMachine (Join-Path $stage 'Scrinium.exe')
    if ($machine -ne $arch) { throw "Scrinium.exe es $machine y se esperaba $arch." }
    $loader = Join-Path $stage 'WebView2Loader.dll'
    if ((Test-Path $loader) -and (Get-PeMachine $loader) -ne $arch) { throw "WebView2Loader.dll no es $arch." }
    # Whisper's native DLLs crash with a msvcp140.dll older than 14.40 (see Scrinium.Audio\CppRuntime.cs)
    $crt = Join-Path $stage 'msvcp140.dll'
    if ($arch -eq 'x64' -and -not (Test-Path $crt)) { Write-Warning 'El paquete x64 no lleva msvcp140.dll: la transcripcion necesitara el runtime de Visual C++ instalado (o copia sus DLL en assets\vcredist\x64).' }
    elseif ($arch -eq 'x64') {
        $crtVersion = (Get-Item $crt).VersionInfo
        if ($crtVersion.FileMajorPart -lt 14 -or ($crtVersion.FileMajorPart -eq 14 -and $crtVersion.FileMinorPart -lt 40)) { throw "msvcp140.dll $($crtVersion.FileVersion) es anterior a la 14.40." }
        if ((Get-PeMachine $crt) -ne 'x64') { throw 'msvcp140.dll no es x64.' }
    }
    # El servidor (componente opcional del instalador, D12): mismo filtro de ficheros y de motores de Whisper que la aplicacion
    $serverBuild = Join-Path $dist "build\server-$arch"
    $serverStage = Join-Path $dist "stage\$arch\Server"
    Write-Step "[$arch] Compilando Scrinium Server"
    if (Test-Path $serverBuild) { [IO.Directory]::Delete($serverBuild, $true) }
    # Built from scratch first (publish has no --no-incremental): the libraries build to the same bin\Release\net10.0 for both architectures, and
    # the x64 server of 2.16.0 took the Scrinium.Remote.dll just built for ARM64, which x64 cannot load (the service did not start)
    $serverProject = Join-Path $root 'src\Scrinium.Server\Scrinium.Server.csproj'
    & dotnet build $serverProject -c Release --no-incremental --nologo -v q -r "win-$arch" --self-contained false "-p:PlatformTarget=$arch"
    if ($LASTEXITCODE -ne 0) { throw "La compilacion del servidor $arch fallo." }
    & dotnet publish $serverProject -c Release --no-build --nologo -v q -r "win-$arch" --self-contained false "-p:PlatformTarget=$arch" -o $serverBuild
    if ($LASTEXITCODE -ne 0) { throw "La publicacion del servidor $arch fallo." }
    if (Test-Path $serverStage) { [IO.Directory]::Delete($serverStage, $true) }
    New-Item -ItemType Directory -Force $serverStage | Out-Null
    Get-ChildItem $serverBuild -Recurse -File | ForEach-Object {
        $relative = $_.FullName.Substring($serverBuild.Length).TrimStart('\')
        if ($_.Extension -in '.pdb', '.xml', '.lib') { return } # .lib: ONNX Runtime's import libraries, only for linking
        if ($relative -eq 'ggml-metal.metal') { return }
        if ($relative -like 'runtimes\*') {
            $inside = $relative.Substring('runtimes\'.Length)
            $keep = $false
            foreach ($k in $keepRuntimes) { if ($inside -like "$k\*") { $keep = $true } }
            if (-not $keep) { return }
        }
        $target = Join-Path $serverStage $relative
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $_.FullName $target
    }
    $serverExe = Join-Path $serverStage 'scrinium-server.exe'
    if (-not (Test-Path $serverExe)) { throw 'Falta scrinium-server.exe en el paquete del servidor.' }
    if ((Get-PeMachine $serverExe) -ne $arch) { throw "scrinium-server.exe no es $arch." }
    if (-not (Test-Path (Join-Path $serverStage 'pdfjs\web\viewer.html'))) { throw 'Falta pdfjs en el paquete del servidor (la web no podria abrir PDF).' }
    if ($arch -eq 'x64' -and -not (Test-Path (Join-Path $serverStage 'msvcp140.dll'))) { Write-Warning 'El servidor x64 no lleva msvcp140.dll.' }
    # «Preguntar» by meaning runs the model with ONNX Runtime: its native DLL must be there and of this architecture
    $onnx = Join-Path $serverStage 'onnxruntime.dll'
    if (-not (Test-Path $onnx)) { throw 'Falta onnxruntime.dll en el paquete del servidor.' }
    if ((Get-PeMachine $onnx) -ne $arch) { throw "onnxruntime.dll no es $arch." }
    Assert-OwnAssemblies $stage $arch
    Assert-OwnAssemblies $serverStage $arch

    $size = [math]::Round(((Get-ChildItem $stage -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
    Write-Host "Carpeta lista: $stage ($size MB, ejecutable $machine)"

    if ($SinInstalador) { continue }

    Write-Step "[$arch] Instalador (Inno Setup)"
    if (-not $iscc) {
        Write-Host 'No encuentro Inno Setup 6 (ISCC.exe): se omite el instalador.' -ForegroundColor Yellow
        Write-Host '   winget install JRSoftware.InnoSetup' -ForegroundColor Yellow
        continue
    }
    $isccArgs = @("/DAppVersion=$version", "/DArch=$arch", "/DSourceDir=$stage", "/DServerDir=$serverStage", "/O$dist")
    # -Prueba: instalador que no toca la instalacion real (otro AppId, otro nombre, otro servicio y otros datos); ver /DTestBuild en Scrinium.iss
    if ($Prueba) { $isccArgs += @('/DTestBuild=1', "/FScrinium-prueba-$version-win-$arch-setup") }
    & $iscc @isccArgs (Join-Path $root 'installer\Scrinium.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup fallo.' }
}

Write-Host ''
Get-ChildItem $dist -Filter 'Scrinium-*' | Select-Object Name, @{ N = 'MB'; E = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
