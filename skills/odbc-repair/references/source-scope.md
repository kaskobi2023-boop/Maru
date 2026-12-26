# 로그인 사용자와 서비스가 다른 데이터 원본을 볼 때
검색어 · IM002, IM012, HY000, 사용자 DSN, 시스템 DSN, 파일 DSN, FILEDSN, DRIVER, 서비스 계정

[ODBC 데이터 원본 구분](https://learn.microsoft.com/en-us/sql/odbc/admin/about-drivers-and-data-sources?view=sql-server-ver17)에 따르면 사용자 DSN은 현재 사용자에, 시스템 DSN은 해당 컴퓨터에 속한다. 후자도 데이터베이스 권한은 따로 필요하다. 파일 DSN은 .dsn 파일을 읽을 수 있고 필요한 드라이버가 설치되어야 한다. DRIVER로 직접 지정하는 앱은 등록된 DSN을 전혀 사용하지 않을 수 있다.

**증거 해석**  [SQLDriverConnect 진단](https://learn.microsoft.com/en-us/sql/odbc/reference/syntax/sqldriverconnect-function?view=sql-server-ver16)에서 IM002는 원본 이름을 찾지 못했고 기본 드라이버 지정도 없다는 뜻이다. IM012는 DRIVER 지정 문법을 가리킨다. FILEDSN에서 HY000과 파일을 읽지 못했다는 문구가 함께 나오면 파일 위치와 실행 계정의 읽기 가능 여부가 단서다. HY000만으로 원인을 좁히기 어렵다.

**모의 사례**  대화형 앱의 테스트는 성공하고 야간 서비스만 IM002가 난다. 같은 이름이 사용자 DSN에만 있으면 서비스 범위가 유력하다. pc_inspect의 registry32로 보이는 현재 사용자 등록은 다른 계정의 등록을 입증하지 않는다. 기존 DSN을 덮어쓰지 않고 서비스의 지정 방식과 승인된 원본 범위를 대조한다. 서비스에서 읽기까지 성공한 경우와 관리자 테스트만 성공한 경우를 구분해 보고한다.
