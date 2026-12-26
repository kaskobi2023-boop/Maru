# 브라우저는 접속되는데 WinHTTP 앱은 HTTPS에 실패할 때
검색어 · TLS 1.2, WinHTTP, Schannel, Windows 7 SP1, DefaultSecureProtocols, 12157, 보안 채널

[WinHTTP 오류 12157](https://learn.microsoft.com/en-us/windows/win32/winhttp/error-messages)은 보안 채널 오류를 넓게 가리킨다. 프로토콜 불일치로 확정하기 전에 같은 시각의 앱 오류와 windows_query의 events_system에서 Schannel 공급자 기록을 대조한다. 다른 앱의 동시 접속도 가능하므로 시각만 일치하는 이벤트는 보조 증거다.

**Win7 차이**  [Microsoft의 WinHTTP 기본 프로토콜 업데이트 안내](https://support.microsoft.com/en-us/servicing/os/windows-server/2019/07/update-to-enable-tls-1-1-and-tls-1-2-as-default-secure-protocols-in-winhttp-in-windows)에 따르면 Win7 SP1에서 이 업데이트는 기본 선택을 따르는 앱에 DefaultSecureProtocols 설정을 적용할 수 있게 한다. Schannel의 TLS 1.2 사용 조건도 별개다. 프로토콜을 직접 지정하는 앱에는 이 기본값 변경이 적용되지 않는다.

**모의 사례**  서버가 TLS 1.2 이상만 허용한 뒤 브라우저는 열리지만 업무 앱만 실패한다. 앱이 WinHTTP를 쓰는지, 직접 버전을 지정하는지, 동일한 접속 대상을 사용하는지 제품 자료로 확인한다. 업데이트 설치 기록만으로 실제 협상 버전을 판단하지 않는다. 구형 프로토콜을 다시 허용하지 않고 원래 앱의 보안 연결과 업무 응답을 각각 확인한다.
