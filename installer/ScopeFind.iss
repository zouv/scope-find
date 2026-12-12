; ScopeFind per-user installer (Inno Setup 6).
; Build with: ISCC.exe /DMyVersion=<x.y.z> /DSourceDir=<unpack dir> /DOutputDir=<release dir> installer\ScopeFind.iss

#ifndef MyVersion
  #define MyVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\release\unpack"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist\release"
#endif

[Setup]
AppId={{B90F8B57-0627-45E2-9136-FEC57165E112}
AppName=ScopeFind
AppVersion={#MyVersion}
AppVerName=ScopeFind {#MyVersion}
AppPublisher=ScopeFind
DefaultDirName={localappdata}\Programs\ScopeFind
DefaultGroupName=ScopeFind
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#OutputDir}
OutputBaseFilename=ScopeFind_{#MyVersion}_win-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\ScopeFind.exe
SetupIconFile=..\docs\icons\scope-find.ico
VersionInfoVersion={#MyVersion}.0

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ScopeFind"; Filename: "{app}\ScopeFind.exe"
Name: "{group}\卸载 ScopeFind"; Filename: "{uninstallexe}"
Name: "{userdesktop}\ScopeFind"; Filename: "{app}\ScopeFind.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ScopeFind.exe"; Description: "启动 ScopeFind"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; User data lives in %LOCALAPPDATA%\ScopeFind and is intentionally kept.
