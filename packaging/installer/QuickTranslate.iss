; QuickTranslate for Windows — Inno Setup 6 Script (User-level, Dual-Arch)
; Usage:
;   ISCC.exe /DArch=x64   /DAppVersion=1.0.0 /DPublishDir=..\..\artifacts\publish\win-x64   /DOutputDir=..\..\artifacts\packages packaging\installer\QuickTranslate.iss
;   ISCC.exe /DArch=arm64 /DAppVersion=1.0.0 /DPublishDir=..\..\artifacts\publish\win-arm64 /DOutputDir=..\..\artifacts\packages packaging\installer\QuickTranslate.iss

#ifndef Arch
  #define Arch "x64"
#endif

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#if Arch == "x64"
  #define ArchSuffix "win-x64"
  #define ArchAllowed "x64compatible"
  #define ArchInstall64 "x64compatible"
#elif Arch == "arm64"
  #define ArchSuffix "win-arm64"
  #define ArchAllowed "arm64"
  #define ArchInstall64 "arm64"
#else
  #error "Unsupported Arch value. Expected 'x64' or 'arm64'."
#endif

#ifndef PublishDir
  #define PublishDir "..\..\artifacts\publish\" + ArchSuffix
#endif

#ifndef OutputDir
  #define OutputDir "..\..\artifacts\packages"
#endif

#define MyAppName "QuickTranslate"
#define MyAppExeName "QuickTranslate.exe"
#define MyAppPublisher "QuickTranslate"
#define MyAppURL "https://github.com/d2025440304-ops/Qtrans_Windows"

[Setup]
AppId={{B7E3A4D1-8F21-4B89-9C64-1E2F3A4B5C6D}
AppName={#MyAppName}
AppVersion={#AppVersion}
AppVerName={#MyAppName} {#AppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\QuickTranslate
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
SetupIconFile=..\..\src\QuickTranslate.App\Assets\QuickTranslate.ico
LicenseFile=..\..\LICENSE
ArchitecturesAllowed={#ArchAllowed}
ArchitecturesInstallIn64BitMode={#ArchInstall64}
OutputDir={#OutputDir}
OutputBaseFilename=QuickTranslate-Setup-{#AppVersion}-{#ArchSuffix}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[UninstallRun]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--quit"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "QuitQuickTranslate"

[Run]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--takeover"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExePath: String;
  ResultCode: Integer;
begin
  Result := '';
  ExePath := ExpandConstant('{app}\{#MyAppExeName}');
  if FileExists(ExePath) then
  begin
    Exec(ExePath, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(300);
  end;
end;
