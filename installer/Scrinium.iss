; Instalador de Scrinium (Inno Setup 6). Es la unica forma de distribucion (no hay version portable) y depende del runtime de
; .NET 10 (Desktop Runtime, de la misma arquitectura que el paquete): si falta, se descarga e instala. Se genera con
; tools\Publish-Scrinium.ps1, que pasa AppVersion, Arch y SourceDir.
;   ISCC.exe /DAppVersion=1.0.0 /DArch=x64 /DSourceDir=..\dist\staged\Scrinium /O..\dist Scrinium.iss  (Arch: x64 o arm64)

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\stage\Scrinium"
#endif
#ifndef Arch
  #define Arch "x64"
#endif

; /DTestBuild=1 genera un instalador de PRUEBA que no toca la instalacion real: otro AppId (otro registro de desinstalacion), otro nombre
; (accesos, entrada de inicio y carpeta de datos), otro servicio y otra carpeta de datos del servidor.
#ifdef TestBuild
  #define AppName "Scrinium Prueba"
  #define ServiceName "ScriniumServerPrueba"
  #define ServerData "Scrinium Server Prueba"
#else
  #define AppName "Scrinium"
  #define ServiceName "ScriniumServer"
  #define ServerData "Scrinium Server"
#endif
#define AppExe "Scrinium.exe"

[Setup]
; El AppId identifica la instalacion: una version nueva con el mismo AppId actualiza la anterior
#ifdef TestBuild
AppId={{7D2C5B0E-3A6F-4B71-9C0D-5E1F8A2B4C99}
#else
AppId={{1DA660A4-23EA-4DDA-86E2-595EEF54C043}
#endif
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Scrinium
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputBaseFilename=Scrinium-{#AppVersion}-win-{#Arch}-setup
SetupIconFile=..\assets\Anaquel.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
VersionInfoVersion={#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
#if Arch == "arm64"
; Paquete nativo ARM64 (por ejemplo Surface Pro 11): solo se instala en Windows ARM64
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
; El paquete x64 tambien se instala en Windows ARM64 (emulado), pero alli lo normal es el paquete arm64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
; Por defecto en el perfil del usuario, sin pedir administrador (el asistente deja elegir "para todos los usuarios")
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline dialog
; La aplicacion vive en la bandeja: se cierra a mano (--quit) antes de copiar, no con el Administrador de reinicio
CloseApplications=no

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear un acceso directo en el escritorio"; Flags: unchecked

#ifdef ServerDir
[Types]
Name: "solo"; Description: "Solo la aplicación"
Name: "custom"; Description: "Personalizada"; Flags: iscustom

; El servidor (D12) es opcional y no viene marcado: un servicio de Windows con la web, el acceso desde el móvil y los trabajos en segundo plano,
; para un equipo que está siempre encendido. Registrar un servicio exige administrador: solo se puede elegir al instalar «para todos los usuarios».
[Components]
Name: "app"; Description: "Scrinium"; Types: solo custom; Flags: fixed
Name: "server"; Description: "Scrinium Server (servicio de Windows: web para el móvil y trabajos; hay que instalar como administrador)"; Types: custom
#endif

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef ServerDir
Source: "{#ServerDir}\*"; DestDir: "{app}\server"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: server
#endif

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon
#ifdef ServerDir
Name: "{autoprograms}\{#AppName} Server\Contraseña de la web"; Filename: "{cmd}"; Parameters: "/k """"{app}\server\scrinium-server.exe"" --data ""{commonappdata}\{#ServerData}"" password"""; Components: server
Name: "{autoprograms}\{#AppName} Server\Certificado HTTPS (crear la primera vez)"; Filename: "{cmd}"; Parameters: "/k """"{app}\server\scrinium-server.exe"" --data ""{commonappdata}\{#ServerData}"" cert --new-ca"""; Components: server
Name: "{autoprograms}\{#AppName} Server\Estado"; Filename: "{cmd}"; Parameters: "/k """"{app}\server\scrinium-server.exe"" --data ""{commonappdata}\{#ServerData}"" status"""; Components: server
Name: "{autoprograms}\{#AppName} Server\Ajustes (machine.json)"; Filename: "{win}\notepad.exe"; Parameters: """{commonappdata}\{#ServerData}\machine.json"""; Components: server
Name: "{autoprograms}\{#AppName} Server\Instalar ffmpeg y Whisper para el servidor"; Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\Install-AudioTools.ps1"" -ToolsFolder ""{commonappdata}\{#ServerData}\tools"" -WhisperModel large-v3-turbo"; Components: server
Name: "{autoprograms}\{#AppName} Server\Registro del servidor"; Filename: "{win}\explorer.exe"; Parameters: """{commonappdata}\{#ServerData}\logs"""; Components: server
#endif

[Run]
Filename: "{app}\{#AppExe}"; Description: "Abrir {#AppName}"; Flags: nowait postinstall skipifsilent

#ifdef ServerDir
[UninstallRun]
Filename: "{app}\server\scrinium-server.exe"; Parameters: "--data ""{commonappdata}\{#ServerData}"" pdf-task --remove"; Flags: runhidden; RunOnceId: "QuitarTareaPdf"; Components: server
#endif

[Code]
#include "DotNetRuntime.iss"

const
  // Runtime de WebView2 (Evergreen): la clave que deja su instalador, por maquina o por usuario
  WebView2Key = 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WebView2Url = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';

function WebView2Installed(): Boolean;
var
  Version: String;
begin
  Result :=
    (RegQueryStringValue(HKLM64, WebView2Key, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM32, WebView2Key, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, WebView2Key, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0'));
end;

// Cierra la instancia en marcha (puede estar oculta en la bandeja) con el --quit que ya entiende la aplicacion
procedure CloseRunningApp();
var
  ExePath: String;
  ResultCode: Integer;
begin
  ExePath := ExpandConstant('{app}\{#AppExe}');
  if FileExists(ExePath) then
  begin
    Exec(ExePath, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1500);
  end;
end;

#ifdef ServerDir
const
  ServerService = '{#ServiceName}';

function ServerDataDir(): String;
begin
  Result := ExpandConstant('{commonappdata}\{#ServerData}');
end;

function ServerServiceExists(): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\sc.exe'), 'query ' + ServerService, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

// «net stop» espera a que el servicio pare del todo (el servidor tarda unos segundos en cerrar lo que tenga en marcha)
procedure StopServerService();
var
  ResultCode: Integer;
begin
  if ServerServiceExists() then
  begin
    Log('Parando el servicio ' + ServerService);
    Exec(ExpandConstant('{sys}\net.exe'), 'stop ' + ServerService, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

// Un machine.json mínimo solo si no hay ninguno: la web queda solo para este equipo, con la Bandeja de entrada ordenable y sin contraseña
// (nadie puede entrar hasta que se ponga con el acceso «Contraseña de la web»). Sin BOM, como lo escribe el propio servidor
procedure WriteServerSeed();
var
  Machine: String;
begin
  Machine := ServerDataDir() + '\machine.json';
  if not FileExists(Machine) then
    SaveStringToFile(Machine, '{' + #13#10 + '  "Web": {' + #13#10 + '    "Enabled": true,' + #13#10 + '    "Port": 8787,' + #13#10 +
      '    "Lan": false,' + #13#10 + '    "AllowInbox": true,' + #13#10 + '    "AllowUploads": true' + #13#10 + '  }' + #13#10 + '}' + #13#10, False);
end;

// Los datos van fuera de todo perfil para que los vea la cuenta del servicio (LocalSystem): el sistema y los administradores con control total y quien instala
// con permiso de modificar (el ejecutable de la aplicación y los accesos del menú Inicio escriben ahí la contraseña y las herramientas). El resto no entra
procedure InstallServerService();
var
  ResultCode: Integer;
  Exe, Dir, Sc: String;
begin
  Exe := ExpandConstant('{app}\server\scrinium-server.exe');
  Dir := ServerDataDir();
  Sc := ExpandConstant('{sys}\sc.exe');
  ForceDirectories(Dir);
  Exec(ExpandConstant('{sys}\icacls.exe'), '"' + Dir + '" /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "' + GetUserNameString() + ':(OI)(CI)M"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  WriteServerSeed();

  // La ruta del ejecutable y la carpeta de datos llevan espacios: comillas escapadas con barra, como pide sc.exe
  if ServerServiceExists() then
    Exec(Sc, 'config ' + ServerService + ' binPath= "\"' + Exe + '\" --data \"' + Dir + '\" run" start= auto', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
  else
    Exec(Sc, 'create ' + ServerService + ' binPath= "\"' + Exe + '\" --data \"' + Dir + '\" run" start= auto DisplayName= "{#AppName} Server"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Log('sc create/config: ' + IntToStr(ResultCode));
  Exec(Sc, 'description ' + ServerService + ' "Web para el móvil, extensión del navegador y trabajos en segundo plano de Scrinium."', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  // Si se cae, vuelve a arrancar a los 60 s (dos veces) y deja de insistir
  Exec(Sc, 'failure ' + ServerService + ' reset= 86400 actions= restart/60000/restart/60000//', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\net.exe'), 'start ' + ServerService, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Log('net start: ' + IntToStr(ResultCode));
  // Edge no funciona con la cuenta del servicio: los PDF del lector los genera una tarea con la cuenta de quien instala, sin guardar su contraseña
  Exec(Exe, '--data "' + Dir + '" pdf-task --user "' + GetUserNameString() + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Log('pdf-task: ' + IntToStr(ResultCode));
end;

function ServerSelected(): Boolean;
begin
  Result := WizardIsComponentSelected('server');
end;
#endif

procedure InitializeWizard();
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
#ifdef ServerDir
  // Registrar un servicio y escribir en ProgramData exige administrador: sin él, el componente no se puede marcar
  if not IsAdminInstallMode then
  begin
    WizardForm.ComponentsList.Checked[1] := False;
    WizardForm.ComponentsList.ItemEnabled[1] := False;
  end;
#endif
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningApp();
#ifdef ServerDir
  // Actualizar encima: el servicio tiene que soltar sus ficheros antes de copiarlos
  if IsAdminInstallMode then StopServerService();
#endif
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Installer: String;
begin
  if (CurStep = ssPostInstall) and not DotNetInstalled() then InstallDotNetRuntime();
#ifdef ServerDir
  if (CurStep = ssPostInstall) and ServerSelected() then InstallServerService();
#endif
  if (CurStep = ssPostInstall) and not WebView2Installed() then
  begin
    DownloadPage.Clear;
    DownloadPage.Add(WebView2Url, 'MicrosoftEdgeWebview2Setup.exe', '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        Installer := ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe');
        if not Exec(Installer, '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
          MsgBox('No se pudo instalar el runtime de WebView2. Scrinium lo necesita para las vistas previas y los PDF: instalalo desde https://developer.microsoft.com/microsoft-edge/webview2/', mbInformation, MB_OK);
      except
        MsgBox('No se pudo descargar el runtime de WebView2 (' + GetExceptionMessage + '). Scrinium lo necesita para las vistas previas y los PDF: instalalo desde https://developer.microsoft.com/microsoft-edge/webview2/', mbInformation, MB_OK);
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
begin
  CloseRunningApp();
#ifdef ServerDir
  // Quitar el servicio antes de que se borren sus ficheros
  if ServerServiceExists() then
  begin
    StopServerService();
    Exec(ExpandConstant('{sys}\sc.exe'), 'delete ' + ServerService, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
#endif
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // La entrada de "Iniciar con Windows" que crea la aplicacion
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}');

    // Los datos del usuario (configuracion, indices, registro, claves) se conservan salvo que se pida lo contrario
    DataDir := ExpandConstant('{localappdata}\{#AppName}');
    if DirExists(DataDir) and (not UninstallSilent) then
      if MsgBox('¿Borrar tambien los datos de Scrinium (configuracion, indices, registro y claves guardadas)?' + #13#10 + DataDir + #13#10#13#10 +
                'Tus documentos y el Inbox no se tocan.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
#ifdef ServerDir
    // Los datos del servidor (índices, contraseña de la web, certificado, claves) también se conservan salvo que se pida
    if DirExists(ServerDataDir()) and (not UninstallSilent) then
      if MsgBox('¿Borrar tambien los datos de Scrinium Server (indices, contraseña de la web, certificado y claves)?' + #13#10 + ServerDataDir() + #13#10#13#10 +
                'Tus documentos y el Inbox no se tocan.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(ServerDataDir(), True, True, True);
#endif
  end;
end;
