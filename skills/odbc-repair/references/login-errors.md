# 로그인 거부와 기본 데이터베이스 열기 실패 구별
검색어 · 28000, 18456, 4064, 42000, 로그인 실패, 기본 데이터베이스, Windows 인증, 권한

[ODBC 진단 레코드](https://learn.microsoft.com/en-us/sql/odbc/reference/syntax/sqlgetdiagrec-function?view=sql-server-ver15)는 SQLSTATE와 제품 고유 번호, 메시지를 함께 제공한다. [ODBC 3.x 분류](https://learn.microsoft.com/en-us/sql/odbc/reference/appendixes/appendix-a-odbc-error-codes)에서 28000은 인증 정보 관련 오류다. 접속이 끝난 뒤 특정 조회에서 42000이 나면 구문 오류와 접근 위반을 모두 고려한다. 드라이버별 상세 문구가 없으면 권한 부족으로 확정할 수 없다.

**SQL Server에 한해**  [18456](https://learn.microsoft.com/en-us/sql/relational-databases/errors-events/mssqlserver-18456-database-engine-error)은 로그인 거부를 나타낸다. 인증 방식 불일치나 암호 만료도 가능하다. Windows 통합 인증이면 앱의 실제 실행 계정이 단서다. 관리자에게 같은 시각 서버 기록의 사유 분류만 확인하면 계정명이나 암호를 공유할 필요가 없다.

**모의 사례**  로그인 실패에 [4064](https://learn.microsoft.com/en-us/sql/relational-databases/errors-events/mssqlserver-4064-database-engine-error?view=sql-server-ver17)가 동반됐다. 기본 데이터베이스의 가용성과 사용자 접근 권한을 살핀다. 다른 데이터베이스에 접속되는 것만으로는 원래 기본값을 검증할 수 없다. 반복 로그인이나 권한 확대를 피하고 같은 인증 방식으로 원래 대상에서 허용된 조회가 되는지 확인한다.
