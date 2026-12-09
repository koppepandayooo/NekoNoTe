; NekoNoTe のインストーラー(Inno Setup 6)
; ビルド: ISCC.exe /DAppVersion=0.2.0 installer\NekoNoTe.iss
; 先に dist を消してから dotnet publish NekoNoTe.csproj -c Release -o dist を実行しておく
; (exe 1 つではなく、exe と DLL などが並んだフォルダ。dist の中身を全部入れる)

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
AppId={{6F0F3C52-8E1B-4B7A-9D0E-5B1C7A2E4D11}
AppName=NekoNoTe
AppVersion={#AppVersion}
AppPublisher=koppepandayooo
AppPublisherURL=https://github.com/koppepandayooo/NekoNoTe
DefaultDirName={localappdata}\Programs\NekoNoTe
DefaultGroupName=NekoNoTe
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
LicenseFile=..\LICENSE
SetupIconFile=..\Resources\app.ico
UninstallDisplayIcon={app}\NekoNoTe.exe
OutputDir=..\dist-installer
OutputBaseFilename=NekoNoTe-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force
RestartApplications=no

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"

[Tasks]
Name: "desktopicon"; Description: "デスクトップにショートカットを作る"

[Files]
Source: "..\dist\*"; Excludes: "*.pdb"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; 前の版の DLL などが残らないように、入れる前に消す(設定は %APPDATA% にあるので消えない)
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\runtimes"

[Icons]
Name: "{group}\NekoNoTe"; Filename: "{app}\NekoNoTe.exe"
Name: "{userdesktop}\NekoNoTe"; Filename: "{app}\NekoNoTe.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "NekoNoTe"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\NekoNoTe.exe"; Description: "NekoNoTe を起動する"; Flags: postinstall nowait
