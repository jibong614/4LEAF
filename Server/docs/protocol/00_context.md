# 4LEAF 클라이언트 정적 분석 공용 컨텍스트

## 목표
2002년 한국 온라인 게임 "4LEAF(포립)" 클라이언트(`E:\4LEAF\4Leaf.exe` + `4Leaf.dll` 등)를 정적 분석해서,
로컬 에뮬레이터 서버(`E:\4LEAF\Server\Program.cs`, .NET)가 구현해야 할 패킷 프로토콜과 기능을 유추한다.
**게임 폴더(E:\4LEAF, Server 제외) 파일은 수정하지 않는다** (읽기만). 결과는 이 폴더(`Server/docs/protocol/`)의 영역별 문서에 정리했다.

## 분석 도구 (Docker, Linux 엔진)
분석 결과 캐시: `Server/tools/re/.cache` (컨테이너 안에서는 `/work`)
게임 폴더는 컨테이너 안에서 `/game` (읽기 전용).
Git Bash에서 실행: `DOCKER_CONTEXT=desktop-linux Server/tools/re/run.sh <dll> <cmd> ...` (Dice.dll은 먼저 `run.sh unpack-dice`)
- `<dll>`: `4Leaf.dll` (기본 /game 기준) 또는 `/work/Dice_unpacked.dll` (UPX 해제본, base 0x41000000)
- `func <addr> [maxins] [endaddr]` : 함수 디스어셈블 (문자열/임포트 주석, switch 점프테이블 case 전개)
- `range <lo> <hi>` : 주소 구간 디스어셈블
- `xref <addr>...` : 해당 주소를 즉시값/변위로 참조하는 명령
- `callers <addr>...` : 직접 call/jmp 호출 위치
- `vcalls <hexoff> [lo hi] [nb]` : `call dword ptr [reg + off]` 간접 호출 위치와 직전 nb개 명령 (가상함수 송신 추적용)
- `calls <import부분문자열> [nb]` : 임포트 함수 호출 위치
- `strs [minlen]` : 문자열과 참조 함수
- `dump <addr>... <n>` : dword n개 덤프 (vtable 확인용)
출력이 길면 파일로 리다이렉트한 뒤 grep/sed로 보라. 컨테이너 1회 실행에 수 초 걸린다.
Docker 연결이 거부되면(`127.0.0.1:2375 refused`) 10초 정도 후 재시도.

## 이미 확인된 사실
### 프레이밍 (DNet.dll)
TCP 프레임: `[u16 channel][u16 payloadLen][payload]` (little endian, 클라→서버/서버→클라 동일)
- Ch0 제어: `[u16 cmd][u16 arg]` — 클라가 `cmd=1 OpenChannel(arg=ch)` 보내면 서버가 `cmd=2 OpenAck(arg=ch)`; `cmd=3 CloseChannel(arg=ch)`.
- Ch1 계정/로그인, Ch2 Agent 요청(`[u32 reqPtr][u32 op][경로 문자열]` → 서버가 Agent 이름 반환), Ch3 쪽지/친구찾기 등 (MainFrame 담당)
  - Ch1/Ch3 페이로드: `[u32 reqPtr][u32 op][data]`. reqPtr는 클라 요청 객체 포인터로 서버가 그대로 echo. 오류 응답은 `[reqPtr][u32 1][u32 errCode]`.
- Ch10: 현재 Agent(화면)의 메인 채널, Ch11: 서브 채널(채팅타운 로비/방 등). 페이로드 `[u32 op][data]`.
- 문자열 인코딩 CP949, 대부분 NUL 종료.

### 송신 헬퍼 (Send = TChannel::Send 의 gather 형태)
- `TChannel::Send(buf1,len1[,buf2,len2...])` 는 버퍼들을 이어붙여 하나의 페이로드로 보냄.
- Region 계열 공용 송신: `40034C30 Send(op, buf, len)` → 페이로드 `[u32 op][buf]`. vtable slot 18 (`call [reg+0x48]`).
  호출 측은 보통 `push len; push buf; push op; mov ecx, this; call [edx+0x48]`.
- MainFrame 송신 헬퍼(vtable 400B10E4 의 slot 9..15): `400268C0, 40026900, 40026950, 400269B0, 40026A20, 40026A60, 40026B00, 40026BC0`
  → 페이로드 `[u32 reqPtr][u32 op][buf...]`, Ch1/Ch2/Ch3 중 하나.
- ChatTown 송신: vtable 400B1814 slot 17..20 = `400540B0(Ch?, 8B 헤더), 40054140, 40054110, 400540F0`.
- SpeechHall: `40060C30, 40060C70, 40060C90, 40060CC0`; SeminarHall: `4006EA50, 4006EA90, 4006EAB0, 4006EAE0`; D1Win: `400A8910, 400A8930, 400A8950, 400A8980, 400A89C0`.
- 상점: DressShop `4007C250,4007C4C0..4007C550`, DressShop2 `40082CF0,40082F60..40082FF0`, Accessory `400894A0..40089580`, HairShop `4008F610..4008F6F0`, CardShop `40094750..40094830`.

### Agent 팩토리 (0x40003EC0): 서버가 Ch2로 돌려준 Agent 이름 → 생성자
| Agent 이름 | 생성자 | 기본 vtable | 비고 |
|---|---|---|---|
| WorldMap | 4002E2F0 | 400B1238 | OnReceived 4002E430 (slot10) |
| ChatRegion, ChatRegion2, KnightsRegion | 4002FA20 | 400B1284 | DChatRegion, OnMainMessage(slot17) 4002FA70 |
| MainStreet | 40031830 | 400B12D8 | slot17 40031880 |
| EventHall | 400337E0 | 400B132C | slot17 40033830, slot11 40033F80 |
| SeminarHall | 4006E6E0 | 400B1B40 | OnReceived 4006E8E0 |
| SpeechHall | 400608D0 | 400B19EC | OnReceived 40060AC0 |
| DressShop | 4007A5E0 | 400B1C68 | slot17 4007A830, slot11 4007C220 |
| DressShop2 | 40081080 | 400B1CDC | slot17 400812D0, slot11 40082CC0 |
| AccessoryShop | 400878F0 | 400B1D50 | (DDressShop3) slot17 40087B20, slot11 40089470 |
| HairShop | 4008DB70 | 400B1DA4 | slot17 4008DDA0, slot11 4008F5E0 |
| CardShop | 40092D50 | 400B1DF8 | slot17 40092F40, slot11 40094720 |
| Office | 40074FD0 | 400B1BD8 | slot17 40075100, slot11 40075C90 |
| D1Region | 4009F3B0 | 400B1F00 | slot17 4009F550 |
| CT_*(16개), KT_*(6개) | 40053B20 | 400B1814 | DChatTown, OnReceived 40053F20 |
| D1_<이름>_<1..4> (28개) | 400A8540 | 400B1FB4 | D1Win, OnReceived 400A86B0 |
Region 계열 공통 기반(DRegion): OnReceived 40034B50 (slot10) → Ch10이면 slot17 OnMainMessage 호출로 추정. 기반 코드 구간 0x40034A00~0x40036700.
MainFrame: vtable 400B10E4, OnReceived 40027580 (Ch1/2/3 처리), 코드 대략 0x40026000~0x4002E2E0.
대략적 코드 구간: ChatTownRoom(ChatRoom) 0x40036700~0x40041900, ChatTownMap 0x40041900~0x40053B00, ChatTown 0x40053B10~0x40054610,
0x40054610~0x400608C0 (SpeechMap/SpeechRoom 추정, vtable 400B18A0/400B18F8/400B1988), SpeechHall 0x400608C0~0x400611A0,
0x400611A0~0x4006E6D0 (SeminarRoom/SeminarMap 추정, vtable 400B1A7C/400B1AD8), SeminarHall 0x4006E6D0~0x40074FC0,
Office 0x40074FC0~0x4007A5D0, DressShop ~0x40081070, DressShop2 ~0x400878E0, Accessory ~0x4008DB60, HairShop ~0x40092D40, CardShop ~0x40097CC0,
D1Lobby/D1CreateRoomDialog 0x40097CC0~0x4009F3A0, D1Region 0x4009F3A0~0x400A15B0, D1WaitRoom 0x400A15B0~0x400A8530, D1Win 0x400A8530~.

### .pak 형식
TOC 전체 XOR 0xFF: `[u32 count]` + count×`[char name[20]][u32 start][u32 end]`, 데이터는 `4+count*28` 오프셋부터.
DBInfo.pak: BodyImage.Dat, CSItemInfo.Dat(카드, 96B 레코드), DressImage.Dat, DSItemInfo.Dat(의상, 60B 레코드), ExpImage.Dat, HairImage.Dat, Str.Dat.

## 문서 읽는 법
- 영역별 문서: `mainframe.md`(로그인·Ch1/Ch3·마법가방), `region_office.md`(월드맵·거리·이벤트홀·사무실·채팅/주사위 지역),
  `shops.md`(상점 5종·DSItemInfo/CSItemInfo), `speech_seminar.md`(강연홀·세미나홀), `dice.md`(주사위의 잔영 로비·대기실·게임).
- **[확실]** 은 코드로 직접 확인한 것, **[추정]** 은 정황 근거다.
- 각 문서 끝의 "Program.cs 와의 불일치" 목록은 분석 당시(이번 작업 전) 서버 기준이다. 반영 현황은 `Server/CLIENT_ANALYSIS.md` 를 본다.
