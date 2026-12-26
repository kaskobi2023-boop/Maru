# 짧은 서버 이름만 늦거나 호스트를 찾지 못할 때
검색어 · DNS, 11001, WSAHOST_NOT_FOUND, 호스트를 찾을 수 없습니다, FQDN, 접미사, Hosts

[Winsock 11001](https://learn.microsoft.com/en-us/windows/win32/winsock/windows-sockets-error-codes-2?redirectedfrom=MSDN)은 요청한 호스트를 이름으로 찾지 못했다는 뜻이다. 주소를 얻은 뒤 발생한 접속 거부와 구분한다. pc_inspect의 network에 DNS 서버 수와 활성 어댑터가 보여도 해당 이름에 어떤 응답을 받았는지는 알 수 없다.

**이름별 차이**  [Microsoft의 이름 해석 사례](https://learn.microsoft.com/en-us/troubleshoot/windows-client/networking/troubleshoot-dns-client-resolution-issues)처럼 짧은 이름에 여러 접미사를 순차 적용하면 올바른 후보에 도달하기까지 시간이 걸릴 수 있다. 로컬 Hosts 항목으로 해석되면 DNS 서버에 질의하지 않을 수도 있다. 최신 Windows용 진단 명령의 제공 여부를 Win7에서 전제하지 않는다.

**모의 사례**  동일 세션에서 승인된 전체 도메인 이름은 즉시 해석되는데 짧은 이름만 늦다. 접미사 순서와 두 이름이 실제로 같은 대상에 대응하는지 기존 기록에서 비교한다. 숫자 주소로 바꾸면 인증서에서 검사할 이름까지 달라질 수 있어 영구 대체하지 않는다. 내부 이름은 외부 해석 서비스로 전송하지 않는다. 원래 이름의 해석 지연이 사라졌는지와 앱의 연결 성공 여부를 따로 기록한다.
