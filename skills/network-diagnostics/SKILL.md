---
name: network-diagnostics
description: DNS·서비스 연결·공유폴더·TLS와 인증서 장애 구분
---

Windows 7 SP1 x86에서 업무 앱이나 공유폴더가 연결되지 않을 때 쓴다. 어느 앱과 실행 세션에서 언제부터 어떤 작업이 실패했는지, 같은 대상의 다른 기능은 되는지 비교한다. 이름 해석, TCP 연결, 보안 협상, 로그인과 파일 접근은 각각 다른 증거가 필요하다.

pc_inspect의 network는 로컬 어댑터 상태를, windows_query의 connections는 관찰 시점의 로컬 연결 표를 보여 준다. 내부 주소·계정명·공유 경로를 공개 검색에 넣지 않는다. 기존 오류와 허용된 범위의 관찰을 우선하고 보안 정책을 낮추지 않는다. 원래 앱과 계정으로 문제가 생긴 동작까지 확인했는지 구분해 보고한다.

- references/dns-resolution.md 짧은 이름만 실패하거나 11001이 표시될 때
- references/socket-errors.md 접속 거부, 시간 초과, 연결 초기화를 구별할 때
- references/share-access.md 공유폴더 오류 53·67·5·32, SMB 협상과 파일 권한을 살필 때
- references/mapped-sessions.md 승격한 앱에서만 드라이브가 사라지거나 1219가 날 때
- references/tls-negotiation.md 브라우저와 업무 앱의 HTTPS 결과가 다를 때
- references/certificate-errors.md 인증서 이름·시각·신뢰 체인·폐기 오류를 구별할 때
