# 충돌 한 번에 여러 이벤트가 생겼을 때
검색어 · Application Error, 1000, Windows Error Reporting, 1001, .NET Runtime, 0xc0000005, 0xc0000374, 0xc0000022, 0xe0434352, ntdll.dll, KERNELBASE.dll

Windows 7 SP1 x86에서는 [Microsoft 충돌 분석 안내](https://learn.microsoft.com/en-us/troubleshoot/windows-server/performance/troubleshoot-application-service-crashing-behavior) 중 공통 이벤트와 예외 의미를 참고한다. 현행 지원 Windows용 수집 절차는 별도 검토가 필요하다. Application Error 1000은 충돌 기록이며 Windows Error Reporting 1001은 보고 관련 기록이다. 동일 사고에서 둘 다 나올 수 있다.

diagnose_launch는 최근 24시간, verify_launch는 실행 시각 이후의 관련 로그를 제한적으로 읽는다. path 일치가 file_name이나 child_file_name보다 대상 식별에 유리하다. windows_query의 events_application은 최근 7일 중 최대 512건을 훑는다. timeUtc를 관찰 시각과 맞추고 공급자와 recordId로 중복을 걸러낸다. limited나 조회 오류가 있으면 검색 누락 가능성을 남긴다.

0xc0000005는 메모리 접근 위반, 0xc0000022는 접근 거부, 0xc0000374는 힙 손상이다. ntdll.dll이나 KERNELBASE.dll은 앞선 손상이 드러난 위치일 수 있어 오류 모듈 이름만으로 교체할 근거가 없다. [0xe0434352](https://learn.microsoft.com/en-us/shows/inside/e0434352)는 CLR 예외다. 같은 실행의 .NET Runtime 기록에서 구체적인 예외 형식을 찾는다.

**모의 사례**  저장 시 1000과 1001이 연달아 남고 1000에 0xe0434352가 보인다. 로컬 상세 기록에서 설정 읽기 예외가 확인되면 해당 설정과 이전 정상본을 대조한다. 시험 사본 저장과 재열기, 같은 충돌의 재발 여부를 확인한다.
