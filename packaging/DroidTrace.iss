; Compiled by packaging/package-exe.ps1 using Inno Setup 6.3 or later.
#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef PayloadDir
  #error PayloadDir is required
#endif
#ifndef OutputDir
  #error OutputDir is required
#endif
#ifndef AppArchitecture
  #define AppArchitecture "x64"
#endif
#ifndef IncludeAdbDriver
  #define IncludeAdbDriver "1"
#endif

[Setup]
AppId={{8F4C6E21-3B9A-4D7E-A512-9C1E0B4F7A28}
AppName=DroidTrace
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=AviderMin
AppPublisherURL=https://github.com/AviderMin/DroidTrace
DefaultDirName={localappdata}\Programs\DroidTrace
DefaultGroupName=DroidTrace
DisableProgramGroupPage=yes
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=yes
UsePreviousLanguage=yes
PrivilegesRequired=lowest
MinVersion=10.0.19044
#if AppArchitecture == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
OutputDir={#OutputDir}
OutputBaseFilename=DroidTrace-Setup-{#AppVersion}-{#AppArchitecture}
SetupIconFile={#PayloadDir}\Assets\AppIcon.ico
UninstallDisplayIcon={app}\DroidTrace.App.WinUI.exe
LicenseFile={#PayloadDir}\LICENSE.txt
Compression=lzma2/ultra64
LZMAUseSeparateProcess=yes
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"

[CustomMessages]
english.AdditionalComponents=Drivers and components:
english.InstallAdbDriver=Install Google Android USB Driver (requires administrator prompt)
chinesesimplified.AdditionalComponents=驱动与组件:
chinesesimplified.InstallAdbDriver=安装 Google Android USB 驱动（需管理员授权）

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
#if (AppArchitecture != "arm64") && (IncludeAdbDriver != "0")
Name: "adbdriver"; Description: "{cm:InstallAdbDriver}"; GroupDescription: "{cm:AdditionalComponents}"
#endif

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "Languages\LICENSE.txt"; DestDir: "{app}\Licenses"; DestName: "InnoSetup-ChineseSimplified.txt"; Flags: ignoreversion

[Icons]
Name: "{group}\DroidTrace"; Filename: "{app}\DroidTrace.App.WinUI.exe"
Name: "{autodesktop}\DroidTrace"; Filename: "{app}\DroidTrace.App.WinUI.exe"; Tasks: desktopicon

[Run]
#if (AppArchitecture != "arm64") && (IncludeAdbDriver != "0")
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\drivers\install-adb-driver.ps1"""; Tasks: adbdriver; Flags: runhidden waituntilterminated skipifsilent
#endif
Filename: "{app}\DroidTrace.App.WinUI.exe"; Description: "{cm:LaunchProgram,DroidTrace}"; Flags: nowait postinstall skipifsilent
