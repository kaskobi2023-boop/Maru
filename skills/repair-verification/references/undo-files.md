# 변경 기록으로 되돌릴 수 있는 범위
검색어 · repair_history, change_id, reversible, rollback_file, rollback_patch, 해시 불일치, 백업, 복원, 묶음 변경

Windows 7 SP1 x86에서 마루의 repair_history는 이 대화의 최근 기록을 최대 64개 보여 준다. src/RepairJournal.cs의 CanUndo는 작업 종류와 기록된 상태를 보고 reversible을 표시한다. 현재 파일과 백업을 다시 검사한 결과는 아니므로 복원 시점에 충돌이 생길 수 있다.

create와 replace는 해당 기록의 id를 change_id로 쓰고 같은 상대 경로로 rollback_file을 요청한다. patch_files는 묶음 ID로 rollback_patch를 쓴다. 두 도구의 복원 범위에는 MSP 설치와 레지스트리 변경, 셸 작업이 포함되지 않는다. 생성 취소는 새 파일이 없어지는 작업이므로 이후 다른 자료가 그 파일을 참조하는지도 고려한다.

src/BatchEdits.cs의 PrepareUndo는 현재 내용이 변경 직후 해시와 일치하는지, 기존 파일을 되돌릴 때 백업이 변경 전 해시와 일치하는지 검사한다. 불일치한 파일에는 후속 편집이 있을 수 있다. src/BatchCommit.cs는 묶음 적용 도중 실패하면 이미 쓴 항목의 복원을 역순으로 시도한다. 다른 쓰기 작업이 겹치면 일부만 복구될 수 있어 대상별 상태를 확인한다.

**모의 사례**  설정 두 개를 고친 뒤 사용자가 한 파일의 출력 위치를 수정했다. 묶음 복원이 거부되면 그 파일을 보존하고 원래 조치와 후속 수정의 차이를 분리한다. 필요한 부분만 되돌린 경우 남긴 변경을 명시하고 앱을 다시 열어 출력 위치와 본래 기능을 모두 확인한다.
