---
name: odbc-repair
description: ODBC 드라이버·DSN·실행 계정과 SQLSTATE별 장애 구분
---

Windows 7 SP1 x86에서 업무 앱이나 Office의 데이터 원본 연결이 실패할 때 쓴다. 앱이 실제 호출하는 드라이버와 실행 계정, 실패 시점이 연결 전인지 조회나 저장 중인지 구분한다. ODBC 관리자에서 테스트한 사용자와 서비스 계정이 다르면 결과를 그대로 적용할 수 없다.

기존 오류에서 SQLSTATE 다섯 자리, 제품 고유 오류 번호, 식별 정보를 뺀 핵심 문구를 함께 해석한다. 연결 문자열, DSN 파일 내용, 계정명과 암호, 실제 쿼리와 업무 데이터는 수집하지 않는다. 설치 목록이나 관리자 테스트만으로 복구를 확정하지 않는다. 원래 앱의 같은 실행 조건에서 허용된 읽기 동작으로 확인하고 저장 결과가 불명확하면 중복 실행을 피한다.

- references/driver-bitness.md x86과 x64, 사용자 DSN 표시, IM014가 헷갈릴 때
- references/source-scope.md 계정별 IM002, 파일 DSN, 직접 드라이버 지정이 의심될 때
- references/driver-loading.md IM003, 모듈 오류 126, 구성 화면과 실제 연결 결과가 다를 때
- references/driver-families.md SQL Server 드라이버 교체 후 암호화나 호환성 문제가 생길 때
- references/login-errors.md 28000, 18456, 4064와 조회 권한 오류를 구분할 때
- references/connection-states.md 연결 시간 초과, 통신 단절, 저장 완료 여부를 판단할 때
