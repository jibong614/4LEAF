# 4LEAF 런처

`4Leaf.exe` 대신 실행하는 프로그램입니다. 업데이트를 확인하고, 할 일이 있으면 적용한 뒤 게임을 켭니다. 할 일이 없으면 바로 켭니다.
C#(.NET Framework 4.8, WinForms)으로 만들어 Windows 10(1903 이상)과 11에서는 따로 설치할 것이 없습니다.

## 켤 때 하는 일

1. 이 저장소의 [`Launcher/updates.json`](updates.json) 과 [`servers.ini`](../servers.ini) 를 GitHub(`main`)에서 받습니다. 받지 못하면 런처에 들어 있는 목록을 쓰고 게임을 켭니다.
2. 새 런처가 있으면 자신을 바꾸고 다시 켭니다.
3. 게임 DLL(`WinCore.dll`, `4Leaf.dll`, `Lime.dll`)에 **아직 적용하지 않은 단계만** 적용합니다. 어디까지 했는지는 파일의 SHA256 으로 압니다.
4. `servers.ini` 를 GitHub 의 것과 똑같이 맞춥니다. 직접 고친 주소는 덮어씁니다.
5. 아직 넣지 않은 추가 파일(주사위 화면 보정 cnc-ddraw)을 받아 넣습니다. 한 번 넣은 뒤에는 사용자가 지우거나 바꿔도 다시 넣지 않습니다.
6. `4Leaf.exe` 를 켜고, 로그인 창이 뜨기 전에 소리 결함(멈춤, 튕김)을 메모리에서 고칩니다. `Rare.dll` 파일은 바꾸지 않습니다.

지키는 것:

- DLL 은 모두 고치거나 하나도 고치지 않습니다. 중간에 실패하면 앞의 것도 되돌립니다. 모르는 판이 하나라도 있으면 손대지 않고, 그대로 게임을 켤지 묻습니다.
- 원본은 `WinCore.dll.orig` 처럼 보관합니다. 예전 설치 도구의 `_old.dll`, `.bak` 백업도 원본과 해시가 같으면 씁니다.
- 게임 폴더에 쓸 권한이 없으면(`Program Files`) 할 일이 있을 때만 관리자 권한을 요청합니다.
- 이 폴더의 게임이 이미 켜져 있으면 업데이트하지 않습니다.

기록은 `%LOCALAPPDATA%\4LEAF-Launcher\launcher.log`, 상태는 게임 폴더의 `4Leaf.Launcher.ini` 에 있습니다.

## 업데이트 배포하기

파일을 고쳐 `main` 에 푸시하면, 사용자가 다음에 런처를 켤 때 적용됩니다. GitHub 이 새 내용을 내주기까지 몇 분 걸릴 수 있습니다.

**서버 주소**: `servers.ini` 를 고쳐 푸시합니다. 첫 줄은 주소의 개수, 그다음 줄부터 주소입니다.

**DLL 수정**: `updates.json` 에서

1. 해당 파일의 `patches` **맨 뒤에** 새 단계를 더합니다. 이미 배포한 단계는 고치지 않습니다. 무엇을 왜 고쳤는지는 [PATCHES.md](PATCHES.md) 에 적습니다.
   ```json
   { "id": "4leaf-0002", "title": "고친 내용", "result": "이 단계까지 적용한 파일의 SHA256",
     "edits": [ ["파일 오프셋(16진수)", "원래 바이트", "새 바이트"] ] }
   ```
   원래 바이트가 `0` 만 이어지면 `"00*106"` 처럼 줄여 씁니다.
2. 맨 위의 `revision` 을 1 올립니다.
3. 게임 폴더 **사본**에서 확인한 뒤 푸시합니다. 원래 바이트나 결과 해시가 다르면 런처는 DLL 을 바꾸지 않습니다.
   ```powershell
   dotnet build Launcher -c Debug
   # updates.json 과 servers.ini 를 넣은 폴더를 GitHub 대신 쓴다 (Debug 빌드에서만 된다)
   .\4Leaf.Launcher.exe --source <폴더>
   ```

**추가 파일**: `downloads` 에 새 `id` 로 더합니다. 주소는 GitHub 만 되고 크기와 SHA256 이 맞아야 합니다.

**런처 자신**: `Program.cs` 의 `Version` 을 올려 빌드하고, exe 를 이 저장소의 GitHub 릴리스에 올린 뒤 `updates.json` 의 `launcher` 에 적습니다.

```json
"launcher": { "version": "1.0.1.0", "url": "https://github.com/jibong614/4LEAF/releases/download/<태그>/4Leaf.Launcher.exe", "sha256": "..." }
```

목록에 쓸 수 있는 것은 위의 네 가지뿐입니다. 임의의 스크립트를 받아 실행하는 기능은 일부러 넣지 않았습니다([보안 기록](../Server/docs/SECURITY.md)).

## 빌드

Visual Studio 2026 에서 저장소 맨 위의 `4LEAF.slnx` 를 열고, 솔루션 탐색기에서 **Launcher** 를 마우스 오른쪽 단추로 눌러 **빌드** 를 고릅니다.
결과는 `Launcher\bin\Release\net48\4Leaf.Launcher.exe`(Debug 구성이면 `bin\Debug`)입니다. 게임 폴더에 복사해 실행합니다.

명령줄에서는:

```powershell
dotnet build Launcher -c Release
# 또는 .NET SDK 없이 (웹 설치기가 쓰는 방법). 게임 폴더에서 실행하면 그 자리에 만든다
powershell -ExecutionPolicy Bypass -File Launcher\build.ps1 -Out 4Leaf.Launcher.exe
```

`build.ps1` 은 Windows 에 들어 있는 C# 5 컴파일러를 쓰므로 소스도 C# 5 문법으로만 씁니다.

## 옵션

| 옵션 | 뜻 |
|---|---|
| (없음) | 업데이트를 확인하고 게임 실행 |
| `--no-update` | GitHub 에서 받지 않고 실행. `servers.ini` 를 직접 고쳐 시험할 때 씁니다 |
| `--install` | 창 없이 모두 적용하고 바탕화면 바로가기까지 바꾼 뒤 결과를 출력. 설치 프로그램이 부릅니다. `--graphics 0` 은 화면 보정을 끄고, `--no-shortcut` 은 바로가기를 건드리지 않습니다 |
| `--check` | 바꾸지 않고 상태만 출력 |
| `--restore` | DLL, `servers.ini`, 바로가기를 원래대로 되돌림 |

바로가기는 바탕화면에서 **이 폴더의 `4Leaf.exe` 를 가리키는 것만** 런처로 바꿉니다. 없으면 `4Leaf Browser 시작` 을 만듭니다.
