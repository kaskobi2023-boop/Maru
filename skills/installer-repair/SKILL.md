---
name: installer-repair
description: 설치 오류와 패치 적용 상태 진단
---

Windows 7 SP1 x86에서 MSI·MSP·EXE 오류를 다룬다. 설치를 시도한 제품과 실패한 구성 요소가 다를 수 있다. 오류 번호는 어느 프로그램이 어느 단계에서 남겼는지 함께 해석한다.

patch_inventory로 등록 상태를 확인하고 patch_assess로 공식 원문의 대상과 대조한다. 공개 제품명·KB만 검색하고 로그 원문과 내부 경로는 외부에 보내지 않는다. patch_verify는 파일과 적용 근거를 검사한다. patch_install은 명시적으로 설치를 요청한 적격 Microsoft MSP에 한해 선행 조건과 복구 방법이 확인된 경우에 쓴다. 차단이나 거절은 우회하지 않는다.

중단되면 patch_status로 기록과 현재 상태를 대조한다. 자동 재시도와 재부팅을 피하고 설치 결과와 원래 증상의 재시험 결과를 구분한다.

- references/package-identity.md EXE와 MSI 구분, 제품 등록·버전·비트 수가 모호할 때
- references/patch-eligibility.md 1642·1648, 선행 패치와 대체 관계를 판단할 때
- references/file-trust.md 다운로드 출처, 서명과 해시, 파일 열기 오류를 검토할 때
- references/failure-log.md 1603과 Return value 3의 원인 동작을 찾을 때
- references/installation-status.md 1618·3010·1641, 관찰 중단과 완료 여부를 판정할 때
- references/rollback-source.md 1612, 설치 캐시 누락, 실패 복원과 패치 제거를 검토할 때
