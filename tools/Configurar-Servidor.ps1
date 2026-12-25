<#
.SYNOPSIS
    Deja listo el servicio «Scrinium Server» ya instalado (componente del instalador) para usarlo desde el movil por HTTPS. Ejecutar COMO ADMINISTRADOR.

.DESCRIPTION
    Parte de lo que ya tiene la aplicacion de este equipo (solo lo LEE: no cambia su configuracion ni sus indices):
    1. Escribe el machine.json del servidor: mismas carpeta compartida, alias, Inbox e indices que la aplicacion (D13: el servidor solo lee los indices,
       IndexReadOnly), la web para la red local por HTTPS y las bases publicadas. Guarda antes una copia machine.json.antes.
    2. Crea la autoridad (CA) nueva y el certificado del servidor con la IP indicada, solo si no hay ya una CA (nunca crea otra: obligaria a reinstalarla
       en los dispositivos).
    3. Pide la contrasena de la web si no hay.
    4. Abre el puerto en el Firewall de Windows (solo redes privadas) para scrinium-server.exe.
    5. Reinicia el servicio, comprueba que responde por HTTPS y deja ca.cer en el Escritorio para instalarlo en el movil.

.PARAMETER Ip
    Direccion por la que se llegara al servidor. Se puede dar mas de una separadas por comas, o un nombre.

.PARAMETER Datos
    Carpeta de datos del servidor (por defecto C:\ProgramData\Scrinium Server).

.PARAMETER Perfil
    Carpeta de datos de la aplicacion (por defecto %LOCALAPPDATA%\Scrinium).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\Configurar-Servidor.ps1 -Ip 192.168.1.10
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Ip,
    [string]$Datos = (Join-Path $env:ProgramData 'Scrinium Server'),
    [string]$Perfil = (Join-Path $env:LOCALAPPDATA 'Scrinium'),
    [string]$Servicio = 'ScriniumServer'
)

$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Ejecuta este guion en una consola de PowerShell como administrador.' }
$svc = Get-CimInstance Win32_Service -Filter "Name='$Servicio'" -ErrorAction SilentlyContinue
if (-not $svc) { throw "No existe el servicio ${Servicio}: instala Scrinium con el componente «Scrinium Server» (instalador, como administrador)." }
$exe = ($svc.PathName -replace '^"([^"]+)".*$', '$1')
if (-not (Test-Path $exe)) { throw "No encuentro $exe." }
if (-not (Test-Path $Datos)) { throw "No existe la carpeta de datos $Datos." }

function Leer-Json([string]$ruta) { if (Test-Path $ruta) { return (Get-Content $ruta -Raw -Encoding UTF8 | ConvertFrom-Json) } return $null }
function Servidor { & $exe --data $Datos @args; if ($LASTEXITCODE -ne 0) { throw "scrinium-server $($args -join ' ') fallo (codigo $LASTEXITCODE)." } }

# 1. machine.json del servidor, a partir de lo que ya tiene la aplicacion
$maquina = Leer-Json (Join-Path $Perfil 'machine.json')
$config = Leer-Json (Join-Path $Perfil 'config.json')
if (-not $maquina) { throw "No encuentro el machine.json de la aplicacion en $Perfil." }
$inbox = if ($config -and $config.InboxFolder) { [string]$config.InboxFolder } else { Join-Path $env:USERPROFILE '.scrinium\Inbox' }
$indices = if ($config -and $config.IndexFolder) { [string]$config.IndexFolder } else { Join-Path $Perfil 'Indexes' }

# Nombres de las bases publicadas: los mismos que da el servidor a sus indices (la ultima carpeta de cada base del perfil compartido)
$publicados = @()
if ($maquina.SharedFolder) {
    $perfilCompartido = Leer-Json (Join-Path $maquina.SharedFolder 'scrinium-shared.json')
    if ($perfilCompartido -and $perfilCompartido.Bases) { foreach ($b in $perfilCompartido.Bases) { $publicados += (($b.TrimEnd('/', '\')) -split '[/\\]')[-1] } }
}

$web = [ordered]@{
    Enabled = $true; Lan = $true; Port = 8787; Https = $true
    AllowDownloads = $true; AllowUploads = $true; AllowInbox = $true; AllowAnnotations = $true
    PublishedIndexes = $publicados
}
$nuevo = [ordered]@{ InboxFolder = $inbox; IndexFolder = $indices; IndexReadOnly = $true; Web = $web }
# La IA (proveedor, URL y modelos de LM Studio): sin ella el servidor usaria localhost:1234. Las claves de Gemini y Claude no se copian (estan cifradas para tu usuario):
# se dan al servidor con «scrinium-server secret gemini-key» (o claude-key, lmstudio-token)
if ($config -and $config.Ai) { $ai = $config.Ai; $ai.AskBeforeFallback = $false; $nuevo.Ai = $ai }
if ($maquina.SharedFolder) { $nuevo.SharedFolder = $maquina.SharedFolder }
if ($maquina.Roots) { $nuevo.Roots = $maquina.Roots }
$destino = Join-Path $Datos 'machine.json'
if (Test-Path $destino) { Copy-Item $destino "$destino.antes" -Force }
[IO.File]::WriteAllText($destino, ($nuevo | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding($false)))
Write-Host "OK    machine.json del servidor escrito (Inbox: $inbox; indices de la aplicacion: $indices; publicados: $($publicados -join ', '))" -ForegroundColor Green
if (-not (Test-Path $indices)) { Write-Host '      (aviso) la aplicacion todavia no ha creado indices: abre Scrinium > Indices y actualiza para que el servidor tenga algo que buscar.' -ForegroundColor Yellow }

# 2. Certificado: solo se crea una autoridad nueva si no hay ninguna
Stop-Service $Servicio -ErrorAction SilentlyContinue
if (Test-Path (Join-Path $Datos 'ca.pfx')) {
    Servidor cert --names $Ip
    Write-Host 'OK    ya habia una autoridad: se reutiliza (los dispositivos que la tienen siguen confiando) y se renueva el certificado del servidor' -ForegroundColor Green
}
else {
    Servidor cert --new-ca --names $Ip
    Write-Host 'OK    autoridad nueva y certificado del servidor creados' -ForegroundColor Green
}

# 3. Contrasena de la web
if (-not (Test-Path (Join-Path $Datos 'web-password'))) {
    Write-Host ''
    Write-Host 'Elige la contrasena de la web (minimo 10 caracteres):' -ForegroundColor Cyan
    Servidor password
}

# 4. Firewall: solo redes privadas y solo para este programa
$regla = 'Scrinium Server (web)'
Get-NetFirewallRule -DisplayName $regla -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName $regla -Direction Inbound -Action Allow -Program $exe -Protocol TCP -LocalPort 8787 -Profile Private | Out-Null
Write-Host 'OK    regla de Firewall (redes privadas, TCP 8787, solo scrinium-server.exe)' -ForegroundColor Green

# 5. Arrancar y comprobar
Start-Service $Servicio
for ($i = 0; $i -lt 30 -and (Get-Service $Servicio).Status -ne 'Running'; $i++) { Start-Sleep -Milliseconds 500 }
if ((Get-Service $Servicio).Status -ne 'Running') { throw "El servicio no arranca: mira $Datos\logs." }
# curl.exe -k: solo comprueba que el servidor contesta (los dispositivos validan el certificado con la CA); el callback de certificados de Windows PowerShell 5.1 falla con frecuencia
$respuesta = $null
$primera = ($Ip -split ',')[0].Trim()
for ($i = 0; $i -lt 10 -and -not $respuesta; $i++) {
    $texto = (& curl.exe -sk -m 5 "https://${primera}:8787/api/session") 2>$null
    if ($LASTEXITCODE -eq 0 -and $texto) { $respuesta = $texto } else { Start-Sleep 1 }
}
if ($respuesta) { Write-Host ('OK    responde por HTTPS en https://' + $primera + ':8787 -> ' + $respuesta) -ForegroundColor Green }
else { Write-Host "FALLA no responde por HTTPS en ${primera}:8787 (mira $Datos\logs)" -ForegroundColor Red }

$escritorio = [Environment]::GetFolderPath('Desktop')
$ca = Join-Path $Datos 'ca.cer'
Copy-Item $ca (Join-Path $escritorio 'Scrinium-CA.cer') -Force
Write-Host ''
Write-Host "Autoridad para los dispositivos: $escritorio\Scrinium-CA.cer" -ForegroundColor Cyan
Write-Host 'Pasala al movil (Drive, correo, cable) e instalala: Android > Ajustes > Seguridad > Mas ajustes > Cifrado y credenciales > Instalar un certificado > Certificado de CA.'
Write-Host "Despues abre https://${primera}:8787 en Chrome y entra con la contrasena."
