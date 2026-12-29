# 4LEAF 설치 프로그램 (WPF)

처음 쓰는 사람이 순서대로 버튼만 눌러 4LEAF 클라이언트를 설치하고 접속 패치까지 마칠 수 있게 하는 Windows 설치 프로그램입니다.
.NET Framework 4.8 로 만들어 Windows 10/11 에서 따로 런타임을 설치하지 않아도 실행됩니다(실행 파일 약 130KB, 런처 포함).

## 진행 순서

| 단계 | 하는 일 |
|---|---|
| 1. 게임 설치 | archive.org 에 보존된 공식 설치본 [`4leaf.zip`](https://archive.org/details/4leaf)(v0.96d, 64,537,476 바이트)을 `%TEMP%\4LEAF-Installer` 에 내려받아 SHA1 을 확인하고, 압축을 풀어 `Setup.exe` 를 실행합니다. `C:\Program Files (x86)\4LEAF\4Leaf.exe` 가 생기면 자동으로 다음 단계로 넘어갑니다. 다른 곳에 설치했다면 **설치 폴더 직접 고르기** 로 `4Leaf.exe` 를 고릅니다. |
| 2. 런처 넣기 | 게임 폴더에 런처 `4Leaf.Launcher.exe` 를 넣고 `--install` 로 한 번 실행합니다. 패치는 모두 런처가 합니다. 런처가 접속 서버(`servers.ini`), 세 DLL 의 보정, **주사위 게임 화면 보정**(기본으로 켜짐)을 적용하고, 마지막에 바탕화면의 `4Leaf.exe` 바로가기를 런처로 바꿉니다. 바로가기가 없으면 **4Leaf Browser 시작** 을 만듭니다. 하는 일은 [런처 설명](../Launcher/README.md)에 있습니다. |
| 3. 확인 | 런처가 돌려준 결과(`servers.ini`, DLL 패치본과 원본 백업의 SHA256, 화면 보정, 바로가기)를 보여 줍니다. 모두 맞으면 "설치를 마쳤습니다." 를 띄웁니다. |

- 패치 표와 접속 서버 주소는 설치 프로그램에 없습니다. 런처의 [updates.json](../Launcher/updates.json) 과 저장소의 [servers.ini](../servers.ini) 를 씁니다. 설치할 때 GitHub 의 최신 것을 받고, 받지 못하면 런처에 들어 있는 것을 씁니다.
- 왼쪽의 로고와 무늬는 게임 폴더의 `MainFrame.pak` 에서 읽습니다([GameArt.cs](../Launcher/GameArt.cs), 런처와 함께 씀). 게임 그림은 저장소와 실행 파일에 넣지 않으므로, 게임을 설치하기 전에는 색과 글자만 보입니다.
- 게임 폴더에 더 새 런처가 있으면 덮어쓰지 않습니다.
- `C:\Program Files (x86)` 에 써야 하므로 Release 빌드는 실행할 때 관리자 권한을 요청합니다.

## 빌드

Visual Studio 2026 에서 저장소 맨 위의 `4LEAF.slnx` 를 열고, 솔루션 탐색기에서 **FourLeafInstaller** 를 마우스 오른쪽 단추로 눌러 **빌드** 를 고릅니다. 런처도 함께 빌드해 실행 파일 안에 넣습니다. 명령줄에서는:

```powershell
cd Installer
dotnet build -c Release
# 결과: Installer\bin\Release\net48\4LEAF-Installer.exe
```

.NET SDK(8 이상)만 있으면 되고, .NET Framework 참조 어셈블리는 NuGet 패키지로 받습니다.

## 시험용 옵션 (Debug 빌드는 관리자 권한 없이 실행)

| 옵션 | 뜻 |
|---|---|
| `--gamedir <폴더>` | 설치 폴더를 바꿔서 실행 |
| `--no-shortcut` | 바탕화면 바로가기를 만들거나 바꾸지 않음 |
| `--selftest-patch <폴더>` | 창 없이 2·3단계만 실행하고 결과를 `<폴더>\installer-selftest.txt` 에 씀 (종료 코드 0 = 성공) |
| `--no-graphics-fix` | `--selftest-patch` 에서 화면 보정(cnc-ddraw)을 빼고 실행 |
