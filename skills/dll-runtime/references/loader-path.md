# 동명 DLL과 진입점 오류의 원인 좁히기
검색어 · 오류 127, ERROR_PROC_NOT_FOUND, 진입점, 프로시저, LoadLibraryEx, KB2533623

Windows 7 SP1 데스크톱 앱에서 Win32 오류 127은 필요한 프로시저를 찾지 못했다는 단서다. 오류창에 나온 함수명과 모듈명을 함께 본다. 잘못 선택된 구버전 DLL, 공급사가 다른 동명 파일, Win7에 없는 운영체제 API가 서로 비슷한 증상을 낸다.

상위 DLL의 절대 경로를 알아도 그 의존 DLL은 이름을 기준으로 검색될 수 있다. 이미 로드된 모듈, KnownDLLs, 병렬 어셈블리 리디렉션, 앱이 지정한 검색 옵션이 영향을 준다. Win7에서는 LoadLibraryEx의 LOAD_LIBRARY_SEARCH 계열 지원에 KB2533623의 기능이 필요하다. 개발자가 호환성을 확인한다면 AddDllDirectory 같은 함수의 제공 여부가 단일 업데이트 기록보다 직접적인 증거다.

모의 사례에서 플러그인 업데이트 후 OpenReportEx를 찾지 못한다. 살아 있는 해당 프로세스의 PID로 windows_query의 modules를 조회하니 앱 폴더의 이전 Report.dll이 보인다. 허용된 파일의 file_info 버전과 공급사 호환표를 비교한다. 모듈 목록은 조회 시점의 기록이며 실패 후 풀린 파일이나 내보낸 함수 목록은 확인할 수 없다. 복구 후 새 PID의 경로와 보고서 열기 결과가 함께 맞는지 본다.

[오류 127](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-), [DLL 검색 순서](https://learn.microsoft.com/en-us/windows/win32/dlls/dynamic-link-library-search-order), [LoadLibraryEx의 버전별 조건](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-loadlibraryexa)은 Microsoft 문서에서 확인할 수 있다.
