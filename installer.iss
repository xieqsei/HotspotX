; ============================================================
; HotspotX 安装包脚本（Inno Setup 6）
; 编译：ISCC.exe /DPublishDir="发布目录绝对路径" /O"输出目录" installer.iss
;
; 发布目录由以下命令生成（自包含，含 Windows App SDK 运行时，目标机无需预装）：
;   dotnet publish XHotspot.csproj -c Release -r win-x64 --self-contained true ^
;     -p:WindowsAppSDKSelfContained=true -o <发布目录>
;
; 安装位置：%LOCALAPPDATA%\Programs\HotspotX（当前用户，无需管理员）
; 用户数据（流量统计、设置）位于 %LOCALAPPDATA%\XHotspot，卸载时保留
; ============================================================
#define MyAppName "HotspotX"
#define MyAppVersion "0.8.9"
#define MyAppPublisher "HotspotX"
; 进程名/文件名统一为 HotspotX，与安装向导里显示的程序名一致
#define MyAppExeName "HotspotX.exe"

#ifndef PublishDir
  #define PublishDir "publish"
#endif

[Setup]
AppId={{6C1F3A52-9B4E-4B7D-8E21-5D3A7C9B0F42}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/xieqsei/HotspotX
AppSupportURL=https://github.com/xieqsei/HotspotX/issues
VersionInfoVersion=0.8.9.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=HotspotX 安装程序
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion=0.8.9
UninstallDisplayName={#MyAppName}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=.
OutputBaseFilename=HotspotX-Setup-{#MyAppVersion}
SetupIconFile=Assets\app.ico
UninstallDisplayIcon={app}\Assets\app.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
AllowNoIcons=yes

[Languages]
Name: "cn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
cn.KeepDataPrompt=是否保留个人数据（流量统计与设置）？%n%n数据目录：%1%n%n选择「是」保留（默认）；选择「否」将删除该目录。
en.KeepDataPrompt=Keep your personal data (traffic statistics and settings)?%n%nData folder: %1%n%nChoose Yes to keep it (default), or No to delete it.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Code]
function CreateFileW(lpFileName: String; dwDesiredAccess, dwShareMode, lpSecurityAttributes,
  dwCreationDisposition, dwFlagsAndAttributes, hTemplateFile: Cardinal): Cardinal;
  external 'CreateFileW@kernel32.dll stdcall';
function CloseHandle(hObject: Cardinal): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

const
  GENERIC_READ_WRITE = $C0000000;
  OPEN_EXISTING = 3;
  INVALID_HANDLE = $FFFFFFFF;

{ 以“独占”方式尝试打开，用来判断文件是否仍被某个进程占用 }
function IsFileInUse(const FileName: String): Boolean;
var
  H: Cardinal;
begin
  Result := False;
  if not FileExists(FileName) then
    Exit;
  H := CreateFileW(FileName, GENERIC_READ_WRITE, 0, 0, OPEN_EXISTING, 0, 0);
  if H = INVALID_HANDLE then
    Result := True
  else
    CloseHandle(H);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  { 1) 先请求已运行实例正常退出。
       应用收到 WM_CLOSE（安装程序的“自动关闭”）只会隐藏到托盘、进程继续存活，
       从而锁住 clrjit.dll 等文件 → 出现 DeleteFile 错误代码 5。--exit 会走完整清理流程。 }
  if FileExists(ExpandConstant('{app}\{#MyAppExeName}')) then
  begin
    Exec(ExpandConstant('{app}\{#MyAppExeName}'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1500);
  end;

  { 2) 兜底强制结束（同时处理改名前遗留的 XHotspot.exe） }
  Exec('taskkill.exe', '/F /T /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('taskkill.exe', '/F /T /IM XHotspot.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(1000);

  { 3) 仍然退出不了：明确中止，而不是装到一半弹出“替换失败” }
  if CheckForMutexes('XHotspot.SingleInstance') then
  begin
    Result := 'HotspotX 仍在运行且无法自动结束。请右键任务栏托盘图标选择“退出”，或重启电脑后重新安装。';
    Exit;
  end;

  { 4) 进程已不在但文件仍被占用：通常是上次异常结束留下的无法回收的残留进程，只能重启 }
  if IsFileInUse(ExpandConstant('{app}\{#MyAppExeName}')) or
     IsFileInUse(ExpandConstant('{app}\XHotspot.exe')) or
     IsFileInUse(ExpandConstant('{app}\clrjit.dll')) then
  begin
    Result := '安装目录中的文件仍被占用（通常是上次异常结束留下的残留进程）。请重启电脑后重新运行安装程序。';
    Exit;
  end;

  { 5) 清掉改名前遗留的旧文件，避免新旧两套并存 }
  DeleteFile(ExpandConstant('{app}\XHotspot.exe'));
  DeleteFile(ExpandConstant('{app}\XHotspot.dll'));
  DeleteFile(ExpandConstant('{app}\XHotspot.pri'));
  DeleteFile(ExpandConstant('{app}\XHotspot.deps.json'));
  DeleteFile(ExpandConstant('{app}\XHotspot.runtimeconfig.json'));

  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  { 卸载完成后询问是否保留个人数据：默认保留（Yes 为默认按钮）；
    静默卸载不询问，也不删除个人数据 }
  if CurUninstallStep <> usPostUninstall then Exit;
  if UninstallSilent then Exit;

  DataDir := ExpandConstant('{localappdata}\XHotspot');
  if not DirExists(DataDir) then Exit;

  if MsgBox(ExpandConstant('{cm:KeepDataPrompt,' + DataDir + '}'), mbConfirmation,
            MB_YESNO or MB_DEFBUTTON1) = IDNO then
    DelTree(DataDir, True, True, True);
end;
