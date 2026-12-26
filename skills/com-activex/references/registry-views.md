# 계정 차이와 WOW64 등록 차이를 분리하는 법
검색어 · HKCR, HKCU, HKLM, WOW64, Registry32, Registry64, 사용자별 등록, 특정 계정

Windows 7 SP1 x86에서 windows_query의 com 결과에 Registry32만 나오는 것은 정상이다. Win7 x64에서는 32비트와 64비트 보기가 따로 있다. Software\Classes의 일부는 공유되지만 CLSID 하위는 리디렉션 대상이다. 따라서 같은 ProgID가 읽혀도 한쪽에서만 클래스가 등록됐을 수 있다. Win7 이전 일부 키의 자동 반영 동작을 전제로 판단하지 않는다.

각 보기의 HKCR은 현재 사용자의 HKCU\Software\Classes와 컴퓨터의 HKLM\Software\Classes를 합쳐 보여 준다. 사용자 쪽에 같은 CLSID 하위 키가 있으면 컴퓨터 쪽 등록이 가려질 수 있다. pc_inspect의 registry32 또는 해당 OS의 registry64에서 두 원본의 Classes\CLSID\{대상 GUID} 하위 키 존재 여부를 대조할 수 있다. 기본값 내용은 제한되므로 경로의 출처를 추측하지 않는다. 다른 서비스 계정의 상태도 현재 사용자 결과만으로 확정하기 어렵다.

모의 사례에서 같은 Win7 x86 PC의 한 사용자만 구형 OCX 경로가 보이고 그 계정에만 같은 CLSID 키가 있다. 우선 사용자용 설치 흔적과 공급사 복구 범위를 살핀다. 복구한 계정에서 원래 기능을 검증하고 다른 계정 결과가 없으면 차이가 해소됐는지는 미확인으로 남긴다.

[Microsoft HKCR 병합 규칙](https://learn.microsoft.com/en-us/windows/win32/sysinfo/merged-view-of-hkey-classes-root)과 [WOW64 레지스트리 키 구분표](https://learn.microsoft.com/en-us/windows/win32/winprog64/shared-registry-keys)를 참고한다.
