# 화면 밖 실클라 조작 도구

실제 `4Leaf.exe` 창을 화면 밖(-10000, 100)으로 옮겨 둔 채 창 메시지로 조작하고 `PrintWindow` 로 캡처한다.
사용자의 화면과 마우스를 쓰지 않으므로 다른 작업과 동시에 실클라 시험을 할 수 있다. Windows 전용(PowerShell 7).

| 파일 | 하는 일 |
|---|---|
| `winctl.ps1` | 창 목록·이동·캡처, 클릭·더블클릭·끌기·키 입력 |
| `offscreen_login.ps1` | `4Leaf.exe` 실행 → 창 숨기기 → 시드 테스트 계정으로 로그인 → 아바타 선택 → 월드맵 |

## 쓰는 법

서버를 먼저 띄운다(`Server/` 에서 `docker compose up -d --build server`).

```powershell
pwsh Server/tools/offscreen/offscreen_login.ps1
```

```powershell
pwsh Server/tools/offscreen/winctl.ps1 "use DMainFrame; sdbl 370 135; wait 9000; shot C:\temp\street.png"
```

여러 명령은 `;` 로 이어 한 번에 준다. 명령마다 결과 한 줄을 출력한다.

| 명령 | 설명 |
|---|---|
| `wins` | 4Leaf 프로세스의 보이는 최상위 창(클래스, 위치, 크기) |
| `use CLASS` | 이후 명령의 대상 창(기본 `DMainFrame`). 예 `DLoginDialog`, `DAvatarDialog`, `DTitleDialog` |
| `hideall` | 보이는 창을 모두 화면 밖으로. 대화상자가 새로 뜨면 다시 부른다 |
| `move X Y` | 대상 창을 화면 좌표 (X, Y) 로. 되돌릴 때 `move 560 216` |
| `info` | 대상 창과 자식 창 목록 |
| `shot PATH` | 대상 창을 PNG 로 캡처 |
| `click X Y` | 이동 → 누름 → 뗌 |
| `sdbl X Y` | 더블클릭(몰아 넣기). **더블클릭은 이것을 쓴다** |
| `dbl X Y` | 더블클릭(게시 메시지). 이탈 메시지가 끼면 무시되어 남겨만 둔 것 |
| `rclick X Y`, `hover X Y` | 우클릭, 마우스 올리기 |
| `drag X1 Y1 X2 Y2` | 끌기(거리 좌우 이동) |
| `type TEXT` | 문자 입력. 한글 가능. 마지막으로 누른 창으로 간다 |
| `key VK` | 가상 키(16진). 엔터는 `key 0D` |
| `wait MS` | 기다리기 |

좌표는 `shot` 그림 좌표(창 테두리 포함)다. 그 점 아래의 보이는 자식 창을 찾아 그 창의 클라이언트 좌표로 바꿔 보낸다.

## 알아 둘 점

- **마우스 이탈 메시지.** 실제 커서가 창 밖에 있으므로 Windows 가 곧바로 `WM_MOUSELEAVE`(0x2A3)를 넣는다. Lime 은 이것을 0x701 로 바꿔 마우스를 올린 상태(거리 건물 번호 +0x1F0 등)를 지운다. 그래서 `click`·`sdbl`·`drag` 는 메시지를 `SendNotifyMessage` 로 한꺼번에 넣는다. 보낸(sent) 메시지는 게시(posted) 메시지보다 먼저 처리되므로 이탈 메시지가 사이에 끼지 않는다.
- **한글 입력.** 클라는 CP949 창이다. 한 바이트 문자는 `WM_CHAR`, 한글은 `WM_IME_CHAR`(선행 바이트 << 8 | 후행 바이트)로 보낸다. 유니코드 `WM_CHAR` 로 보내면 깨진다.
- **기다리기.** 화면이 다 뜨기 전에 누르면 엉뚱한 곳에 들어간다(월드맵을 너무 빨리 누르면 채팅 지역, 거리를 끌기 전에 누르면 사무실). 에이전트 이동 뒤에는 6~9초를 둔다.
- **단일 실행.** `4Leaf.exe` 는 한 PC 에 하나만 뜬다. 서버를 다시 올리면 클라가 끊겨 종료되므로 `offscreen_login.ps1` 을 다시 실행한다.
- **오류 상자.** 서버 오류 응답의 문구는 모달 `DMsgBox` 로 뜬다. 메인 창을 화면 밖에 두어도 이 상자는 **사용자 화면 왼쪽**에 나타나고, 열려 있는 동안 게임 화면 입력이 먹지 않는다. `use DMsgBox; click 100 95` 로 닫는다.
- **웹 링크.** 월드맵 m4Leaf, 사무실 공지·자유 게시판은 웹 링크(ShellExecute)라 누르지 않는다.

## 자주 쓰는 좌표 (메인 창 기준)

| 화면 | 동작 | 명령 |
|---|---|---|
| 툴바 | 월드맵(상공으로) | `click 505 40` |
| 월드맵 | 켈티카의 거리 | `sdbl 370 135` |
| 거리 | 오른쪽 건물 보이기 | `drag 150 200 700 200` |
| 거리(끈 뒤) | 이벤트홀 | `sdbl 438 250` |
| 거리·상점·홀 | 나가기 | `click 752 460` |
| 이벤트홀 | 강연홀 / 세미나홀 | `sdbl 205 220` / `sdbl 570 220` |
| 강연홀 로비 | 1관 | `sdbl 178 239` |
| 강연실 | 예약하기·취소하기 / 나가기 | `click 680 434` / `click 757 457` |
| 강연실 | 채팅 입력 | `click 250 573; type 안녕; key 0D` |
| 세미나 대기실 | 입장 | `click 530 185` |
| 세미나장 | EXIT | `click 752 577` |
| 예약 주제 창(`DTitleDialog`) | 입력 / 예약 | `click 100 56; type 주제` / `click 77 80` |
