# SQL Server 드라이버를 바꾼 뒤 인증서 오류가 생길 때
검색어 · SQL Server Native Client, SQLNCLI11, ODBC Driver 17, ODBC Driver 18, Encrypt, 인증서 신뢰, 08001

[SQL Server 드라이버 계보](https://learn.microsoft.com/en-us/sql/connect/connect-history)에 따라 Windows 기본 제공 SQL Server, SQL Server Native Client, Microsoft ODBC Driver 17·18을 구분한다. Native Client에는 ODBC와 OLE DB가 모두 있어 SQLNCLI11이라는 단서만으로 DSN 사용을 확정할 수 없다. 같은 서버용이어도 앱이 요청한 드라이버 등록명이 중요하다. 17과 18을 함께 설치할 수 있어 설치 날짜로 선택된 버전을 추정하기 어렵다.

[Microsoft 지원 환경 표](https://learn.microsoft.com/sql/connect/odbc/windows/system-requirements-installation-and-driver-files)는 서버 버전 호환성과 클라이언트 OS 지원을 나누어 제시한다. 현재 표에는 Windows 7이 없다. x86 설치 파일의 존재만으로 해당 버전의 Win7 SP1 지원을 보장할 수 없다. 기존 앱의 검증된 버전과 배포 요건을 우선 대조한다.

**모의 사례**  비교 PC에서 17을 쓰던 앱이 18로 전환한 뒤 08001과 인증서 신뢰 오류를 낸다. [기본값 차이](https://learn.microsoft.com/en-us/sql/connect/odbc/major-version-differences)에 따르면 일반 원격 연결에서 별도 암호화 설정이나 인증 옵션이 없다면 17의 Encrypt 기본값은 꺼짐이고 18.0.1부터는 켜짐이다. 실제 적용 옵션과 접속 이름, 인증서 체인을 비교한다. 검증을 우회하지 않고 같은 드라이버와 보안 정책에서 읽기 성공을 확인한다.
