# 공유 이름 오류와 접근 거부, 파일 잠금 구별
검색어 · SMB, 공유폴더, 오류 53, 오류 67, 오류 5, 오류 32, STATUS_BAD_NETWORK_NAME, NTFS, 암호화

[Windows 시스템 오류표](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-)에서 53은 네트워크 경로를 찾지 못함, 67은 네트워크 이름을 찾지 못함을 나타낸다. 53만으로 DNS 장애를 단정하기 어렵다. 같은 서버의 다른 허용된 공유는 열리고 특정 공유에서 67과 STATUS_BAD_NETWORK_NAME이 관찰됐다면 공유 이름과 게시 상태가 단서다.

**실패 단계**  [SMB 협상·인증·공유 연결 설명](https://learn.microsoft.com/en-us/troubleshoot/windows-server/networking/negotiate-session-setup-tree-connect-fails)에 따라 협상 실패, 세션 인증 실패, 특정 공유 연결 실패를 구별한다. 오류 5는 접근 거부다. 공유 권한과 NTFS 권한이 모두 필요한 작업인지 살핀다. 폴더는 열리고 특정 파일에만 오류 32가 뜨면 다른 프로세스의 사용과 공유 방식 충돌을 고려한다. 사용 중인 파일을 강제로 해제하지 않는다.

**모의 사례**  서버 정책 변경 뒤 같은 계정의 최신 PC는 되고 Win7만 특정 공유에서 거부된다. Win7은 SMB 3의 클라이언트 암호화를 지원하지 않는다. 서버 담당자가 해당 공유의 암호화 필수 정책을 확인하면 호환되는 승인 단말에서 같은 자료의 읽기를 검증한다. SMB 1을 켜거나 암호화 요건을 낮추지 않는다. 다른 단말에서만 성공한 경우 원래 단말의 제한은 남는다.
