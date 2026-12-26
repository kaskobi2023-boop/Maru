---
name: windows-repair
description: Windows 앱 시작 실패·응답 없음·충돌과 이벤트 진단
---

Windows 7 SP1 x86에서 프로그램을 열었을 때 창이 안 뜨거나 중간에 멈추는 증상을 다룬다. 아이콘을 눌렀을 때부터 문제가 생겼는지, 특정 작업을 시작한 뒤에만 나타나는지에 따라 살펴볼 근거가 다르다.

diagnose_launch는 로컬 바로가기와 실행 파일을 읽는다. verify_launch는 실제로 한 번 실행하므로 중복 작업이나 저장하지 않은 문서에 미칠 영향을 고려한다. 최초 프로세스의 종료와 실제 업무 창의 상태를 따로 해석한다.

windows_query로 확인한 이벤트의 시각·공급자·대상을 증상과 연결한다. 이름만 같은 앱, 이전 실패 기록, 관찰이 끝난 뒤의 결과가 섞일 수 있다. 원인이 불분명하면 시스템 파일과 보안 설정을 유지하고 남은 가설을 구분할 증거를 적는다.

- references/shortcut-start.md 바로가기만 실패하거나 파일·경로·권한 오류가 날 때
- references/launcher-handoff.md 실행 직후 종료되거나 기존 창으로 전환될 때
- references/window-hang.md 응답 없음, 대화상자 대기, 느린 초기화를 구별할 때
- references/loader-errors.md 잘못된 이미지, DLL 누락, 진입점 오류가 날 때
- references/side-by-side.md 병렬 구성 오류와 런타임 버전을 대조할 때
- references/crash-events.md 이벤트 1000·1001과 예외 코드를 해석할 때
