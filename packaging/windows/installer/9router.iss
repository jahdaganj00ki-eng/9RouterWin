; Inno Setup installer for 9Router (per-user, no admin, x64 only).
; Build with: ISCC.exe 9router.iss
; Expects the assembled runtime at ..\dist\9Router (produced by assemble-runtime.ps1
; plus the launcher build outputs copied in by the workflow).

#define MyAppName "9Router"
#define MyAppVersion GetEnv("APP_VERSION")
#if MyAppVersion == ""
#define MyAppVersion "0.0.0"
#endif
#define MyAppExeName "9Router.exe"

[Setup]
AppId={{B7A2E4C1-9F3D-4A6E-8C21-9F0E7A1B2C3D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=9Router
DefaultDirName={localappdata}\Programs\9Router
DefaultGroupName=9Router
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=9RouterSetup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Deep node_modules trees + per-user install: enable long paths.
LongPathsEnabled=yes
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "autostart"; Description: "9Router beim Windows-Start ausfuehren"; GroupDescription: "Optionen:"

[Files]
Source: "..\dist\9Router\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\9Router"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\9Router deinstallieren"; Filename: "{uninstallexe}"

[Registry]
; Optional "start with Windows" (per-user, no admin). Removed on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "9Router"; ValueData: """{app}\{#MyAppExeName}"" --tray"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "9Router jetzt starten"; Flags: nowait postinstall skipifsilent