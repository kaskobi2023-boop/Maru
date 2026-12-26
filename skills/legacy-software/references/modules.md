# DLL 후보와 실제 로드 경로 대조
검색어 · DLL, PE, Machine, x86, pe_imports, windows_query, modules, 지연 로드, SideBySide, 종속성

Win7 SP1 x86 네이티브 프로그램에서 시작 실패와 기능별 오류를 구분할 때 쓴다. 최신 Windows 전용 검색 순서를 그대로 적용하기 어렵다.

프로젝트 또는 첨부한 실행 파일에 pe_imports를 쓰면 코드를 실행하지 않고 Machine과 일반·지연 가져오기를 비교할 수 있다. 네이티브 PE의 0x014C는 I386이다. 일반 가져오기에는 시작 단계에서 필요한 파일이 보이고 지연 가져오기에는 첫 사용까지 로드를 미룰 수 있는 파일이 보인다. 런타임에 이름을 만들어 불러오는 모듈까지 망라하지는 못한다.

전체 경로로 상위 DLL을 지정해도 그 하위 종속성이 같은 폴더에서 해결된다는 보장은 없다. 이미 로드한 모듈이나 병렬 어셈블리 리디렉션도 영향을 준다. 시험 프로세스가 살아 있다면 windows_query의 modules에 해당 PID를 넣어 실제 경로를 대조한다. 조회 권한 부족이나 조기 종료는 미확인으로 기록한다.

모의 사례에서 앱은 열리지만 내보내기를 누르면 DLL 오류가 난다. 대상 라이브러리 파일은 존재해도 하위 DLL이 빠졌을 수 있다. 기능 진입 전후에 달라진 모듈과 동일 배포본에서의 정상 경로를 비교한다. 업체 복구 뒤 같은 시험 파일로 내보내고 결과를 다시 열어 검증한다. 공용 시스템 폴더에 DLL을 덮으면 다른 프로그램도 영향을 받는다.

근거는 Microsoft의 [PE 형식](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format)과 [DLL 검색 규칙](https://learn.microsoft.com/en-us/windows/win32/dlls/dynamic-link-library-search-order)이다.
