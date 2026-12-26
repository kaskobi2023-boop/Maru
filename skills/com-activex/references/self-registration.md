# regsvr32 메시지에서 실패 단계 읽기
검색어 · regsvr32, DllRegisterServer, SELFREG_E_CLASS, SELFREG_E_TYPELIB, 진입점 없음, OCX 등록 실패, SysWOW64

Windows 7 SP1 x86에서 System32의 regsvr32는 32비트다. x64 Windows에서는 SysWOW64에 32비트 도구가 있고 네이티브 System32에는 64비트 도구가 있다. 32비트 프로세스의 System32 접근은 리디렉션될 수 있다. 실행한 도구와 인프로세스 서버의 비트 수를 함께 본다.

- 모듈 로드 실패는 대상 경로, 하위 DLL 누락, 잘못된 이미지 등 등록 함수 호출 전의 문제일 수 있다.
- 로드됐지만 DllRegisterServer 진입점이 없으면 대상이 자체 등록을 지원하는지 살핀다. pe_imports는 내보내기 함수를 조회하지 않는다.
- 호출 후 SELFREG_E_TYPELIB는 형식 라이브러리, SELFREG_E_CLASS는 클래스 등록 실패를 가리킨다. 실패해도 일부 등록이 변경됐을 수 있다.

모의 사례에서 설치 중 보조 DLL의 진입점 오류가 보였다. 공급사 문서에는 설치 관리자가 등록하는 OCX만 명시돼 있다. 자체 등록은 대상 코드를 실행하고 시스템 상태를 바꿀 수 있어 일괄 등록이나 해제는 피한다. 신뢰할 수 있는 설치본의 복구 전후에 해당 CLSID와 경로, 원래 기능의 동작을 비교한다.

[Microsoft regsvr32 설명](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/regsvr32), [등록 함수의 반환값](https://learn.microsoft.com/en-us/windows/win32/api/olectl/nf-olectl-dllregisterserver), [파일 시스템 리디렉션](https://learn.microsoft.com/en-us/windows/win32/winprog64/file-system-redirector)을 참고한다.
