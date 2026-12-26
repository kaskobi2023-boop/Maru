# 중단된 작업에서 이미 반영된 부분 찾기
검색어 · 중단, 취소, repair_history, queued, unknown, matches_expected, matches_original, terminal_poll, stopped, truncated

Windows 7 SP1 x86에서 마루 대화가 끊겼을 때 src/RepairJournal.cs의 Recover는 실행 순서가 오기 전인 queued와 결과를 받지 못한 unknown을 구분한다. unknown에는 이미 쓰기가 끝난 작업도 포함될 수 있다. 대상과 변경 ID, 마지막으로 확인한 단계, 현재 남은 결과물을 연결해 기록한다.

파일 변경 근거가 남아 있으면 Reconcile이 현재 해시와 예정 해시를 비교한다. matches_expected는 변경 후, matches_original은 변경 전 내용과 일치한다는 뜻이다. 여러 파일의 상태가 섞이거나 읽을 수 없는 항목이 있으면 묶음은 unknown으로 남는다. 이 비교로 작업 도중 실행됐던 다른 프로그램의 영향까지 판단할 수 없다.

src/TerminalSessions.cs의 terminal_poll은 이번 요청의 session_id에 대해 state와 출력을 돌려준다. exited일 때 exit_code를 해석한다. more는 읽을 출력이 더 있다는 뜻이며 next부터 이어진다. truncated가 참이면 앞부분이 유실됐다. 요청 종료 시 남은 작업은 중지 대상이며 다음 요청에서 같은 세션을 계속 조회할 수 없다.

**모의 사례**  두 사본을 만드는 명령을 중지하자 stopped가 남고 첫 사본만 보인다. 첫 사본도 크기와 재열기를 확인하기 전에는 완성 여부가 모호하다. 두 번째 경로의 임시 파일과 잠금을 살펴보고, 확인된 산출물과 미완료 대상을 구분한다. 전체를 다시 실행하면 첫 사본이 덮이거나 중복 생성될 수 있다.
