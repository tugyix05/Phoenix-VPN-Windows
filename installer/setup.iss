; Phoenix VPN for Windows installer script (Inno Setup 6)
; Build from repo root: ISCC.exe /DAppVersion=1.0.0 installer/setup.iss
; Requires admin: the tunnel runs as a Windows service and the
; WireGuardNT driver is installed on first adapter creation.

#define AppName "PGuard"
#define ExeName "PGuard.exe"

[Setup]
AppId={{7A3F1B2C-9D4E-4F8A-A1C5-3E6B9D0F5A2C}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Phoenix
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
OutputDir=Output
OutputBaseFilename=PGuard-Setup-{#AppVersion}
SetupIconFile=..\src\PhoenixVpnWindows\pguard.ico
UninstallDisplayIcon={app}\{#ExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\publish\{#ExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\Native\tunnel.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\Native\wireguard.dll"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#ExeName}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#ExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop icon"; GroupDescription: "Additional icons:"; Flags: unchecked

[Run]
Filename: "{app}\{#ExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent runascurrentuser
; runascurrentuser (v1.0.2): the postinstall flag makes [Run] launch as the
; ORIGINAL non-elevated user by default, so a requireAdministrator exe failed
; with CreateProcess code 740 (field test 2026-11-29). runascurrentuser makes
; the launched app inherit Setup's admin credentials instead, so the
; auto-launch works directly. (Inno Setup [Run] docs: "This is the default
; behavior when the postinstall flag is not used.")
