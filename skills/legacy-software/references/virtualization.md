# 저장한 설정이 사용자마다 달라지는 이유
검색어 · VirtualStore, UAC, 권한 상승, 설정 저장, Program Files, requestedExecutionLevel, HKLM

Win7 SP1 x86의 대화형 구형 앱에서 보호 경로 쓰기가 사용자별 위치로 바뀌는 경우를 다룬다.

Program Files 아래에 기록하는 일부 32비트 앱은 가상화가 켜져 있으면 %LOCALAPPDATA%\VirtualStore 아래 사용자 사본을 볼 수 있다. 매니페스트에 requestedExecutionLevel이 있거나 승격된 경우는 같은 동작을 기대하기 어렵다. C:\ExampleApp 같은 임의의 루트 하위 폴더가 보인다는 사실만으로 가상화 대상이 되지는 않는다.

레지스트리의 경우 HKLM\Software 중 대상 키의 사용자별 값이 전역 값과 합쳐져 보일 수 있고 같은 이름이면 사용자 값이 우선한다. 서비스와 대화형 프로그램은 다른 결과를 볼 수 있다. 파일 사본과 레지스트리 가상화는 따로 검증한다.

모의 사례에서 화면 배치를 저장하고 다시 열면 표준 실행에서만 새 배치가 보인다. 같은 사용자였는지, 앱이 종료될 때 어느 사본의 시각이 바뀌었는지 비교한다. 시각만으로 실제 읽은 대상을 확정할 수는 없다. 승인된 시험 프로필에서 무해한 표시 옵션을 한 번 바꾸고 정상 종료와 재실행으로 저장 여부를 확인한 뒤 원래 옵션으로 복구한다. 사용자 사본 삭제나 폴더 전체 쓰기 허용은 비교 근거와 다른 사용자 설정을 해칠 수 있다.

근거는 Microsoft의 [구형 앱과 UAC](https://learn.microsoft.com/en-us/windows/win32/dxtecharts/user-account-control-for-game-developers), [레지스트리 가상화 적용 범위](https://learn.microsoft.com/en-us/windows/win32/sysinfo/registry-virtualization)다.
