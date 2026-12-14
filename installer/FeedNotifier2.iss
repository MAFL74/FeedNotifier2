#define AppName "Simple RSS Lite"
#define AppExe "FeedNotifier2.exe"
#define AppSite "https://github.com/MAFL74/SimpleRSSLite"
#define StartupKey "Software\Microsoft\Windows\CurrentVersion\Run"

[Setup]
AppId=MAFL74.FeedNotifier2
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppPublisher=Mads Falch Larsen
VersionInfoCopyright=Copyright © 2026 Mads Falch Larsen
AppPublisherURL={#AppSite}
AppSupportURL={#AppSite}/issues
AppUpdatesURL={#AppSite}/releases/latest
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
SetupIconFile=..\src\FeedNotifier2\FeedNotifier.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
OutputDir={#ReleaseDir}
OutputBaseFilename=SimpleRSSLite-{#AppVersion}-win-x64-Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "norwegian"; MessagesFile: "compiler:Languages\Norwegian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion

[InstallDelete]
Type: files; Name: "{app}\licenses\FeedNotifier-original-BSD-3-Clause.txt"
Type: files; Name: "{autoprograms}\Feed Notifier 2.lnk"
Type: files; Name: "{autodesktop}\Feed Notifier 2.lnk"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  StartupCommand: String;
begin
  if CurStep = ssPostInstall then
    if RegQueryStringValue(HKCU, '{#StartupKey}', 'FeedNotifier2', StartupCommand) then
      RegWriteStringValue(HKCU, '{#StartupKey}', 'FeedNotifier2',
        '"' + ExpandConstant('{app}\{#AppExe}') + '" --background');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand: String;
begin
  if CurUninstallStep = usPostUninstall then
    if RegQueryStringValue(HKCU, '{#StartupKey}', 'FeedNotifier2', StartupCommand) then
      if CompareText(StartupCommand, '"' + ExpandConstant('{app}\{#AppExe}') + '" --background') = 0 then
        RegDeleteValue(HKCU, '{#StartupKey}', 'FeedNotifier2');
end;
