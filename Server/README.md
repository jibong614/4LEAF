# 4LEAF Local Server Emulator

저장소 루트의 `4Leaf.exe` 클라이언트를 로컬(`127.0.0.1:33000`, `servers.ini`)에서 실행하기 위한 .NET 10 + SQLite 에뮬레이터 서버입니다.

## 실행 방법
- 원클릭 실행: [Start_4LEAF.bat](../Start_4LEAF.bat)
- 창에서 켜고 관리하기: [Manager](../Manager/README.md) (WPF)
- 서버 단독 실행: `bin/Release/net10.0/FourLeafServer.exe` (Windows 로컬 빌드)
- 셀프 테스트 실행: `FourLeafServer.exe --test` (84개 통합 테스트, Docker 실행은 아래 참고). 게임 파일이 필요 없는 시험만: `FourLeafServer.exe --test-basic`
- 인수인계 및 작업 내역: [HANDOFF.md](HANDOFF.md)

## 구성 파일
- [Program.cs](Program.cs): TCP 리스너, DNet 채널(`0, 1, 2, 3, 10, 11`) 디스패치, 로그인/아바타(Ch1), 화면 이동(Ch2), 채팅타운
- [MainFrame.cs](MainFrame.cs): Ch3(친구찾기·쪽지·마법가방·날씨)와 Ch1 서버 푸시
- [Regions.cs](Regions.cs): 월드맵·켈티카의 거리·이벤트홀·사무실·채팅/주사위 지역(화면별 op 표)
- [ChatTown.cs](ChatTown.cs): 채팅마을 지도·채팅방(방 만들기, 방 설정, 귓속말, 강퇴, 금지)
- [Attendance.cs](Attendance.cs): 출석 FP와 연속 출석 보너스 지급
- [Memos.cs](Memos.cs): 쪽지 보내기, 부재중 쪽지 보관과 전달
- [Weather.cs](Weather.cs): 채팅마을 날씨 시간표, 운영자 조회·설정과 채팅 명령 `/날씨`, 마을 지도 전달
- [WeatherForecast.cs](WeatherForecast.cs): 서울 날씨 예보를 마을 날씨 값으로 바꾸기(매니저와 함께 씀)
- [Halls.cs](Halls.cs): 강연홀·세미나홀
- [Office.cs](Office.cs): 사무실 회원 검색·내 정보 수정·비밀번호 변경
- [Shops.cs](Shops.cs), [ShopRules.cs](ShopRules.cs), [Inventory.cs](Inventory.cs): 상점 5종, 진열·가격 규칙, 가방 35칸·장착 마스크
- [Dice.cs](Dice.cs): 주사위의 잔영 로비·대기실·인게임 lockstep 중계
- [DailyStats.cs](DailyStats.cs): 날짜별 이용 통계
- [AddressBlocks.cs](AddressBlocks.cs): 접속 주소 차단
- [PlannedNotices.cs](PlannedNotices.cs): 예약·반복 공지
- [Levels.cs](Levels.cs): 경험치와 레벨업, 보상 안내 창, 채팅 명령 `/레벨`
- [DicePrizes.cs](DicePrizes.cs): 주사위 월간 순위 보상
- [DiceRecords.cs](DiceRecords.cs): 주사위 전적과 순위, 채팅 명령 `/전적`·`/순위`
- [Reports.cs](Reports.cs): 채팅 명령 `/신고`와 신고 목록
- [WordFilter.cs](WordFilter.cs): 금칙어와 감시 단어 찾기
- [GiveAll.cs](GiveAll.cs): GP·FP 전체 지급
- [ActionLog.cs](ActionLog.cs): 관리 프로그램과 게임 안 운영자 명령으로 한 일을 남기는 조치 기록
- [Gifts.cs](Gifts.cs): GP 선물하기 `/송금`
- [ItemGifts.cs](ItemGifts.cs): 가방의 옷과 카드 선물하기 `/아이템선물`
- [Missions.cs](Missions.cs): 오늘의 임무, 이번 주 임무와 `/임무`
- [Help.cs](Help.cs): 모든 화면에서 함께 쓰는 `/도움말`, 채팅 칸 안내 줄
- [Exchange.cs](Exchange.cs): FP 교환소 `/교환`
- [ShopSales.cs](ShopSales.cs): 상점 할인 요일과 기간
- [BotLadder.cs](BotLadder.cs): 컴퓨터 단계별 도전 `/단계`
- [RoomGames.cs](RoomGames.cs): 채팅방 놀이 `/굴림`, `/대결`
- [Quiz.cs](Quiz.cs): 퀴즈와 `/정답`
- [Tournaments.cs](Tournaments.cs): 주사위 대회 `/대회`
- [Achievements.cs](Achievements.cs): 도전 과제와 `/도전`
- [Friends.cs](Friends.cs): 친구 목록과 접속 알림 `/친구…`, 쪽지·귓속말 `/수신거부`
- [Guilds.cs](Guilds.cs): 기사단과 채팅 명령 `/기사단…`, 단원 대화 `/단`
- [GuildRanks.cs](GuildRanks.cs): 기사단 순위 `/기사단순위`
- [OperatorCommands.cs](OperatorCommands.cs): 채팅 명령 `/전체공지`, `/접속끊기`, `/대화금지`, `/대화해제`, `/운영자`
- [RewardEvents.cs](RewardEvents.cs): 정한 기간에 경험치, 접속 GP, 출석 FP를 늘리는 보상 이벤트
- [Coupons.cs](Coupons.cs): 쿠폰 만들기와 삭제, 채팅 명령 `/쿠폰`
- [StopPlan.cs](StopPlan.cs): 점검 예고(접속자 안내와 예약 중지)
- [LogFile.cs](LogFile.cs), [LogFiles.cs](LogFiles.cs): 날짜별 서버 로그 파일(`logs` 폴더)
- [Admin.cs](Admin.cs), [AdminModels.cs](AdminModels.cs): 관리 프로그램용 로컬 파이프 명령(상태, 공지, 강퇴, 방·계정 관리, 설정 적용, 중지)과 설정 파일 형식
- [GameRepository.cs](GameRepository.cs): `winsqlite3.dll` 기반 SQLite 영속성 (`accounts`, `avatars`, `avatar_items`, `avatar_cards`, `point_logs`, `memos`)
- [DataProtection.cs](DataProtection.cs): 비밀번호 해시, 개인정보 암호화와 키 파일
- [WalFlusher.cs](WalFlusher.cs): 저장한 내용을 3초마다 디스크에 쓰기
- [QueuedWriter.cs](QueuedWriter.cs): 콘솔 출력을 따로 처리해 게임이 기다리지 않게 하기
- [Accepting.cs](Accepting.cs): 접속 받기, 접속 수와 재접속 제한
- [Hardening.cs](Hardening.cs): 로그인 추측 막기, 글 길이 제한, 주사위 중계 명령 검사, 접속 한도
- [ItemCatalog.cs](ItemCatalog.cs): `DBInfo.pak` (`XOR 0xFF`) 디코더 — 의상/악세서리 927종(`DSItemInfo.Dat`), 카드 98종(`CSItemInfo.Dat`, 더미 제외)
- [SelfTest.cs](SelfTest.cs) 외 `SelfTest.*.cs`: 84개 자동화 TCP/SQLite 통합 시험(2인 동시 접속 포함)

## 지원 기능
- **로그인 / 회원가입 / 아바타**: 중복 확인, 가입, 로그인(계정 ID·실명 헤더), 아바타 생성·선택, 종료 시 연결 끊기
- **월드맵 & 지역**: `WorldMap`(36B 인원 레코드·공지), `MainStreet`, `EventHall`, `Office`, `ChatRegion`, `ChatRegion2`, `KnightsRegion`, `D1Region` — 화면별 목록·입장·퇴장·채팅 op
- **채팅타운**: `CT_*`, `KT_*` (Ch10->Ch11, 방 목록, 방 개설(집모양·방 종류·비밀번호)·입장, 자리 이동, 채팅·이모티콘, 귓속말, 방 설정, 강퇴·금지·방장 위임)
- **사무실 / 접속 관리**: 회원 검색, 내 정보 수정, 비밀번호 변경, 중복 로그인 시 강제 로그인, 운영자 계정(`FOURLEAF_OPERATORS`)
- **마을 날씨**: 채팅마을 지도에 반디·안개·구름·비·눈을 보여 줍니다. 매니저가 서울 날씨를 하루 두 번 모든 마을에 적용합니다([매니저 설명](../Manager/README.md#채팅마을-날씨)). 운영자용 날씨 창의 요청도 처리하지만, 배포된 클라이언트에는 그 창의 그림(`WeatherM.pak`)이 없어 단추가 나오지 않습니다. 대신 운영자는 채팅마을의 지도나 방에서 `/날씨 비 많음`(이 마을), `/날씨 전체 눈`(모든 마을), `/날씨 맑음`처럼 입력해 바꿉니다. `/날씨`만 입력하면 누구나 지금 날씨를 봅니다. 종류는 비·눈·안개·구름·반디, 양은 적음·약간·보통·많음이고, 양을 빼면 보통입니다.
- **강연홀 / 세미나홀**: 로비·방 전환, 강연 예약·시작·종료, 강연실 운영자 명령(`/강퇴 이름`, `/설정 10:00-22:00`, `/설정` 조회, `/설정 00:00-24:00` 해제), 세미나 방장 권한(제목, 전체 채팅 금지, 보너스 GP)
- **상점 5종**: `DressShop`, `DressShop2`, `AccessoryShop`, `HairShop`, `CardShop` — 진열, 가격·중고가, 구매·판매, 장착 중 판매 거부
- **가방(마법가방)**: 35칸, 아이템 키 `(class<<16)|id`, 5B 장착 마스크(Ch1 op7 / Ch3 op7)
- **주사위의 잔영**: 로비(방 생성·비밀번호·입장 오류), 대기실(팀·카드·레디·강퇴·밴·옵션), 시작 seed, 인게임 lockstep 중계·배리어·투표, 종료 보상
- **툴바(Ch3)**: 친구찾기 op5, 쪽지 op6(접속 중이면 Ch1 푸시 5로 전달, 아니면 보관했다가 다음 접속 때 전달), 운영자 날씨 조회·설정 op0x0A/0x0B(그 밖에는 권한 없음)

## 채팅 도움말

`/도움말`을 입력하면 본인에게만 안내가 보입니다.

- 할 일, 선물, 기사단, 대회처럼 쓸 수 있는 명령을 묶어 한 창에 보여 줍니다. 주사위 게임 중에는 채팅 줄로 나옵니다.
- 채팅방에서 `/주사위`를 입력하면 게임이 1~6 주사위 그림을, `/가위`·`/바위`·`/보`를 입력하면 손 그림을 바로 띄웁니다. 원래 게임에 있던 기능입니다. 1~100에서 뽑으려면 `/굴림`, 낸 것을 숨겼다가 함께 보여 주는 가위바위보는 `/대결 바위`를 씁니다.
- 채팅방에서 `/이모티콘`으로 목록을 보고 `/땀`, `/하트`처럼 입력하세요. `/?`, `/물음표` 또는 메뉴의 물음표 아이콘으로 물음표를 보낼 수 있습니다.
- 주사위의 잔영에서는 지역, 로비, 대기실에서 도움말을 볼 수 있습니다. 게임 중에는 `!도움말`로 입력합니다. 방장은 게임 시작 전 대기실에서 `/봇 추가`로 컴퓨터를 넣고 `/봇 빼기`로 뺄 수 있습니다.

## 채널과 보상

- 채널과 정원 설정은 [매니저 설명](../Manager/README.md#채널과-정원)을 참고하세요. 서버 설정 파일에서는 `channelCount`, `channelLimit`, `regionLimit`, `regionLimits`를 사용합니다.
- 주사위 대기실에서 방장이 `/랜덤맵`을 입력하면 같은 난이도에서 현재 맵을 제외하고 다시 선택합니다. 보너스는 실제 선택된 맵과 경기 시작 당시의 설정을 따릅니다.
- 온라인 캐릭터의 GP를 매니저에서 올리거나 주사위 게임 보상을 받으면 증가분을 게임 내 알림으로 보냅니다.
- 상점은 서버의 가격 계산 규칙을 사용합니다. 매니저의 **게임 설정 → 상점**에서 계산 규칙과 중고 매입 비율을 변경할 수 있습니다. 같은 화면의 상품별 가격 표에서 개별 상품 가격을 정하며, 저장하면 다음 가격 조회부터 적용합니다. 설정 파일에는 상품 키로 저장합니다. 예를 들어 `"shopPrices": { "66059": 1200 }`은 의상 ID 523의 구입가를 1200 GP로 지정합니다. 상품별 가격을 지정한 경우에도 중고가는 현재 매입 비율로 계산합니다.
- 매니저에서 바꾼 접속 시간 GP, 발표·세미나 운영 수치, 상점 계산 규칙은 `server-settings.json`의 `tuning`에 저장됩니다. 적용 시점은 [매니저 운영 수치 안내](../Manager/README.md#운영-수치와-상점)를 참고하세요.

## 저장 보호와 보안

비밀번호는 해시로, 실명·힌트·프로필·쪽지 내용은 암호화해서 저장합니다. 암호화 키는 Windows 에서 `%USERPROFILE%\.4leaf\db.key`, Docker 에서 `/data/4leaf.key` 에 있습니다. **DB 와 키를 함께 백업하세요.** 키가 없으면 서버가 켜지지 않습니다. 예전 DB 는 처음 켤 때 자동으로 바뀌며 되돌릴 수 없습니다.

점검 결과, 키를 옮기거나 잃어버렸을 때의 방법, 인터넷에서 쓸 때의 주의는 [docs/SECURITY.md](docs/SECURITY.md)에 있습니다.

## DB 백업

서버는 저장할 때마다 디스크를 기다리지 않고 3초마다 모아서 확실히 씁니다. 서버만 갑자기 꺼지면 잃는 것이 없고, 정전이나 Windows 가 멈췄을 때는 마지막 몇 초의 기록이 사라질 수 있습니다. DB 가 깨지지는 않습니다.

서버가 켜져 있으면 한국 날짜로 하루 한 번 DB 를 백업합니다. 게임을 멈추지 않습니다. 기본 위치는 DB 옆의 `backups` 폴더(`Server\backups`)이고 자동 백업 14개를 남깁니다. 매니저의 **서버 설정 → 백업**에서 바꾸고 되돌립니다([매니저 설명](../Manager/README.md#db-백업)).

매니저 없이 할 때는 서버 실행 파일을 씁니다. 되돌리기는 서버를 끈 뒤에 합니다.

| 명령 | 하는 일 |
|---|---|
| `FourLeafServer.exe --backup` | 지금 백업. 서버가 켜져 있어도 됩니다 |
| `FourLeafServer.exe --restore` | 백업 목록 보기 |
| `FourLeafServer.exe --restore <파일 이름>` | 그 백업으로 되돌리기. 지금 DB 는 `before-restore` 백업으로 남깁니다 |

Docker 에서는 `docker compose stop server` 뒤에 `docker compose run --rm server --restore <파일 이름>` 을 씁니다. 백업이 DB 와 같은 볼륨(`/data/backups`)에 있으므로, 볼륨을 잃을 때를 대비하려면 `FOURLEAF_BACKUP_DIR` 로 다른 곳을 지정하세요.

백업에는 암호화 키가 들어 있지 않습니다. **키 파일은 따로 한 번 보관해 두세요.** 키가 다르면 되돌리기를 거부합니다.

## 로컬 통합 테스트

저장소 루트에서 `dotnet run --project Server/FourLeafServer.csproj -c Release -- --test`를 실행합니다. 클라이언트의 `DBInfo.pak`이 필요합니다. 테스트는 임시 SQLite DB와 루프백 임의 포트를 사용합니다. 실제 게임 계정은 변경하지 않습니다.

두 TCP 접속으로 채팅방 권한, 주사위 개인전과 팀전 재경기, 강연 평점과 세미나 보상을 검사합니다. 게임 화면과 Dice.dll 진행 동기화는 별도 PC 또는 가상 머신으로 확인해야 합니다.

GitHub에 올리면 [check.yml](../.github/workflows/check.yml)이 전체 빌드, `--test-basic`, 완성본 만들기를 확인합니다. 게임 파일은 저장소에 없으므로 `--test`는 각자 컴퓨터에서 합니다.

## 완성본 만들기

.NET이나 Docker 없이 압축만 풀어 켜는 `4LEAF-Server.zip`을 만듭니다(약 93MB, .NET 10 SDK 필요).

```powershell
powershell -ExecutionPolicy Bypass -File Server\package.ps1 -Out 4LEAF-Server.zip
```

- 관리 프로그램, 서버, 안내문([package-readme.txt](package-readme.txt)), .NET 사용 조건만 들어갑니다. 다른 파일이 섞이면 만들기를 멈춥니다. **게임 파일은 넣지 않습니다.**
- 관리 프로그램은 게임 폴더(`DBInfo.pak`이 있는 곳)를 먼저 찾아보고, 없으면 고르게 합니다.
- 계정 DB와 설정은 압축을 푼 폴더의 `Server`에 생깁니다. 새 완성본을 덮어써도 남습니다.

## Docker로 실행/테스트 (권장)
저장소 루트(`E:\4LEAF`)의 `DBInfo.pak`을 이미지에 넣으므로, 빌드 컨텍스트는 저장소 루트입니다. `Server` 폴더에서:
- 서버 실행: `docker compose up -d --build server` → Windows의 `127.0.0.1:33000`으로 열립니다(`servers.ini` 그대로 사용). 그 뒤 `4Leaf.exe` 실행.
- 패킷 로그: `docker compose logs -f server`
- 통합 셀프 테스트: `docker compose run --rm selftest`
- 중지: `docker compose down` (DB는 `fourleaf-data` 볼륨에 남습니다. 지우려면 `docker compose down -v`)
- Docker 엔진이 WSL 안에 있는 환경이면 `docker --context desktop-linux compose ...`처럼 context를 지정합니다.

환경 변수(로컬 실행 시에도 사용 가능): `FOURLEAF_BIND`(기본 127.0.0.1), `FOURLEAF_PORT`(기본 33000), `FOURLEAF_BACKUP_DIR`(백업 폴더), `FOURLEAF_BACKUP_KEEP`(남겨 둘 자동 백업 수, 0 이면 끔), `FOURLEAF_DB`(SQLite 파일), `FOURLEAF_CLIENT_DIR`(DBInfo.pak 폴더), `FOURLEAF_KEY_FILE`(DB 암호화 키 파일), `FOURLEAF_LOG_PACKETS`(0 이면 패킷 로그 끔), `FOURLEAF_LOG_KEEP`(로그 파일을 남겨 둘 날 수, 0 이면 파일을 만들지 않음). 전체 목록은 [ServerConfig.cs](ServerConfig.cs).
환경 변수가 없는 항목은 설정 파일 `server-settings.json`(관리 프로그램이 저장, 위치는 `FOURLEAF_SETTINGS` 로 변경)을 따르고, 그것도 없으면 기본값을 씁니다.

## 클라이언트 분석 자료
- [CLIENT_ANALYSIS.md](CLIENT_ANALYSIS.md): `4Leaf.exe`/`4Leaf.dll`/`Dice.dll` 정적 분석으로 유추한 기능·패킷 프로토콜 정리
- `tools/re/run.sh`: 정적 분석 도구(Docker, pefile+capstone). 예: `tools/re/run.sh 4Leaf.dll func 40031880`
- `tools/offscreen/`: 실제 `4Leaf.exe` 를 화면 밖에 두고 창 메시지로 조작·캡처하는 PowerShell 도구([사용법](tools/offscreen/README.md))
- [docs/protocol/](docs/protocol/): 영역별 상세 명세(MainFrame, 지역·사무실, 채팅마을, 상점, 강연·세미나홀, 주사위)
