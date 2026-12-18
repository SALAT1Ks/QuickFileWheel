#define MyAppName "QuickFileWheel"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "SALAT1Ks"
#define MyAppURL "https://github.com/SALAT1Ks/QuickFileWheel"
#define MyAppExeName "QuickFileWheel.exe"

[Setup]
AppId={{8B4E3A91-6C72-4F5A-9D1E-2F4A8C3B7E10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=dist
OutputBaseFilename={#MyAppName}-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
#if FileExists("Assets\app.ico")
SetupIconFile=Assets\app.ico
#endif

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "autostart"; Description: "Запускать вместе с Windows"; GroupDescription: "Интеграция с Windows:"; Flags: checkedonce
Name: "contextmenu"; Description: "Добавить «Открыть в QuickFileWheel» в контекстное меню ПКМ"; GroupDescription: "Интеграция с Windows:"; Flags: checkedonce
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "publish_share\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
; Если в publish_share\tools лежат pandoc.exe / ffmpeg.exe — они автоматически попадут в установщик
Source: "publish_share\tools\*"; DestDir: "{app}\tools"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Автозапуск (совпадает с StartupRegistrar.cs)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "QuickFileWheel"; ValueData: """{app}\{#MyAppExeName}"""; Tasks: autostart; Flags: uninsdeletevalue

; Контекстное меню ПКМ для файлов (совпадает с ContextMenuRegistrar.cs)
Root: HKCU; Subkey: "Software\Classes\*\shell\QuickFileWheel"; ValueType: string; ValueName: ""; ValueData: "Открыть в QuickFileWheel"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\*\shell\QuickFileWheel"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#MyAppExeName}"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\*\shell\QuickFileWheel\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu

; Контекстное меню ПКМ для папок (совпадает с ContextMenuRegistrar.cs)
Root: HKCU; Subkey: "Software\Classes\Directory\shell\QuickFileWheel"; ValueType: string; ValueName: ""; ValueData: "Открыть в QuickFileWheel"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\QuickFileWheel"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#MyAppExeName}"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\shell\QuickFileWheel\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
procedure StopRunningApp();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningApp();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningApp();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // Гарантированная зачистка реестра, даже если тумблеры включались внутри приложения
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'QuickFileWheel');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\*\shell\QuickFileWheel');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\Directory\shell\QuickFileWheel');
  end;
end;
