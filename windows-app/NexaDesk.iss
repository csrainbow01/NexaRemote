#ifndef MyAppVersion
  #define MyAppVersion "1.1.0"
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

#define MyAppName "NexaDesk"

[Setup]
AppId={{A920341A-6308-4C3B-93DB-F2636BF7725D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion} (build {#MyBuildNumber})
AppPublisher={#MyAppName}
AppPublisherURL=https://nexa-remote.cslink.web.id/
AppSupportURL=https://cslink.web.id/
DefaultDirName={autopf}\NexaDesk
DefaultGroupName={#MyAppName}
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\NexaDesk.exe
OutputDir={#OutputDir}
OutputBaseFilename=NexaDeskSetup-build-{#MyBuildNumber}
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
SetupIconFile=Assets\NexaDesk.ico
WizardImageFile=Assets\wizard-large.png
WizardSmallImageFile=Assets\wizard-small.png
InfoBeforeFile=Assets\privacy-notice.txt

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "indonesian"; MessagesFile: "Languages\Indonesian.isl"

[CustomMessages]
english.VirtualDisplayGroup=Optional features:
english.VirtualDisplayTask=Install NexaDesk Virtual Display Adapter (test-signed; trusts the bundled test certificate)
indonesian.VirtualDisplayGroup=Fitur opsional:
indonesian.VirtualDisplayTask=Instal NexaDesk Virtual Display Adapter (test-signed; memercayai sertifikat uji bawaan)

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "virtualdisplay"; Description: "{cm:VirtualDisplayTask}"; GroupDescription: "{cm:VirtualDisplayGroup}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Remove the executable and shortcuts from the Nexa Remote branding when
; upgrading an existing installation.
Type: files; Name: "{app}\NexaRemote.exe"
Type: files; Name: "{app}\NexaRemote.pdb"
Type: files; Name: "{app}\NexaRemote.deps.json"
Type: files; Name: "{app}\NexaRemote.dll"
Type: files; Name: "{app}\NexaRemote.runtimeconfig.json"
Type: files; Name: "{autoprograms}\Nexa Remote.lnk"
Type: files; Name: "{autodesktop}\Nexa Remote.lnk"

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\NexaDesk.exe"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\NexaDesk.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NexaDesk.exe"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\drivers\NexaDeskIdd\NexaDeskIddCtl.exe"; Parameters: "uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveNexaDeskVirtualDisplay"; Check: VirtualDisplayDriverPresent

[Code]
function VirtualDisplayDriverPresent: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\drivers\NexaDeskIdd\NexaDeskIddCtl.exe')) and
            FileExists(ExpandConstant('{app}\drivers\NexaDeskIdd\NexaDeskIdd.inf'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  ExePath, InfPath, LogPath: String;
begin
  if CurStep = ssPostInstall then
  begin
    if WizardIsTaskSelected('virtualdisplay') and VirtualDisplayDriverPresent then
    begin
      ExePath := ExpandConstant('{app}\drivers\NexaDeskIdd\NexaDeskIddCtl.exe');
      InfPath := ExpandConstant('{app}\drivers\NexaDeskIdd\NexaDeskIdd.inf');
      LogPath := ExpandConstant('{commonappdata}\NexaDesk\virtual-display-install.log');
      if not WizardSilent then
        WizardForm.StatusLabel.Caption := 'Installing NexaDesk Virtual Display Adapter...';
      if not Exec(ExePath, 'install "' + InfPath + '"', ExpandConstant('{app}\drivers\NexaDeskIdd'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      begin
        if WizardSilent then
          Log('Virtual display driver setup could not be started: ' + SysErrorMessage(ResultCode))
        else
          MsgBox(
            'NexaDesk was installed, but the virtual display driver setup could not be started (' + SysErrorMessage(ResultCode) + ').' + #13#10#13#10 +
            'See ' + LogPath + ' for details.',
            mbError,
            MB_OK);
      end
      else if ResultCode <> 0 then
      begin
        if WizardSilent then
          Log('Virtual display driver setup failed with exit code ' + IntToStr(ResultCode) + '. See ' + LogPath)
        else
          MsgBox(
            'NexaDesk was installed, but the virtual display driver could not be activated (exit code ' + IntToStr(ResultCode) + ').' + #13#10#13#10 +
            'If Secure Boot is enabled, Windows requires a Microsoft-signed driver; test-signed drivers only load when Secure Boot is disabled. See ' + LogPath + ' for details.',
            mbError,
            MB_OK);
      end;
    end;
  end;
end;
