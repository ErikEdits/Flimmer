; Flimmer installer (Inno Setup 6). Built by installer\build.ps1 – do not edit the version here by hand.
#ifndef AppVersion
  #define AppVersion "0.4.0"
#endif
#define PublishDir "..\dist\publish"

[Setup]
AppId={{6B7C3E52-9F1A-4C8E-9A57-2E4F1D6C8B10}
AppName=Flimmer
AppVersion={#AppVersion}
AppVerName=Flimmer {#AppVersion}
AppPublisher=ErikEdits
AppPublisherURL=https://github.com/ErikEdits/Flimmer
AppSupportURL=https://github.com/ErikEdits/Flimmer/issues
AppUpdatesURL=https://github.com/ErikEdits/Flimmer/releases
; per-user install: no admin rights needed, and the auto-update can run silently
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Flimmer
DisableProgramGroupPage=yes
DisableDirPage=yes
OutputDir=..\dist
OutputBaseFilename=Flimmer-Setup-{#AppVersion}
SetupIconFile=..\client\Flimmer\Assets\flimmer.ico
UninstallDisplayIcon={app}\Flimmer.exe
UninstallDisplayName=Flimmer
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=force
RestartApplications=no
LicenseFile=..\LICENSE

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.xml"
Source: "THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\NOTICE"; DestDir: "{app}"; DestName: "NOTICE.txt"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Flimmer"; Filename: "{app}\Flimmer.exe"
Name: "{userdesktop}\Flimmer"; Filename: "{app}\Flimmer.exe"; Tasks: desktopicon

[Run]
; also runs after a silent auto-update, so Flimmer comes back by itself
Filename: "{app}\Flimmer.exe"; Description: "{cm:LaunchProgram,Flimmer}"; Flags: nowait postinstall

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Code]
// Flimmer itself writes its "start with Windows" entry; it goes away with the uninstall
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Flimmer');
end;
