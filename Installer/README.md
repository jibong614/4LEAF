# 4LEAF 설치 프로그램 (WPF)

처음 쓰는 사람이 순서대로 버튼만 눌러 4LEAF 클라이언트를 설치하고 접속 패치까지 마칠 수 있게 하는 Windows 설치 프로그램입니다.
.NET Framework 4.8 로 만들어 Windows 10/11 에서 따로 런타임을 설치하지 않아도 실행됩니다(실행 파일 약 64KB).

## 진행 순서

| 단계 | 하는 일 |
|---|---|
| 1. 게임 클라이언트 설치 | archive.org 에 보존된 공식 설치본 [`4leaf.zip`](https://archive.org/details/4leaf)(v0.96d, 64,537,476 바이트)을 `%TEMP%\4LEAF-Installer` 에 내려받아 SHA1 을 확인하고, 압축을 풀어 `Setup.exe` 를 실행합니다. `C:\Program Files (x86)\4LEAF\4Leaf.exe` 가 생기면 자동으로 다음 단계로 넘어갑니다. 다른 곳에 설치했다면 **설치 폴더 직접 고르기** 로 `4Leaf.exe` 를 고릅니다. |
| 2. 패치하기 | 세 DLL의 버전과 패치 가능 여부를 먼저 검사합니다. 기존 `servers.ini` 는 `servers_old.ini` 로 보관하고 접속 서버 주소를 쓴 `servers.ini` 를 넣습니다. `WinCore.dll` 은 로컬 접속 패치, `4Leaf.dll` 은 캐릭터 이름 표시와 입력 지연 보정, `Lime.dll` 은 한글 IME 조합 보정 패치를 적용합니다. 각 원본 DLL은 `WinCore_old.dll`, `4Leaf_old.dll`, `Lime.dll.orig` 로 보관합니다. **주사위 게임 화면 보정**(기본으로 켜짐)을 고르면 공개 프로그램 [cnc-ddraw](https://github.com/FunkyFr3sh/cnc-ddraw) v7.1.0.0 을 GitHub 에서 내려받아 SHA256 을 확인하고, `ddraw.dll` 과 창 모드 설정(`windowed=true`, `maintas=true`, `hook=2`)을 넣은 `ddraw.ini` 를 게임 폴더에 넣습니다. |
| 3. 확인 | `4Leaf.exe`, `servers.ini` 내용, `WinCore.dll`·`4Leaf.dll`·`Lime.dll` 패치본의 SHA256, 세 DLL의 원본 백업 SHA256, 화면 보정을 골랐다면 `ddraw.dll`(SHA256)과 `ddraw.ini` 설정, 바탕화면 바로가기 **4Leaf Browser 시작** 을 확인합니다. 바로가기가 없으면 새로 만듭니다. 모두 맞으면 "설치 및 패치가 완료되었습니다." 를 띄웁니다. |

- 클라이언트 패치 원본 스크립트는 [Server/tools/client-patch](../Server/tools/client-patch/) 에 있습니다. DLL 수정본을 배포하지 않고, 해시가 확인된 사용자 PC의 파일에만 적용합니다. DLL이 없거나 지원하지 않는 버전이면 파일 변경 전에 중단합니다. 이미 패치된 경우에도 복구에 쓸 수 있는 원본이 필요합니다.
- 웹 설치기의 `WinCore.dll.orig`와 `4Leaf.dll.orig`도 원본으로 인정합니다. 웹 설치기에서도 Windows 설치기의 `_old.dll` 백업을 인식합니다. 게임을 종료하고 해당 패치 스크립트를 `-Restore`로 실행하면 원본을 복원할 수 있습니다.
- DLL은 한 파일씩 교체합니다. 디스크 오류 등으로 중간에 멈추면 진행 기록을 확인하고 문제를 해결한 뒤 **패치하기**를 다시 누르세요. 이미 적용된 파일은 건너뜁니다.
- 접속 서버 주소의 기본값은 [`InstallerCore.cs`](InstallerCore.cs) 의 `InstallerConfig.DefaultServerHost` 이고, 화면에서 바꿀 수 있습니다(IPv4). 클라이언트는 이 주소의 TCP 33000 으로 접속합니다.
- `C:\Program Files (x86)` 에 써야 하므로 Release 빌드는 실행할 때 관리자 권한을 요청합니다.

## 빌드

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
| `--no-shortcut` | 확인 단계에서 바탕화면 바로가기를 새로 만들지 않음 |
| `--selftest-patch <폴더> [주소]` | 창 없이 2·3단계만 실행하고 결과를 `<폴더>\installer-selftest.txt` 에 씀 (종료 코드 0 = 성공) |
| `--no-graphics-fix` | `--selftest-patch` 에서 화면 보정(cnc-ddraw)을 빼고 실행 |
