<#
.SYNOPSIS
    Instala Tesseract (OCR) para Scrinium a partir de su instalador oficial de Windows, en una carpeta del perfil, sin tocar el PATH.

.DESCRIPTION
    Scrinium usa Tesseract para el OCR de imagenes y PDF del servidor. Este script:

      1. Busca la ultima version en https://digi.bib.uni-mannheim.de/tesseract/ (UB-Mannheim: los binarios de Windows que enlaza la
         documentacion oficial de Tesseract; Google no publica binarios de Windows).
      2. Descarga el instalador oficial (~48 MB), muestra su firma y su SHA-256 y lo ejecuta en silencio (/S) en la carpeta elegida.
      3. Descarga los idiomas que falten de https://github.com/tesseract-ocr/tessdata_fast (el repositorio oficial de modelos; spa ~2 MB, fra ~1 MB).
      4. Comprueba que 'tesseract --list-langs' los ve y escribe al final la linea «Ruta: ...».

    Por defecto la carpeta es %LOCALAPPDATA%\Scrinium\tools\Tesseract-OCR (en el perfil de la instalacion, local de este equipo).
    NO modifica el PATH: Scrinium busca Tesseract ahi. Es seguro ejecutarlo varias veces: si ya esta instalado y tiene los idiomas se omite (usa -Force para reinstalar).

    El instalador es de tipo NSIS y puede pedir permisos de administrador (aparece el aviso de Windows); desde un servicio no puede mostrarlo,
    asi que ejecutalo tu, en tu sesion.

.PARAMETER Carpeta
    Carpeta de destino (sin espacios es lo mas seguro para el instalador).

.PARAMETER Idiomas
    Idiomas de OCR (codigos de Tesseract). Por defecto spa, eng y fra.

.PARAMETER Version
    Version concreta del instalador (por ejemplo 5.4.0.20240606). Por defecto, la ultima que lista UB-Mannheim.

.PARAMETER SoloMostrar
    No descarga ni instala nada: muestra la version, la direccion y el tamano que se descargarian.

.PARAMETER Force
    Reinstala aunque ya este.

.PARAMETER NoPause
    No espera a pulsar Intro al terminar (para ejecutarlo desde otro programa).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\Install-Tesseract.ps1 -SoloMostrar

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\Install-Tesseract.ps1 -Carpeta D:\Herramientas\Tesseract-OCR
#>
[CmdletBinding()]
param(
    [string]$Carpeta = (Join-Path $env:LOCALAPPDATA 'Scrinium\tools\Tesseract-OCR'),
    [string[]]$Idiomas = @('spa', 'eng', 'fra'),
    [string]$Version = '',
    [switch]$SoloMostrar,
    [switch]$SoloIdiomas,
    [switch]$Reemplazar,
    [switch]$Force,
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # el progreso de Invoke-WebRequest hace la descarga lentisima en Windows PowerShell 5.1
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$agente = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) Scrinium-instalador' # el sitio de UB-Mannheim rechaza las peticiones sin agente (403)
$origen = 'https://digi.bib.uni-mannheim.de/tesseract/'
$modelos = 'https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/main/'

function Salir([int]$codigo) { if (-not $NoPause -and -not $SoloMostrar) { Read-Host 'Pulsa Intro para cerrar' | Out-Null }; exit $codigo }
function Tamano([long]$bytes) { '{0:N1} MB' -f ($bytes / 1MB) }
# La instalacion de Tesseract que ya hay en el equipo (registrada, en un sitio habitual o en el PATH), o $null
function BuscarInstalada {
    $claves = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
    foreach ($clave in $claves) {
        $entrada = Get-ChildItem $clave -ErrorAction SilentlyContinue | Get-ItemProperty -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -match 'Tesseract' } | Select-Object -First 1
        if ($entrada) {
            $carpeta = if ($entrada.InstallLocation) { $entrada.InstallLocation.Trim('"') } elseif ($entrada.UninstallString) { Split-Path ($entrada.UninstallString.Trim('"')) -Parent } else { $null }
            if ($carpeta -and (Test-Path (Join-Path $carpeta 'tesseract.exe'))) { return (Join-Path $carpeta 'tesseract.exe') }
        }
    }
    foreach ($sitio in "$env:ProgramFiles\Tesseract-OCR", "${env:ProgramFiles(x86)}\Tesseract-OCR") { if ($sitio -and (Test-Path (Join-Path $sitio 'tesseract.exe'))) { return (Join-Path $sitio 'tesseract.exe') } }
    $enPath = Get-Command tesseract.exe -ErrorAction SilentlyContinue
    if ($enPath) { return $enPath.Source }
    return $null
}

try {
    # 1. Version e instalador
    if (-not $Version) {
        $lista = (Invoke-WebRequest $origen -UseBasicParsing -UserAgent $agente -TimeoutSec 60).Content
        $versiones = [regex]::Matches($lista, 'tesseract-ocr-w64-setup-([\d\.]+)\.exe') | ForEach-Object { $_.Groups[1].Value } | Sort-Object { [version]$_ } -Unique
        if (-not $versiones) { throw "No encuentro instaladores en $origen" }
        $Version = @($versiones)[-1]
    }
    $nombre = "tesseract-ocr-w64-setup-$Version.exe"
    $url = $origen + $nombre
    $cabecera = Invoke-WebRequest $url -Method Head -UseBasicParsing -UserAgent $agente -TimeoutSec 60
    $bytes = [long]$cabecera.Headers['Content-Length']
    Write-Host "Tesseract $Version  ($(Tamano $bytes))"
    Write-Host "  Instalador: $url"
    Write-Host "  Idiomas:    $($Idiomas -join ', ')  (desde $modelos)"
    Write-Host "  Carpeta:    $Carpeta"

    $exe = Join-Path $Carpeta 'tesseract.exe'
    $datos = Join-Path $Carpeta 'tessdata'
    $faltan = @($Idiomas | Where-Object { -not (Test-Path (Join-Path $datos "$_.traineddata")) })
    if ($SoloMostrar) {
        $hay = BuscarInstalada
        if ($hay) { Write-Host "  Ya hay un Tesseract instalado en $(Split-Path $hay -Parent) ($(& $hay --version 2>&1 | Select-Object -First 1)): el instalador no se ejecutaria (usaria esa instalacion)." }
        elseif ((Test-Path $exe) -and $faltan.Count -eq 0 -and -not $Force) { Write-Host 'Ya esta instalado en esa carpeta con los idiomas pedidos: no se descargaria nada.' }
        else { Write-Host 'Con -SoloMostrar no se descarga ni se instala nada.' }
        exit 0
    }

    # El instalador oficial IGNORA /D= cuando ya hay una instalacion registrada: la actualiza en su sitio y le borra los idiomas que no trae. Por eso,
    # si hay una en otra carpeta no se ejecuta; se usa la que esta (o se piden los idiomas con -SoloIdiomas, o se reemplaza a proposito con -Reemplazar).
    $existente = BuscarInstalada
    if ($existente -and ($existente -ne $exe) -and -not $Reemplazar) {
        Write-Host "AVISO: ya hay un Tesseract instalado en $(Split-Path $existente -Parent)." -ForegroundColor Yellow
        Write-Host '       El instalador oficial lo actualizaria alli (ignora -Carpeta) y le borraria los idiomas. No se ejecuta el instalador.'
        Write-Host '       Scrinium puede usar esa instalacion tal cual; usa -Reemplazar solo si de verdad quieres actualizarla.'
        $exe = $existente; $Carpeta = Split-Path $existente -Parent; $datos = Join-Path $Carpeta 'tessdata'
        $omitirInstalador = $true
    }
    else { $omitirInstalador = $SoloIdiomas }

    # 2. Instalador oficial (solo si no esta ya)
    if ($omitirInstalador) { Write-Host "Se omite el instalador ($exe)." }
    elseif ((Test-Path $exe) -and -not $Force) { Write-Host "Tesseract ya esta en ${Carpeta}: se omite el instalador." }
    else {
        $bajada = Join-Path $env:TEMP $nombre
        Write-Host "Descargando $nombre ..."
        Invoke-WebRequest $url -OutFile $bajada -UseBasicParsing -UserAgent $agente -TimeoutSec 900
        $firma = Get-AuthenticodeSignature $bajada
        $suma = (Get-FileHash $bajada -Algorithm SHA256).Hash
        Write-Host "  SHA-256: $suma"
        Write-Host "  Firma:   $($firma.Status)$(if ($firma.SignerCertificate) { ' - ' + $firma.SignerCertificate.Subject })"
        if ($firma.Status -ne 'Valid') { Write-Host '  (aviso) Windows no ha podido verificar la firma del instalador (la direccion si es la oficial y por HTTPS). Compara el SHA-256 con el que publique el proyecto si quieres estar seguro.' -ForegroundColor Yellow }
        New-Item -ItemType Directory $Carpeta -Force | Out-Null
        Write-Host 'Instalando (puede aparecer el aviso de permisos de Windows)...'
        # NSIS: /S silencioso y /D= (siempre el ultimo, sin comillas) la carpeta de destino
        $proceso = Start-Process $bajada -ArgumentList '/S', "/D=$Carpeta" -Wait -PassThru
        Remove-Item $bajada -ErrorAction SilentlyContinue
        if ($proceso.ExitCode -ne 0) { throw "El instalador termino con el codigo $($proceso.ExitCode)." }
        if (-not (Test-Path $exe)) { throw "El instalador termino pero no esta $exe (¿se cancelo el aviso de permisos?)." }
    }

    # 3. Idiomas (si la carpeta es de Program Files hacen falta permisos de administrador para escribir en ella)
    if (-not (Test-Path $exe)) { throw "No hay Tesseract en ${Carpeta}: instalalo primero (sin -SoloIdiomas)." }
    $pendientes = @($Idiomas | Where-Object { $Force -or -not (Test-Path (Join-Path $datos "$_.traineddata")) })
    if ($pendientes.Count -gt 0) {
        try { New-Item -ItemType Directory $datos -Force | Out-Null; $prueba = Join-Path $datos '.escritura'; Set-Content $prueba 'x' -ErrorAction Stop; Remove-Item $prueba }
        catch { throw "No se puede escribir en $datos. Ejecuta este script en una consola de administrador, o copia a mano $($pendientes -join ', ').traineddata desde ${modelos}." }
    }
    foreach ($idioma in $pendientes) {
        $fichero = Join-Path $datos "$idioma.traineddata"
        Write-Host "Descargando el idioma $idioma ..."
        $parcial = "$fichero.parcial"
        Invoke-WebRequest "$modelos$idioma.traineddata" -OutFile $parcial -UseBasicParsing -TimeoutSec 300
        Move-Item $parcial $fichero -Force
    }

    # 4. Comprobacion
    $vistos = @(& $exe --list-langs 2>&1 | Select-Object -Skip 1 | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
    $sinVer = @($Idiomas | Where-Object { $vistos -notcontains $_ })
    if ($sinVer.Count -gt 0) { throw "Tesseract no ve los idiomas: $($sinVer -join ', ')" }
    Write-Host "Idiomas que ve Tesseract: $($vistos -join ', ')"
    Write-Host "Ruta: $exe"
    Salir 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Salir 1
}
