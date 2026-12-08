# 4LEAF Local Server Emulator — Handoff & Worklog

- **작성일**: 2026-12-08
- **작업 경로**: `C:\4LEAF\Server` (`C:\Program Files (x86)\4LEAF` 원본 폴더는 수정하지 않고 유지)
- **대상 클라이언트**: `C:\4LEAF\4Leaf.exe` (`127.0.0.1:33000`, `servers.ini`)
- **스택**: .NET 10 (`net10.0`), `winsqlite3.dll` (SQLite WAL), `DBInfo.pak` (`XOR 0xFF`)

---

## 1. 프로젝트 구성

| 파일 | 역할 |
| --- | --- |
| [Program.cs](file:///C:/4LEAF/Server/Program.cs) | TCP 리스너(`127.0.0.1:33000`), DNet 채널(`0, 1, 2, 3, 10, 11`), 인증/월드맵/광장/상점/채팅타운/채팅방/주사위의 잔영/쪽지·친구찾기 핸들러 |
| [GameRepository.cs](file:///C:/4LEAF/Server/GameRepository.cs) | SQLite 영속성 (`accounts`, `avatars`, `avatar_items`, `avatar_cards`, `point_logs`, `memos`) |
| [SqliteDb.cs](file:///C:/4LEAF/Server/SqliteDb.cs) | `winsqlite3.dll` P/Invoke 래퍼 |
| [ItemCatalog.cs](file:///C:/4LEAF/Server/ItemCatalog.cs) | `C:\4LEAF\DBInfo.pak` 디코더 — 아이템 927종(`DSItemInfo.Dat`), 카드 135종(`CSItemInfo.Dat`) 로드 |
| [SelfTest.cs](file:///C:/4LEAF/Server/SelfTest.cs) | 22단계 자동화 TCP/SQLite 프로토콜 및 2인 동시 접속 브로드캐스트 검증 스위트 |
| [README.md](file:///C:/4LEAF/Server/README.md) | 실행 방법 및 기능 요약 |

---

## 2. 완료된 작업 목록

### A. 인증 · 아바타 · 메뉴 · 가방 · 접속 시간 GP 보상
1. **계정 및 아바타 (`Ch1`)**: 버전 핸드셰이크(`54`), 입학 공지(`0x03`), 아이디 중복 확인(`0x04`), 회원가입(`0x05`), 로그인(`0x01`), 아바타 생성(`0x06`) 및 선택(`0x07`)
2. **가방(인벤토리) 장착/해제 및 동기화**: `Ch1 op=0x07` 장착/해제 반영, `EquipBlob` / `ExtraBlob` 동기화 및 SQLite `avatar_items` 영속성
3. **접속 시간 GP(포인트) 보상**: `Ch1 op=0x09` 수신 시 접속 경과 시간 기반 GP 지급(`op=0x07` 응답 및 `point_logs` 기록)
4. **메뉴 친구 찾기 & 쪽지 (`Ch3`)**: `op=0x0A` 온라인/오프라인 유저 위치 조회, `op=0x06` 쪽지 전송 및 SQLite `memos` 저장

### B. 월드맵 · 광장 · 상점 · 주사위의 잔영
1. **월드맵 (`WorldMap`)**: `Ch10 op=0` 지역별 실시간 인원 집계
2. **광장 (`MainStreet`, `EventHall`, `Office`)**: `Ch10 op=0` UI 활성화, `op=2` 유저 목록(42B), `op=3` 입장, `op=4` 퇴장, `op=5` 한글 채팅
3. **상점 (`DressShop`, `DressShop2`, `HairShop`, `AccessoryShop`, `CardShop`)**: 카탈로그 조회, 구매/판매(GP/FP 차감 및 `point_logs` 기록), 랜덤 팩, 장착 반영
4. **주사위의 잔영 (`D1_*`, `D1Lobby`, `D1WaitRoom`)**: 유저 목록(`op=201`), 방 목록(`op=204`), 방 생성/입장/대기실 스냅샷/채팅/게임 시작/주사위 동기화(`0xFA6`) 및 2인 동시 브로드캐스트

### C. 채팅 지역(`DChatRegion`) 및 채팅타운(`ChatTown` / `ChatRoom`) 프로토콜 수정 (`4Leaf.dll` 역어셈블 검증)
실제 `4Leaf.exe` 접속 테스트 로그와 `4Leaf.dll` 역어셈블을 통해 불일치하던 패킷 구조를 수정했습니다.

1. **`DChatRegion` (`ChatRegion`, `ChatRegion2`, `KnightsRegion`, `D1Region` — `0x4002FA70..0x4003036C`)**
   - `Ch10` 오프코드가 `0`이 아닌 `1..8`을 사용함을 확인
   - `op=2`: 마을 인원 수(`TownCounts`, `8 * 4B`), `op=3`: 유저 목록(`42B`), `op=4`: 유저 입장, `op=5`: 유저 퇴장, `op=6`: 지역 채팅
2. **`ChatTown` 전환 메커니즘 (`0x40053C40`, `0x40053F50`)**
   - `ChatTown::OnReceived`(`0x40054028`)는 `Ch10 op=4`를 수신할 때 `OpenChannel(11)`을 호출함 (`op=1`에서 `op=4`로 수정)
   - `ChatTown::OnConnected(11)`(`0x40053C40`)은 `Ch11`이 연결될 때마다 내부 플래그(`[esi+248h]`)를 `0`(로비 `ChatTownMap`) <-> `1`(채팅방 `ChatRoom`)로 토글함
   - 따라서 방 개설(`op=3`), 방 입장(`op=0`), 채팅방 퇴장(`op=0`) 시 `CloseChannel(11)` (`03 00 0B 00`) + `Ch10 op=4`를 전송하도록 수정
3. **채팅타운 로비 (`ChatTownMap`, `0x40043430` `Ch11 op 0..9`)**
   - `S->C`: `op=0` 유저 목록(`42B`), `op=1` 유저 입장, `op=2` 유저 퇴장, `op=3` 방 목록(`uint16 roomId`, 5B 헤더, 제목), `op=4` 슬롯 예약(`6B`), `op=5` 방 제거(`6B`), `op=8` 로비 채팅
   - `C->S`: `op=1 [uint16 slotId]` 빈방 클릭 -> `S->C op=4 [uint16 slotId]`로 방개설 다이얼로그(`0x40044260`) 오픈, `op=2` 취소 -> `op=5`, `op=3` 방 개설 -> `PendingChatRoomSlot` 유지 후 `ChatRoom` 진입, `op=4` 로비 채팅
4. **채팅방 (`ChatRoom`, `0x40036950` `Ch11 op 0..10`)**
   - `S->C`: `op=0` 방 정보, `op=2` 방 유저 목록(`N * 83B`, flag 바이트 없음), `op=3` 방 유저 입장(`83B`), `op=4` 방 유저 퇴장, `op=6` 채팅(`[uint32 6][uint32 sid][byte chatType=1][text\0]`), `op=7` 시스템 메시지(`[uint32 7][byte 0][text\0]`), `op=8` 이동/행동(`[uint32 8][uint32 sid][byte subOp][data...]`)
   - `C->S`: `op=0` 방 퇴장, `op=1` 방 채팅, `op=3` 이동/행동(`subOp=2` 자리 이동 실클라이언트 확인 완료; `subOp=1` 제자리 회전은 본인 캐릭터 우클릭 `dx == 5` 시 `0x4003C120`에서 전송되며 서버는 `op=8` 브로드캐스트 지원 완료)

---

## 3. 빌드 및 테스트 현황

- **Release 빌드**: `dotnet build "C:\4LEAF\Server\FourLeafServer.csproj" -c Release --nologo` -> **경고 0개, 오류 0개**
- **자동화 통합 테스트**: `C:\4LEAF\Server\bin\Release\net10.0\FourLeafServer.exe --test` -> **22/22 전체 통과 (`[ALL SELF-TESTS PASSED!]`)**
- **실제 클라이언트(`4Leaf.exe`) 검증 완료 구간**:
  - 로그인 -> 월드맵 -> `ChatRegion2` -> `CT_Sea04` / `CT_Plain06` 입장 -> 빈방 선택(`op=1 -> op=4`) -> 방 개설(`op=3 -> CloseCh(11) + Ch10 op=4 -> ChatRoom 진입`) -> 채팅방 내 이동(`op=3 subOp=2 -> op=8`)

---

## 4. 미확인 / 다음 작업 (Next Handoff)

1. **채팅방 제자리 회전 확인**: 실제 클라이언트에서 본인 캐릭터 스프라이트 위 우클릭(`dx == 5`, `0x4003F34B -> 0x4003C120`) 시 `C->S Ch11 op=3 subOp=1`이 정상 송수신되는지 확인
2. **다중 클라이언트 동시 채팅타운 테스트**: 2개 이상 클라이언트에서 로비 <-> 방 개설/입장/퇴장/방 목록 실시간 동기화(`op=4/5/6`) 검증
3. **GitHub 업로드 준비**: 현재 PC에 `git`/`gh` CLI가 설치되어 있지 않으며 `.git` 저장소도 초기화되지 않은 상태이므로, Git 설치 및 원격 저장소 생성 후 초기 커밋 및 푸시 필요
