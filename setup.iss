; Inno Setup Script for Device Manager

#define MyAppName "DeviceManager"
#define MyAppVersion "2.0.0"
#define MyAppExeName "ThisDLL.exe"

[Setup]
AppId={{A1B2C3D4-E5F6-7890-ABCD-EF1234567890}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
DefaultDirName={autopf}\{#MyAppName}
DisableProgramGroupPage=yes
OutputDir=installer
OutputBaseFilename=DeviceManager_Setup
Compression=lzma
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "publish\ThisDLL.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\ThisDLL.Updater.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\ThisDLL.Updater.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\ThisDLL.Updater.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\ThisDLL.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\ThisDLL.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\ThisDLL.deps.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\OpenCvSharp*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\opencv_videoio_ffmpeg490_64.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\System.Management.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "publish\config\*"; DestDir: "{app}\config"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "publish\plugins\*"; DestDir: "{app}\plugins"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "publish\settings.xml"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
