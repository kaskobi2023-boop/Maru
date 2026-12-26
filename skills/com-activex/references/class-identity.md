# 클래스 이름, CLSID와 요청한 인터페이스
검색어 · 0x80040154, REGDB_E_CLASSNOTREG, 0x80004002, E_NOINTERFACE, ProgID, CLSID, 클래스가 등록되지 않았습니다

Windows 7 SP1을 포함한 데스크톱 COM에서 ProgID는 사람이 읽는 클래스 이름이고 CLSID는 클래스를 식별하는 GUID다. CoCreateInstance의 0x80040154는 클래스 등록이 없거나 요청한 서버 형식의 등록이 빠졌거나 손상된 경우에 나타날 수 있다. 0x80004002는 요청한 인터페이스를 제공하지 않는다는 뜻이므로 앱이 기대하는 IID와 구성 요소 세대를 비교한다.

windows_query의 com은 ProgID 아래 CLSID 기본값을 해석한다. registered가 거짓이면서 clsid가 비면 이 연결을 해결하지 못한 것이다. 공급사 문서에 나온 정확한 CLSID로도 조회하면 이름 연결 문제와 클래스 키 누락을 구분하는 데 도움이 된다. 매니페스트로 COM 클래스를 제공하는 앱이라면 어셈블리의 file과 comClass도 단서가 된다.

모의 사례에서 Sample.Report.2는 조회되지 않지만 설치 문서에 나온 CLSID는 등록되어 있다. 기존 앱이 .1을 사용한다는 이유로 둘을 임의로 연결하면 요구 인터페이스가 다를 수 있다. 설치본이 제공하는 버전별 이름과 앱 설정을 대조하고, 복구 후 실제 보고서 생성까지 확인한다.

[Microsoft ProgID 설명](https://learn.microsoft.com/en-us/windows/win32/com/progid), [CoCreateInstance 결과](https://learn.microsoft.com/en-us/windows/win32/api/combaseapi/nf-combaseapi-cocreateinstance), [HRESULT 표](https://learn.microsoft.com/en-us/windows/win32/com/com-error-codes-1), [매니페스트의 comClass](https://learn.microsoft.com/en-us/windows/win32/sbscs/assembly-manifests)를 참고한다.
