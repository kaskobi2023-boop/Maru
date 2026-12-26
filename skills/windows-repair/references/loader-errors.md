# 파일이 있는데도 DLL이나 진입점을 찾지 못할 때
검색어 · 193, 126, 127, 0xc000007b, 0xc0000135, 0xc0000139, 잘못된 이미지, DLL 누락, 진입점, pe_imports, machine_mismatch

Windows 7 SP1 x86에서 시작 시 표시된 [Win32 오류](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-)와 [NTSTATUS](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-erref/596a1078-e883-4972-9bbc-49e60bebca55)는 기록 위치가 다르다. 다음 조합은 비슷한 증상을 찾는 단서다.

- 193과 0xc000007b는 이미지 형식을 살핀다. 32비트 OS에서 실행 대상이 amd64라면 x86용 배포본을 찾는다. 파일 손상 가능성도 있어 코드만으로 비트 수를 확정하지 않는다.
- 126과 0xc0000135는 모듈 누락을 의심한다. [DLL 검색 방식](https://learn.microsoft.com/en-us/windows/win32/dlls/dynamic-link-library-search-order)에 따라 그 모듈이 다시 요구하는 다른 DLL을 못 찾을 수 있다.
- 127과 0xc0000139는 기대한 함수가 실제 DLL에 있는지 살핀다. 제품 버전 혼용이나 Windows 7에서 제공하지 않는 API가 단서다.

pe_imports는 작업 폴더 또는 첨부 파일의 직접·지연 참조를 읽고 같은 폴더와 시스템 폴더의 후보만 본다. found여도 함수 존재를 보장하지 않고 api_set_unresolved도 누락 확정은 아니다. 실행 중에는 windows_query의 modules로 해당 PID에 실제 로드된 경로를 대조할 수 있다.

**모의 사례**  인쇄할 때만 127이 나고 인쇄 모듈이 delay로 표시된다. 공급사의 Windows 7용 호환 버전과 대조하고 정상 패키지로 복원한 뒤 인쇄 미리 보기까지 비교한다. 임의로 내려받은 DLL을 시스템 폴더에 넣지 않는다.
