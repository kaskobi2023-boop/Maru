# 설치 파일과 실제 설치 대상 구별
검색어 · Setup.exe, MSI, MSP, ProductCode, 1605, 1633, 1638, 사용자별 설치, x86

Windows 7 SP1 x86에서 MSI는 제품 설치 패키지이고 MSP는 기존 제품을 갱신하는 패치다. [설치 시작 프로그램](https://learn.microsoft.com/en-us/windows/win32/msi/bootstrapping)처럼 Setup.exe가 선행 조건을 검사하고 다른 설치를 시작하는 경우도 있다. EXE 창의 종료 숫자는 제작사 문서나 하위 설치 로그에서 Windows Installer 코드임이 확인될 때 그 의미를 적용한다. EXE에서 추출한 파일을 단독 실행하면 선행 조건과 설치 옵션이 달라질 수 있다.

[설치 범위](https://learn.microsoft.com/en-us/windows/win32/msi/installation-context)에는 컴퓨터 전체와 사용자별 등록이 있다. patch_inventory가 보여 주는 현재 사용자 항목과 시스템 MSI 항목을 구분한다. 마루가 패치 대상을 식별할 때는 시스템 MSI의 제품 코드와 등록 정보를 쓴다. 앱 bits 공란은 비트 수를 확인하지 못한 경우다. gaps에 조회 상한이 보이면 구체적인 제품명으로 범위를 좁힌다.

**모의 사례**  제어판에 같은 이름이 보이는데 유지 관리에서 1605가 발생했다. 요청한 제품 코드가 해당 범위에 등록됐는지 대조한다. [MSI 종료 코드](https://learn.microsoft.com/en-us/windows/win32/msi/error-codes)상 1638은 다른 버전이 설치된 경우, 1633은 플랫폼이 맞지 않는 경우다. 32비트 Windows라면 x64 패키지 여부를 살핀다. 제품명을 공유하는 언어 구성 요소까지 지우는 조치는 이 증거만으로 정당화되지 않는다.
