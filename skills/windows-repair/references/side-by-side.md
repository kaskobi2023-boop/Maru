# 병렬 구성이 잘못되었다는 메시지 읽기
검색어 · SideBySide, SxS, 14001, 병렬 구성, 활성화 컨텍스트, 매니페스트, VC 런타임, processorArchitecture

Windows 7 SP1 x86에서 [Win32 오류 14001](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--12000-15999-)은 앱의 병렬 구성 문제로 시작에 필요한 활성화 컨텍스트를 만들지 못한 경우다. 같은 시각의 응용 프로그램 로그에서 SideBySide 공급자를 찾는다. windows_query의 events_application은 이 공급자의 메시지 전문을 제공하지 않는다. 기록의 대상과 세부 원인이 필요하면 로컬 이벤트 뷰어에서 시각과 recordId가 맞는 항목을 대조한다.

[어셈블리 매니페스트](https://learn.microsoft.com/en-us/windows/win32/sbscs/assembly-manifests)는 구성 요소의 이름·버전·종속 관계 등을 기술한다. 오류에 나오는 이름, version, processorArchitecture와 공급사의 필수 구성 요소를 비교한다. 문법 오류로 행 번호가 제시된 경우와 특정 어셈블리를 찾지 못한 경우는 복구 대상이 다르다. 재배포 패키지가 설치 목록에 있어도 필요한 세대와 아키텍처가 다를 수 있다.

**모의 사례**  패키지 업데이트 뒤 14001이 발생했고 상세 기록에 앱 옆 매니페스트의 특정 행이 표시됐다. 정상 배포본의 같은 버전과 비교해 파일이 중간에 끊긴 것을 확인했다. 앱의 정식 복구 기능을 이용했다면 원래 바로가기와 문제 기능을 재시험하고 새 SideBySide 오류가 있는지 본다. WinSxS를 직접 정리하거나 매니페스트에서 버전 요구를 지우면 다른 프로그램에도 영향을 줄 수 있다.
