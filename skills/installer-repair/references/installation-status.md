# 설치 관찰이 끊기거나 재시작을 요구할 때
검색어 · 설치 중단, 1618, 3010, 1641, patch_status, no_record, patchState, 재부팅

Windows Installer의 [종료 코드](https://learn.microsoft.com/en-us/windows/win32/msi/error-codes) 1618은 다른 설치가 진행 중이라는 뜻이다. 진행 중인 설치의 결과를 확인하기 전에 프로세스를 종료하거나 같은 파일을 또 실행하면 상태 판단이 어려워진다. 3010은 성공 후 완료에 재시작이 필요하고 1641은 성공과 함께 설치 관리자가 이미 재시작을 시작했다는 뜻이다. 마루에서는 둘 다 reboot_required로 표시되므로 exit_code를 함께 읽는다. 미저장 작업과 재시작 가능 시점을 고려해 자동 재부팅은 피한다.

patch_status는 작업 폴더에 있는 같은 설치 파일의 SHA-256으로 시작 기록을 찾는다. no_record는 그 해시의 마루 기록이 없다는 뜻이다. 시작 기록만 있거나 결과의 종료 코드가 비어 있으면 실행 여부 또는 완료 여부가 불분명하다. 관찰이 중단돼도 이미 시작한 설치가 계속될 수 있다.

**모의 사례**  관찰 결과가 unknown이지만 나중에 조회한 patchState가 1이다. [패치 상태 정의](https://learn.microsoft.com/en-us/windows/win32/api/msi/nf-msi-msigetpatchinfoexw)에 따르면 현재 적용 상태이고 2는 다른 패치로 대체, 4는 더 이상 유효하지 않은 상태다. 공란은 미확인이다. 과거 result와 현재 상태는 시점이 다르다. 종료 코드가 0이어도 등록이 확인되지 않으면 마루는 unconfirmed로 남긴다. 필요한 재시작이 끝난 뒤 같은 제품의 등록 상태와 최초 실패 동작을 다시 확인하고, 버전 문자열이 그대로라는 이유만으로 재설치하지 않는다.
