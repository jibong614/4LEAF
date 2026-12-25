<div align="center">

# 🍀 4LEAF Local Server Emulator

**추억 속 온라인 커뮤니티 게임 4LEAF(포립)를 다시 실행해 볼 수 있게 해 주는 비공식 에뮬레이터 서버**

<a href="https://jibong614.github.io/4LEAF/"><img src="https://img.shields.io/badge/%EC%B2%B4%ED%97%98%ED%95%B4%EB%B3%B4%EA%B8%B0-jibong614.github.io%2F4LEAF-2E7D32?style=for-the-badge&logo=githubpages&logoColor=white" alt="체험해보기" height="36"></a>

[![Platform](https://img.shields.io/badge/Client-Windows%2010%20%2F%2011-0078d4)](#-빠른-시작)
[![.NET](https://img.shields.io/badge/.NET-10.0-512bd4)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Docker](https://img.shields.io/badge/Docker-compose-2496ed)](Server/docker-compose.yml)
[![SQLite](https://img.shields.io/badge/DB-SQLite-003b57)](Server/GameRepository.cs)
[![Self Test](https://img.shields.io/badge/Self%20Test-passing-brightgreen)](Server/SelfTest.cs)

[🍀 체험해보기](https://jibong614.github.io/4LEAF/) · [🎮 소개](#-소개) · [📸 스크린샷](#-스크린샷) · [✨ 되살린 기능](#-되살린-기능) · [🚀 빠른 시작](#-빠른-시작) · [📁 저장소 구성](#-저장소-구성) · [❓ FAQ](#-자주-묻는-질문)

<br/>

<img src="docs/screenshots/worldmap.png" width="640" alt="월드맵">

</div>

> [!IMPORTANT]
> 이 저장소는 **4LEAF 게임 자체가 아닙니다.** 게임은 원 개발사의 작품이며, 여기 있는 것은 서비스가 끝난 게임의 클라이언트를
> 내 PC 에서 다시 켜 볼 수 있도록 **서버 쪽을 흉내 낸 에뮬레이터**입니다.
> 게임 클라이언트(`4Leaf.exe`, 각종 `.dll`·`.pak` 데이터)는 들어 있지 않습니다. 가지고 있는 클라이언트를 쓰거나, 설치 프로그램으로 archive.org 에 보존된 설치본을 받아 씁니다.
> 원 개발사·운영사와 아무 관계가 없는 개인 비영리 프로젝트입니다.

---

## 🎮 소개

서비스가 끝나 더는 접속할 수 없는 4LEAF 클라이언트는 실행해도 로그인 창에서 멈춥니다.
이 프로젝트는 클라이언트를 분석해 서버가 주고받던 패킷을 다시 만들고, 그 서버를 로컬(`127.0.0.1:33000`)에서 띄워
**로그인부터 월드맵, 채팅방, 상점, 주사위 게임까지** 혼자서도 돌아다녀 볼 수 있게 합니다.

- **서버**: .NET 10 + SQLite. 계정·아바타·가방·GP 가 DB 에 저장되어 껐다 켜도 남습니다.
- **Docker 한 줄 실행**: `docker compose up -d --build server` 로 서버를 띄우고 클라이언트를 켜면 끝입니다.
- **실제 클라이언트로 확인**: 화면마다 원본 `4Leaf.exe` 로 직접 접속해 동작을 확인하며 고쳐 왔습니다.
- **분석 기록 공개**: 클라이언트 정적 분석으로 알아낸 프로토콜을 [문서](Server/docs/protocol/)로 정리해 두었습니다.

## 📸 스크린샷

| 🔐 로그인 (서버가 보내는 News 문구) | 🗺️ 월드맵 |
| :---: | :---: |
| <img src="docs/screenshots/login.png" width="380" alt="로그인 창"> | <img src="docs/screenshots/worldmap.png" width="420" alt="월드맵"> |
| *가입·로그인·아바타 선택* | *지역별 접속 인원과 공지* |

| 💬 채팅방 | 👜 마법가방 |
| :---: | :---: |
| <img src="docs/screenshots/chatroom.png" width="420" alt="채팅방"> | <img src="docs/screenshots/satchel.png" width="380" alt="마법가방"> |
| *방 만들기·채팅·자리 이동·회전, 장착하면 모습이 바로 바뀜* | *35칸 가방, 장착/해제와 적용* |

## ✨ 되살린 기능

| 영역 | 동작하는 것 |
|---|---|
| 🔐 로그인·가입 | 입학 공지, ID 중복 확인, 회원 가입, 로그인, 중복 접속 시 강제 로그인, 아바타 만들기·선택, 로그인 창 News |
| 🗺️ 월드맵·지역 | 켈티카의 거리, 북/남 하이아칸(채팅), 레코드다블(기사단), 주사위의 잔영, 이벤트홀, 사무실 |
| 💬 채팅마을 | 22개 마을 지도, 방 만들기(집 모양·분위기·비밀번호), 입장, 채팅·이모티콘, 귓속말, 자리 이동·회전, 방장 설정·강퇴·금지, 마을 날씨(운영자 `/날씨` 명령) |
| 🛍️ 상점 | 드레스샵 2곳, 악세사리샵, 헤어샵, 카드샵 — 진열, 가격 문의, 구매, 중고 판매 |
| 👜 마법가방 | 35칸 가방, 장착 마스크, 장착 결과가 채팅방 모습에 반영 |
| 🎤 강연·세미나홀 | 강연 예약·시작·종료, 운영자 강퇴·운영 시간, 세미나 방장 기능(제목, 주인공, 조명, 전체 발언 금지, 보너스 GP) |
| 🎲 주사위의 잔영 | 로비, 대기실(팀·카드 덱·레디·옵션), 게임 시작과 인게임 중계, 결과와 GP 보상, 전적과 순위(`/전적`, `/순위`), 월간 순위 보상, 경험치와 레벨업(`/레벨`), 오늘의 임무(`/임무`), GP와 아이템 선물(`/송금`, `/아이템선물`), 쿠폰(`/쿠폰`), 기사단과 순위(`/기사단`, `/기사단순위`), 친구와 수신거부(`/친구`, `/수신거부`), 대기실 `/봇 추가`·`/봇 빼기`로 컴퓨터와 혼자 하기 |
| 📨 툴바 | 쪽지(E 카드, 접속하지 않은 사람에게는 다음 접속 때 전달), 친구 찾기, 사무실 회원 검색·내 정보 수정 |

자세한 진행 상황과 아직 확인하지 못한 기능은 [HANDOFF.md](Server/HANDOFF.md) 와 [CLIENT_ANALYSIS.md](Server/CLIENT_ANALYSIS.md) 에 있습니다.

---

## 🚀 빠른 시작

### 준비물
- Windows 10/11
- **4LEAF 클라이언트 폴더**(`4Leaf.exe`, `WinCore.dll`, `DBInfo.pak` 등이 있는 폴더). 없으면 1단계에서 설치합니다
- 서버 실행용으로 둘 중 하나: [Docker Desktop](https://www.docker.com/products/docker-desktop/) (권장) 또는 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### 1. 게임 설치와 패치
[**⬇ 4LEAF-Installer.exe**](https://github.com/jibong614/4LEAF/releases/latest/download/4LEAF-Installer.exe) 를 받아 실행하고 버튼을 순서대로 누릅니다.
archive.org 에 보존된 설치본(v0.96d, 약 62MB)을 받아 원본 설치 창을 띄우고, 설치가 끝나면 런처를 넣어 접속 패치를 합니다. 이미 게임이 있으면 **[설치 폴더 직접 고르기]** 로 그 폴더를 고릅니다.
서명이 없는 프로그램이라 "Windows의 PC 보호" 창이 뜰 수 있습니다. [릴리스 페이지](https://github.com/jibong614/4LEAF/releases/latest)의 SHA256 으로 확인하거나 [Installer/](Installer/README.md) 에서 직접 빌드할 수 있습니다.

### 2. 서버 설치
[**⬇ 4LEAF-Setup.bat**](https://jibong614.github.io/4LEAF/4LEAF-Setup.bat) 을 마우스 오른쪽 단추로 눌러 **[관리자 권한으로 실행]** 을 고릅니다.
또는 클라이언트 폴더에서 PowerShell 을 열고(`Program Files` 안이면 관리자 권한으로) 아래 한 줄을 붙여 넣습니다.

```powershell
$w=New-Object Net.WebClient;$w.Encoding=[Text.Encoding]::UTF8;iex $w.DownloadString('https://jibong614.github.io/4LEAF/install.ps1')
```

이 스크립트([docs/install.ps1](docs/install.ps1))가 하는 일:
1. 클라이언트 폴더를 찾고(현재 폴더 → `C:\4LEAF` → 폴더 선택 창), 이 저장소를 내려받아 `Server/`, `Manager/`, `Start_4LEAF.bat` 을 넣습니다. 게임이 `Program Files` 안에 있으면 `Server/`, `Manager/` 두 폴더에만 지금 사용자의 쓰기 권한을 줍니다.
2. **런처**([4Leaf.Launcher.exe](Launcher/README.md))를 빌드해 넣고 실행합니다. 런처는 접속 서버(`servers.ini`)를 맞추고 `WinCore.dll`(접속), `4Leaf.dll`(닉네임·입력 지연·News 팝업), `Lime.dll`(한글 입력 취소 오류)을 보정합니다. 원본은 `.orig` 로 보관합니다. 주사위 게임 화면 보정으로 공개 프로그램 [cnc-ddraw](https://github.com/FunkyFr3sh/cnc-ddraw) v7.1.0.0 도 내려받아(SHA256 확인) 넣습니다. 화면 보정을 빼려면 환경 변수 `FOURLEAF_NOGRAPHICSFIX=1`.
3. Docker 가 켜져 있으면 서버 컨테이너를 띄우고, 없으면 .NET 10 SDK 로 빌드합니다.
4. .NET 10 SDK 가 있으면 [서버 관리 프로그램](Manager/README.md)을 빌드합니다. 건너뛰려면 환경 변수 `FOURLEAF_NOMANAGER=1`.
5. 바탕화면에 **4LEAF (로컬 서버)** 와 **4LEAF 서버 관리**(빌드했을 때) 바로가기를 만듭니다. `4Leaf.exe` 를 가리키던 바로가기는 런처를 실행하도록 바꿉니다.

이 저장소와 릴리스에는 게임 파일도, 수정된 `WinCore.dll` 도 없습니다.

<details>
<summary><b>직접 설치하기 (설치기 없이)</b></summary>

1. 이 저장소의 `Server/`, `Manager/`, `Launcher/`, `servers.ini`, `Start_4LEAF.bat` 을 클라이언트 폴더에 복사합니다(원래 `servers.ini` 는 따로 보관).
2. 게임을 종료한 뒤 클라이언트 폴더에서 런처를 만듭니다. 패치는 런처를 처음 켤 때 적용됩니다.
   ```powershell
   powershell -ExecutionPolicy Bypass -File Launcher\build.ps1 -Out 4Leaf.Launcher.exe
   ```
3. 서버 켜기:
   ```powershell
   cd Server
   docker compose up -d --build server
   ```
   Docker 없이 실행하려면 `Server` 폴더에서 `dotnet build -c Release` 로 빌드한 뒤 `Start_4LEAF.bat` 을 실행하면 서버와 클라이언트를 함께 띄웁니다.
</details>

서버는 `127.0.0.1:33000` 에서 기다리고, Docker 로 띄우면 계정·아바타는 볼륨 `fourleaf-data` 에 저장됩니다.

### 3. 게임 실행
바탕화면의 **4LEAF (로컬 서버)**(또는 `Start_4LEAF.bat`, `4Leaf.Launcher.exe`)를 실행하고 **가입** 버튼으로 계정을 만들면 됩니다.
[런처](Launcher/README.md)는 켤 때마다 GitHub 에서 업데이트와 접속 서버 주소를 확인하고, 새로 할 일이 있을 때만 적용한 뒤 게임을 켭니다. 인터넷에 연결되지 않아도 게임은 켜집니다.
시험용 계정 `test` 도 처음부터 들어 있습니다(비밀번호는 [Program.cs](Server/Program.cs) 의 `CreateAccount("test", …)` 줄). 다른 PC 에서도 접속하게 열었다면 이 비밀번호부터 바꾸거나 계정을 지우세요.

### 4. 서버를 창에서 관리하기 (선택)
배치 파일 대신 WPF 관리 프로그램([Manager/](Manager/README.md))으로 서버를 켜고 끄고, 설정하고, 접속자·방·계정을 관리할 수 있습니다(.NET 10 SDK 필요).
설치기로 설치했다면 바탕화면의 **4LEAF 서버 관리** 로 켭니다. 직접 빌드하려면:

```powershell
dotnet build Manager -c Release
.\Manager\bin\Release\net10.0-windows\4LEAF-Manager.exe
```

Visual Studio 2026 에서는 [4LEAF.slnx](4LEAF.slnx) 를 열고, 시작 단추 옆 목록에서 **서버 + 관리 프로그램**, **관리 프로그램만**, **서버만** 가운데 하나를 골라 F5 를 누릅니다. 게임 런처(`Launcher`)와 설치 프로그램(`FourLeafInstaller`)도 이 솔루션에 들어 있습니다.

Docker 로 켠 서버는 관리할 수 없으므로 먼저 `Server` 폴더에서 `docker compose stop server` 로 끕니다. Docker 서버와 계정 DB 가 서로 다릅니다.

### 4. 되돌리기
게임 폴더에서 실행합니다. DLL, `servers.ini`, 바탕화면 바로가기를 원래대로 되돌립니다. 다시 런처를 켜면 다시 적용됩니다.

```powershell
.\4Leaf.Launcher.exe --restore
```

### 자주 쓰는 명령
| 할 일 | 명령 (`Server` 폴더에서) |
|---|---|
| 패킷 로그 보기 | `docker compose logs -f server` |
| 서버 자체 시험 | `docker compose run --rm selftest` |
| 서버 끄기 | `docker compose down` (데이터까지 지우려면 `down -v`) |
| 로그인 창 News 문구 바꾸기 | 매니저의 설정 → 공지 → 로그인 창 News. 패치한 클라이언트에서 News 글자나 요약을 누르면 4Leaf의 Information 창이 열린다. Docker에서는 `FOURLEAF_NEWS`로도 설정할 수 있다(줄바꿈은 `\n`). |

---

## 📁 저장소 구성

```
4LEAF/
├─ Server/                   에뮬레이터 서버 (.NET 10, SQLite)
│  ├─ Program.cs …           채널별 패킷 처리 (로그인·지역·채팅마을·상점·홀·주사위)
│  ├─ SelfTest*.cs           TCP 로 실제 패킷을 주고받는 통합 자체 시험
│  ├─ docs/protocol/         영역별 프로토콜 명세
│  ├─ tools/re/              클라이언트 정적 분석 도구 (Docker, pefile + capstone)
│  ├─ tools/offscreen/       실제 클라이언트를 창 메시지로 조작·캡처하는 도구
│  ├─ tools/client-patch/    주사위 화면 보정(cnc-ddraw)을 따로 넣고 빼는 도구
│  ├─ CLIENT_ANALYSIS.md     클라이언트 분석 요약과 실클라 확인 기록
│  └─ HANDOFF.md             작업 기록과 다음 할 일
├─ docs/                     소개 페이지(GitHub Pages), 설치기(install.ps1, 4LEAF-Setup.bat), 스크린샷
├─ Launcher/                 게임 런처 (업데이트·DLL 패치·servers.ini·소리 수정 → 4Leaf.exe 실행)
├─ Installer/                WPF 설치 프로그램 (클라이언트 내려받기·설치 → 런처 넣기 → 확인)
├─ Manager/                  WPF 서버 관리 프로그램 (시작·중지, 설정, 접속자·방·계정 관리)
├─ 4LEAF.slnx                서버·관리 프로그램·런처·설치 프로그램 솔루션 (시작 프로필은 4LEAF.slnLaunch)
├─ servers.ini               접속 주소 (127.0.0.1)
└─ Start_4LEAF.bat           서버 확인 후 클라이언트 실행
```

서버 내부 구조와 지원 범위는 [Server/README.md](Server/README.md) 에 더 자세히 있습니다.

---

## ❓ 자주 묻는 질문

<details>
<summary><b>게임 파일은 어디서 받나요?</b></summary>

이 저장소는 게임 클라이언트를 배포하지 않습니다. 예전에 설치해 두었던 클라이언트처럼 직접 가지고 있는 파일을 사용해 주세요.
</details>

<details>
<summary><b>WinCore.dll 패치는 무엇을 바꾸나요?</b></summary>

클라이언트가 접속할 서버를 정하는 부분 두 곳에 짧은 코드를 덧붙여 `servers.ini` 의 로컬 주소로 접속하게 합니다.
바뀌는 바이트는 런처의 [updates.json](Launcher/updates.json)에 모두 적혀 있고, 설명은 [PATCHES.md](Launcher/PATCHES.md)에 있습니다.
알려진 원본(2003-01-21 판, 73,778 바이트)과 해시가 같을 때만 적용합니다. 다른 판이면 아무것도 바꾸지 않습니다.
</details>

<details>
<summary><b>버튼을 눌러도 몇 초씩 늦게 반응하거나, 화면을 옮길 때 가끔 게임이 꺼져요</b></summary>

로그인, OUT, 마을 나가기 등이 늦는 것은 원본 클라이언트의 소리 처리 스레드가 잠금을 오래 쥐고 있기 때문입니다(처음 듣는 효과음마다 멈춤).
배경음악이 바뀔 때 가끔 꺼지는 것은 재생 중인 음악을 잠그지 않고 지우기 때문입니다.
[런처](Launcher/README.md)로 게임을 켜면 두 문제를 자동으로 막습니다. `4Leaf.exe` 를 직접 켰다면 `pwsh Server/tools/offscreen/fix_sound_lock.ps1` 을 실행하세요.
두 방법 모두 실행 중인 클라이언트의 메모리만 고치고 게임 파일은 바꾸지 않습니다. 자세한 원인은 [도구 설명](Server/tools/offscreen/README.md#소리-잠금-처음-쓰는-효과음마다-몇-초수십-초-멈춤)에 있습니다.
</details>

<details>
<summary><b>주사위 게임 화면 색이 깨지거나 "Can't recognize color depth" 창이 떠요</b></summary>

주사위 게임 화면(`Dice.dll`)은 800×600, 16비트 색 전체 화면을 요구합니다. 요즘 Windows 에서는 이 화면 모드로 바꾸지 못해 오류 창이 뜨고 색이 깨진 채 진행됩니다.
공개 DirectDraw 대체 프로그램 [cnc-ddraw](https://github.com/FunkyFr3sh/cnc-ddraw/releases)(v7.1.0.0 에서 확인)의 `ddraw.dll` 과 `ddraw.ini` 를 게임 폴더(`4Leaf.exe` 옆)에 넣으면 창 모드로 제 색이 나옵니다.
`ddraw.ini` 의 `[ddraw]` 부분에서 아래 세 값을 바꿉니다. `hook=2` 가 꼭 필요합니다(압축된 `Dice.dll` 이 창 위치를 직접 계산해서, 기본값 `hook=4` 로는 그림이 창 오른쪽 아래로 밀려 그려집니다).

```ini
windowed=true
maintas=true
hook=2
```

런처가 처음 한 번 자동으로 넣습니다. 따로 넣거나 빼려면:

```powershell
powershell -ExecutionPolicy Bypass -File Server\tools\client-patch\Install-CncDdraw.ps1
powershell -ExecutionPolicy Bypass -File Server\tools\client-patch\Install-CncDdraw.ps1 -Restore
```
</details>

<details>
<summary><b>주사위 게임을 혼자 할 수 있나요?</b></summary>

방을 만든 뒤 대기실 채팅에 `/봇 추가` 를 치면 빈 자리에 컴퓨터 참가자("컴퓨터1" 등)가 준비 상태로 들어옵니다. `/봇 빼기` 로 마지막에 넣은 봇을 뺍니다(방장만).
봇은 자기 차례에 자동으로 굴리고 고릅니다. 아이템(손패 카드)은 쓰지 않습니다. 시작하려면 방장도 말 카드를 하나 골라야 합니다.
</details>

<details>
<summary><b>여러 명이 함께 할 수 있나요?</b></summary>

서버는 여러 접속을 받도록 만들어져 있고 자체 시험에서 2인 동시 접속(채팅마을, 주사위 게임)을 검사합니다.
다만 실제 클라이언트 두 대로 함께 해 본 확인은 아직 부족합니다. 같은 PC 에서는 클라이언트를 하나만 켤 수 있습니다.
</details>

<details>
<summary><b>비밀번호와 개인정보는 어떻게 저장되나요?</b></summary>

비밀번호는 되돌릴 수 없는 해시로, 실명·힌트·프로필·쪽지 내용은 암호화해서 저장합니다.
암호화 키는 DB 와 따로 `%USERPROFILE%\.4leaf\db.key` 에 있습니다(Docker 는 볼륨 안의 `4leaf.key`). 백업하거나 다른 PC 로 옮길 때는 **DB 와 키를 함께** 옮겨야 합니다.
예전 버전에서 쓰던 DB 는 새 서버를 처음 켤 때 자동으로 바뀌고 되돌릴 수 없습니다. 자세한 내용은 [보안 문서](Server/docs/SECURITY.md)에 있습니다.
</details>

<details>
<summary><b>인터넷으로 친구와 함께 해도 안전한가요?</b></summary>

클라이언트가 ID 와 비밀번호를 암호화하지 않고 보내므로 포트를 직접 여는 대신 VPN 을 쓰세요. 다른 곳에서 쓰는 비밀번호로는 가입하지 마세요.
클라이언트는 접속한 서버를 그대로 믿으므로, 모르는 사람의 서버에는 접속하지 않는 편이 안전합니다.
</details>

<details>
<summary><b>서버를 껐다 켜면 게임이 꺼져요</b></summary>

클라이언트는 서버 연결이 끊기면 스스로 종료합니다. 서버를 다시 띄운 뒤 클라이언트를 다시 실행해 주세요.
</details>

---

## ⚖️ 고지

- 4LEAF 와 게임 안의 이름·그림·데이터에 대한 모든 권리는 원 저작권자에게 있습니다. 이 프로젝트는 원 개발사·운영사와 관계가 없습니다.
- 이 저장소에는 직접 작성한 서버 코드·문서·도구와 접속 설정(`servers.ini`)만 있고, 게임 파일은 없습니다. `WinCore.dll` 은 사용자가 가진 원본에 패치 도구로 수정을 적용하며 수정본을 배포하지 않습니다. 스크린샷은 동작 설명을 위한 것입니다.
- 추억을 되살려 보는 개인 학습·보존 목적의 프로젝트이며, 상업적으로 이용하지 않습니다. 권리자의 요청이 있으면 내용을 내리겠습니다.
