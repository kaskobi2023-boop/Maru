# 원본 설치 매체와 복원 경로 판단
검색어 · 1612, 원본 경로, Windows Installer 캐시, 복원, 롤백, 패치 제거, AllowRemoval

Windows 7에서 유지 관리 중 1612가 나오면 [설치 원본](https://learn.microsoft.com/en-us/windows/win32/msi/source-resiliency)을 사용할 수 있는지 확인한다. 초기 배포 공유 경로가 바뀌었거나 접근할 수 없는 경우와 로컬 설치 캐시 누락을 구별한다. Windows의 Installer 폴더에는 업데이트와 제거에 필요한 제품별 정보가 남는다. [캐시 복원 안내](https://learn.microsoft.com/en-us/troubleshoot/windows-client/application-management/missing-windows-installer-cache)에 따르면 다른 PC에서 같은 이름의 파일을 복사해 채울 수 없다. 임의로 캐시를 정리하면 정상 앱도 다음 유지 관리 때 실패할 수 있다.

**실패와 완료 후의 차이**  [설치 중 롤백](https://learn.microsoft.com/en-us/windows/win32/msi/rollback-installation)은 설치 도중 실패했을 때 변경을 되돌리기 위한 기능이다. 정상 완료 후에는 임시 복원 자료가 삭제된다. 이미 적용된 MSP를 제거할 수 있는지는 [패치 제거 조건](https://learn.microsoft.com/en-us/windows/win32/msi/uninstallable-patches)에 달려 있다. 마루가 AllowRemoval 값 1을 확인해도 실제 제거는 정책, 권한, 패치가 바꾼 내용에 따라 제한될 수 있다. rollback_patch는 마루의 파일 편집을 되돌리는 도구여서 MSP 제거에는 쓸 수 없다.

**모의 사례**  앱은 실행되지만 복구와 제거에서 모두 같은 원본을 찾는다. 기존 제품 버전과 언어에 맞는 승인된 원본, 배포 경로 접근성, 해당 PC의 백업과 공급사 복원 절차를 검토한다. 원본 확보 전 제품을 제거하면 재설치까지 막힐 수 있다. 복원 결과는 앱 실행과 유지 관리 기능, 기존 사용자 설정 보존을 따로 평가한다.
