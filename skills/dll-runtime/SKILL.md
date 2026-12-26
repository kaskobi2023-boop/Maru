---
name: dll-runtime
description: DLL 로드와 VC++ 런타임 오류 판별
---

Windows 7 SP1 x86에서 실행 직후와 특정 기능을 누른 뒤의 실패를 구분한다. 오류를 낸 프로세스와 DLL 이름, 원래 코드와 시각을 함께 보면 조사할 모듈을 좁힐 수 있다. 프로젝트 파일이나 첨부 프로그램은 pe_imports로 실행 없이 살펴본다. 후보가 보이더라도 실제로 선택됐는지는 별개다.

- references/import-chain.md — 파일은 있는데 모듈이 없다고 하거나 일부 기능만 실패할 때
- references/image-format.md — 0xc000007b, Win32 오류 193 또는 AnyCPU가 보일 때
- references/loader-path.md — 같은 이름의 구버전이 있거나 진입점을 찾지 못할 때
- references/visual-cpp.md — DLL 이름으로 VC++ 세대와 재배포 패키지 범위를 좁힐 때
- references/universal-crt.md — api-ms-win-crt 계열과 ucrtbase.dll의 배포 상태를 구분할 때
- references/side-by-side.md — 병렬 구성이나 매니페스트 오류가 있을 때

임의로 DLL을 덮어쓰지 않는다. 복구가 요청되면 해당 OS와 프로그램에 맞는 공급사 배포본 및 복원 방법을 확인한다. 검증 결과에는 원래 실패한 기능의 동작과 아직 확인하지 못한 의존성을 구분해 적는다.
