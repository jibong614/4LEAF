# 화면 밖 실클라 조작 도구

실제 `4Leaf.exe` 창을 화면 밖(-10000, 100)으로 옮겨 둔 채 창 메시지로 조작하고 `PrintWindow` 로 캡처한다.
사용자의 화면과 마우스를 쓰지 않으므로 다른 작업과 동시에 실클라 시험을 할 수 있다. Windows 전용(PowerShell 7).

| 파일 | 하는 일 |
|---|---|
| `winctl.ps1` | 창 목록·이동·캡처, 클릭·더블클릭·끌기·키 입력 |
| `offscreen_login.ps1` | `4Leaf.exe` 실행 → 소리 잠금 수정 → 창 숨기기 → 시드 테스트 계정으로 로그인 → 아바타 선택 → 월드맵. `-Visible` 이면 창을 숨기지 않고 제자리(560, 216)에 둔다. `-NoSoundFix` 이면 소리 잠금 수정을 건너뛴다 |
| `fix_sound_lock.ps1` | 실행 중인 4Leaf 의 Rare.dll 소리 잠금 문제를 메모리에서만 고친다(아래 "소리 잠금"). 여러 번 불러도 한 번만 고친다 |

### 소리 잠금 (처음 쓰는 효과음마다 몇 초~수십 초 멈춤)

증상: 로그인 버튼, 로그인 뒤 처음 누르는 OUT 의 "종료 하겠습니까?" 창, 마을 나가기 등이 3~16초 늦게 반응한다. 같은 소리는 캐시되므로 두 번째부터는 빠르다.
원인: Rare.dll 소리 스레드(10018B30)가 임계 구역을 쥔 채 `Sleep(50)`(Rare+0x18DDE) 하고, 놓자마자 다시 잡는다.
메인 스레드가 새 효과음을 열 때(`Rare_OpenSound` → 10018E14 `EnterCriticalSection`) 그 틈을 잡지 못해 기다린다(Vista 이후 임계 구역은 공정하지 않다).
`fix_sound_lock.ps1` 은 그 8바이트를 작은 코드로의 `call` 로 바꿔 "놓고 → 잠자고 → 다시 잡는" 순서로 만든다. 파일은 건드리지 않으므로 클라를 다시 켜면 다시 적용해야 한다.
적용 뒤 첫 OUT 확인 창 0.2~0.9초(전 3.5~15.8초). CPU 한 개 고정이나 메인 스레드 우선순위로는 충분히 줄지 않았다.

## 쓰는 법

서버를 먼저 띄운다(`Server/` 에서 `docker compose up -d --build server`).

```powershell
pwsh Server/tools/offscreen/offscreen_login.ps1            # 창을 화면 밖으로
pwsh Server/tools/offscreen/offscreen_login.ps1 -Visible   # 창을 화면에 둔 채
```

4Leaf 는 셸 실행으로 띄우므로 이 스크립트를 파이프나 작업(Job)으로 불러도 끝까지 돌아온다.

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
| `type TEXT` | 문자 입력. 마지막으로 누른 창으로 간다. 한글은 칸에 따라 버려진다. 앞뒤 공백은 지워진다 |
| `typeime TEXT` | 한글을 IME 조합 메시지(0x10D → 0x10F 조합 중·완성 → 0x10E)로 입력. 가입 양식과 채팅칸처럼 `type` 의 한글이 안 들어가는 Lime 입력칸용. 영문·공백도 섞을 수 있으니 `typeime /설정 10:00-22:00` 처럼 한 번에 넣는다(`type` 과 나누면 순서가 바뀔 수 있다) |
| `key VK` | 가상 키(16진). 엔터는 `key 0D` |
| `wait MS` | 기다리기 |
| `waitfor CLASS [MS]` | 대상 창 아래에 그 클래스의 자식 창이 보일 때까지 기다린 뒤 1초 더 쉰다(기본 30000 ms, 넘으면 오류). 예 `waitfor DChatTownMap`, `waitfor DChatRegion` |

좌표는 `shot` 그림 좌표(창 테두리 포함)다. 그 점 아래의 보이는 자식 창을 찾아 그 창의 클라이언트 좌표로 바꿔 보낸다.

## 알아 둘 점

- **마우스 이탈 메시지.** 실제 커서가 창 밖에 있으므로 Windows 가 곧바로 `WM_MOUSELEAVE`(0x2A3)를 넣는다. Lime 은 이것을 0x701 로 바꿔 마우스를 올린 상태(거리 건물 번호 +0x1F0 등)를 지운다. 그래서 `click`·`sdbl`·`drag` 는 메시지를 `SendNotifyMessage` 로 한꺼번에 넣는다. 보낸(sent) 메시지는 게시(posted) 메시지보다 먼저 처리되므로 이탈 메시지가 사이에 끼지 않는다.
- **한글 입력.** 클라는 CP949 창이다. 한 바이트 문자는 `WM_CHAR`, 한글은 `WM_IME_CHAR`(선행 바이트 << 8 | 후행 바이트)로 보낸다. 유니코드 `WM_CHAR` 로 보내면 깨진다.
- **기다리기.** 화면이 다 뜨기 전에 누르면 엉뚱한 곳에 들어간다(월드맵을 너무 빨리 누르면 채팅 지역, 거리를 끌기 전에 누르면 사무실). 에이전트 이동 뒤에는 고정 대기보다 `waitfor` 로 다음 화면의 창 클래스를 기다린다. 채팅 마을은 `waitfor DChatTownMap; wait 2000` 뒤에 나가기를 눌러야 곧바로 지역 화면으로 돌아간다(마을이 다 뜨기 전에 누르면 지역 요청이 수십 초 늦게 나가고, 그 사이 누른 더블클릭은 메인 창으로 가서 `/WorldMap` 요청이 된다).
- **단일 실행.** `4Leaf.exe` 는 한 PC 에 하나만 뜬다. 서버를 다시 올리면 클라가 끊겨 종료되므로 `offscreen_login.ps1` 을 다시 실행한다.
- **오류 상자.** 서버 오류 응답의 문구는 모달 `DMsgBox` 로 뜬다. 메인 창을 화면 밖에 두어도 이 상자는 **사용자 화면 왼쪽**에 나타나고, 열려 있는 동안 게임 화면 입력이 먹지 않는다. `use DMsgBox; click 100 95` 로 닫는다.
- **가입 양식 한글.** Lime `LEdit` 은 `WM_IME_CHAR` 를 버리고(100148D0) `WM_IME_COMPOSITION`(10014440, wParam = CP949 두 바이트, lParam 0x800 = 완성)만 받는다. 이런 칸에는 `typeime` 를 쓴다.
- **웹 링크.** 월드맵 m4Leaf, 사무실 공지·자유 게시판은 웹 링크(ShellExecute)라 누르지 않는다.

## 자주 쓰는 좌표 (메인 창 기준)

| 화면 | 동작 | 명령 |
|---|---|---|
| 툴바 | 월드맵(상공으로) | `click 505 40` |
| 월드맵 | 켈티카의 거리 | `sdbl 370 135` |
| 거리 | 오른쪽 건물 보이기 | `drag 150 200 700 200` |
| 거리(끈 뒤) | 이벤트홀 | `sdbl 438 250` |
| 거리 | 댄디캣 모던(DressShop2) | `drag 700 200 150 200; wait 1000; drag 700 200 150 200; wait 1500; sdbl 290 330` |
| 채팅 지역 | 마을(북쪽 첫 마을) → 기본 방 | `sdbl 155 160; waitfor DChatTownMap; wait 2000` → 집 `sdbl 330 280` |
| 채팅방 | 제자리 회전 / 자기 메뉴 | 자기 아바타 `click X Y` / `hover X Y; rclick X Y` |
| 거리·상점·홀·채팅 마을 | 나가기 | `click 752 460` |
| 이벤트홀 | 강연홀 / 세미나홀 | `sdbl 205 220` / `sdbl 570 220` |
| 강연홀 로비 | 1관 | `sdbl 178 239` |
| 강연실 | 예약하기·취소하기 / 나가기 | `click 680 434` / `click 757 457` |
| 강연실 | 채팅 입력 | `click 250 573; typeime 안녕; key 0D`(지도·홀 로비의 채팅칸도 같은 자리) |
| 세미나 대기실 | 입장 | `click 530 185` |
| 세미나장 | EXIT | `click 752 577` |
| 예약 주제 창(`DTitleDialog`) | 입력 / 예약 | `click 100 56; type 주제` / `click 77 80` |
