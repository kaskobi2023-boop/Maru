---
name: com-activex
description: COM·OCX 등록과 ActiveX 활성화 오류 판별
---

Windows 7 SP1 x86에서는 컨트롤을 실제로 여는 앱과 사용자, 실패한 기능, HRESULT를 연결한다. windows_query의 com에 정확한 ProgID나 CLSID를 넣으면 객체를 만들지 않고 현재 계정에서 보이는 등록을 읽을 수 있다. registered는 클래스 키 유무만 나타낸다.

- references/class-identity.md — 클래스가 등록되지 않았거나 인터페이스를 찾지 못할 때
- references/registry-views.md — 특정 계정 또는 한쪽 비트 수에서만 실패할 때
- references/server-model.md — 프로세스 안의 OCX와 별도 서버의 시작 실패를 구분할 때
- references/self-registration.md — regsvr32의 로드, 진입점, 등록 오류를 해석할 때
- references/thread-initialization.md — 화면에서는 되지만 작업 스레드에서 실패할 때
- references/activex-policy.md — IE에서만 컨트롤이 차단되거나 빈 영역이 보일 때

복구가 필요하면 공급사 설치 방식과 기존 등록 상태, 되돌릴 방법을 고려한다. 임의 등록이나 정책 완화는 피하고 같은 계정과 원래 앱에서 실패한 기능까지 확인한 범위를 보고한다.
