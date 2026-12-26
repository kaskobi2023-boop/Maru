# 바로가기만 열리지 않을 때
검색어 · 바로가기, lnk, 작업 폴더, 시작 위치, start_failed, win32Error, 오류 2, 오류 3, 오류 5, 740, 액세스 거부

Windows 7 SP1 x86의 로컬 .lnk와 .exe에 적용한다. [Windows 바로가기](https://learn.microsoft.com/en-us/windows/win32/shell/links)에는 실행 대상 외에도 인수와 작업 폴더가 들어간다. 같은 파일을 직접 실행해도 상대 경로로 찾는 설정이나 처음 여는 문서가 달라질 수 있다.

diagnose_launch의 executableExists와 workingDirectoryExists를 구분한다. 시작 위치가 비어 있으면 마루는 실행 파일이 있는 폴더를 사용한다. hasArguments는 인수 유무만 알려 준다. 네트워크 드라이브나 UNC 경로를 이 도구로 검사할 수 없다는 메시지는 파일 소실의 증거가 아니다.

verify_launch에서 blocked는 실행 전에 멈춘 상태다. start_failed의 [Win32 코드 2·3·5](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-)는 각각 파일 없음, 경로 없음, 접근 거부를 뜻한다. [740](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--500-999-)은 권한 상승 요구다. 접근 거부만으로 관리자 실행을 고정하거나 폴더 전체의 권한을 넓히지 않는다.

**모의 사례**  이전 설치 폴더가 시작 위치에 남아 있고 대상 파일은 새 위치에 있다. 별도 시험용 바로가기에서 인수를 유지한 채 시작 위치만 바꿔 일반 사용자로 연다. 원래 문서까지 열려야 시작 위치 가설을 지지한다. 원본 링크와 옵션이 다른 링크는 보존한다.
