# 받은 파일의 출처와 실행 가능성
검색어 · 1619, 1620, 1625, 1635, 1636, SHA-256, 서명, 다운로드 기록, blocked

Windows 7 SP1에서 [Windows Installer 오류](https://learn.microsoft.com/en-us/windows/win32/msi/error-codes) 1619와 1635는 각각 설치 패키지와 패치 파일을 열지 못한 경우다. 파일이 그 위치에 있는지, 설치 과정에서 접근 가능한지, 올바른 패키지인지가 쟁점이다. 1620과 1636은 각각 MSI와 MSP의 유효성 문제에 해당한다. 1625는 정책에 따른 설치 거부다. 이름 변경이나 정책 완화로 해결할 근거는 없다.

마루는 Microsoft 다운로드 센터의 상세 페이지와 현재 대화의 다운로드 기록, 최초·최종 배포 주소와 파일명, 내려받은 뒤의 해시 변화를 대조한다. [디지털 서명 검사](https://learn.microsoft.com/en-us/windows/win32/seccrypto/using-signtool-to-verify-a-file-signature)는 게시자와 서명된 파일의 무결성에 관한 근거다. patch_verify의 revocationChecked가 거짓이면 인증서 폐지 여부는 미확인이다. 공식 SHA-256이 어느 파일에 대응하는지 불명확하면 자체 계산값으로 공식 일치를 주장할 수 없다.

**모의 사례**  다른 곳에서 받은 Microsoft 서명 EXE의 계산값이 이전 메모와 일치한다. 같은 파일일 가능성은 있지만 공식 기준값 대조와 현재 대화의 다운로드 경로는 미확인이다. EXE는 마루 자동 설치 대상에서도 제외된다. blocked의 구체적인 사유와 executed 값을 함께 읽으면 실행 전 검증 중단과 설치 실행 후 실패를 구별할 수 있다.
