#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef MyBuildNumber
  #define MyBuildNumber "1"
#endif
#ifndef PublishDir
  #define PublishDir "bin\Release\net10.0-windows\win-x64\publish"
#endif
#ifndef OutputDir
  #define OutputDir "artifacts"
#endif

#define MyAppName "Nexa Remote"

[Setup]
AppId={{A920341A-6308-4C3B-93DB-F2636BF7725D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion} (build {#MyBuildNumber})
AppPublisher={#MyAppName}
AppPublisherURL=https://nexa-remote.cslink.web.id/
AppSupportURL=https://cslink.web.id/
DefaultDirName={autopf}\Nexa Remote
DefaultGroupName={#MyAppName}
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\NexaRemote.exe
OutputDir={#OutputDir}
OutputBaseFilename=NexaRemoteSetup-build-{#MyBuildNumber}
VersionInfoVersion={#MyAppVersion}.{#MyBuildNumber}
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
MinVersion=10.0.17763
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=Assets\NexaRemote.ico
WizardImageFile=Assets\wizard-large.png
WizardSmallImageFile=Assets\wizard-small.png
InfoBeforeFile=Assets\privacy-notice.txt

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "indonesian"; MessagesFile: "Languages\Indonesian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\NexaRemote.exe"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\NexaRemote.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NexaRemote.exe"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent
