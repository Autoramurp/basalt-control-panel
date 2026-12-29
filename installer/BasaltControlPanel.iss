; Basalt Control Panel - per-user installer
; Build with: powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
; Requires Inno Setup 6 (ISCC.exe). The installer contains only the launcher;
; Basalt runtime, Python environment and models are installed by the app wizard.

#ifndef MyAppVersion
  #define MyAppVersion "3.1.31"
#endif
#ifndef MyAppFileVersion
  #define MyAppFileVersion "3.1.31.0"
#endif
; Target architecture must be explicit: x64 (legacy Setup name) or arm64 (Install name).
#ifndef MyArch
  #define MyArch "x64"
#endif

#if MyArch == "arm64"
  #define MyOutputName "BasaltControlPanel-Install-" + MyAppVersion + "-arm64"
  #define MyArchAllowed "arm64"
  #define MyInstall64Mode "arm64"
  #define MyNetRelease 533320
  #define MyNetName ".NET Framework 4.8.1"
  #define MyNetDownload "https://dotnet.microsoft.com/download/dotnet-framework/net481"
  #define MyArchMarker "installer\install-arch-arm64.txt"
  #define MyArchLabel "Windows ARM64"
#else
  #if MyArch != "x64"
    #error MyArch must be x64 or arm64
  #endif
  #define MyOutputName "BasaltControlPanel-Setup-" + MyAppVersion
  ; Keep old x64 users on x64; never let x64compatible install over native ARM64.
  #define MyArchAllowed "x64compatible and not arm64"
  #define MyInstall64Mode "x64compatible"
  #define MyNetRelease 528040
  #define MyNetName ".NET Framework 4.8"
  #define MyNetDownload "https://dotnet.microsoft.com/download/dotnet-framework/net48"
  #define MyArchMarker "installer\install-arch-x64.txt"
  #define MyArchLabel "Windows x64"
#endif

#define MyAppName "Basalt 控制台"
#define MyAppExeName "Basalt控制台.exe"
#define MyAppId "{{B7E1B6B4-6E6D-4A56-9A3E-6D4F6B1C2A90}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=Basalt 控制台
VersionInfoVersion={#MyAppFileVersion}
VersionInfoDescription={#MyAppName} 安装程序
VersionInfoProductName={#MyAppName}
VersionInfoCompany=Basalt 控制台
DefaultDirName={localappdata}\Programs\BasaltControlPanel
DefaultGroupName={#MyAppName}
DisableDirPage=no
DisableProgramGroupPage=yes
AllowNoIcons=yes
OutputDir=..\dist
OutputBaseFilename={#MyOutputName}
SetupIconFile=..\assets\Basalt512.ico
WizardImageFile=..\assets\installer-wizard.bmp
WizardSmallImageFile=..\assets\installer-small.bmp
WizardImageStretch=no
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
PrivilegesRequired=lowest
ArchitecturesAllowed={#MyArchAllowed}
ArchitecturesInstallIn64BitMode={#MyInstall64Mode}
MinVersion=10.0
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
LanguageDetectionMethod=uilanguage

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
chinesesimplified.CreateDesktopIcon=创建桌面快捷方式
english.CreateDesktopIcon=Create a desktop shortcut
chinesesimplified.AdditionalIcons=附加图标：
english.AdditionalIcons=Additional icons:
chinesesimplified.LaunchApp=启动 Basalt 控制台
english.LaunchApp=Launch Basalt Control Panel

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\Basalt控制台.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\{#MyArchMarker}"; DestDir: "{app}"; DestName: "install-arch.txt"; Flags: ignoreversion
; Bundled documentation lives in {app}\Docs. No default INI, history or log
; is shipped, so an upgrade never overwrites user data.
Source: "..\README.md"; DestDir: "{app}\Docs"; DestName: "README.md"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}\Docs"; DestName: "LICENSE"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}\Docs"; DestName: "THIRD_PARTY_NOTICES.md"; Flags: ignoreversion
Source: "..\assets\guide.html"; DestDir: "{app}\Docs"; DestName: "guide.html"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Cleanup removes only old install-root documentation whose SHA-256 matches a
; known released package original and only after the new Docs copy is readable.
; User-modified README files, backups, preferences, history and other files
; are kept. There is intentionally no wildcard [InstallDelete].
Filename: "{app}\{#MyAppExeName}"; Parameters: "--cleanup-legacy-docs"; WorkingDir: "{app}"; Flags: runhidden waituntilterminated; StatusMsg: "正在整理旧版说明文件…"
Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall

; [UninstallDelete] is intentionally omitted: preferences, paths, history,
; logs and the user's Basalt runtime/models must survive uninstall. Inno
; still removes the files it installed (launcher, marker, Docs, uninstaller)
; and never recursively deletes Config, Data, Logs, Docs or {app}.

[Code]
function InitializeSetup(): Boolean;
var
  Release: Cardinal;
begin
  Result := False;
  if IsArm64 then
  begin
    if RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
    begin
      if Release >= {#MyNetRelease} then
        Result := True;
    end;
  end
  else
  begin
    if RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
    begin
      if Release >= {#MyNetRelease} then
        Result := True;
    end;
  end;

  if not Result then
  begin
    MsgBox('Basalt 控制台（{#MyArchLabel}）需要 {#MyNetName} 或更高版本。' + #13#10 +
      'Windows 10/11 通常已经自带；如果系统较旧，请先安装 {#MyNetName} 后重新运行安装程序：' + #13#10 +
      '{#MyNetDownload}',
      mbError, MB_OK);
  end;
end;


