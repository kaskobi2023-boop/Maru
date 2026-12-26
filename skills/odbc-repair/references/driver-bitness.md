# 사용자 DSN이 보이는데 앱에서 찾지 못할 때
검색어 · IM014, IM002, 아키텍처 불일치, 32비트, 64비트, x86, x64, Odbcad32, SysWOW64

**적용 범위**  ODBC 호출 프로세스와 그 안에서 실행되는 드라이버의 비트 수가 맞아야 한다. Windows 7 SP1 x86에서는 System32의 Odbcad32가 32비트 관리자다. 다른 PC가 x64라면 System32는 64비트, SysWOW64는 32비트 관리자다. 두 도구의 실행 파일 이름만으로는 구별이 안 된다. 별도 프로세스가 연결을 담당하면 그 프로세스가 기준이다.

[Microsoft의 DSN 표시 설명](https://learn.microsoft.com/en-us/troubleshoot/sql/connect/odbc-tool-displays-32-bit-64-bit)에 따르면 x64의 두 관리자에 사용자 DSN이 모두 보일 수 있다. 시스템 DSN과 설치 드라이버 목록은 비트 수에 따라 달라진다. [SQLDriverConnect 진단표](https://learn.microsoft.com/en-us/sql/odbc/reference/syntax/sqldriverconnect-function?view=sql-server-ver16)에서 IM014에 아키텍처 불일치 문구가 붙으면 앱과 드라이버를 대조한다. 파일 DSN 이름 오류 문구가 붙었다면 파일 지정도 살핀다.

**모의 사례**  x64 비교 PC에서 관리자 테스트는 성공하고 32비트 Excel만 IM002를 낸다. 64비트 관리자에서만 해당 드라이버가 보인다면 사용자 DSN의 표시 여부는 약한 근거다. x86 원본 PC에서는 별도의 64비트 관리자를 찾기보다 해당 드라이버의 32비트 등록과 같은 Excel에서의 읽기 결과를 확인한다.
