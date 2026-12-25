// El runtime de .NET, comun a los instaladores de Scrinium y de la aplicacion de OCR. Se incluye al principio de [Code]; usa AppName y Arch
const
  // Windows Desktop Runtime de .NET 10 (WPF): el instalador de .NET deja una clave por arquitectura con un valor por version instalada
  DotNetMajor = '10.0.';
  // Parche minimo: el de diciembre de 2026 (26 CVE, entre ellos la descompresion Brotli, que usan los feeds y los podcasts del servidor)
  DotNetMinPatch = 16;
  DotNetUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-{#Arch}.exe';

var
  DownloadPage: TDownloadWizardPage;

// Hay un Windows Desktop Runtime 10.0.x, con al menos el parche DotNetMinPatch, de la arquitectura del paquete (Windows Update solo lo
// mantiene al dia si se ha marcado "actualizar otros productos de Microsoft"; si no, este instalador pone el ultimo). El instalador de .NET deja
// la clave en la vista de 32 bits del registro (WOW6432Node) tambien para x64 y arm64; se mira la de 64 por si algun dia cambia
function DotNetInstalledIn(RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\{#Arch}\sharedfx\Microsoft.WindowsDesktop.App', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if (Pos(DotNetMajor, Names[I]) = 1) and (StrToIntDef(Copy(Names[I], Length(DotNetMajor) + 1, 3), 0) >= DotNetMinPatch) then Result := True;
end;

function DotNetInstalled(): Boolean;
begin
  Result := DotNetInstalledIn(HKLM32) or DotNetInstalledIn(HKLM64);
  Log('Windows Desktop Runtime 10.0.' + IntToStr(DotNetMinPatch) + ' o posterior ({#Arch}) instalado: ' + IntToStr(Integer(Result)));
end;

// Descarga e instala el runtime de .NET; el instalador de Microsoft pide permisos de administrador (UAC) porque es para todo el equipo
procedure InstallDotNetRuntime();
var
  ResultCode: Integer;
  Installer: String;
begin
  DownloadPage.Clear;
  DownloadPage.Add(DotNetUrl, 'windowsdesktop-runtime-{#Arch}.exe', '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
      Installer := ExpandConstant('{tmp}\windowsdesktop-runtime-{#Arch}.exe');
      if not ShellExec('runas', Installer, '/install /quiet /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) or (not DotNetInstalled()) then
        MsgBox('No se pudo instalar el runtime de .NET 10. {#AppName} lo necesita para arrancar: instala el "Desktop Runtime" ({#Arch}) desde https://dotnet.microsoft.com/download/dotnet/10.0', mbInformation, MB_OK);
    except
      MsgBox('No se pudo descargar el runtime de .NET 10 (' + GetExceptionMessage + '). {#AppName} lo necesita para arrancar: instala el "Desktop Runtime" ({#Arch}) desde https://dotnet.microsoft.com/download/dotnet/10.0', mbInformation, MB_OK);
    end;
  finally
    DownloadPage.Hide;
  end;
end;
