# 같은 클래스가 작업 스레드에서만 실패하는 이유
검색어 · 0x800401F0, CO_E_NOTINITIALIZED, 0x80010106, RPC_E_CHANGED_MODE, CoInitializeEx, STA, MTA, 백그라운드 오류

Windows 7 SP1을 포함한 데스크톱 COM 앱에서 초기화 상태는 스레드마다 다르다. 화면 스레드에서 객체가 생성됐어도 별도 작업 스레드가 초기화 없이 COM을 쓰면 0x800401F0이 발생할 수 있다. 반대로 CoInitializeEx에서 0x80010106이 발생하면 이미 설정된 동시성 모델과 새 요청이 충돌했는지 살핀다. 같은 모델로 다시 초기화해 받은 S_FALSE는 성공이다.

호출 로그나 프로젝트 코드가 있다면 스레드별로 첫 초기화와 객체 생성이 일어난 위치를 연결한다. 화면에서 사용하는 OleInitialize는 내부적으로 STA 모델을 사용한다. 같은 스레드에 MTA 초기화를 추가하면 충돌할 수 있다. 성공한 CoInitializeEx 호출은 S_FALSE를 포함해 각각 같은 스레드의 CoUninitialize와 짝이 맞아야 한다.

모의 사례에서 수동 조회는 되지만 예약 출력 경로만 0x800401F0으로 실패한다. 작업 스레드 생성 뒤 초기화 코드가 빠진 기록이 있으면 클래스 등록을 바꿀 이유가 약하다. 수정 후 첫 작업과 같은 스레드를 재사용한 다음 작업, 기존 수동 조회를 비교해 재현 여부를 확인한다.

[Microsoft CoInitializeEx 설명](https://learn.microsoft.com/en-us/windows/win32/api/combaseapi/nf-combaseapi-coinitializeex), [일반 COM 오류](https://learn.microsoft.com/en-us/windows/win32/com/com-error-codes-1), [RPC 오류](https://learn.microsoft.com/en-us/windows/win32/com/com-error-codes-3)를 참고한다.
