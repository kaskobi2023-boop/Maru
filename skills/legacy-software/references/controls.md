# OCX가 있어도 컨트롤을 만들지 못할 때
검색어 · ActiveX, OCX, COM, CLSID, ProgID, InprocServer32, 0x80040154, 클래스가 등록되지 않음

대상은 Win7 SP1 x86의 네이티브 인프로세스 COM 컨트롤이다. x64 PC와 비교할 때에는 호스트 비트 수도 구분한다.

오류 0x80040154가 나타난 화면에서 요청한 클래스를 업체 문서나 비식별 오류 코드로 특정한다. 파일명으로 ProgID를 지어내면 무관한 클래스를 찾을 수 있다. windows_query의 com 조회에는 정확한 CLSID 또는 ProgID를 쓴다. InprocServer32가 가리키는 파일이 존재하는지, 그 파일과 실제 호스트가 같은 아키텍처인지, 종속 DLL을 찾을 수 있는지 구분한다. 등록된 경로가 존재해도 초기화에 성공했다는 뜻은 아니다.

Win7 x86에는 x64 호스트와 WOW64의 별도 32비트 환경을 전제하지 않는다. x64 비교기에서 x86 OCX를 프로세스 안에 올리려면 x86 호스트가 필요하다. 별도 EXE로 동작하는 COM 서버는 비트 수가 서로 달라도 통신할 수 있다.

모의 사례에서 같은 이름의 OCX가 두 제품 폴더에 있고 등록 경로는 이전 버전 폴더였다. 업체가 의도한 공유 경로인지와 정상 PC의 호스트 구성을 대조한다. 임의 재등록은 공유 클래스 연결을 바꿀 수 있다. 승인된 제품 복구 후에는 원래 실패하던 창과 같은 클래스를 쓰는 다른 창이 모두 열리는지 검증한다.

근거는 Microsoft의 [InprocServer32](https://learn.microsoft.com/en-us/windows/win32/com/inprocserver32)와 [프로세스 호환성](https://learn.microsoft.com/en-us/windows/win32/winprog64/process-interoperability)이다.
