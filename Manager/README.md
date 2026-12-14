# 4LEAF 서버 관리 (WPF)

서버를 창에서 켜고 끄고, 설정하고, 접속 상황을 보고 관리하는 Windows 프로그램입니다. `Start_4LEAF.bat` 대신 쓸 수 있습니다.

## 빌드와 실행

웹 설치기(`4LEAF-Setup.bat`)는 .NET 10 SDK 가 있으면 이 프로그램을 빌드하고 바탕화면에 **4LEAF 서버 관리** 바로가기를 만듭니다. 직접 빌드하려면:

```powershell
dotnet build Manager -c Release
.\Manager\bin\Release\net10.0-windows\4LEAF-Manager.exe
```

서버와 함께 개발할 때는 Visual Studio 2026 에서 저장소 맨 위의 `4LEAF.slnx` 를 엽니다(명령줄은 `dotnet build 4LEAF.slnx`). 시작 프로필 **서버 + 관리 프로그램** 을 고르면 F5 로 둘 다 켜지고, 관리 프로그램이 그 서버에 연결됩니다.

.NET 10 SDK 가 필요합니다. 프로그램은 위쪽 폴더로 올라가며 `Server\FourLeafServer.csproj` 를 찾으므로 4LEAF 폴더 안에 두어야 합니다.
[서버 시작] 을 누르면 서버 실행 파일이 없거나 소스가 더 새로울 때 먼저 빌드합니다.

## 화면

**설정 → 관리 프로그램 → 테마** 에서 모양을 고르고 저장하면 바로 바뀝니다. 배치와 기능은 모두 같습니다.

| 테마 | 모양 |
|---|---|
| 4Leaf 테마 (처음 값) | 창, 단추, 아이콘, 지도, 캐릭터가 모두 4Leaf 클라이언트의 그림 |
| Simple 테마 (어둡게·밝게) | 그림 없이 Visual Studio·VS Code 처럼 수수한 모양. 월드맵 자리에는 지역별 접속자 표가 나옵니다 |

4Leaf 테마의 그림은 이 저장소에 없고, 게임 폴더의 `.pak` 파일에서 읽기만 합니다([Skin/SkinAssets.cs](Skin/SkinAssets.cs)).
설정의 게임 폴더나 4LEAF 폴더에서 그림을 읽지 못하면 Simple 테마로 열리고, 이유를 로그에 적습니다. 게임 폴더를 맞추고 저장하면 4Leaf 테마로 바뀝니다.

| 화면 | 내용 |
|---|---|
| 현황 | 접속자·채팅방·주사위 방·계정 수, 지역별 접속자, 서버 정보, 전체 공지 |
| 접속자 | 계정·아바타(4Leaf 테마에서는 캐릭터 그림)·위치·접속 시간·주소, 메시지 보내기, 접속 끊기 |
| 방 | 채팅방(마을을 누르면 그 마을만 보기, 제목 바꾸기, 비밀번호 풀기, 메시지), 주사위의 잔영 방, 강연홀·세미나홀 |
| 주사위 | 봇의 목표 소환 수치와 맵별 GP 보너스 설정 |
| 계정 | 계정·아바타 목록, 레벨·GP·FP 수정, 비밀번호 변경, 계정 삭제 |
| 로그 | 서버 로그(패킷 보기, 찾기, 파일로 저장) |
| 설정 | 접속 범위·포트·DB·클라이언트 폴더(다시 시작하면 적용), News·월드맵 공지·회원가입 안내·주사위의 잔영 공지·운영자·시작 포인트·패킷 로그(바로 적용) |

- **X 버튼**은 프로그램을 끄지 않고 작업 표시줄로 내립니다. 설정에서 알림 영역(시계 옆) 아이콘만 남기게 바꿀 수 있습니다. 끝낼 때는 오른쪽 아래 **EXIT 나가기**(Simple 테마는 **프로그램 종료**)나 알림 영역 아이콘의 메뉴를 씁니다.
- 서버는 별도 프로세스입니다. 관리 프로그램만 끄고 서버는 켜 둘 수 있고, 다시 켜면 이어서 관리합니다.

## 코드

동작은 [ManagerWindow.cs](ManagerWindow.cs), 배치는 [Skin/SkinWindow.xaml](Skin/SkinWindow.xaml) 한 곳에 있습니다. 화면에는 `ManagerWindow` 가 이름으로 찾는 부품이 모두 있어야 합니다.

테마는 모양만 정하는 사전입니다. [App.xaml.cs](App.xaml.cs) 가 고른 테마의 사전을 넣고 창을 새로 만들어 보던 내용을 넘깁니다.

- 4Leaf 테마: 게임 그림 + [Skin/SkinStyles.xaml](Skin/SkinStyles.xaml)
- Simple 테마: [Skin/SimpleDark.xaml](Skin/SimpleDark.xaml) 이나 [Skin/SimpleLight.xaml](Skin/SimpleLight.xaml) 의 색 + [Skin/SimpleStyles.xaml](Skin/SimpleStyles.xaml)

`SkinStyles.xaml` 과 `SimpleStyles.xaml` 은 같은 이름의 스타일을 모두 갖고 있어야 합니다. 한쪽에 새 이름을 만들면 다른 쪽에도 만듭니다.

## 서버와의 연결

서버([Server/Admin.cs](../Server/Admin.cs))의 로컬 파이프 `FourLeafServer.Admin.{포트}` 로 JSON 한 줄씩 주고받습니다. 같은 Windows 사용자만 접속할 수 있고 네트워크 포트는 열지 않습니다.
자료형은 [Server/AdminModels.cs](../Server/AdminModels.cs) 를 함께 씁니다. 설정은 `Server\server-settings.json` 에 저장되어 배치 파일로 켠 서버에도 적용됩니다(git 에는 올리지 않음).

**Docker 로 켠 서버는 관리할 수 없습니다.** 같은 포트를 쓰므로 `Server` 폴더에서 `docker compose stop server` 로 끈 뒤 시작하세요.
Docker 서버의 계정은 볼륨 `fourleaf-data` 에, 여기서 켠 서버의 계정은 `Server\4leaf.db` 에 있어 서로 다릅니다.
