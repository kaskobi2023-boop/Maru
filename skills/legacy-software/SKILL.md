---
name: legacy-software
description: 구형 업무 앱의 경로·권한·구성 요소 진단
---

Win7 SP1 x86 현장에서 같은 앱이 다른 결과를 내면 실제 실행 파일과 버전, 호출 방식, 사용자 범위, 실패한 기능을 대조한다. 시작 전에 종료되는 경우와 저장 후 다시 열 때만 달라지는 경우에는 필요한 증거가 다르다.

정상 PC를 비교할 때는 같은 배포본인지 확인하고 등록 경로와 실제 로드 위치를 구분한다. 승격 실행에서 증상이 사라져도 쓰기 권한, 사용자 설정, 가상화 중 무엇이 달라졌는지는 따로 확인한다. 원본과 공유 설정을 보존하며 시험 사본에서 한 조건씩 바꾸고 원래 실행 방식으로 재검증한다.

- references/paths.md — 바로가기나 파일 선택 뒤 상대 경로가 바뀔 때
- references/virtualization.md — 저장 결과가 계정이나 승격 여부에 따라 다를 때
- references/controls.md — OCX가 있는데도 클래스 생성이 실패할 때
- references/modules.md — 시작이나 특정 기능에서 DLL 오류가 날 때
- references/encoding.md — 한글 파일명 또는 내보낸 텍스트가 깨질 때
- references/duplicate-components.md — 런처나 OCX의 이름·경로는 다르지만 크기와 버전이 같을 때
