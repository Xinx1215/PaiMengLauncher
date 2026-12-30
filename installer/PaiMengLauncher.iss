; 派蒙启动器 — Inno Setup 6 installer
#define MyAppName "派蒙启动器"
#define MyAppShortName "派蒙启动器"
#define MyAppVersion "1.7.6.6"
#define MyAppPublisher "派蒙启动器"
#define MyAppExeName "PaiMengLauncher.exe"
#define SourceDir "..\publish-v1766"

[Setup]
AppId={{8D6E2A7C-6F71-4D6A-9A4F-3B5E7C1D2A10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppComments=派蒙启动器 · 纯白主题原神启动器，离线精简版，数据独立保存。
VersionInfoVersion=1.7.6.6
VersionInfoTextVersion=1.7.6.6
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion=1.7.6.6
VersionInfoDescription={#MyAppName} 安装程序
VersionInfoCompany={#MyAppPublisher}
DefaultDirName={autopf}\PaiMengLauncher
DefaultGroupName={#MyAppShortName}
DisableProgramGroupPage=yes
DisableDirPage=no
DisableWelcomePage=no
AllowNoIcons=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
MinVersion=10.0.19041
OutputDir=..\..
OutputBaseFilename=派蒙启动器-安装器-v1.7.6.6
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
SetupIconFile=app-icon.ico
UninstallDisplayIcon={app}\PaiMengLauncher.exe
WizardStyle=modern
WizardResizable=no
ShowLanguageDialog=no
SetupLogging=yes
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
UsePreviousTasks=yes
AppMutex=PaiMengLauncherInstallerMutex
ChangesAssociations=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,Plugins\PaiMengPlugin\*"; Flags: ignoreversion recursesubdirs createallsubdirs
; 新安装放入官方默认主插件；已有旧版 FuFuPlugin 时跳过，让程序首次启动
; 将用户原有的 DLL/配置整体迁移为 PaiMengPlugin，避免出现两套主插件。
Source: "{#SourceDir}\Plugins\PaiMengPlugin\PaiMengPlugin.dll"; DestDir: "{app}\Plugins\PaiMengPlugin"; Flags: ignoreversion; Check: ShouldInstallDefaultMainPackage
; 用户配置只补缺，不覆盖；卸载也保留。
Source: "{#SourceDir}\Plugins\PaiMengPlugin\config.ini"; DestDir: "{app}\Plugins\PaiMengPlugin"; Flags: onlyifdoesntexist uninsneveruninstall; Check: ShouldInstallDefaultMainPackage

[Code]
function ShouldInstallDefaultMainPackage: Boolean;
var
  LegacyDir: string;
begin
  LegacyDir := ExpandConstant('{app}\Plugins\FuFuPlugin');
  Result := not (
    FileExists(LegacyDir + '\FufuLauncher.UnlockerIsland.dll') or
    FileExists(LegacyDir + '\FufuLauncher.UnlockerIsland.dll.disabled') or
    FileExists(LegacyDir + '\PaiMengLauncher.UnlockerIsland.dll') or
    FileExists(LegacyDir + '\PaiMengLauncher.UnlockerIsland.dll.disabled')
  ) or FileExists(ExpandConstant('{app}\Plugins\PaiMengPlugin\PaiMengPlugin.dll'));
end;

function ShouldRelaunchAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;

function InitializeSetup(): Boolean;
begin
  // In-app updates start this installer first, then close the launcher.
  // Give the outgoing process time to release its files before extraction.
  Sleep(3000);
  Result := True;
end;

[InstallDelete]
; 升级后清理旧品牌快捷方式，只保留当前的“派蒙启动器”。
Type: files; Name: "{autoprograms}\芙芙重制版.lnk"
Type: files; Name: "{autodesktop}\芙芙重制版.lnk"
Type: files; Name: "{autoprograms}\芙芙启动器 纯白版.lnk"
Type: files; Name: "{autodesktop}\芙芙启动器 纯白版.lnk"

[Icons]
Name: "{autoprograms}\{#MyAppShortName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Comment: "派蒙启动器"
Name: "{autodesktop}\{#MyAppShortName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon; Comment: "派蒙启动器"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppShortName}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#MyAppExeName}"; Flags: nowait runasoriginaluser; Check: ShouldRelaunchAfterUpdate

[UninstallDelete]
Type: files; Name: "{autoprograms}\芙芙重制版.lnk"
Type: files; Name: "{autodesktop}\芙芙重制版.lnk"
Type: files; Name: "{autoprograms}\芙芙启动器 纯白版.lnk"
Type: files; Name: "{autodesktop}\芙芙启动器 纯白版.lnk"
