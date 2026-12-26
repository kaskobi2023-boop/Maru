# PowerPoint 슬라이드와 마스터를 나누어 진단하기
검색어 · PowerPoint, 파워포인트, 슬라이드 다시 사용, 마스터, 원본 서식 유지, SmartArt, 재생 오류

PowerPoint 2007~2016에서 빈 프레젠테이션도 생성·저장·재열기가 실패하면 앱이나 저장 경로에 공통된 원인을 먼저 고려한다. 한 파일만 실패할 때는 [손상된 프레젠테이션 안내](https://learn.microsoft.com/en-us/troubleshoot/microsoft-365-apps/powerpoint/damaged-presentation)의 ‘슬라이드 다시 사용’으로 빈 사본에 일부씩 가져오면 문제가 따라오는 범위를 좁힐 수 있다. 새로 만든 기본 슬라이드가 남으면 전체 장수가 하나 늘어날 수 있다.

**모의 사례**  24장 중 8~12장을 가져올 때에만 저장 후 다시 열리지 않는다. 정상 구간을 별도 보존하고 해당 구간을 한 장씩 나누어 시험한다. 같은 장이라도 대상 테마에서는 열리고 [원본 서식 유지](https://support.microsoft.com/en-us/powerpoint/reuse-import-slides-from-another-presentation)를 선택하면 실패한다면 원본 디자인과 마스터를 함께 의심한다. 원본 테마 재적용은 정상 사본을 따로 남긴 뒤에 검토한다.

pptx·pptm에서 slides는 목록 항목, slideParts는 실제 슬라이드 부품 집계다. 두 수가 같아도 순서, 숨김 여부, 발표자 노트나 동영상 재생은 검증되지 않는다. media 감소가 보이면 어느 장의 그림과 소리가 누락됐는지 대조한다. 외부 연결이나 매크로 활성화 없이 확인하지 못한 재생은 미검증으로 남긴다. [ppt 호환 모드](https://support.microsoft.com/en-us/powerpoint/about-compatibility-mode-in-powerpoint)에서는 SmartArt가 그림으로 바뀌어 화면은 같아도 편집 기능을 잃을 수 있다.
