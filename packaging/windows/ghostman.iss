; Inno Setup script for Ghostman.Desktop (ADR 0066)
; Build with:
;   iscc /DVersion=1.0.0 /DRid=win-x64 /DPublishDir=..\..\artifacts\publish-win-x64 /DOutputDir=..\..\artifacts\packages packaging\windows\ghostman.iss

#ifndef Version
  #define Version "1.0.0"
#endif
#ifndef Rid
  #define Rid "win-x64"
#endif
#ifndef PublishDir
  #define PublishDir "..\..\artifacts\publish-" + Rid
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts\packages"
#endif

[Setup]
AppId={{8F6E6E24-3E8A-4D75-9A3B-0E5F8F65E9B1}
AppName=Ghostman
AppVersion={#Version}
AppPublisher=Ghostman
AppPublisherURL=https://github.com/akash-kelkar-amla/Ghostman
AppSupportURL=https://github.com/akash-kelkar-amla/Ghostman/issues
DefaultDirName={autopf}\Ghostman
DefaultGroupName=Ghostman
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=Ghostman-Setup-{#Version}-{#Rid}
SetupIconFile=..\..\src\Ghostman.Desktop\Assets\Ghostman.ico
UninstallDisplayIcon={app}\Ghostman.Desktop.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible arm64
ArchitecturesInstallIn64BitMode=x64compatible arm64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Ghostman"; Filename: "{app}\Ghostman.Desktop.exe"
Name: "{group}\Uninstall Ghostman"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Ghostman"; Filename: "{app}\Ghostman.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Ghostman.Desktop.exe"; Description: "{cm:LaunchProgram,Ghostman}"; Flags: nowait postinstall skipifsilent
