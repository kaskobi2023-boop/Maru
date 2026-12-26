# 드라이버 등록은 있는데 모듈을 읽지 못할 때
검색어 · IM003, 오류 126, 모듈을 찾을 수 없습니다, DLL, Driver, Setup, 의존성, pe_imports

[IM003](https://learn.microsoft.com/en-us/sql/odbc/reference/syntax/sqldriverconnect-function?view=sql-server-ver16)은 지정 드라이버를 찾지 못하거나 로드하지 못했다는 뜻이다. [드라이버 등록 항목](https://learn.microsoft.com/en-us/sql/odbc/reference/install/driver-specification-subkeys?view=sql-server-ver15) 중 Driver는 연결용 DLL, Setup은 구성용 DLL을 가리킨다. 두 항목이 같은 파일을 가리킬 수도 있다. 구성 대화상자만 실패하는 경우와 실제 연결에서만 실패하는 경우를 구별한다.

**모의 사례**  DSN 편집은 되지만 업무 앱은 IM003과 [시스템 오류 126](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-)을 낸다. 드라이버 파일이 있어도 [종속 DLL 탐색](https://learn.microsoft.com/en-us/windows/win32/dlls/dynamic-link-library-search-order)에서 필요한 모듈을 찾지 못할 수 있다. 설치 제품명만으로 파일 완전성을 판단하기 어렵다.

작업 폴더나 첨부 파일에 있는 해당 모듈의 pe_imports 결과에서 기계 유형과 일반·지연 로드 후보를 구별한다. 다른 위치로 복사한 파일의 후보 누락은 원래 환경에서의 실패를 입증하지 못한다. 임의 DLL을 복사하지 않는다. 정식 구성 요소의 호환성이 확인된 환경에서 원래 앱의 연결과 읽기까지 검증한다.
