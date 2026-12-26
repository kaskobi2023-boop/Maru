# 파일이 있는데도 모듈을 찾지 못하는 경우
검색어 · 오류 126, ERROR_MOD_NOT_FOUND, 지연 로드, 하위 의존성, pe_imports

Windows 7 SP1 x86을 포함한 Win32 앱에서 오류 126은 요청한 모듈을 찾지 못했다는 뜻이다. 대화상자에 표시된 플러그인이 있어도 그 안에서 요구하는 DLL을 찾지 못하면 로드가 실패할 수 있다. 시작부터 막히면 실행 파일의 일반 가져오기를, 특정 기능에서만 막히면 그 기능이 처음 호출하는 라이브러리를 의심할 수 있다.

pe_imports의 delay가 참이면 보통 해당 함수를 호출할 때 로드한다. 앱이 미리 불러오는 경우도 있다. 결과는 입력 파일 한 단계에 해당하므로 허용된 프로젝트 안에 플러그인이 있다면 그 파일의 가져오기도 따로 볼 가치가 있다. next가 남았는지, limited로 일부가 생략됐는지 구분한다. 코드가 실행 중 이름을 조합해 LoadLibrary로 연 DLL은 목록에서 빠질 수 있다.

모의 사례에서 첫 화면은 뜨지만 내보내기를 누르면 오류 126이 난다. 실행 파일의 지연 항목 Export.dll은 found이고 Export.dll이 요구하는 Codec.dll은 두 후보 모두 not_found다. 다른 경로에서 읽을 가능성이 있으므로 배포 목록과 실패 시점의 로그가 같은 이름을 가리킬 때 누락 가능성이 높아진다. 공급사 복구 후에는 내보낸 결과가 다시 열리는지도 확인한다.

[Microsoft의 Win32 오류표](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-)와 [지연 로드 설명](https://learn.microsoft.com/en-us/cpp/build/reference/linker-support-for-delay-loaded-dlls?view=msvc-170), [종속 DLL 검색 규칙](https://learn.microsoft.com/en-us/windows/win32/dlls/dynamic-link-library-search-order)을 참고한다.
