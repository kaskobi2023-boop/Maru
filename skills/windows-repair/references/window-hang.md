# 화면이 멈춘 시점과 다시 반응한 시점
검색어 · 응답 없음, 멈춤, 느림, 모달 창, 대화상자, Application Hang, 1002, responding, possibleDialog, possibleErrorTitle

[Windows 7의 응답 없음 판정](https://learn.microsoft.com/en-us/previous-versions/windows/win32/win7appqual/preventing-hangs-in-windows-applications)은 창의 메시지 대기열에 있는 메시지를 약 5초 동안 가져가지 못한 상태와 관련된다. 디스크를 읽거나 계산하는 동안에도 생길 수 있다. 교착 상태, 데이터 손상, 프로세스 종료 중 어느 것인지 이 표시만으로는 모른다.

마루 src/LaunchDiagnostics.cs의 DescribeInitialProcess는 관찰 끝에 최초 프로세스의 보이는 주 창으로 한 번 메시지를 보내며 제한 시간은 400ms다. responding이 false여도 일시적인 지연일 수 있고, null이면 반응을 확인하지 못한 것이다. true여도 다른 창이 입력을 기다리면 주 창을 쓸 수 없다.

possibleDialog는 창 종류와 소유 관계, possibleErrorTitle은 제목 일부를 이용한 추정이다. 뒤에 가려진 저장 확인 창이나 연결 대화상자가 있는지 살펴본다. 이름을 모르는 버튼을 누르거나 강제 종료하기 전에 미저장 내용과 중복 처리 가능성을 고려한다.

**모의 사례**  일반 파일은 2초, 큰 시험 파일은 12초 뒤 편집 가능해졌다. 기본 5초 관찰에서는 멈춘 것처럼 보였다. 충분한 관찰 시간 안에 같은 작업이 끝나는지, 완료 후 메뉴가 반응하는지 비교한다. Application Hang 1002도 발생 시각과 앱이 맞는 경우에만 이번 멈춤의 근거로 삼는다.
