# 바로가기와 작업 폴더가 다를 때
검색어 · 바로가기, 시작 위치, 상대 경로, 현재 디렉터리, INI, GetPrivateProfileString, IniFileMapping

Win7 SP1 x86의 전통적인 데스크톱 앱에서 같은 EXE가 호출 방법에 따라 다른 환경을 보일 때 적용한다.

바로가기의 대상은 실행 파일, 시작 위치는 작업 디렉터리 단서다. 인수에는 실행 모드나 설정 경로가 들어갈 수 있어 값은 제외하고 옵션 종류의 차이만 확인한다. 일반적인 상대 경로는 프로세스의 현재 디렉터리를 기준으로 풀린다. 파일 선택 창을 사용하거나 앱이 직접 디렉터리를 바꾸는 경우에는 실행 직후와 장애 시점의 기준이 다를 수 있다.

예외로 GetPrivateProfileString에 전체 경로 없이 INI 이름만 넘기면 Windows 디렉터리를 검색한다. IniFileMapping으로 일부 접근이 레지스트리에 연결되기도 한다. 앱이 직접 파싱할 수도 있으므로 INI 확장자만으로 동작을 추정하기 어렵다.

모의 사례에서 바탕화면 바로가기로 연 경우에만 서식이 비었다. 두 실행의 EXE 버전과 옵션 구성이 같다면 시작 위치만 맞춘 시험용 바로가기로 재현 차이를 본다. 첫 실행과 파일 선택 후의 재조회에서 모두 서식이 나오는지 확인한다. 시작 위치를 맞춰도 계속 다르면 실제 접근 경로가 확인될 때까지 추정으로 남긴다. 원본 바로가기나 설치 폴더는 보존한다.

근거는 Microsoft의 [작업 폴더](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ishelllinkw-getworkingdirectory), [상대 경로 해석](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfullpathnamew), [INI 검색](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getprivateprofilestringw) 설명이다.
