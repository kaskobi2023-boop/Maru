# 실행기가 사라진 뒤 어느 창이 남았는지 판별하기
검색어 · 무반응, 바로 종료, 실행기, 자식 프로세스, 기존 인스턴스, PID, exited, exitCode, existing, same_image, running_without_window

Windows 7 SP1 x86의 데스크톱 앱에서 verify_launch의 state와 exitCode는 최초 프로세스 기준이다. exited와 종료 코드 0은 실행기가 정상 종료됐을 가능성을 보여 준다. 요청한 작업이 완료됐는지는 후속 창에서 확인한다. running_without_window는 관찰 끝에 최초 프로세스의 보이는 주 창을 찾지 못했다는 뜻이다.

마루의 src/LaunchObservation.cs에서 Processes는 같은 세션에서 PID와 생성 시각을 함께 본다. existing은 실행 전부터 같은 경로에서 돌던 인스턴스, child는 생성 관계를 추적한 프로세스다. same_image는 같은 경로에서 새로 발견한 별도 프로세스로, 부모 관계가 입증된 것은 아니다. PID만 같아도 재사용된 프로세스일 수 있다.

windows에서 해당 pid의 presentBefore와 visibleAtEnd를 비교한다. 실행 전부터 있던 창이 전면으로 오면 새 창 수가 0이어도 요청이 전달됐을 수 있다. foregroundObserved는 포커스가 옮겨 갔다는 단서다. 짧게 나타난 창이나 observationLimited가 있는 결과는 해석에 한계가 있다.

**모의 사례**  실행기는 종료됐고 child의 새 창은 잠시 보였다가 사라졌다. existing의 창만 남았다. 그 창에 시험 문서가 열렸다면 기존 인스턴스가 처리한 사례다. 빈 화면이면 전달 여부를 보류하고 자식 프로그램의 같은 시각 오류를 찾는다. 기존 앱을 강제로 닫으면 미저장 작업을 잃을 수 있다.
