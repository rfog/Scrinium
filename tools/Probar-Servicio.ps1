<#
.SYNOPSIS
    Prueba scrinium-server como servicio de Windows con datos aislados (no toca la instalacion real). Ejecutar en una consola de PowerShell COMO ADMINISTRADOR.

.DESCRIPTION
    1. Registra un servicio temporal «ScriniumServerPrueba» (arranque manual) con --data en una carpeta de prueba y un puerto de prueba.
    2. Lo arranca y comprueba que pasa a Running, que responde por HTTP y que escribe en logs\. Comprueba tambien que se reinicia solo cuando se le pide con el fichero restart-request y que se niega si machine.json no sirve.
    3. Lo para y comprueba que termina limpio (el log dice «Servidor parado»).
    4. Prueba el fallo: con el puerto ocupado, el servicio debe parar solo con un codigo de salida distinto de 0 (no quedar colgado «Iniciando»).
    5. Borra el servicio. No deja nada instalado.

.PARAMETER Servidor
    Ruta de scrinium-server.exe (por defecto dist\server junto a este repositorio).

.PARAMETER Herramientas
    Carpeta con ffmpeg y models\ggml-*.bin (por defecto la de la aplicacion, %LOCALAPPDATA%\Scrinium\tools, si existe). Se pone como Audio.ToolsFolder del servicio de prueba para comprobar que la cuenta del servicio la lee; Tesseract se busca ademas en Program Files\Tesseract-OCR.

.PARAMETER Datos
    Carpeta de datos de la prueba (se crea; por defecto D:\ScriniumServerPrueba-servicio).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\Probar-Servicio.ps1
#>
[CmdletBinding()]
param(
    [string]$Servidor = '',
    [string]$Datos = 'D:\ScriniumServerPrueba-servicio',
    [int]$Puerto = 18791,
    [string]$Herramientas = ''
)

$ErrorActionPreference = 'Stop'
# $PSScriptRoot esta vacio dentro del valor por defecto de un parametro en Windows PowerShell 5.1: se calcula aqui
if (-not $Servidor) {
    $aqui = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
    $Servidor = Join-Path (Split-Path -Parent $aqui) 'dist\server\scrinium-server.exe'
}
$nombre = 'ScriniumServerPrueba'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Ejecuta este guion en una consola de PowerShell como administrador.' }
if (-not (Test-Path $Servidor)) { throw "No encuentro $Servidor (publica antes con: dotnet publish src\Scrinium.Server -c Release -r win-x64 --self-contained false -o dist\server)." }
if (Get-Service $nombre -ErrorAction SilentlyContinue) { throw "Ya existe un servicio ${nombre}: borralo antes (sc.exe delete $nombre)." }

$fallos = 0
function Comprobar([string]$que, [bool]$bien) { if ($bien) { Write-Host "OK    $que" -ForegroundColor Green } else { Write-Host "FALLA $que" -ForegroundColor Red; $script:fallos++ } }
function EsperarEstado([string]$estado, [int]$segundos) {
    for ($i = 0; $i -lt $segundos * 2; $i++) { if ((Get-Service $nombre).Status -eq $estado) { return $true }; Start-Sleep -Milliseconds 500 }
    return ((Get-Service $nombre).Status -eq $estado)
}

# Datos de la prueba: una base minima y la contrasena puesta por la entrada estandar de cmd (no por una tuberia de PowerShell 5.1)
New-Item -ItemType Directory $Datos -Force | Out-Null
$docs = Join-Path $Datos 'Docs'; New-Item -ItemType Directory $docs -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $docs 'contrato.txt'), 'Contrato de alquiler: la fianza es de dos mensualidades.', (New-Object Text.UTF8Encoding($false)))
$machine = '{"Bases":["' + ($docs -replace '\\', '\\') + '"],"Web":{"Enabled":true,"Port":' + $Puerto + ',"AllowInbox":true,"PublishedIndexes":["Docs"]}}'
if (-not $Herramientas) { $porDefecto = Join-Path $env:LOCALAPPDATA 'Scrinium\tools'; if (Test-Path $porDefecto) { $Herramientas = $porDefecto } }
if ($Herramientas) { $machine = $machine.Substring(0, $machine.Length - 1) + ',"Audio":{"ToolsFolder":"' + ($Herramientas -replace '\\', '\\') + '"}}' }
[IO.File]::WriteAllText((Join-Path $Datos 'machine.json'), $machine, (New-Object Text.UTF8Encoding($false)))
# stderr se descarta DENTRO de cmd (2>nul): en Windows PowerShell 5.1, con ErrorActionPreference=Stop, una linea de stderr de un programa nativo es un error terminante
cmd /c "echo PruebaServicio-2026!| `"$Servidor`" --data `"$Datos`" password 2>nul" | Out-Null
cmd /c "`"$Servidor`" --data `"$Datos`" index 2>nul" | Out-Null
if (-not (Test-Path (Join-Path $Datos 'web-password'))) { throw 'No se pudo definir la contrasena de prueba.' }

try {
    sc.exe create $nombre binPath= "`"$Servidor`" --data `"$Datos`" run" start= demand | Out-Null
    Comprobar 'el servicio se registra' ($null -ne (Get-Service $nombre -ErrorAction SilentlyContinue))

    # 1. arranque normal
    Start-Service $nombre -ErrorAction Stop
    Comprobar 'arranca y llega a Running (sin error 1053)' (EsperarEstado 'Running' 20)
    $respuesta = $null
    for ($i = 0; $i -lt 10 -and -not $respuesta; $i++) { try { $respuesta = Invoke-WebRequest "http://127.0.0.1:$Puerto/" -UseBasicParsing -TimeoutSec 3 } catch { Start-Sleep 1 } }
    Comprobar 'responde por HTTP' ($respuesta -and $respuesta.StatusCode -eq 200)
    # Trabajos que ve el servicio. Corre con SU cuenta y el PATH del SISTEMA, no con los de tu sesion: transcribe necesita ffmpeg y el modelo (en el PATH del
    # sistema o en Audio.ToolsFolder de machine.json), ocr necesita tesseract (y pdftoppm para los PDF) y epub necesita ebook-convert. Solo se avisa, no es un fallo.
    try {
        $sesion = New-Object Microsoft.PowerShell.Commands.WebRequestSession
        Invoke-WebRequest "http://127.0.0.1:$Puerto/api/login" -Method POST -Body '{"password":"PruebaServicio-2026!"}' -ContentType 'application/json' -Headers @{ 'X-Anaquel' = '1' } -WebSession $sesion -UseBasicParsing | Out-Null
        $tipos = @(((Invoke-WebRequest "http://127.0.0.1:$Puerto/api/session" -WebSession $sesion -UseBasicParsing).Content | ConvertFrom-Json).jobs)
        Write-Host "      trabajos que ve el servicio: $($tipos -join ', ')"
        foreach ($t in 'transcribe', 'ocr', 'epub') { if ($tipos -notcontains $t) { Write-Host "      (aviso) '$t' no se ofrece al servicio: falta su herramienta en el PATH del sistema (o en Audio.ToolsFolder)" -ForegroundColor Yellow } }
    } catch { Write-Host "      (aviso) no se pudo consultar /api/session: $($_.Exception.Message)" -ForegroundColor Yellow }
    $log = Get-ChildItem (Join-Path $Datos 'logs') -Filter 'scrinium-server-*.log' -ErrorAction SilentlyContinue | Select-Object -Last 1
    Comprobar 'escribe en logs\' ($null -ne $log)
    Comprobar 'el log dice que el servidor se inicio' ($log -and ((Get-Content $log.FullName -Encoding UTF8 -Raw) -match 'Servidor iniciado en el puerto'))

    # 1b. se reinicia solo cuando la aplicacion se lo pide con un fichero (sin administrador), y se niega si la configuracion nueva no sirve
    $estadoPath = Join-Path $Datos 'server-status.json'
    $peticion = Join-Path $Datos 'restart-request'
    $antes = Get-Content $estadoPath -Raw -Encoding UTF8 | ConvertFrom-Json
    Comprobar 'deja server-status.json y sabe que es un servicio' ($antes.RunsAsService -eq $true)
    $original = [IO.File]::ReadAllText((Join-Path $Datos 'machine.json'))
    [IO.File]::WriteAllText((Join-Path $Datos 'machine.json'), '{ esto no es json', (New-Object Text.UTF8Encoding($false)))
    [IO.File]::WriteAllText($peticion, '')
    $negado = $false
    for ($i = 0; $i -lt 20 -and -not $negado; $i++) { Start-Sleep 1; $negado = [bool](Get-Content $estadoPath -Raw -Encoding UTF8 | ConvertFrom-Json).RestartRefused }
    Comprobar 'con machine.json roto se niega a reiniciarse' $negado
    Comprobar 'y sigue en marcha, el mismo proceso' (((Get-Service $nombre).Status -eq 'Running') -and ((Get-Content $estadoPath -Raw -Encoding UTF8 | ConvertFrom-Json).Pid -eq $antes.Pid))
    [IO.File]::WriteAllText((Join-Path $Datos 'machine.json'), $original, (New-Object Text.UTF8Encoding($false)))

    [IO.File]::WriteAllText($peticion, '')
    $despues = $null
    for ($i = 0; $i -lt 60 -and -not $despues; $i++) {
        Start-Sleep 1
        try { $e = Get-Content $estadoPath -Raw -Encoding UTF8 | ConvertFrom-Json; if ($e.Pid -ne $antes.Pid -and (Get-Service $nombre).Status -eq 'Running') { $despues = $e } } catch { }
    }
    Comprobar 'con machine.json bueno se reinicia solo (proceso nuevo, Running)' ($null -ne $despues)
    Comprobar 'se lleva la peticion' (-not (Test-Path $peticion))
    $respuesta = $null
    for ($i = 0; $i -lt 10 -and -not $respuesta; $i++) { try { $respuesta = Invoke-WebRequest "http://127.0.0.1:$Puerto/" -UseBasicParsing -TimeoutSec 3 } catch { Start-Sleep 1 } }
    Comprobar 'y vuelve a responder (el puerto no se queda ocupado)' ($respuesta -and $respuesta.StatusCode -eq 200)
    if (-not $despues) { Get-Content $log.FullName -Encoding UTF8 -Tail 6 | ForEach-Object { Write-Host "      log: $_" } }

    # 2. parada limpia
    Stop-Service $nombre -ErrorAction Stop
    Comprobar 'se para y llega a Stopped' (EsperarEstado 'Stopped' 30)
    $texto = Get-Content $log.FullName -Encoding UTF8 -Raw
    Comprobar 'el log dice «Servidor parado»' ($texto -match 'Servidor parado')
    $cierra = $true; try { Invoke-WebRequest "http://127.0.0.1:$Puerto/" -UseBasicParsing -TimeoutSec 3 | Out-Null; $cierra = $false } catch { }
    Comprobar 'el puerto queda libre' $cierra

    # 3. fallo: puerto ocupado -> el servicio debe parar solo con un codigo de error
    # Se ocupa la MISMA direccion que usa el servidor sin --lan (127.0.0.1): ocupar 0.0.0.0 no impide que Windows deje abrir 127.0.0.1 en el mismo puerto
    $ocupa = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, $Puerto); $ocupa.Start()
    try {
        try { Start-Service $nombre -ErrorAction Stop } catch { }
        $parado = EsperarEstado 'Stopped' 25
        Comprobar 'con el puerto ocupado NO se queda colgado (acaba en Stopped)' $parado
        $codigo = (sc.exe query $nombre | Select-String 'WIN32_EXIT_CODE').ToString()
        Write-Host "      $($codigo.Trim())"
        Comprobar 'y deja un codigo de salida distinto de 0' ($codigo -notmatch ':\s*0\s')
        if (-not $parado) { Write-Host "      estado actual: $((Get-Service $nombre).Status)"; Get-Content $log.FullName -Encoding UTF8 -Tail 4 | ForEach-Object { Write-Host "      log: $_" } }
    } finally { $ocupa.Stop() }
}
finally {
    Stop-Service $nombre -ErrorAction SilentlyContinue
    sc.exe delete $nombre | Out-Null
    Write-Host "Servicio $nombre borrado. Datos de la prueba en $Datos (puedes borrarlos)."
}
if ($fallos -gt 0) { Write-Host "$fallos comprobacion(es) fallaron." -ForegroundColor Red; exit 1 } else { Write-Host 'Todo correcto.' -ForegroundColor Green }
