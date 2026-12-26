# 패치가 제품에 맞지 않거나 순서를 정할 수 없을 때
검색어 · MSP, PatchCode, 1642, 1647, 1648, 선행 조건, 대체 패치, MsiDeterminePatchSequence

Windows 7의 Windows Installer 패치에서는 제품을 가리키는 ProductCode와 패치 자체의 PatchCode를 구별한다. [패치 패키지 구조](https://learn.microsoft.com/en-us/windows/win32/msi/patch-packages)에는 대상 제품과 변경 정보가 들어간다. 하나의 KB에 여러 배포 파일이 있으면 설치된 제품의 언어, 버전, 서비스 팩과 아키텍처까지 맞춰야 한다. Office 간편 실행 항목은 시스템 MSI 대상에서 제외한다.

[오류 코드](https://learn.microsoft.com/en-us/windows/win32/msi/error-codes)에서 1642는 갱신할 제품이 없거나 대상 버전과 맞지 않을 때, 1648은 가능한 패치 순서를 찾지 못했을 때 나타난다. 1647은 지정한 제품에 그 패치가 적용되지 않았다는 뜻이다. 이 코드만으로 신규 설치 가능성을 판단할 수 없다. [순서 판정 함수](https://learn.microsoft.com/en-us/windows/win32/api/msi/nf-msi-msideterminepatchsequencew)는 이미 적용됐거나 대체된 패치까지 고려한다. 마루는 단일 후보에 대해 함수 성공과 개별 상태 성공, 순번 0을 함께 본다.

**모의 사례**  배포 문서에 선행 KB가 있지만 applied 목록이 비었다. 이 목록은 패치 표시 이름에서 추출하므로 count가 양수여도 KB는 빠질 수 있다. updatesComplete가 거짓이면 열거 자체가 불완전하다. 대체 패치의 선행 조건 충족 여부는 해당 배포 문서로 확인한다. prerequisites의 none은 선행 조건이 없다고 확인한 경우에만 맞는다. 실제 요구 사항을 도구가 확인하지 못하면 적용 보류 사유를 기록한다.
