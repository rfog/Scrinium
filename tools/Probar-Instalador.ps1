<#
.SYNOPSIS
    Prueba el componente «Scrinium Server» del instalador SIN tocar la instalacion real. Ejecutar en una consola de PowerShell COMO ADMINISTRADOR.

.DESCRIPTION
    Usa el instalador de PRUEBA (tools\Publish-Scrinium.ps1 -Arquitectura x64 -Prueba), que tiene otro AppId, otro nombre («Scrinium Prueba»),
    otro servicio (ScriniumServerPrueba) y otra carpeta de datos (C:\ProgramData\Scrinium Server Prueba).
    1. Instala en silencio, para todos los usuarios, con la aplicacion y el servidor, en una carpeta de prueba.
    2. Comprueba: el servicio existe, esta en automatico y Running; la carpeta de datos con su machine.json; la web responde; se ven los
       accesos del menu Inicio; el servicio ve los trabajos que le tocan.
    3. Actualiza encima (instala otra vez) con el servicio en marcha y comprueba que sigue Running.
    4. Desinstala en silencio y comprueba que el servicio desaparece y que los datos del servidor se conservan (el modo silencioso no los borra).
    5. Borra los datos de prueba.

.PARAMETER Instalador
    Ruta del instalador de prueba (por defecto dist\Scrinium-prueba-<version>-win-x64-setup.exe del repositorio).

.PARAMETER Carpeta
    Donde se instala la aplicacion de prueba (por defecto D:\ScriniumInstalarPrueba).
#>
[CmdletBinding()]
param(
    [string]$Instalador = '',
    [string]$Carpeta = 'D:\ScriniumInstalarPrueba'
)

$ErrorActionPreference = 'Stop'
$aqui = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $Instalador) { $Instalador = (Get-ChildItem (Join-Path (Split-Path -Parent $aqui) 'dist') -Filter 'Scrinium-prueba-*-win-x64-setup.exe' | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName }
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Ejecuta este guion en una consola de PowerShell como administrador.' }
if (-not $Instalador -or -not (Test-Path $Instalador)) { throw 'No encuentro el instalador de prueba: genera con tools\Publish-Scrinium.ps1 -Arquitectura x64 -Prueba.' }

$servicio = 'ScriniumServerPrueba'
$datos = Join-Path $env:ProgramData 'Scrinium Server Prueba'
if (Get-Service $servicio -ErrorAction SilentlyContinue) { throw "Ya existe el servicio ${servicio}: borralo antes (sc.exe delete $servicio)." }

$fallos = 0
function Comprobar([string]$que, [bool]$bien) { if ($bien) { Write-Host "OK    $que" -ForegroundColor Green } else { Write-Host "FALLA $que" -ForegroundColor Red; $script:fallos++ } }
function Instalar([string]$registro) {
    $p = Start-Process $Instalador -ArgumentList '/VERYSILENT', '/NORESTART', '/SUPPRESSMSGBOXES', '/ALLUSERS', '/COMPONENTS="app,server"', "/DIR=`"$Carpeta`"", "/LOG=`"$registro`"" -PassThru -Wait
    return $p.ExitCode
}

try {
    $registro = Join-Path $env:TEMP 'scr-instalar-prueba.log'
    Comprobar 'el instalador termina bien' ((Instalar $registro) -eq 0)
    Comprobar 'esta la aplicacion' (Test-Path (Join-Path $Carpeta 'Scrinium.exe'))
    Comprobar 'esta el servidor' (Test-Path (Join-Path $Carpeta 'server\scrinium-server.exe'))
    Comprobar 'el servidor lleva pdfjs' (Test-Path (Join-Path $Carpeta 'server\pdfjs\web\viewer.html'))
    Comprobar 'existe la carpeta de datos con machine.json' (Test-Path (Join-Path $datos 'machine.json'))
    $s = Get-Service $servicio -ErrorAction SilentlyContinue
    Comprobar 'el servicio existe' ($null -ne $s)
    if ($s) {
        for ($i = 0; $i -lt 30 -and (Get-Service $servicio).Status -ne 'Running'; $i++) { Start-Sleep -Milliseconds 500 }
        Comprobar 'el servicio esta Running' ((Get-Service $servicio).Status -eq 'Running')
        $cfg = Get-CimInstance Win32_Service -Filter "Name='$servicio'"
        Comprobar 'arranque automatico' ($cfg.StartMode -eq 'Auto')
        Comprobar 'la ruta lleva --data de la carpeta de datos' ($cfg.PathName -like "*--data*Scrinium Server Prueba*")
        $web = $null
        for ($i = 0; $i -lt 10 -and -not $web; $i++) { try { $web = Invoke-WebRequest 'http://127.0.0.1:8787/' -UseBasicParsing -TimeoutSec 3 } catch { Start-Sleep 1 } }
        Comprobar 'la web responde en el puerto 8787' ($null -ne $web)
        if ($web) {
            $sesion = Invoke-RestMethod 'http://127.0.0.1:8787/api/session' -UseBasicParsing
            Write-Host ('      trabajos y estado: ' + ($sesion | ConvertTo-Json -Compress))
        }
        $acl = (Get-Acl $datos).Access | ForEach-Object { "$($_.IdentityReference):$($_.FileSystemRights)" }
        Write-Host ('      permisos de la carpeta de datos: ' + ($acl -join ' | '))
        Comprobar 'Users no tiene acceso a los datos del servidor' (-not ($acl -match 'BUILTIN\\Users|Todos|Everyone'))
    }
    $accesos = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Scrinium Prueba Server'
    Comprobar 'accesos del menu Inicio del servidor' ((Get-ChildItem $accesos -ErrorAction SilentlyContinue | Measure-Object).Count -ge 4)

    # Actualizar encima con el servicio en marcha
    Comprobar 'instalar encima con el servicio en marcha termina bien' ((Instalar (Join-Path $env:TEMP 'scr-instalar-prueba2.log')) -eq 0)
    for ($i = 0; $i -lt 30 -and (Get-Service $servicio -ErrorAction SilentlyContinue).Status -ne 'Running'; $i++) { Start-Sleep -Milliseconds 500 }
    Comprobar 'tras actualizar el servicio sigue Running' ((Get-Service $servicio -ErrorAction SilentlyContinue).Status -eq 'Running')

    # Desinstalar
    $unins = Get-ChildItem $Carpeta -Filter 'unins*.exe' | Select-Object -First 1
    $q = Start-Process $unins.FullName -ArgumentList '/VERYSILENT', '/NORESTART', '/SUPPRESSMSGBOXES' -PassThru -Wait
    Comprobar 'el desinstalador termina bien' ($q.ExitCode -eq 0)
    Start-Sleep 2
    Comprobar 'el servicio desaparece' ($null -eq (Get-Service $servicio -ErrorAction SilentlyContinue))
    Comprobar 'los datos del servidor se conservan (modo silencioso)' (Test-Path (Join-Path $datos 'machine.json'))
}
finally {
    # Que no quede nada de la prueba
    if (Get-Service $servicio -ErrorAction SilentlyContinue) { Stop-Service $servicio -Force -ErrorAction SilentlyContinue; sc.exe delete $servicio | Out-Null }
    if (Test-Path $datos) { Remove-Item $datos -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $Carpeta) { Remove-Item $Carpeta -Recurse -Force -ErrorAction SilentlyContinue }
}
Write-Host ''
if ($fallos -eq 0) { Write-Host 'Todo correcto.' -ForegroundColor Green } else { Write-Host "$fallos comprobacion(es) fallida(s). Registros: $env:TEMP\scr-instalar-prueba*.log" -ForegroundColor Red; exit 1 }
