# DLL 이름으로 좁히는 Visual C++ 재배포 패키지
검색어 · MSVCR100.dll, MSVCR110.dll, MSVCR120.dll, MSVCP140.dll, VCRUNTIME140.dll, VC++, 재배포 패키지

Win7 SP1 x86의 네이티브 앱이 요구하는 DLL을 출발점으로 삼는다. DLL 번호는 제품 세대를 좁히지만 정확한 보안 업데이트 수준까지 나타내지는 않는다.

| 단서 | 비교할 세대 |
| --- | --- |
| Microsoft.VC80.CRT, Microsoft.VC90.CRT | 각각 2005, 2008의 병렬 어셈블리와 매니페스트 |
| MSVCR100.dll, MSVCR110.dll, MSVCR120.dll | 각각 2010, 2012, 2013의 x86 런타임 |
| VCRUNTIME140.dll, MSVCP140.dll | 2015부터 이어지는 v14 계열 |
| VCRUNTIME140D.dll | 재배포 대상에서 제외된 디버그 빌드로 공급사 릴리스본 확인 |

2013까지는 세대별 공존이 가능하다. v14는 같은 아키텍처에서 새 버전이 기존 버전을 갱신하며 앱을 빌드한 도구 버전 이상이어야 한다. Visual Studio 2026과 함께 제공되는 최신 v14의 클라이언트 지원 범위는 Windows 10과 11이다. Win7용으로는 공급사가 명시한 OS와 빌드 조건을 함께 충족하는 배포본이 있는지 본다.

모의 사례에서 pc_inspect의 apps에 2013 x86과 v14가 있는데 2012용 MSVCR110.dll이 필요하다. 다른 세대는 그대로 두고 앱 전용 배포 여부도 확인한다. 복구 후 원래 기능에서 로드된 파일 경로와 오류 재발 여부가 검증 기준이다.

[Microsoft 버전별 배포표](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist?view=msvc-170), [런타임 파일명과 디버그 구분](https://learn.microsoft.com/en-us/cpp/c-runtime-library/crt-library-features?view=msvc-170), [세대별 CRT](https://learn.microsoft.com/en-us/cpp/windows/universal-crt-deployment?view=msvc-170)를 참고한다.
