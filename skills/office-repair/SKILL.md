---
name: office-repair
description: Office 문서 오류 진단과 사본 복구
---

Windows 7 SP1 x86에서 Office 2007~2016 문서가 열리지 않거나 내용이 달라졌을 때 쓴다. 같은 앱에서 정상 문서도 실패하는지, 특정 경로나 열기 방식에서만 재현되는지에 따라 가설을 나눈다.

office_inspect는 작업 폴더 문서나 이번에 첨부한 파일의 구조를 읽는다. 원본을 보존하고 office_copy로 로컬 작업 폴더에 새 사본을 만든다. repair는 availableRepair에 표시된 교정에만 쓴다. 암호나 문서 내용을 요청하지 않고 매크로 실행과 외부 링크 갱신을 피한다.

office_compare의 reopened는 구조 재검사 결과다. 실제 Office 재열기, 핵심 내용 보존, 원래 경로에서의 증상 해소를 나누어 보고한다. 모르는 항목은 미확인으로 남긴다.

- references/package-format.md 확장자 경고, 암호화, 시작 관계 오류가 있을 때
- references/shared-files.md 공유 경로 저장 실패, 편집 잠금, 더블클릭 오류가 있을 때
- references/excel-recovery.md Excel 수식·시트 손실, 계산 중 멈춤, xls 변환을 판단할 때
- references/word-recovery.md Word 페이지 깨짐, 구역 손상, 텍스트 회수가 필요할 때
- references/powerpoint-recovery.md PowerPoint 슬라이드 누락, 원본 서식과 재생 오류를 구별할 때
- references/office-updates.md 여러 문서에서 같은 증상이 나거나 Office SP·KB를 고를 때
