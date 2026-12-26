# 설치 결과와 증상 해소를 구별하기
검색어 · MSP, patch_status, patchState, 3010, 1641, 1603, 1618, reboot_required, no_record, unconfirmed, 재시작

Windows 7 SP1 x86에서 마루가 설치를 시작한 Microsoft MSP에 적용한다. [Windows Installer 반환 코드](https://learn.microsoft.com/en-us/windows/win32/msi/error-codes)에서 3010은 설치 성공 뒤 완료를 위해 재시작이 필요하고, 1641은 설치 관리자가 이미 재시작을 시작했다는 의미다. 마루는 둘을 reboot_required로 표시한다. 1618은 다른 설치가 진행 중인 경우, 1603은 구체적인 원인을 더 확인해야 하는 설치 실패다. 이 해석을 일반 앱의 종료 코드에 그대로 적용하지 않는다.

src/PatchInstall.cs의 Outcome은 종료 코드가 0이고 patchState가 1이면 completed, 0인데 적용이 확인되지 않으면 unconfirmed를 반환한다. 관찰을 취소해도 설치가 계속될 수 있다. 종료 코드가 없으면 unknown이다. 같은 설치 파일을 대상으로 patch_status가 반환한 현재 patchState와 저장된 result를 비교한다. 빈 상태는 미확인이며 no_record는 해당 해시로 시작한 마루 기록이 없다는 뜻이다.

**모의 사례**  설치 관찰이 끊긴 뒤 result는 없지만 현재 patchState는 1이다. 현재 적용은 확인됐고 종료 코드와 재시작 필요 여부는 미확인으로 기록한다. 자동 재설치나 재부팅을 피하고 제품의 설치 정보와 원래 실패한 시험 문서를 대조한다. 필요한 재시작이 남아 있으면 재시작 이후의 증상 판정도 보류한다.
