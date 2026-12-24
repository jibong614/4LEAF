# 4LEAF Local Server Emulator 설치 스크립트
# 가지고 있는 4LEAF 클라이언트 폴더에 에뮬레이터 서버와 접속 설정을 넣고, WinCore/4Leaf/Lime 호환성 패치를 적용한다.
# 게임 파일은 내려받지 않는다.
#
# 실행: 4LEAF-Setup.bat 을 더블클릭하거나 PowerShell 에서
#   $w=New-Object Net.WebClient;$w.Encoding=[Text.Encoding]::UTF8;iex $w.DownloadString('https://jibong614.github.io/4LEAF/install.ps1')
# 바꿀 수 있는 값(환경 변수):
#   FOURLEAF_GAMEDIR  클라이언트 폴더(없으면 현재 폴더, C:\4LEAF 를 살피고 폴더 선택 창을 띄운다)
#   FOURLEAF_BRANCH   받을 저장소 분기(기본 main)
#   FOURLEAF_NOSERVER 1 이면 서버 실행(Docker/빌드)을 건너뛴다
#   FOURLEAF_NOSHORTCUT 1 이면 바탕화면 바로가기를 만들지 않는다
#   FOURLEAF_NOGRAPHICSFIX 1 이면 주사위 게임 화면 보정(cnc-ddraw)을 넣지 않는다
#   FOURLEAF_NOMANAGER 1 이면 서버 관리 프로그램(WPF)을 빌드하지 않는다
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$Repo = 'jibong614/4LEAF'
$Branch = if ($env:FOURLEAF_BRANCH) { $env:FOURLEAF_BRANCH } else { 'main' }

function Write-Step([string]$m) { Write-Host "`n▶ $m" -ForegroundColor Cyan }
function Write-Ok([string]$m) { Write-Host "  ✓ $m" -ForegroundColor Green }
function Write-Warn2([string]$m) { Write-Host "  ! $m" -ForegroundColor Yellow }
function Test-GameDir([string]$d) {
    $d -and (Test-Path -LiteralPath (Join-Path $d '4Leaf.exe')) -and (Test-Path -LiteralPath (Join-Path $d 'WinCore.dll')) -and (Test-Path -LiteralPath (Join-Path $d 'DBInfo.pak'))
}

Write-Host '=========================================================='
Write-Host '   🍀 4LEAF Local Server Emulator 설치'
Write-Host '   (비공식 에뮬레이터 서버 — 게임 파일은 포함하지 않습니다)'
Write-Host '=========================================================='

# 1. 클라이언트 폴더 찾기
Write-Step '4LEAF 클라이언트 폴더 찾기'
$GameDir = $null
foreach ($c in @($env:FOURLEAF_GAMEDIR, (Get-Location).Path, 'C:\4LEAF', 'C:\Program Files (x86)\4LEAF', 'C:\Program Files\4LEAF')) {
    if (Test-GameDir $c) { $GameDir = (Resolve-Path -LiteralPath $c).Path; break }
}
if (-not $GameDir) {
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
        $dlg.Description = '4Leaf.exe 가 들어 있는 4LEAF 클라이언트 폴더를 고르세요'
        if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) { $GameDir = $dlg.SelectedPath }
    } catch { }
}
if (-not $GameDir) { $GameDir = Read-Host '4Leaf.exe 가 있는 폴더 경로를 입력하세요' }
if (-not (Test-GameDir $GameDir)) { throw "4LEAF 클라이언트 폴더가 아닙니다(4Leaf.exe, WinCore.dll, DBInfo.pak 필요): $GameDir" }
$exePath = Join-Path (Resolve-Path -LiteralPath $GameDir).Path '4Leaf.exe'
if (Get-Process -Name 4Leaf -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $exePath }) { throw '이 폴더의 4Leaf.exe 가 실행 중입니다. 게임을 끈 뒤 다시 설치하세요.' }
# 켜져 있으면 실행 파일이 잠겨 새로 빌드할 수 없다
$gameRoot = Split-Path -Parent $exePath
$managerExe = Join-Path $gameRoot 'Manager\bin\Release\net10.0-windows\4LEAF-Manager.exe'
$serverBin = (Join-Path $gameRoot 'Server\bin') + '\'
if (Get-Process -Name '4LEAF-Manager' -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $managerExe }) { throw '이 폴더의 서버 관리 프로그램이 실행 중입니다. [프로그램 종료] 로 서버와 함께 끈 뒤 다시 설치하세요.' }
if (Get-Process -Name FourLeafServer -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($serverBin, [StringComparison]::OrdinalIgnoreCase) }) { throw '이 폴더의 서버가 실행 중입니다. 서버를 끈 뒤 다시 설치하세요.' }
# 내려받기 전에 이 폴더에 파일을 쓸 수 있는지 본다(Program Files 에는 관리자 권한이 필요하다)
$probe = Join-Path $gameRoot ([IO.Path]::GetRandomFileName())
try {
    [IO.File]::WriteAllText($probe, '')
    [IO.File]::Delete($probe)
} catch [UnauthorizedAccessException] {
    throw "이 폴더에 파일을 쓸 권한이 없습니다: $gameRoot`n4LEAF-Setup.bat 을 마우스 오른쪽 단추로 눌러 [관리자 권한으로 실행] 을 고르거나, PowerShell 을 관리자 권한으로 열고 다시 실행하세요."
}
Write-Ok $GameDir

# 2. 저장소 받기
Write-Step "에뮬레이터 서버 받기 ($Repo, $Branch)"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('4leaf-setup-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
# 접속 설정과 DLL 은 모두 바뀌거나 하나도 바뀌지 않아야 한다. 중간에 실패하면 이 사본으로 되돌린다
$guarded = 'servers.ini', 'WinCore.dll', '4Leaf.dll', 'Lime.dll'
$snapshot = $null
$patched = $false
try {
    $zip = Join-Path $tmp 'repo.zip'
    Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/$Repo/archive/refs/heads/$Branch.zip" -OutFile $zip
    Expand-Archive -LiteralPath $zip -DestinationPath $tmp -Force
    $src = Get-ChildItem -LiteralPath $tmp -Directory | Select-Object -First 1
    $patches = 'Patch-WinCore.ps1', 'Patch-4Leaf.ps1', 'Patch-LimeIme.ps1'
    Write-Step '필수 패치와 클라이언트 버전 확인'
    foreach ($name in $patches) {
        $scriptFile = Join-Path $src.FullName "Server\tools\client-patch\$name"
        if (-not (Test-Path -LiteralPath $scriptFile -PathType Leaf)) { throw "필수 패치가 없습니다 ($Branch): $name" }
        & $scriptFile -GameDir $gameRoot -CheckOnly | Out-Null
    }
    Write-Ok '내려받기 및 버전 확인 완료'

    # 3. 파일 복사 (원래 servers.ini 는 servers.ini.orig 로 보관)
    Write-Step '클라이언트 폴더에 서버 파일 넣기'
    $ini = Join-Path $GameDir 'servers.ini'
    $copies = Join-Path ([IO.Path]::GetTempPath()) ('4leaf-rollback-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $copies | Out-Null
    foreach ($f in $guarded) {
        if (Test-Path -LiteralPath (Join-Path $gameRoot $f)) { Copy-Item -LiteralPath (Join-Path $gameRoot $f) -Destination (Join-Path $copies $f) }
    }
    $snapshot = $copies
    if ((Test-Path -LiteralPath $ini) -and -not (Test-Path -LiteralPath "$ini.orig")) { Copy-Item -LiteralPath $ini -Destination "$ini.orig" }
    Copy-Item -Path (Join-Path $src.FullName 'Server') -Destination $GameDir -Recurse -Force
    $managerSrc = Join-Path $src.FullName 'Manager'
    if (Test-Path -LiteralPath $managerSrc) { Copy-Item -Path $managerSrc -Destination $GameDir -Recurse -Force }
    foreach ($f in 'servers.ini', 'Start_4LEAF.bat', '.dockerignore') {
        Copy-Item -LiteralPath (Join-Path $src.FullName $f) -Destination (Join-Path $GameDir $f) -Force
    }
    Write-Ok 'Server\, Manager\, servers.ini(원본은 servers.ini.orig), Start_4LEAF.bat'

    # 4. 필수 DLL 패치
    Write-Step 'WinCore.dll / 4Leaf.dll / Lime.dll 호환성 패치 적용'
    foreach ($name in $patches) {
        & (Join-Path $gameRoot "Server\tools\client-patch\$name") -GameDir $gameRoot | ForEach-Object { Write-Ok $_ }
    }
    $patched = $true
} finally {
    if ($snapshot -and -not $patched) {
        Write-Warn2 '설치를 끝내지 못해 접속 설정과 DLL 을 설치 전으로 되돌립니다.'
        $failed = @()
        foreach ($f in $guarded) {
            $saved = Join-Path $snapshot $f
            $dest = Join-Path $gameRoot $f
            try {
                if (-not (Test-Path -LiteralPath $saved)) {
                    if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Force -ErrorAction Stop }
                } elseif (-not (Test-Path -LiteralPath $dest) -or (Get-FileHash -LiteralPath $saved).Hash -ne (Get-FileHash -LiteralPath $dest).Hash) {
                    Copy-Item -LiteralPath $saved -Destination $dest -Force -ErrorAction Stop
                }
            } catch { $failed += $f }
        }
        if ($failed.Count -eq 0) { Write-Ok '되돌렸습니다. 아래 오류를 해결한 뒤 설치를 다시 실행하세요.' }
        else {
            Write-Warn2 "되돌리지 못한 파일: $($failed -join ', ')"
            Write-Warn2 "설치 전 파일은 여기에 있습니다. 게임 폴더로 직접 복사하세요: $snapshot"
            $snapshot = $null # 남겨 둔다
        }
    }
    if ($snapshot) { Remove-Item -LiteralPath $snapshot -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

# 4b. 주사위 게임 화면 보정 (cnc-ddraw: 16비트 전체 화면 → 창 모드). 실패해도 설치는 계속한다
if ($env:FOURLEAF_NOGRAPHICSFIX -ne '1') {
    Write-Step '주사위 게임 화면 보정 (cnc-ddraw) 넣기'
    try {
        & (Join-Path $GameDir 'Server\tools\client-patch\Install-CncDdraw.ps1') -GameDir $GameDir | ForEach-Object { Write-Ok $_ }
    } catch { Write-Warn2 "화면 보정을 넣지 못했습니다(게임은 실행되지만 주사위 게임 색이 깨질 수 있음): $($_.Exception.Message)" }
}

# 5. 서버 준비: Docker 가 있으면 컨테이너로, 없으면 .NET 10 SDK 로 빌드
$serverReady = $false
$dockerServer = $false
$sdk = (& { try { dotnet --list-sdks 2>$null } catch { } }) -match '^10\.'
if ($env:FOURLEAF_NOSERVER -ne '1') {
    Write-Step '서버 준비'
    $docker = Get-Command docker -ErrorAction SilentlyContinue
    $dockerUp = $false
    if ($docker) { & docker info *> $null; $dockerUp = ($LASTEXITCODE -eq 0) }
    if ($dockerUp) {
        Write-Host '  Docker 로 서버를 빌드하고 켭니다(처음에는 몇 분 걸립니다)...'
        & docker compose -f (Join-Path $GameDir 'Server\docker-compose.yml') up -d --build server
        if ($LASTEXITCODE -eq 0) { $serverReady = $true; $dockerServer = $true; Write-Ok 'Docker 서버 실행 중 (127.0.0.1:33000, Docker Desktop 이 켜지면 자동 실행)' }
        else { Write-Warn2 'Docker 로 서버를 띄우지 못했습니다.' }
    }
    if (-not $serverReady) {
        if ($sdk) {
            Write-Host '  .NET 10 SDK 로 서버를 빌드합니다...'
            & dotnet build (Join-Path $GameDir 'Server\FourLeafServer.csproj') -c Release -nologo -v q
            if ($LASTEXITCODE -eq 0) { $serverReady = $true; Write-Ok '빌드 완료 (Start_4LEAF.bat 이 서버를 함께 켭니다)' }
        }
    }
    if (-not $serverReady) {
        Write-Warn2 '서버를 준비하지 못했습니다. 아래 중 하나를 설치한 뒤 이 설치를 다시 실행하세요.'
        Write-Warn2 '  Docker Desktop: https://www.docker.com/products/docker-desktop/'
        Write-Warn2 '  .NET 10 SDK   : https://dotnet.microsoft.com/download/dotnet/10.0'
    }
}

# 5b. 서버 관리 프로그램(WPF) 빌드. 실패해도 설치는 계속한다
$managerReady = $false
$managerProj = Join-Path $GameDir 'Manager\FourLeafManager.csproj'
if ($env:FOURLEAF_NOMANAGER -ne '1' -and (Test-Path -LiteralPath $managerProj)) {
    Write-Step '서버 관리 프로그램 준비'
    if ($sdk) {
        & dotnet build $managerProj -c Release -nologo -v q
        if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $managerExe)) {
            $managerReady = $true
            Write-Ok $managerExe
            if ($dockerServer) {
                Write-Warn2 '지금 켠 Docker 서버는 관리 프로그램으로 관리할 수 없습니다. 관리 프로그램을 쓰려면 먼저 Docker 서버를 끄세요(계정은 서로 따로 저장됩니다):'
                Write-Warn2 "  docker compose -f `"$(Join-Path $GameDir 'Server\docker-compose.yml')`" stop server"
            }
        } else { Write-Warn2 '관리 프로그램을 빌드하지 못했습니다(게임과 서버는 그대로 쓸 수 있습니다).' }
    } else {
        Write-Warn2 '관리 프로그램에는 .NET 10 SDK 가 필요해 건너뜁니다(게임과 서버에는 영향 없음). 쓰려면 SDK 를 설치한 뒤 다시 실행하세요.'
        Write-Warn2 '  https://dotnet.microsoft.com/download/dotnet/10.0'
    }
}

# 6. 바탕화면 바로가기
if ($env:FOURLEAF_NOSHORTCUT -ne '1') {
    Write-Step '바탕화면 바로가기 만들기'
    $links = @(, @('4LEAF (로컬 서버).lnk', (Join-Path $GameDir 'Start_4LEAF.bat'), ((Join-Path $GameDir '4Leaf.exe') + ',0')))
    if ($managerReady) { $links += , @('4LEAF 서버 관리.lnk', $managerExe, "$managerExe,0") }
    foreach ($l in $links) {
        try {
            $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) $l[0]
            $s = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
            $s.TargetPath = $l[1]
            $s.WorkingDirectory = $GameDir
            $s.IconLocation = $l[2]
            $s.Save()
            Write-Ok $lnk
        } catch { Write-Warn2 "바로가기를 만들지 못했습니다($($l[0])): $($_.Exception.Message)" }
    }
}

Write-Host ''
Write-Host '=========================================================='
if (!$serverReady -and $env:FOURLEAF_NOSERVER -ne '1') {
    Write-Warn2 '클라이언트 패치는 완료했지만 서버 준비에 실패했습니다. 위 안내를 확인하세요.'
} else {
    Write-Host '   클라이언트 패치 완료!'
}
if ($managerReady) { Write-Host '   서버 켜기·설정·접속자 관리는 "4LEAF 서버 관리" 로 합니다.' }
Write-Host '   계정은 로그인 창의 [가입] 버튼으로 만듭니다.'
Write-Host '   되돌리기 (게임 폴더에서 실행)'
foreach ($name in $patches) { Write-Host "     .\Server\tools\client-patch\$name -Restore" }
if (Test-Path -LiteralPath "$ini.orig") { Write-Host '     servers.ini.orig 를 servers.ini 로 복사' }
if ($env:FOURLEAF_NOGRAPHICSFIX -ne '1') { Write-Host '     .\Server\tools\client-patch\Install-CncDdraw.ps1 -Restore' }
Write-Host '=========================================================='
