---
name: repair-verification
description: 증상별 재시험과 변경·복원·중단 결과 판정
---

Windows 7 SP1 x86에서 조치가 실제 문제를 해결했는지 확인할 때 쓴다. 실패했던 계정과 권한, 실행 경로, 입력 자료, 문제가 나타난 동작을 기준으로 삼는다. 실제 전송이나 덮어쓰기가 필요한 시험은 안전한 사본이나 시험 환경에서 확인할 수 있는 범위를 밝힌다.

repair_history의 변경 기록과 현재 파일 상태, 사용자가 겪은 증상을 따로 비교한다. 저장 후에 다른 사람이 수정한 파일은 보존한다. 비교 기준이 사라졌거나 중단 뒤 결과가 모호하면 현재 상태에서 확인할 수 있는 근거를 찾는다.

보고에는 무엇이 바뀌었고 어떤 동작까지 성공했는지 적는다. 기존 오류가 다른 오류로 바뀌었거나 재시작 뒤 확인이 남았다면 그 지점과 다음에 볼 증거를 남긴다.

- references/symptom-retest.md 시작 실패, 멈춤, 충돌을 같은 조건으로 재시험할 때
- references/path-results.md 로컬·공유 경로, 저장·재열기 결과가 다를 때
- references/config-evidence.md 파일 행과 레지스트리 비교 결과를 판독할 때
- references/undo-files.md 변경 ID로 파일을 복원하거나 충돌을 확인할 때
- references/interrupted-work.md 중단된 명령과 누락된 변경 기록을 해석할 때
- references/installer-result.md MSP 적용 여부와 재시작 대기 상태를 확인할 때
