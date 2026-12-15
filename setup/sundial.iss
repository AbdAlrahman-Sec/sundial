; Sundial-Setup.exe: installs for the current user only, so it never asks for admin permission.
; Built by the release workflow:  ISCC /DVersion=0.6.0 setup\sundial.iss  (after publishing into pub\Sundial).
#ifndef Version
  #define Version "0.0.0"
#endif

[Setup]
AppId={{CA7F105D-8039-4ED3-860C-063F821EFCED}
AppName=Sundial
AppVersion={#Version}
AppPublisher=Abd Alrahman Abd Alfatah
AppPublisherURL=https://github.com/AbdAlrahman-Sec/sundial
DefaultDirName={localappdata}\Programs\Sundial
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
SetupIconFile=..\src\Sundial.Agent\sundial.ico
UninstallDisplayIcon={app}\Sundial.exe
OutputDir=..\pub
OutputBaseFilename=Sundial-Setup
Compression=lzma2
SolidCompression=yes
; Setup quits a running Sundial itself (see QuitSundial), the way Sundial's own Quit does.
CloseApplications=no

[Tasks]
Name: startup; Description: "Start Sundial when I sign in to Windows"

[Files]
Source: "..\pub\Sundial\*"; DestDir: "{app}"; Excludes: "*.pdb,createdump.exe"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Sundial"; Filename: "{app}\Sundial.exe"

[Registry]
; The same value Settings > Open at sign-in writes.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Sundial"; ValueData: """{app}\Sundial.Agent.exe"""; Tasks: startup

[Run]
; Always, also after a silent update: an update that left Sundial stopped would stop counting without a word.
Filename: "{app}\Sundial.Agent.exe"; Flags: nowait

[Code]
// The tray program quits cleanly on this message, saving its last minute first. The dashboard holds nothing unsaved.
procedure QuitSundial;
var
  Tray: HWND;
  I, Code: Integer;
begin
  Tray := FindWindowByClassName('Sundial.Agent.Window');
  if Tray <> 0 then PostMessage(Tray, $8004, 0, 0);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im Sundial.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  for I := 1 to 50 do
  begin
    if not CheckForMutexes('Local\Sundial.Agent') then Exit;
    Sleep(100);
  end;
  // Still there after 5 seconds: end it, or its files can't be replaced.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im Sundial.Agent.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  QuitSundial;
  Result := '';
end;

function InitializeUninstall: Boolean;
begin
  QuitSundial;
  Result := True;
end;

// What Sundial wrote outside its folder while it ran. The data in %LOCALAPPDATA%\Sundial is the user's and stays.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Sundial');
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, 'Software\Classes\AppUserModelId\Sundial');
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, 'Software\Classes\sundial');
  end;
end;
