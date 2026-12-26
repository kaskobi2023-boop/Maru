# API 세트와 Universal CRT 배포 구분
검색어 · api-ms-win-crt-runtime-l1-1-0.dll, ucrtbase.dll, UCRT, KB2999226, api_set_unresolved, 누락

Windows 10 이상에 기본 포함된 Universal CRT는 Windows 7에서는 SP1이 있어야 공식 업데이트를 적용할 수 있다. 최초 배포는 KB2999226이며 후속 배포도 있다. 이 번호가 설치 목록에 없다는 사실만으로 UCRT 누락을 확정하기 어렵다. Win7에서 제공되는 UCRT의 버전 범위도 최신 Windows와 다르다.

API 세트 이름은 함수 집합을 식별하며 같은 이름의 파일이 항상 존재해야 하는 것은 아니다. 한편 구형 OS를 위한 UCRT 앱 로컬 배포는 ucrtbase.dll과 해당 아키텍처의 전달용 DLL 묶음을 사용한다. 그래서 pe_imports의 api_set_unresolved 하나를 무시하거나 이름이 같은 파일 하나를 내려받아 채우는 방식은 모두 위험하다. api-ms-win-core 계열까지 모두 UCRT로 분류할 근거도 없다.

모의 사례에서 Win7 SP1 x86 PC에 앱 폴더만 복사한 뒤 api-ms-win-crt-runtime-l1-1-0.dll 오류가 나타난다. 공급사 설치본이 중앙 업데이트를 전제하는지, 자체 포함한 전달용 파일들이 누락됐는지 비교한다. 복구 검증에서는 앱을 새로 시작해 실패했던 작업을 수행하고 실제 ucrtbase.dll 경로가 의도한 배포와 일치하는지 본다.

[Microsoft UCRT 배포 지침](https://learn.microsoft.com/en-us/cpp/windows/universal-crt-deployment?view=msvc-170)은 구형 OS와 로컬 배포를, [Windows API 세트 설명](https://learn.microsoft.com/en-us/windows/win32/apiindex/windows-apisets)은 이름 해석 원리를 다룬다.
