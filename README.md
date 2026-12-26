# 마루 (Maru)

마루는 Windows 7 SP1에서 파일을 확인하고 프로그램 실행 오류를 진단할 수 있는 C# WinForms 앱입니다. x86 빌드 하나로 32비트와 64비트 Windows에서 사용합니다. ChatGPT 플랜 연동을 사용하는 독립 앱으로, OpenAI 공식 제품과는 별개입니다.

공개판의 PACS·EMR 진단 문서는 가상의 프로그램과 시험 자료를 사용합니다. 실제 제품의 파일명과 설치 위치는 작업하는 PC에서 확인하세요.

**[1.4.3 설치 파일](https://github.com/kaskobi2023-boop/Maru/releases/download/v1.4.3/Maru-Setup-1.4.3-x86.exe)** · [릴리스 내역](https://github.com/kaskobi2023-boop/Maru/releases) · [사용 안내](Guide.txt) · [빌드 방법](BUILD.txt) · [1.4.3 검수 기록](Verification.txt)

## 설치와 실행

1. 릴리스에서 `Maru-Setup-1.4.3-x86.exe`를 내려받습니다. 마루 설치 파일은 자체 코드 서명이 없습니다. [검수 기록](Verification.txt)의 SHA-256과 대조하세요.
2. .NET Framework 4.8이 없으면 설치 마법사에서 동봉한 Microsoft 설치 프로그램을 실행할 수 있습니다.
3. 시작 메뉴에서 **Maru (확인 모드)** 를 실행하고 브라우저로 ChatGPT에 로그인합니다. 기본 **Maru** 바로가기는 관리자 전체 권한을 요청합니다. 명령으로 바꾼 파일은 자동으로 백업되지 않으므로 중요한 자료는 먼저 백업하세요.

## 1.4.3의 사진 판독

프로젝트 폴더에서 JPG, JPEG, PNG 파일을 차례로 읽고 자산 라벨의 시리얼 번호를 추출할 수 있습니다. 판독 실패와 중복 후보는 별도로 확인할 수 있습니다. 엑셀 파일은 사용자가 요청한 경우에만 만듭니다.

판독할 사진은 모델에 전송됩니다. 외부 전송이 허용된 자료를 사용하세요. 300장 순차 처리와 중단 후 재개는 모의 응답으로 검증했습니다. 실제 인식 정확도는 사진과 모델에 따라 달라집니다.

## 개발

Windows PowerShell에서 저장소 루트를 열고 다음 명령을 실행합니다.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

실행 파일은 `out\Maru.exe`에 만들어집니다. 설치 파일 빌드에 필요한 Inno Setup과 Microsoft 오프라인 런타임 준비 방법은 [BUILD.txt](BUILD.txt)를 참고하세요. 글꼴 라이선스는 [Pretendard-LICENSE.txt](assets/Pretendard-LICENSE.txt)에 있습니다.
