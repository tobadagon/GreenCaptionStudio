#ifndef AppVersion
  #error "AppVersion is required; pass /DAppVersion=<version> on the command line."
#endif
#ifndef SourceDir
  #error "SourceDir is required; pass /DSourceDir=<published-files-directory> on the command line."
#endif

[Setup]
AppId={{80360589-BCE3-4C92-9167-73B610E6764A}
AppName=Green Caption Studio
AppVerName=Green Caption Studio {#AppVersion}
AppVersion={#AppVersion}
AppPublisher=Green Caption Studio
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Green Caption Studio
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22621
SetupIconFile=..\CaptionStudio.App\Resources\gcs.ico
UninstallDisplayIcon={app}\GreenCaptionStudio.exe
OutputBaseFilename=GreenCaptionStudio-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

; Settings in {localappdata}\CaptionStudio are kept when uninstalling.

[Languages]
Name: english; MessagesFile: compiler:Default.isl
Name: spanish; MessagesFile: compiler:Languages\Spanish.isl

[Tasks]
Name: desktopicon; Description: {cm:CreateDesktopIcon}; GroupDescription: {cm:AdditionalIcons}; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Green Caption Studio"; Filename: "{app}\GreenCaptionStudio.exe"
Name: "{autodesktop}\Green Caption Studio"; Filename: "{app}\GreenCaptionStudio.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\GreenCaptionStudio.exe"; Description: "{cm:LaunchProgram,Green Caption Studio}"; Flags: postinstall nowait skipifsilent
