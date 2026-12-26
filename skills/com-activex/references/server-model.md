# OCX 로드 실패와 별도 EXE 서버 시작 실패
검색어 · InprocServer32, LocalServer32, LocalService, OCX, 서버 시작 실패, 시간 초과, 비트 수

Win7 SP1 x86과 x64에서 InprocServer32는 호출 프로세스 안에서 실행하는 DLL이나 OCX 등록이다. 키 이름의 32만으로 파일의 비트 수를 알 수 없다. x64 Windows에서도 x86 호스트 안에 넣을 네이티브 컨트롤과 종속 DLL은 x86이어야 한다. windows_query의 com에 표시된 inprocServer는 등록 문자열에서 얻은 경로다. 실제 파일 유무나 로드 성공은 보장하지 않는다.

LocalServer32는 별도의 EXE를 가리킨다. x64 Windows에서는 프로세스 간 통신으로 32비트 클라이언트와 64비트 서버가 함께 동작할 수도 있다. LocalService가 지정된 경우 서비스 등록을 고려한다. com 조회는 EXE 인수와 서비스 구성을 보여 주지 않는다. EXE가 뜨더라도 COM이 시작한 서버가 기본 60초 안에 클래스 객체를 등록하지 못하면 시간 초과가 가능하다.

모의 사례에서 내보내기를 누르면 별도 서버가 잠깐 나타났다 사라진다. pc_inspect의 processes 기록과 windows_query의 events_application에서 해당 EXE의 같은 시각 오류를 비교한다. 공급사 복구 후 검증할 대상은 서버 창의 표시 여부와 함께 호출 앱에 결과가 실제로 돌아오는지다.

[Microsoft 프로세스 호환성](https://learn.microsoft.com/en-us/windows/win32/winprog64/process-interoperability), [InprocServer32](https://learn.microsoft.com/en-us/windows/win32/com/inprocserver32), [LocalServer32](https://learn.microsoft.com/en-us/windows/win32/com/localserver32)에 근거한다.
