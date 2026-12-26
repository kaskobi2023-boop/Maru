# 병렬 구성 오류에서 실패한 어셈블리 찾기
검색어 · SideBySide, SxS, 14001, 14003, 14004, 14005, 매니페스트, sxstrace, 병렬 구성

Win7 SP1 x86의 병렬 구성 오류 14001은 활성화 컨텍스트를 만들지 못했다는 뜻이다. 더 구체적인 오류가 있다면 14003은 어셈블리 탐색 실패, 14004와 14005는 매니페스트 형식 및 구문 문제로 구분한다. 같은 이름의 DLL이 옆에 있어도 매니페스트가 요구한 어셈블리와 일치한다고 단정하기 어렵다.

windows_query에서 events_application의 공급자 SideBySide를 조회하면 UTC 시각과 레코드 ID로 해당 실행과 대조할 수 있다. 이 도구는 이벤트 설명 전문을 제공하지 않는다. 상세 이벤트나 이미 수집해 해석한 sxstrace에서 해당 실행 파일의 종속 항목을 골라 이름, 버전, processorArchitecture, publicKeyToken을 묶어 본다. 탐색 과정의 개별 실패보다 최종적으로 바인딩에 실패한 참조가 중요하다.

모의 사례에서 x86 앱의 매니페스트가 Microsoft.VC90.CRT를 가리키지만 상세 기록에는 매니페스트 XML 구문 오류가 있다. 이때 재배포 패키지 추가보다 원본 배포본과 매니페스트 차이를 비교하는 편이 유용하다. 복구 뒤 같은 앱을 다시 열어 작업 화면 진입과 새 오류 유무를 함께 확인한다.

[Microsoft 병렬 구성 오류표](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--12000-15999-), [앱 매니페스트](https://learn.microsoft.com/en-us/windows/win32/sbscs/application-manifests), [sxstrace의 기록과 해석](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/sxstrace)을 참고한다.
