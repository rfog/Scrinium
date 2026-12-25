<#
.SYNOPSIS
    Descarga el instalador oficial de Calibre (para convertir a ePub desde Scrinium) y lo abre.

.DESCRIPTION
    Scrinium usa 'ebook-convert' de Calibre para convertir documentos a ePub. Calibre se instala con su propio instalador oficial; este script:

      1. Lee la version actual de la pagina oficial de descarga (https://calibre-ebook.com/download_windows64), que enlaza el MSI de su proyecto.
      2. Descarga ese MSI (~240 MB), muestra su SHA-256 y su firma.
      3. Lo abre con el asistente de Windows (el instalador pide permisos de administrador). Con -Silencioso lo instala sin asistente (/qn): hace falta una consola de administrador.
      4. Busca ebook-convert.exe y escribe al final la linea «Ruta: ...».

    Si Calibre ya esta instalado (o hay un ebook-convert en el PATH) se omite (usa -Force para reinstalar). NO modifica el PATH.

    Para elegir una carpeta propia en vez de Program Files, Calibre ofrece tambien una version portable en su misma web; este script no la usa
    porque su instalador no tiene modo silencioso documentado.

.PARAMETER SoloMostrar
    No descarga ni instala nada: muestra la version, la direccion y el tamano.

.PARAMETER Silencioso
    Instala sin asistente (msiexec /qn). Requiere una consola de administrador.

.PARAMETER Force
    Descarga e instala aunque ya este instalado.

.PARAMETER NoPause
    No espera a pulsar Intro al terminar.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\Install-Calibre.ps1 -SoloMostrar
#>
[CmdletBinding()]
param(
    [switch]$SoloMostrar,
    [switch]$Silencioso,
    [switch]$Force,
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$agente = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) Scrinium-instalador'
$pagina = 'https://calibre-ebook.com/download_windows64'

function Salir([int]$codigo) { if (-not $NoPause -and -not $SoloMostrar) { Read-Host 'Pulsa Intro para cerrar' | Out-Null }; exit $codigo }
function Tamano([long]$bytes) { '{0:N0} MB' -f ($bytes / 1MB) }
function BuscarCalibre {
    $sitios = @("$env:ProgramFiles\Calibre2\ebook-convert.exe", "${env:ProgramFiles(x86)}\Calibre2\ebook-convert.exe", "$env:LOCALAPPDATA\Programs\Calibre2\ebook-convert.exe")
    $hallado = $sitios | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if ($hallado) { return $hallado }
    $enPath = Get-Command ebook-convert.exe -ErrorAction SilentlyContinue
    if ($enPath) { return $enPath.Source }
    return $null
}

try {
    # 1. Version y enlace, de la pagina oficial
    $html = (Invoke-WebRequest $pagina -UseBasicParsing -UserAgent $agente -TimeoutSec 60).Content
    $enlace = [regex]::Matches($html, 'https?://[^"''\s<>]*calibre-64bit-[\d\.]+\.msi') | ForEach-Object { $_.Value } | Select-Object -First 1
    if (-not $enlace) { throw "No encuentro el enlace del instalador en $pagina" }
    $version = [regex]::Match($enlace, 'calibre-64bit-([\d\.]+)\.msi').Groups[1].Value
    $cabecera = Invoke-WebRequest $enlace -Method Head -UseBasicParsing -UserAgent $agente -TimeoutSec 60
    $bytes = [long]$cabecera.Headers['Content-Length']
    Write-Host "Calibre $version  ($(Tamano $bytes))"
    Write-Host "  Instalador: $enlace"
    $actual = BuscarCalibre
    if ($actual) { Write-Host "  Ya instalado: $actual" }
    if ($SoloMostrar) { Write-Host 'Con -SoloMostrar no se descarga ni se instala nada.'; exit 0 }
    if ($actual -and -not $Force) { Write-Host 'Calibre ya esta instalado: no se hace nada (usa -Force para reinstalar).'; Write-Host "Ruta: $actual"; Salir 0 }

    # 2. Descarga
    $bajada = Join-Path $env:TEMP "calibre-64bit-$version.msi"
    Write-Host "Descargando calibre-64bit-$version.msi ..."
    Invoke-WebRequest $enlace -OutFile $bajada -UseBasicParsing -UserAgent $agente -TimeoutSec 1800
    $firma = Get-AuthenticodeSignature $bajada
    Write-Host "  SHA-256: $((Get-FileHash $bajada -Algorithm SHA256).Hash)"
    Write-Host "  Firma:   $($firma.Status)$(if ($firma.SignerCertificate) { ' - ' + $firma.SignerCertificate.Subject })"

    # 3. Instalacion con el instalador oficial
    if ($Silencioso) {
        Write-Host 'Instalando en silencio (msiexec /qn)...'
        $proceso = Start-Process msiexec.exe -ArgumentList '/i', "`"$bajada`"", '/qn', '/norestart' -Wait -PassThru
        if ($proceso.ExitCode -notin 0, 3010) { throw "msiexec termino con el codigo $($proceso.ExitCode) (¿es una consola de administrador?)." }
    }
    else {
        Write-Host 'Abriendo el instalador de Calibre: sigue el asistente (pide permisos de administrador)...'
        $proceso = Start-Process msiexec.exe -ArgumentList '/i', "`"$bajada`"" -Wait -PassThru
        if ($proceso.ExitCode -notin 0, 3010) { throw "El instalador termino con el codigo $($proceso.ExitCode) (¿se cancelo?)." }
    }
    Remove-Item $bajada -ErrorAction SilentlyContinue

    # 4. Comprobacion
    $ruta = BuscarCalibre
    if (-not $ruta) { throw 'El instalador termino pero no encuentro ebook-convert.exe.' }
    Write-Host "Version: $(& $ruta --version 2>&1 | Select-Object -First 1)"
    Write-Host "Ruta: $ruta"
    Salir 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Salir 1
}
