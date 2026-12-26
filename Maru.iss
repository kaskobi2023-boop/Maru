[Setup]
AppId=MaruLocal.Win7
AppName=Maru
AppVersion=1.4.3
AppVerName=Maru 1.4.3
AppPublisher=Maru Local
DefaultDirName={localappdata}\Programs\Maru
DefaultGroupName=Maru
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
MinVersion=6.1sp1
WizardStyle=modern
OutputDir=out
OutputBaseFilename=Maru-Setup
SetupIconFile=assets\Maru.ico
UninstallDisplayIcon={app}\Maru.exe
Compression=lzma2/normal
SolidCompression=no
SetupLogging=no
RestartApplications=no
VersionInfoDescription=Maru Local Setup
VersionInfoVersion=1.4.3.0

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Messages]
WelcomeLabel1=Maru 설치
WelcomeLabel2=Windows 7 SP1의 32비트와 64비트에서 같은 프로그램을 사용합니다.%n%nMaru는 기본 실행 시 관리자 전체 권한을 요청합니다. 권한을 높이지 않고 사용하려면 시작 메뉴의 ‘Maru (확인 모드)’를 여세요.%n%nChatGPT 로그인에는 브라우저와 플랜 사용 권한이 필요합니다. 필요하면 Microsoft .NET Framework 4.8 설치 프로그램이 열립니다.

[Tasks]
Name: desktopicon; Description: "바탕화면에 Maru 바로가기 만들기"; Flags: unchecked

[Files]
Source: ".build\ndp48.exe"; Flags: dontcopy nocompression
Source: "out\Maru.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "Guide.txt"; DestDir: "{app}"; DestName: "사용안내.txt"; Flags: ignoreversion

[Icons]
Name: "{group}\Maru"; Filename: "{app}\Maru.exe"; Parameters: "--admin-full"; WorkingDir: "{app}"
Name: "{group}\Maru (확인 모드)"; Filename: "{app}\Maru.exe"; Parameters: "--review"; WorkingDir: "{app}"
Name: "{group}\사용 안내"; Filename: "{app}\사용안내.txt"
Name: "{userdesktop}\Maru"; Filename: "{app}\Maru.exe"; Parameters: "--admin-full"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Maru.exe"; Description: "Maru 실행"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
function HasFramework: Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM32, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
    and (Release >= 528040);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
  Runtime: String;
begin
  Result := '';
  if HasFramework then Exit;
  if WizardSilent then begin
    Result := '.NET Framework 4.8 설치가 필요합니다. 설치 마법사를 화면에서 실행하세요.';
    Exit;
  end;
  if MsgBox('Maru를 실행하려면 Microsoft .NET Framework 4.8이 필요합니다.' + #13#10 +
    '포함된 Microsoft 설치 프로그램을 열까요? 관리자 권한이 필요할 수 있습니다.',
    mbConfirmation, MB_YESNO) <> IDYES then begin
    Result := '.NET Framework 4.8을 설치한 다음 다시 진행하세요.';
    Exit;
  end;
  ExtractTemporaryFile('ndp48.exe');
  Runtime := ExpandConstant('{tmp}\ndp48.exe');
  if Lowercase(GetSHA256OfFile(Runtime)) <> '0a3a390c47e639d0f7fc65b21195fee6b7f65b066f80f70c60fab191d14b7e40' then begin
    Result := 'Microsoft 설치 파일 검증에 실패했습니다.';
    Exit;
  end;
  if not ShellExec('runas', Runtime, '/norestart', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode) then begin
    Result := 'Microsoft 설치 프로그램을 열 수 없습니다. ' + SysErrorMessage(ExitCode);
    Exit;
  end;
  if (ExitCode = 3010) or (ExitCode = 1641) then begin
    NeedsRestart := True;
    Result := 'Windows를 다시 시작한 다음 Maru 설치 프로그램을 다시 실행하세요.';
  end else if not HasFramework then
    Result := '.NET Framework 4.8 설치가 완료되지 않았습니다. Windows 7 SP1과 Windows 업데이트 상태를 확인하세요. 종료 코드 ' + IntToStr(ExitCode);
end;
