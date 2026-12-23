; Convertino-Setup.exe: per user, no admin rights, silent with /VERYSILENT (what WinGet uses).
;   iscc /DVersion=1.5.0 /DSource=..\..\out\convertino\app packaging\windows\setup.iss
[Setup]
AppId={{6C1C6A52-5F0B-4F0A-9B0B-2F6A3E5B7C11}
AppName=Convertino
AppVersion={#Version}
AppPublisher=hasanzadee
AppPublisherURL=https://github.com/hasanzadee/convertino
AppSupportURL=https://github.com/hasanzadee/convertino/issues
DefaultDirName={localappdata}\Programs\Convertino
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputBaseFilename=Convertino-Setup
OutputDir={#SourcePath}\..\..
SetupIconFile={#SourcePath}\..\..\src\Convertino.Windows\Assets\convertino.ico
UninstallDisplayIcon={app}\Convertino.exe
LicenseFile={#SourcePath}\..\..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no

[InstallDelete]
Type: files; Name: "{app}\*.dll"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{userprograms}\Convertino"; Filename: "{app}\Convertino.exe"; WorkingDir: "{app}"
Name: "{usersendto}\Convertino"; Filename: "{app}\Convertino.exe"; Parameters: "menu"; WorkingDir: "{app}"

[Run]
Filename: "{app}\Convertino.exe"; Flags: nowait

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM Convertino.exe"; Flags: runhidden; RunOnceId: "StopConvertino"

Filename: "{app}\Convertino.exe"; Parameters: "--explorer-menu remove"; Flags: runhidden; RunOnceId: "ExplorerMenu"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Convertino"; ValueType: none; Flags: uninsdeletevalue dontcreatekey

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Convertino.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
  Result := '';
end;
