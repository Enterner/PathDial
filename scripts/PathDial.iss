#ifndef Payload
  #error Payload directory required
#endif
[Setup]
#ifdef SmokeTest
AppId=PathDial.SetupSmoke
PrivilegesRequired=lowest
DefaultDirName={localappdata}\PathDial.SetupSmoke
Uninstallable=yes
CreateUninstallRegKey=no
#else
AppId=PathDial.Windows
PrivilegesRequired=admin
DefaultDirName={autopf}\PathDial
#endif
AppName=PathDial
AppVersion={#ReleaseVersion}
AppPublisher=PathDial
VersionInfoVersion={#ReleaseVersion}.0
AppPublisherURL=https://github.com/Enterner/PathDial
AppUpdatesURL=https://github.com/Enterner/PathDial/releases
UninstallDisplayIcon={app}\PathDial.exe
DefaultGroupName=PathDial
DisableProgramGroupPage=yes
DisableDirPage=auto
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\PathDial.Desktop\PathDial.ico
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=no
RestartApplications=no
OutputBaseFilename=PathDial-{#ReleaseVersion}-win-x64-setup
SetupLogging=yes

[Languages]
Name: "zh"; MessagesFile: "{#Translation}"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
zh.CloseApp=请先从系统托盘退出 PathDial，再继续安装或卸载。
en.CloseApp=Exit PathDial from the system tray before installing or uninstalling.
zh.Driver=安装 ProxiFyre 透明分流组件（首次使用该模式时需要联网安装）
en.Driver=Install ProxiFyre for transparent routing (internet access required)
zh.Launch=启动 PathDial
en.Launch=Launch PathDial

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#Payload}\PathDial.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\mihomo.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\Documentation.zip"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\prerequisites\*"; DestDir: "{app}\prerequisites"; Flags: ignoreversion

[INI]
Filename: "{app}\PathDial.install"; Section: "Setup"; Key: "Edition"; String: "Windows"; Flags: uninsdeletesectionifempty uninsdeleteentry

[UninstallDelete]
Type: files; Name: "{app}\PathDial.install"
Type: files; Name: "{app}\.pathdial-previous\PathDial.exe"
Type: files; Name: "{app}\.pathdial-previous\Documentation.zip"
Type: files; Name: "{app}\.pathdial-previous\mihomo.exe"
Type: files; Name: "{app}\.pathdial-previous\prerequisites\{#DriverSetup}"
Type: files; Name: "{app}\.pathdial-previous\prerequisites\{#DriverSetup}.sha256"
Type: dirifempty; Name: "{app}\.pathdial-previous\prerequisites"
Type: dirifempty; Name: "{app}\.pathdial-previous"

#ifndef SmokeTest
[Icons]
Name: "{autoprograms}\PathDial"; Filename: "{app}\PathDial.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\PathDial"; Filename: "{app}\PathDial.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\PathDial.exe"; Parameters: "--migrate-startup"; Flags: waituntilterminated runascurrentuser
Filename: "{app}\prerequisites\{#DriverSetup}"; Description: "{cm:Driver}"; Flags: postinstall unchecked skipifsilent runascurrentuser
Filename: "{app}\PathDial.exe"; Description: "{cm:Launch}"; Flags: postinstall nowait skipifsilent runascurrentuser

[UninstallRun]
Filename: "{app}\PathDial.exe"; Parameters: "--remove-startup"; RunOnceId: "PathDialStartup"; Flags: waituntilterminated skipifdoesntexist
#endif

[Code]
// The live application requests only extraction into a new adjacent staging directory.
procedure StageFile(Name, Subdir: String);
begin
  ExtractTemporaryFile(Name);
  if not FileCopy(ExpandConstant('{tmp}\') + Name, ExpandConstant('{src}\payload\') + Subdir + Name, True) then
    RaiseException('Cannot stage ' + Name);
end;

function CanChangeInstallation: Boolean;
begin
  Result := True;
#ifndef SmokeTest
  Result := not CheckForMutexes('Local\PathDial.Desktop');
  if not Result then
    SuppressibleMsgBox(CustomMessage('CloseApp'), mbError, MB_OK, IDOK);
#endif
end;

function InitializeSetup: Boolean;
begin
  if ExpandConstant('{param:PathDialStage|0}') = '1' then begin
    Result := False;
    if not WizardSilent or not CreateDir(ExpandConstant('{src}\payload')) then exit;
    if not CreateDir(ExpandConstant('{src}\payload\prerequisites')) then exit;
    StageFile('PathDial.exe', '');
    StageFile('mihomo.exe', '');
    StageFile('Documentation.zip', '');
    StageFile('{#DriverSetup}', 'prerequisites\');
    StageFile('{#DriverSetup}.sha256', 'prerequisites\');
    exit;
  end;
  Result := CanChangeInstallation;
end;

function InitializeUninstall: Boolean;
begin
  Result := CanChangeInstallation;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Existing: Int64;
  Incoming: Int64;
begin
  Result := '';
  if GetPackedVersion(ExpandConstant('{app}\PathDial.exe'), Existing) and
     StrToVersion('{#ReleaseVersion}.0', Incoming) and (Existing > Incoming) then
    Result := 'A newer PathDial version is already installed.';
end;
