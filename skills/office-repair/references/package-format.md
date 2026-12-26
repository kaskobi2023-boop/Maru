# 확장자와 본문 형식이 다를 때
검색어 · OOXML, OLE, EncryptedPackage, EncryptionInfo, 확장자 불일치, 암호, missingRoot, CRC

Office 2007~2016의 doc·xls·ppt와 각 앱의 x형·m형 문서를 대상으로 한다. 예컨대 xlsx가 OLE로 보이면 구형 xls 여부와 암호화 가능성을 함께 본다. [Microsoft 암호화 규격](https://learn.microsoft.com/en-us/openspecs/office_file_formats/ms-offcrypto/2895eba1-acb1-4624-9bde-2cdad3fea015)에 나오는 EncryptionInfo와 EncryptedPackage가 함께 잡히면 암호화된 패키지의 단서다. 한쪽만 관찰한 possible이나 구형 스트림을 찾은 legacyStreamObserved로 본문 상태를 판단할 수 없다. 암호가 필요한 경우 권한 있는 사용자가 로컬 Office에서 열 수 있는지 확인한다.

[Open XML 문서 구조](https://learn.microsoft.com/en-us/office/open-xml/general/how-to-create-a-package)에서 시작 관계는 패키지의 주 문서를 가리킨다. _rels/.rels 파일만 빠졌고 본문과 선언이 일치하면 마루가 restoreRootRelationship을 제안할 수 있다. 이때 매크로나 서명 징후가 있으면 복원 대상에서 빠진다. 깨진 시트 XML, 누락된 그림이나 CRC 불일치는 시작 관계를 만들어도 고쳐지지 않는다. 128 MiB 초과로 검사를 생략했거나 검사 한도에 걸렸다면 손상 여부는 미정이다.

**모의 사례**  xls라는 이름의 파일에서 정상 ZIP 구조와 xlsx 선언이 확인됐다. correctExtension으로 만든 xlsx 사본의 SHA-256이 원본과 같아도 정상이다. 이름만 바뀌었다. 보안 경고가 사라졌다는 이유로 출처나 매크로 안전성까지 보증하지 않는다.
