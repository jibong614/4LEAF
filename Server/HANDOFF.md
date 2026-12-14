# 4LEAF Local Server Emulator — Handoff & Worklog

- **작성일**: 2026-12-08
- **작업 경로**: 저장소 루트 `E:/4LEAF` (게임 클라이언트), 서버는 `Server/`. 게임 파일은 수정하지 않는다. (이전 기록의 `C:/4LEAF` 는 당시 경로)
- **대상 클라이언트**: 저장소 루트의 `4Leaf.exe` (`127.0.0.1:33000`, `servers.ini`)
- **스택**: .NET 10 (`net10.0`), `winsqlite3.dll` (SQLite WAL), `DBInfo.pak` (`XOR 0xFF`)

---

## 1. 프로젝트 구성

| 파일 | 역할 |
| --- | --- |
| [Program.cs](Program.cs) | TCP 리스너(`127.0.0.1:33000`), DNet 채널(`0, 1, 2, 3, 10, 11`), 인증/월드맵/광장/상점/채팅타운/채팅방/주사위의 잔영/쪽지·친구찾기 핸들러 |
| [GameRepository.cs](GameRepository.cs) | SQLite 영속성 (`accounts`, `avatars`, `avatar_items`, `avatar_cards`, `point_logs`, `memos`) |
| [SqliteDb.cs](SqliteDb.cs) | `winsqlite3.dll` P/Invoke 래퍼 |
| [ItemCatalog.cs](ItemCatalog.cs) | `C:\4LEAF\DBInfo.pak` 디코더 — 아이템 927종(`DSItemInfo.Dat`), 카드 135종(`CSItemInfo.Dat`) 로드 |
| [SelfTest.cs](SelfTest.cs) | 22단계 자동화 TCP/SQLite 프로토콜 및 2인 동시 접속 브로드캐스트 검증 스위트 |
| [README.md](README.md) | 실행 방법 및 기능 요약 |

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
   - `C->S`: `op=0` 방 퇴장, `op=1` 방 채팅, `op=3` 이동/행동(`subOp=2` 자리 이동 실클라이언트 확인 완료; `subOp=1` 제자리 회전은 본인 캐릭터 **왼쪽 클릭**(Lime 알림 5, `0x4003C120`)에서 `[1][방향 0/1]`로 전송되며 서버 `op=8` 브로드캐스트까지 실클라이언트 확인 완료)

---

## 3. 빌드 및 테스트 현황

- **Release 빌드**: `dotnet build "C:\4LEAF\Server\FourLeafServer.csproj" -c Release --nologo` -> **경고 0개, 오류 0개**
- **자동화 통합 테스트**: `C:\4LEAF\Server\bin\Release\net10.0\FourLeafServer.exe --test` -> **22/22 전체 통과 (`[ALL SELF-TESTS PASSED!]`)**
- **실제 클라이언트(`4Leaf.exe`) 검증 완료 구간**:
  - 로그인 -> 월드맵 -> `ChatRegion2` -> `CT_Sea04` / `CT_Plain06` 입장 -> 빈방 선택(`op=1 -> op=4`) -> 방 개설(`op=3 -> CloseCh(11) + Ch10 op=4 -> ChatRoom 진입`) -> 채팅방 내 이동(`op=3 subOp=2 -> op=8`)

---

## 4. 미확인 / 다음 작업 (Next Handoff)

> 1차 작업 때 목록이다. 최신 다음 작업은 **5.5** 를 본다.

1. ~~**채팅방 제자리 회전 확인**~~: 완료(2026-12-08). `dx == 5` 는 우클릭이 아니라 Lime 알림 5(같은 컨트롤 위 왼쪽 누름→뗌)다. 본인 아바타를 왼쪽 클릭하면 `C->S Ch11 op=3 [1][1]` → `S->C op=8 [sid][1][1]`, 다시 누르면 `[1][0]` 으로 처음 방향으로 돌아온다(우클릭 = 알림 6 = 자기 메뉴)
2. **다중 클라이언트 동시 채팅타운 테스트**: Docker 셀프 테스트 21d(2인 TCP)로 방 목록 동기화(`op=4/5/6`)·입장 실패·강퇴 등을 확인했다. 실제 클라이언트 2개로는 아직 못 봤다(5.5 의 2번).
3. ~~**GitHub 업로드 준비**~~: 완료. 저장소 https://github.com/jibong614/4LEAF, 브랜치 `feat/client-analysis-docker`.

---

## 5. 2026-12-08 2차 작업: 클라이언트 정적 분석과 서버 보강 (브랜치 `feat/client-analysis-docker`)

실클라이언트를 일일이 눌러 보는 대신 `4Leaf.dll`·`Dice.dll` 을 디스어셈블해 화면별 패킷 형식을 먼저 유추하고, 서버에 반영했다.
정리 문서: [CLIENT_ANALYSIS.md](CLIENT_ANALYSIS.md)(요약·반영 현황·미확인 목록), [docs/protocol/](docs/protocol/)(영역별 상세 명세).

### 5.1 바뀐 것
- 코드를 영역별 파일로 나눴다: `MainFrame.cs`(Ch3·Ch1 푸시), `Regions.cs`, `Halls.cs`, `Shops.cs`, `Inventory.cs`, `Dice.cs`, `PacketWriter.cs`, `ServerConfig.cs`.
- 이전 기록 중 정적 분석과 어긋난 부분을 고쳤다.
  - 친구찾기는 Ch3 **op5**(이전 0x0A 는 날씨 조회), 실패 코드 0x15. 쪽지는 `[ID16][kind][text]` 이고 접속 중인 수신자에게 Ch1 푸시 5 로 전달.
  - 마법가방 적용은 **Ch3 op7** 5B 마스크. 가방은 35칸, 키 `(class<<16)|id`, EquipBlob 은 u16×16.
  - 광장 3종(거리·이벤트홀·사무실)과 채팅/주사위 지역은 초기 상태를 서버가 먼저 보내고, op 번호가 화면마다 다르다(`RegionOps`). 채팅 송신은 모두 op0.
  - 주사위 인게임은 lockstep: 서버는 seed 와 플레이어 정보를 주고 명령을 전원(보낸 사람 포함)에게 중계, 배리어가 모이면 3003.
  - 로그인 헤더에 계정 ID·실명, 아바타 생성 응답은 생성 후 개수, 선택은 목록 인덱스, 종료(op9) 후 연결 종료.
- Docker 실행 환경(`Dockerfile`, `docker-compose.yml`)과 정적 분석 도구(`tools/re/`)를 추가했다.

### 5.2 테스트
- Docker 에서 셀프 테스트 33개(1~22, 5b, 14a, 19a, 19b, 20b, 21a~21f) 전부 통과.

### 5.3 같은 날 이어서 한 일
- 사무실(`Office.cs`): 회원 검색, 접속 위치, 내 정보 수정, 비밀번호 변경. 로그인 op 와 번호가 겹쳐 아바타 선택 뒤에만 이 분기를 탄다.
- 중복 로그인 0x14 → 강제 로그인(Ch1 op2) → 기존 접속에 푸시 2 후 끊기. 로그인 플래그(여성 계정 bit0, 운영자 bit1 = 환경 변수 `FOURLEAF_OPERATORS`).
- 유저 엔트리의 ID 칸을 전부 계정 ID 로 통일(클라가 로그인 ID 와 비교해 '나'를 판별한다).
- 주사위: 투표 결과 4/5, 채팅 색, 314 의 FP, 무입력 3006, GP 공식, `/재산`, **진입 시 로비 표시 op 200**.
- 주사위 봇: 대기실 채팅 `/봇 추가`·`/봇 빼기`(방장). 봇 차례(3004 val = 현재 차례 gameIdx)에 서버가 2초 뒤 3006 을 보내 자동 진행한다. 아이템 사용은 하지 않는다. 명세는 [docs/protocol/dice.md](docs/protocol/dice.md) §3.5a.
- 주사위 게임 화면(Dice.dll)은 16비트 색 전체 화면을 요구한다. 32비트 바탕 화면에서는 "SetDisplayMode FAILED / DDERR_UNSUPPORTED", "Can't recognize color depth" 창이 뜬 뒤 색이 깨진 채 진행된다(로직은 정상). 해결: cnc-ddraw v7.1.0.0 의 `ddraw.dll` + `ddraw.ini`(`windowed=true`, `maintas=true`, **`hook=2`**)를 게임 폴더에 넣으면 창 모드로 정상 표시된다(실클라 확인). 웹 설치기(`docs/install.ps1` → `Server/tools/client-patch/Install-CncDdraw.ps1`)와 WPF 설치 프로그램(`Installer/`, 2단계 '주사위 게임 화면 보정')이 공식 zip 을 받아 SHA256 확인 후 자동으로 넣는다. `Dice.dll` 은 UPX 압축이라 가져오기 표 후킹(기본 `hook=4`)이 `GetClientRect`/`ClientToScreen`(410390E0, 41039839) 을 잡지 못해 그림이 창 시작 위치만큼 밀린다. 화면 밖 조작에서는 버튼을 `hover` 한 뒤 `click` 해야 눌린다.
- 채팅마을(`ChatTown.cs`)을 다시 썼다: 방 만들기 `[집모양][인원][방 종류]`, 방 머리 5B, 지도 부분 갱신 op6, 입장 실패 op7, 방 설정·귓속말·정보·강퇴·금지·방장 위임, 빈 방 제거. 명세는 [docs/protocol/chattown.md](docs/protocol/chattown.md).

### 5.4 실제 `4Leaf.exe` 확인 (1인)
- 확인됨: 로그인, 아바타 선택, 월드맵(공지 포함), 채팅 지역, 채팅마을 지도·방 만들기·채팅방(이름표, 채팅, 자기 메뉴, Room master 로 제목 변경·문 닫기, 나가면 방 제거), 쪽지 창, 친구 찾기, 켈티카의 거리, 카드샵 구입, 드레스샵 구입·판매, 주사위 지역 → 로비 → 방 만들기 → 말 선택 → 혼자 START 거부(313) → 나가기.
- 실클라에서 드러나 고친 것(모두 실클라로 재확인): 공지 요청은 Ch3 으로 온다, 방 목록 상태 2 는 "공사중"(열린 방은 3), 채팅방 op7 `[0][text]` 는 "님은 이 방에 없습니다", 방 종류를 안 주면 배경이 다르다, 지역 환영 문구는 본인 발언으로 찍힌다, 주사위 로비는 op 200 을 받아야 화면이 나온다, **주사위 말 선택(303 sub2)의 번호는 카드 키가 아니라 CSItemInfo +0x5B(말 번호)** 다. 상세 표는 CLIENT_ANALYSIS.md §6.
- 2차 확인(나머지 화면): 회원 가입(제출 제외), 악세사리·헤어샵, 마법가방, 사무실, 강연홀, 세미나홀. 고친 것: 로그인/가입 취소 Ch0 cmd 4 → 서버가 끊기, 사무실 요청은 Ch3 으로 온다, 강연실 나가기 op8·세미나장 EXIT op6 → 로비/대기실 복귀, 세미나 대기실 열림 상태 (2,0), Ch2 표시 제목 32바이트 제한(넘치면 클라 현재 경로를 덮어 나가기 때 종료). 상세는 CLIENT_ANALYSIS.md §6.
- 화면 밖 조작([tools/offscreen/](tools/offscreen/README.md)): 창을 (-10000,100) 으로 옮기고 창 메시지 + `PrintWindow` 로 조작·캡처할 수 있다. 마우스 메시지는 `SendNotifyMessage` 로 몰아 넣어야 한다(CLIENT_ANALYSIS.md §6).
- 실클라 조작 요령: 게임 화면 안의 버튼은 마우스를 먼저 올린 뒤 눌러야 반응하고, 창과 구입 결과가 뜨는 데 1~8초 걸린다. 채팅방 자기 메뉴는 아바타에 마우스를 올린 뒤 우클릭, 제자리 회전은 아바타 왼쪽 클릭이다. 채팅 마을은 다 뜬 뒤에 나가기를 눌러야 바로 지역으로 돌아간다(tools/offscreen/README.md). `4Leaf.exe` 는 서버가 끊기면 종료되므로 서버를 다시 올릴 때마다 재실행해야 하고, 한 PC 에서 하나만 실행된다.

### 5.4.1 실클라로 고친 것 (3차)
- 채팅마을 배경 반짝임: 지도를 열 때 하늘색(Ch11 op9)을 한 번 보낸다. 안 보내면 색 단계 길이가 0이라 매 틱 바뀐다. [chattown.md](docs/protocol/chattown.md) 2.1.
- 모르는 경로로 클라가 종료되던 문제: 클라 팩토리에 없는 이름은 Ch2 code 0x28("이용할 수 없습니다.")로 거절한다. 오류 상자 `DMsgBox` 는 사용자 화면에 뜬다.
- 채팅방 제자리 회전(본인 아바타 왼쪽 클릭)과 댄디캣 모던(DressShop2: 진열·가격 말풍선·구입 800 GP·판매 +400 GP·부위 바꾸기·나가기)을 실클라로 확인했다. 고칠 것은 없었다.
- 주민번호는 저장하지 않는다(2026-12-09): 가입 때 성별(accounts.gender 1 남, 2 여)만 정해 남긴다. 가입 양식 성별 칸(정보 블록 +0x0A, 0 남·1 여)이 우선이고, 블록이 없으면 뒷자리 첫 숫자(홀수 남, 짝수 여). 예전 DB 의 ssn_blob 은 서버 시작 때 성별로 옮기고 지운 뒤 VACUUM 한다(secure_delete). 가입 제출 패킷은 로그에 머리 8바이트만 찍는다.
- 회원 가입 제출: 주민번호는 사용자가 직접 넣고 나머지는 화면 밖 도구로 채웠다. 가입 → 아바타 만들기 → 월드맵 → 재실행 후 새 계정 로그인까지 정상. 가입 양식의 한글 칸은 `WM_IME_CHAR` 를 버려서 `winctl typeime`(IME 조합 메시지)로 넣는다.
- 처음 쓰는 효과음마다 몇 초~수십 초 멈추던 문제(로그인, 첫 OUT 확인 창, 마을 나가기): Rare.dll 소리 스레드가 임계 구역을 쥔 채 잠드는 클라 결함이다. `tools/offscreen/fix_sound_lock.ps1` 이 메모리에서만 고치며(파일 변경 없음) `offscreen_login.ps1` 이 자동으로 부른다. 첫 OUT 3.5~15.8초 → 0.2~0.9초.
- 로그인 창 News 칸 쓰레기 글자: 핸드셰이크 응답에 버전 뒤 News 문자열을 붙였다(첫 줄 = News 칸, 나머지 = 툴팁, 첫 줄 127B 이하). 문구는 `FOURLEAF_NEWS`(줄바꿈 `\n`)로 바꾸며 기본값은 `ServerConfig.DefaultNews`. 툴팁 표시는 미확인.
- 채팅방에서 마법가방으로 지팡이를 장착해도 모습이 그대로이던 문제: 클라 ChatTown 은 사첼 적용 통지를 무시하므로 서버가 성공 응답 뒤 방에 op4 퇴장 + op3 입장(새 모습)을 보낸다. 채팅창에 나갔습니다/들어왔습니다가 찍힌다. [chattown.md](docs/protocol/chattown.md) 4.
- 채팅마을 기본 방이 안 보이던 문제: 방 번호는 지도 파일(`MapInfo.pak`)의 집터 순번이다. 마을 22곳마다 첫 화면에 보이는 집터를 골라 두고(`DefaultTownSlots`), 22곳 모두 실클라로 확인했다. [chattown.md](docs/protocol/chattown.md) 2.0.

- 서버 관리 프로그램(`Manager/`, WPF)과 서버 쪽 관리 파이프(`Admin.cs`). 설정 파일 `server-settings.json`. 로그인·가입·사무실 요청 패킷은 비밀번호가 들어 있어 로그에 머리 8바이트만 남긴다. WSL(미러 네트워크)의 Docker 가 잡은 33000 포트는 Windows 수신 목록에 나오지 않고 127.0.0.2 도 함께 막히므로, 관리 프로그램은 포트를 직접 열어 보고 판단한다. 공지(Ch1 푸시 3)는 실클라에서 `DMsgBox` 로 뜬다(본문 줄바꿈 LF 정상). 제목은 표시되지 않고 늘 "Information" 그림이 나온다.

### 5.5 다음 작업
1. 강연 평점·종료 GP(청중 필요). (회원 가입 제출·댄디캣 모던·채팅방 제자리 회전은 확인 완료)
2. 클라이언트 2개(PC 두 대 또는 가상 머신)로 채팅방(귓속말·강퇴·금지·위임)과 주사위 게임(312 → `Dice.dll` → 314 보상).
3. Ch1 푸시 3/4/6 을 보낼 계기(운영자 공지 등), 다중 채널, Ch2 정원 초과 0xC8. (모르는 경로의 Ch2 실패 응답은 code 0x28 로 해결)
- **주사위 봇 개선(사용자 요청, 나중에)**:
  1. 사람이 가진 카드 수준에 맞춰 봇도 비슷한 카드를 들고 입장.
  2. 봇마다 아바타 무작위(성별, 캐릭터, 옷·장신구 등).
  3. 봇이 가진 아이템을 무작위로, 또는 상황에 맞게 사용. 4006 카드 사용은 클라가 검증하지 않아(4100CB5C) 잘못 보내면 동기가 깨질 수 있으므로, 사용 가능한 시점·대상 규칙부터 역분석해야 한다.
  4. 갈래길 선택 자동(지금은 23초 무입력 대기 후 진행).
  5. 봇 대화: 방 입장 인사, 이긴 뒤 놀리기, 사람이 진행하지 않을 때 재촉, 게임 시작·끝 인사 등.
