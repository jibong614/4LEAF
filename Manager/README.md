# 4LEAF 서버 관리 (WPF)

서버를 창에서 켜고 끄고, 설정하고, 접속 상황을 보고 관리하는 Windows 프로그램입니다. `Start_4LEAF.bat` 대신 쓸 수 있습니다.

## 빌드와 실행

웹 설치기(`4LEAF-Setup.bat`)는 .NET 10 SDK 가 있으면 이 프로그램을 빌드하고 바탕화면에 **4LEAF 서버 관리** 바로가기를 만듭니다. 직접 빌드하려면:

```powershell
dotnet build Manager -c Release
.\Manager\bin\Release\net10.0-windows\4LEAF-Manager.exe
```

.NET 10 SDK 가 필요합니다. 프로그램은 위쪽 폴더로 올라가며 `Server\FourLeafServer.csproj` 를 찾으므로 4LEAF 폴더 안에 두어야 합니다.
[서버 시작] 을 누르면 서버 실행 파일이 없거나 소스가 더 새로울 때 먼저 빌드합니다.

## 화면

| 화면 | 내용 |
|---|---|
| 현황 | 접속자·채팅방·주사위 방·계정 수, 지역별 접속자, 서버 정보, 전체 공지 |
| 접속자 | 계정·아바타·위치·접속 시간·주소, 메시지 보내기, 접속 끊기 |
| 방 | 채팅방(제목 바꾸기, 비밀번호 풀기, 메시지), 주사위의 잔영 방, 강연홀·세미나홀 |
| 계정 | 계정·아바타 목록, 레벨·GP·FP 수정, 비밀번호 변경, 계정 삭제 |
| 로그 | 서버 로그(패킷 보기, 찾기, 파일로 저장) |
| 설정 | 접속 범위·포트·DB·클라이언트 폴더(다시 시작하면 적용), News·월드맵 공지·운영자·시작 포인트·패킷 로그(바로 적용) |

- **X 버튼**은 프로그램을 끄지 않고 작업 표시줄로 내립니다. 설정에서 알림 영역(시계 옆) 아이콘만 남기게 바꿀 수 있습니다. 끝낼 때는 왼쪽 아래 **프로그램 종료** 나 알림 영역 아이콘의 메뉴를 씁니다.
- 서버는 별도 프로세스입니다. 관리 프로그램만 끄고 서버는 켜 둘 수 있고, 다시 켜면 이어서 관리합니다.

## 서버와의 연결

서버([Server/Admin.cs](../Server/Admin.cs))의 로컬 파이프 `FourLeafServer.Admin.{포트}` 로 JSON 한 줄씩 주고받습니다. 같은 Windows 사용자만 접속할 수 있고 네트워크 포트는 열지 않습니다.
자료형은 [Server/AdminModels.cs](../Server/AdminModels.cs) 를 함께 씁니다. 설정은 `Server\server-settings.json` 에 저장되어 배치 파일로 켠 서버에도 적용됩니다(git 에는 올리지 않음).

**Docker 로 켠 서버는 관리할 수 없습니다.** 같은 포트를 쓰므로 `Server` 폴더에서 `docker compose stop server` 로 끈 뒤 시작하세요.
Docker 서버의 계정은 볼륨 `fourleaf-data` 에, 여기서 켠 서버의 계정은 `Server\4leaf.db` 에 있어 서로 다릅니다.
