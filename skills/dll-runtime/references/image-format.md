# 잘못된 이미지 형식과 프로세스 비트 수
검색어 · 0xc000007b, STATUS_INVALID_IMAGE_FORMAT, 오류 193, 잘못된 이미지, machine_mismatch, AnyCPU

Windows 7 SP1 x86은 x64 실행 파일을 구동할 수 없다. Win7 x64에서는 x86 앱이 동작하지만 그 프로세스 안에서 실행할 네이티브 DLL 역시 x86이어야 한다. NTSTATUS 0xc000007b와 Win32 오류 193은 각각 이미지 형식과 관련된 코드다. 코드만으로 어느 파일이 잘못됐는지, 손상인지 비트 수 차이인지 결정할 수 없다.

pe_imports의 machine은 PE 헤더에 있는 값이다. managed가 참이면 target도 함께 읽는다. AnyCPU나 host_dependent는 실제 관리 코드 호스트가 어느 비트 수로 실행되는지에 따라 판단이 달라진다. 네이티브 후보의 machine_mismatch는 아키텍처 차이, invalid_pe는 분석기가 구조를 읽지 못한 경우다. unreadable이면 접근이나 파일 상태부터 불명확하다.

모의 사례에서 Win7 x86용 본체에 업데이트한 출력 모듈만 x64이고 직후 0xc000007b가 발생했다. 같은 이름의 다른 후보가 있는지와 공급사 x86 배포 목록을 비교한다. 대상 파일이 잘못 배포된 것으로 확인됐다면 올바른 패키지로 복구한 뒤 새 프로세스에서 인쇄 미리보기까지 확인한다. 창만 열리면 출력 모듈의 호환성은 아직 미확인이다.

[Microsoft NTSTATUS 표](https://learn.microsoft.com/openspecs/windows_protocols/ms-erref/596a1078-e883-4972-9bbc-49e60bebca55), [Win32 오류표](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-), [프로세스 간 호환성](https://learn.microsoft.com/en-us/windows/win32/winprog64/process-interoperability)에 근거한다.
