# 4LEAF Local Server Emulator

`C:\4LEAF\4Leaf.exe` 클라이언트를 로컬(`127.0.0.1:33000`, `servers.ini`)에서 실행하기 위한 .NET 10 + SQLite 에뮬레이터 서버입니다.

## 실행 방법
- 원클릭 실행: [Start_4LEAF.bat](file:///C:/4LEAF/Start_4LEAF.bat)
- 서버 단독 실행: `C:\4LEAF\Server\bin\Release\net10.0\FourLeafServer.exe`
- 셀프 테스트 실행: `C:\4LEAF\Server\bin\Release\net10.0\FourLeafServer.exe --test` (22개 통합 테스트)
- 인수인계 및 작업 내역: [HANDOFF.md](file:///C:/4LEAF/Server/HANDOFF.md)

## 구성 파일
- [Program.cs](file:///C:/4LEAF/Server/Program.cs): TCP 리스너, DNet 채널(`0, 1, 2, 3, 10, 11`), 월드맵·채팅타운·상점·주사위의 잔영·쪽지 핸들러
- [GameRepository.cs](file:///C:/4LEAF/Server/GameRepository.cs): `winsqlite3.dll` 기반 SQLite 영속성 (`accounts`, `avatars`, `avatar_items`, `avatar_cards`, `point_logs`, `memos`)
- [ItemCatalog.cs](file:///C:/4LEAF/Server/ItemCatalog.cs): `DBInfo.pak` (`XOR 0xFF`) 디코더 — 의상/악세서리 927종(`DSItemInfo.Dat`), 카드 135종(`CSItemInfo.Dat`) 로드
- [SelfTest.cs](file:///C:/4LEAF/Server/SelfTest.cs): 22단계 자동화 TCP/SQLite 프로토콜 및 2인 동시 접속 브로드캐스트 검증 스위트

## 지원 기능
- **로그인 / 회원가입 / 아바타**: 중복 확인, 가입, 로그인, 아바타 생성·선택·`equip_blob` 동기화
- **월드맵 & 지역 선택**: `WorldMap` (실시간 지역별 인원 집계), `ChatRegion`, `ChatRegion2`, `KnightsRegion`, `D1Region`
- **채팅타운 & 이벤트홀**: `CT_*`, `KT_*`, `SpeechHall`, `SeminarHall` (Ch10->Ch11, 방 목록, 이동, 한글 채팅 브로드캐스트)
- **광장 & 상점**: `MainStreet`, `EventHall`, `Office`, `DressShop`, `DressShop2`, `HairShop`, `AccessoryShop`, `CardShop` (카탈로그 조회, 구매/판매, 랜덤 팩, 장착 반영)
- **주사위의 잔영**: `D1Lobby` (`D1_*` 접속자/방 목록/방 생성/방 정보/채팅), `D1WaitRoom` (방 정보 스냅샷/슬롯/채팅/팀·덱 변경/방 설정/게임 시작 `0xBC4->0xBC5`/인게임 채팅 `0x138B`/인게임 동기화 중계 `0xFA0..0x138A`/퇴장)
- **쪽지함 (Channel 3)**: `op=6` 쪽지 전송 및 SQLite `memos` 저장
