# IE에서만 ActiveX 영역이 비거나 차단되는 경우
검색어 · IE11, ActiveX, 오래된 컨트롤, 보안 영역, 차단 알림, 빈 화면, 추가 기능

Windows 7 SP1의 Internet Explorer 11에서 구버전 ActiveX 차단 기능은 특정 컨트롤의 버전에 따라 작동할 수 있다. 이 기능은 로컬 인트라넷 영역과 신뢰할 수 있는 사이트 영역에는 적용되지 않는다. 그 두 영역에서도 다른 정책으로 실행이 제한될 수 있다. 이는 당시 IE의 동작 범위이며 최신 브라우저의 일반 탭이나 Office 문서에 그대로 대입할 수 없다.

일반 앱에서 같은 CLSID가 정상이고 IE에서만 실패하면 차단 알림의 정확한 문구와 컨트롤 이름, 파일 버전, 실제 보안 영역을 비교한다. windows_query의 com에서 등록이 보여도 해당 페이지에서 실행이 허용됐다는 뜻은 아니다. 빈 사각형만 보이면 스크립트 오류, 페이지가 요청한 다른 CLSID, 호스트와 맞지 않는 비트 수도 후보로 남긴다.

모의 사례에서 사내 뷰어는 정상이나 인터넷 영역의 페이지에 오래된 컨트롤 경고가 뜬다. 보안 영역을 바꾸거나 차단을 해제하지 않고 공급사가 제공한 호환 업데이트와 조직의 승인 범위를 살핀다. 같은 정책과 계정으로 해당 페이지를 다시 열어 경고와 실제 미리보기 결과를 확인한다. 호환판이 없다면 차단 사유와 지원되는 대체 경로의 확인 상태를 전달한다.

[Microsoft의 IE 구버전 ActiveX 차단 범위](https://learn.microsoft.com/en-us/previous-versions/windows/internet-explorer/ie-it-pro/internet-explorer-11/ie11-deploy-guide/out-of-date-activex-control-blocking)와 [프로세스 비트 수 호환성](https://learn.microsoft.com/en-us/windows/win32/winprog64/process-interoperability)을 참고한다.
