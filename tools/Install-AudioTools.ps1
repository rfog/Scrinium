<#
.SYNOPSIS
    Instala las herramientas externas que necesita el procesado de audio de Scrinium.

.DESCRIPTION
    Scrinium limpia el ruido con DeepFilterNet3, transcribe con Whisper y convierte audio con ffmpeg.
    Ninguna de esas piezas se incluye con la aplicacion; este script las descarga a una carpeta:

        <ToolsFolder>\ffmpeg.exe        (ffmpeg 'essentials', gyan.dev, ~109 MB comprimido)
        <ToolsFolder>\deep-filter.exe   (DeepFilterNet 0.5.6, GitHub Rikorose/DeepFilterNet, ~26 MB)
        <ToolsFolder>\models\ggml-<modelo>.bin   (modelo de Whisper, HuggingFace ggerganov/whisper.cpp)
        <ToolsFolder>\yt-dlp.exe        (yt-dlp, GitHub yt-dlp/yt-dlp, ~18 MB: el audio y los subtitulos de los videos de YouTube del lector)
        <ToolsFolder>\models\multilingual-e5-small\   (modelo de Preguntar por significado, HuggingFace Xenova/multilingual-e5-small, ~123 MB)

    Por defecto ToolsFolder es %LOCALAPPDATA%\Scrinium\tools (la carpeta de herramientas del perfil de esta instalacion, local de cada equipo), que es donde Scrinium las busca.
    Si DeskPanel ya las tiene en %LOCALAPPDATA%\DeskPanel\tools, se COPIAN de alli (DeskPanel no se toca ni se mueve) en vez de descargarlas otra vez; -NoImportar lo evita.
    Si ffmpeg ya esta en el PATH no se vuelve a descargar. Es seguro ejecutarlo varias veces:
    lo que ya esta instalado se omite (usa -Force para reinstalar). yt-dlp es la excepcion: si ya esta, se actualiza
    (yt-dlp -U), porque YouTube cambia a menudo y una version vieja deja de funcionar.

    No necesita permisos de administrador.

.PARAMETER ToolsFolder
    Carpeta de destino.

.PARAMETER WhisperModel
    Modelo de Whisper. 'large-v3-turbo' (1,5 GB) es la recomendacion: casi la calidad de large-v3 y mucho mas rapido.
    Tamanos aproximados: tiny 74 MB, base 142 MB, small 466 MB, medium 1,5 GB, large-v3-turbo-q5_0 547 MB,
    large-v3-turbo 1,5 GB, large-v3 2,9 GB.

.PARAMETER CarpetaDeskPanel
    Carpeta de herramientas de DeskPanel de la que se copia lo que ya tenga.

.PARAMETER NoImportar
    No copia nada de DeskPanel: descarga todo.

.PARAMETER SkipFfmpeg / SkipDeepFilter / SkipWhisper / SkipYtDlp / SkipAsk
    Omite esa descarga.

.PARAMETER Force
    Descarga de nuevo aunque ya exista.

.PARAMETER NoPause
    No espera a pulsar Intro al terminar (para ejecutarlo desde otro programa o en automatico).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Install-AudioTools.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Install-AudioTools.ps1 -WhisperModel large-v3 -ToolsFolder D:\Herramientas\Scrinium
#>
[CmdletBinding()]
param(
    [string]$ToolsFolder = (Join-Path $env:LOCALAPPDATA 'Scrinium\tools'),
    [string]$CarpetaDeskPanel = (Join-Path $env:LOCALAPPDATA 'DeskPanel\tools'),
    [ValidateSet('tiny', 'base', 'small', 'medium', 'large-v3', 'large-v3-turbo', 'large-v3-turbo-q5_0')]
    [string]$WhisperModel = 'large-v3-turbo',
    [switch]$SkipFfmpeg,
    [switch]$SkipDeepFilter,
    [switch]$SkipWhisper,
    [switch]$SkipYtDlp,
    [switch]$SkipAsk,
    [switch]$NoImportar,
    [switch]$Force,
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # la barra de progreso de Invoke-WebRequest multiplica por 10 el tiempo de descarga
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$DeepFilterUrl = 'https://github.com/Rikorose/DeepFilterNet/releases/download/v0.5.6/deep-filter-0.5.6-x86_64-pc-windows-msvc.exe'
$FfmpegUrl     = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
$ModelUrl      = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-$WhisperModel.bin"
$YtDlpUrl      = 'https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe'
$YtDlpSumsUrl  = 'https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS'
$AskModelBase  = 'https://huggingface.co/Xenova/multilingual-e5-small/resolve/main'

$results = New-Object System.Collections.Generic.List[object]

function Write-Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }

function Save-Download([string]$Url, [string]$Target) {
    # Se descarga a un fichero temporal y solo se renombra si esta completo: un corte de red no deja un .exe/.bin a medias.
    $part = "$Target.part"
    for ($try = 1; $try -le 3; $try++) {
        try {
            if (Test-Path $part) { Remove-Item $part -Force }
            Invoke-WebRequest -Uri $Url -OutFile $part -UseBasicParsing
            $head = Invoke-WebRequest -Uri $Url -Method Head -UseBasicParsing
            $expected = [int64]($head.Headers['Content-Length'] | Select-Object -First 1)
            $actual = (Get-Item $part).Length
            if ($expected -gt 0 -and $actual -ne $expected) { throw "tamano incorrecto ($actual de $expected bytes)" }
            Move-Item $part $Target -Force
            return
        }
        catch {
            Write-Host "   intento $try fallido: $($_.Exception.Message)" -ForegroundColor Yellow
            if ($try -eq 3) { throw }
            Start-Sleep -Seconds (3 * $try)
        }
    }
}

function Test-Sha256([string]$File, [string]$Expected, [string]$What) {
    if (-not $Expected) { Write-Host "   (sin suma de verificacion publicada para $What; se omite la comprobacion)" -ForegroundColor DarkGray; return }
    $actual = (Get-FileHash $File -Algorithm SHA256).Hash
    if ($actual -ne $Expected.Trim('"').ToUpperInvariant()) { throw "La suma SHA-256 de $What no coincide. Borra el fichero y vuelve a intentarlo." }
    Write-Host '   SHA-256 correcto' -ForegroundColor DarkGray
}

function Get-LinkedSha256([string]$Url) {
    # HuggingFace publica el SHA-256 del fichero en la cabecera X-Linked-Etag de la primera respuesta (la redireccion),
    # que se pierde si se sigue la redireccion; por eso se pide sin seguirla.
    try {
        $request = [Net.HttpWebRequest]::Create($Url)
        $request.Method = 'HEAD'
        $request.AllowAutoRedirect = $false
        $response = $request.GetResponse()
        try { return $response.Headers['X-Linked-ETag'] } finally { $response.Close() }
    }
    catch { return $null }
}

# DeskPanel guardaba estas mismas herramientas en su carpeta: se COPIAN (no se mueven ni se tocan) a la del perfil de Scrinium en vez de descargarlas otra vez.
# Se copia a un .part y solo se renombra si el tamano coincide: una copia cortada no deja un fichero a medias.
function Import-FromDeskPanel([string]$Relative, [string]$Target, [string]$What) {
    if ($NoImportar -or $Force) { return $false }
    $source = Join-Path $CarpetaDeskPanel $Relative
    if (-not (Test-Path $source)) { return $false }
    $size = (Get-Item $source).Length
    Write-Host ('   copiando desde DeskPanel ({0:N0} MB): {1}' -f ($size / 1MB), $source)
    $part = "$Target.part"
    New-Item -ItemType Directory -Force -Path (Split-Path $Target -Parent) | Out-Null
    Copy-Item $source $part -Force
    if ((Get-Item $part).Length -ne $size) { Remove-Item $part -Force; throw "la copia de $What quedo incompleta" }
    Move-Item $part $Target -Force
    return $true
}

function Add-Result([string]$Name, [string]$State, [string]$Detail) { $results.Add([pscustomobject]@{ Herramienta = $Name; Estado = $State; Detalle = $Detail }) }

New-Item -ItemType Directory -Force -Path $ToolsFolder | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $ToolsFolder 'models') | Out-Null
Write-Host "Carpeta de herramientas: $ToolsFolder"

$failed = $false

# ---------- ffmpeg ----------
if ($SkipFfmpeg) { Add-Result 'ffmpeg' 'omitido' '' }
else {
    Write-Step 'ffmpeg'
    $ffmpegTarget = Join-Path $ToolsFolder 'ffmpeg.exe'
    $onPath = Get-Command ffmpeg -ErrorAction SilentlyContinue
    try {
        if ((Test-Path $ffmpegTarget) -and -not $Force) { Write-Host '   ya instalado'; Add-Result 'ffmpeg' 'ya estaba' $ffmpegTarget }
        elseif ($onPath -and -not $Force) { Write-Host "   ya esta en el PATH: $($onPath.Source)"; Add-Result 'ffmpeg' 'ya estaba (PATH)' $onPath.Source }
        elseif (Import-FromDeskPanel 'ffmpeg.exe' $ffmpegTarget 'ffmpeg') { Add-Result 'ffmpeg' 'copiado de DeskPanel' $ffmpegTarget }
        else {
            $zip = Join-Path ([IO.Path]::GetTempPath()) "scrinium-ffmpeg-$([guid]::NewGuid().ToString('N')).zip"
            $extract = Join-Path ([IO.Path]::GetTempPath()) "scrinium-ffmpeg-$([guid]::NewGuid().ToString('N'))"
            try {
                Write-Host '   descargando (~109 MB)...'
                Save-Download $FfmpegUrl $zip
                $sha = (Invoke-WebRequest -Uri "$FfmpegUrl.sha256" -UseBasicParsing).Content
                # Segun el tipo MIME del servidor llega como texto o como bytes.
                $shaText = if ($sha -is [byte[]]) { [Text.Encoding]::ASCII.GetString($sha) } else { [string]$sha }
                Test-Sha256 $zip $shaText.Trim().Split()[0] 'ffmpeg'
                Expand-Archive -Path $zip -DestinationPath $extract -Force
                $exe = Get-ChildItem $extract -Recurse -Filter ffmpeg.exe | Select-Object -First 1
                if (-not $exe) { throw 'el zip no contiene ffmpeg.exe' }
                Copy-Item $exe.FullName $ffmpegTarget -Force
                Add-Result 'ffmpeg' 'instalado' $ffmpegTarget
            }
            finally {
                if (Test-Path $zip) { Remove-Item $zip -Force -ErrorAction SilentlyContinue }
                if (Test-Path $extract) { Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue }
            }
        }
    }
    catch { Write-Host "   ERROR: $($_.Exception.Message)" -ForegroundColor Red; Add-Result 'ffmpeg' 'ERROR' $_.Exception.Message; $failed = $true }
}

# ---------- deep-filter ----------
if ($SkipDeepFilter) { Add-Result 'deep-filter' 'omitido' '' }
else {
    Write-Step 'DeepFilterNet (deep-filter.exe)'
    $dfTarget = Join-Path $ToolsFolder 'deep-filter.exe'
    try {
        if ((Test-Path $dfTarget) -and -not $Force) { Write-Host '   ya instalado'; Add-Result 'deep-filter' 'ya estaba' $dfTarget }
        elseif (Import-FromDeskPanel 'deep-filter.exe' $dfTarget 'deep-filter') { Add-Result 'deep-filter' 'copiado de DeskPanel' $dfTarget }
        else {
            Write-Host '   descargando (~26 MB)...'
            Save-Download $DeepFilterUrl $dfTarget
            Add-Result 'deep-filter' 'instalado' $dfTarget
        }
    }
    catch { Write-Host "   ERROR: $($_.Exception.Message)" -ForegroundColor Red; Add-Result 'deep-filter' 'ERROR' $_.Exception.Message; $failed = $true }
}

# ---------- modelo de Whisper ----------
if ($SkipWhisper) { Add-Result "whisper $WhisperModel" 'omitido' '' }
else {
    Write-Step "Modelo de Whisper ($WhisperModel)"
    $modelTarget = Join-Path $ToolsFolder "models\ggml-$WhisperModel.bin"
    try {
        if ((Test-Path $modelTarget) -and -not $Force) { Write-Host '   ya instalado'; Add-Result "whisper $WhisperModel" 'ya estaba' $modelTarget }
        elseif (Import-FromDeskPanel "models\ggml-$WhisperModel.bin" $modelTarget 'el modelo') { Add-Result "whisper $WhisperModel" 'copiado de DeskPanel' $modelTarget }
        else {
            $head = Invoke-WebRequest -Uri $ModelUrl -Method Head -UseBasicParsing
            $size = [int64]($head.Headers['Content-Length'] | Select-Object -First 1)
            Write-Host ("   descargando ({0:N0} MB, puede tardar)..." -f ($size / 1MB))
            Save-Download $ModelUrl $modelTarget
            Test-Sha256 $modelTarget (Get-LinkedSha256 $ModelUrl) 'el modelo'
            Add-Result "whisper $WhisperModel" 'instalado' $modelTarget
        }
    }
    catch { Write-Host "   ERROR: $($_.Exception.Message)" -ForegroundColor Red; Add-Result "whisper $WhisperModel" 'ERROR' $_.Exception.Message; $failed = $true }
}

# ---------- yt-dlp ----------
if ($SkipYtDlp) { Add-Result 'yt-dlp' 'omitido' '' }
else {
    Write-Step 'yt-dlp'
    $ytTarget = Join-Path $ToolsFolder 'yt-dlp.exe'
    try {
        if ((Test-Path $ytTarget) -and -not $Force) {
            # Se actualiza solo: la version del ejecutable de GitHub sabe hacerlo y comprueba lo que baja
            Write-Host '   ya instalado; buscando una version nueva...'
            $update = (& $ytTarget -U 2>&1 | Out-String).Trim()
            Write-Host "   $update"
            Add-Result 'yt-dlp' 'actualizado' $ytTarget
        }
        else {
            Write-Host '   descargando (~18 MB)...'
            Save-Download $YtDlpUrl $ytTarget
            $sums = (Invoke-WebRequest -Uri $YtDlpSumsUrl -UseBasicParsing).Content
            $sumsText = if ($sums -is [byte[]]) { [Text.Encoding]::ASCII.GetString($sums) } else { [string]$sums }
            $line = $sumsText -split "`n" | Where-Object { $_ -match '\s\*?yt-dlp\.exe\s*$' } | Select-Object -First 1
            try { Test-Sha256 $ytTarget ($(if ($line) { $line.Trim().Split()[0] } else { $null })) 'yt-dlp' }
            catch { Remove-Item $ytTarget -Force -ErrorAction SilentlyContinue; throw }
            Add-Result 'yt-dlp' 'instalado' $ytTarget
        }
    }
    catch { Write-Host "   ERROR: $($_.Exception.Message)" -ForegroundColor Red; Add-Result 'yt-dlp' 'ERROR' $_.Exception.Message; $failed = $true }
}

# ---------- modelo de Preguntar (busqueda por significado) ----------
if ($SkipAsk) { Add-Result 'multilingual-e5-small' 'omitido' '' }
else {
    Write-Step 'Modelo de Preguntar (multilingual-e5-small)'
    $askFolder = Join-Path $ToolsFolder 'models\multilingual-e5-small'
    New-Item -ItemType Directory -Force -Path $askFolder | Out-Null
    try {
        foreach ($file in @(@{ Url = "$AskModelBase/onnx/model_int8.onnx"; Name = 'model_int8.onnx'; Size = '~118 MB' }, @{ Url = "$AskModelBase/sentencepiece.bpe.model"; Name = 'sentencepiece.bpe.model'; Size = '~5 MB' })) {
            $target = Join-Path $askFolder $file.Name
            if ((Test-Path $target) -and -not $Force) { Write-Host "   $($file.Name): ya instalado"; continue }
            Write-Host "   descargando $($file.Name) ($($file.Size))..."
            Save-Download $file.Url $target
            try { Test-Sha256 $target (Get-LinkedSha256 $file.Url) $file.Name }
            catch { Remove-Item $target -Force -ErrorAction SilentlyContinue; throw }
        }
        Add-Result 'multilingual-e5-small' 'instalado' $askFolder
    }
    catch { Write-Host "   ERROR: $($_.Exception.Message)" -ForegroundColor Red; Add-Result 'multilingual-e5-small' 'ERROR' $_.Exception.Message; $failed = $true }
}

# ---------- Comprobacion ----------
Write-Step 'Comprobacion'
foreach ($check in @(@{ N = 'ffmpeg'; P = (Join-Path $ToolsFolder 'ffmpeg.exe'); A = '-version' }, @{ N = 'deep-filter'; P = (Join-Path $ToolsFolder 'deep-filter.exe'); A = '--version' }, @{ N = 'yt-dlp'; P = (Join-Path $ToolsFolder 'yt-dlp.exe'); A = '--version' })) {
    $exe = if (Test-Path $check.P) { $check.P } else { (Get-Command $check.N -ErrorAction SilentlyContinue).Source }
    if ($exe) { Write-Host ("   {0,-12} {1}" -f $check.N, ((& $exe $check.A 2>&1 | Select-Object -First 1) -as [string])) }
    else { Write-Host ("   {0,-12} no disponible" -f $check.N) -ForegroundColor Yellow }
}


Write-Host ''
$results | Format-Table -AutoSize | Out-String | Write-Host
if ($failed) { Write-Host 'Terminado CON ERRORES: vuelve a ejecutar el script cuando haya conexion.' -ForegroundColor Red }
else { Write-Host 'Listo. Scrinium ya puede procesar audio en este equipo.' -ForegroundColor Green }

if (-not $NoPause) { Read-Host 'Pulsa Intro para cerrar' | Out-Null }
if ($failed) { exit 1 }
