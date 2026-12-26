# Office 제품과 업데이트 경로 확인
검색어 · Office 2007, Office 2010 SP2, KB2687455, KB2687447, Filter Pack, Office 2013, Office 2016, MSI, 간편 실행

Windows 7 SP1 x86에서 같은 형식의 정상 문서 여러 개가 특정 빌드에서만 실패한다면 설치 버전과 해당 업데이트의 수정 내역을 대조한다. 특정 문서 한 건의 XML 오류만으로 공통 구성 요소를 갱신할 근거는 약하다. Office 본체, 언어 팩, 별도 설치한 앱의 제품명과 버전은 구분한다.

**모의 사례**  ‘Office 2010 SP2 설치됨’이라는 설명과 함께 Filter Pack 항목만 보인다. [2010 SP2 패키지 목록](https://support.microsoft.com/en-au/topic/list-of-all-office-2010-sp2-packages-940dd938-1d2b-485a-2d77-85a8e929a6af)에서 본체는 KB2687455이며 32비트와 64비트가 번호를 공유한다. Filter Pack은 KB2687447이다. x86 환경에서 64비트 패키지를 제외해도 본체 적용 여부는 아직 모른다. patch_inventory의 제품별 설치 방식과 비트 수, 버전 및 패치 조회 누락을 대조한다.

[Office 2016 업데이트 예시](https://support.microsoft.com/en-us/servicing/office/update/december-6-2016-update-for-office-2016-kb3115278)의 계정 화면에서는 업데이트 옵션이 간편 실행을 구별하는 단서다. MSI용 패치를 간편 실행에 적용하지 않는다. 해당 예시의 KB 자체는 증상에 대한 처방이 아니다. [Microsoft 지원 일정](https://learn.microsoft.com/deployoffice/endofsupport/plan-upgrade-older-versions-office)상 2007·2010·2013·2016은 지원이 종료됐다. 과거 패치의 적용 가능성과 현재 지원 여부는 따로 기록한다. 변경 효과는 같은 문서 사본과 정상 대조 문서에서 동일한 동작을 반복해 판단한다.
