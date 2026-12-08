# 4Leaf.exe 를 실행하고 창을 화면 밖으로 옮긴 뒤 시드 테스트 계정으로 로그인해 월드맵까지 간다.
# 사용: pwsh Server/tools/offscreen/offscreen_login.ps1 [-GameDir <4Leaf.exe 폴더>]
# 비밀번호는 Server/Program.cs 의 시드 줄에서 읽는다(출력하지 않는다).
# 서버(docker compose)가 먼저 떠 있어야 한다. 4Leaf.exe 가 이미 실행 중이면 실행은 건너뛴다.
param([string]$GameDir)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$serverDir = (Resolve-Path (Join-Path $here '..\..')).Path
if (-not $GameDir) { $GameDir = (Resolve-Path (Join-Path $serverDir '..')).Path }
$ctl = Join-Path $here 'winctl.ps1'

function Wait-Window([string]$class, [int]$tries = 40) {
    for ($i = 0; $i -lt $tries; $i++) {
        if ((& $ctl 'wins' 2>$null) -match $class) { return $true }
        Start-Sleep -Milliseconds 250
    }
    throw "창이 뜨지 않았다: $class"
}

if (-not (Get-Process -Name 4Leaf -ErrorAction SilentlyContinue)) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = Join-Path $GameDir '4Leaf.exe'; $psi.WorkingDirectory = $GameDir; $psi.UseShellExecute = $false
    [void][System.Diagnostics.Process]::Start($psi)
}

# 로그인 창이 뜨면 바로 숨긴다
[void](Wait-Window 'DLoginDialog')
& $ctl 'hideall' | Out-Null
Start-Sleep -Milliseconds 1500  # 창이 막 떴을 때 입력하면 비밀번호 칸이 비어 '패스워드가 잘못되었습니다'가 뜬다
$seed = Get-Content (Join-Path $serverDir 'Program.cs') -Raw
$pw = ([regex]'CreateAccount\("test", "([^"]+)"').Match($seed).Groups[1].Value
if (-not $pw) { throw 'Program.cs 에서 시드 계정 비밀번호를 찾지 못했다' }
& $ctl "use DLoginDialog; click 305 160; wait 300; type $pw; wait 300; click 238 187" | Out-Null

# 아바타 선택 → OK
[void](Wait-Window 'DAvatarDialog')
& $ctl 'hideall' | Out-Null
& $ctl 'use DAvatarDialog; click 284 280; wait 5000; hideall' | Out-Null
& $ctl 'wins'
