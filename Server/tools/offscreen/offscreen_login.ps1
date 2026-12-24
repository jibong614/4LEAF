# 4Leaf.exe 를 실행하고 창을 화면 밖으로 옮긴 뒤 시드 테스트 계정으로 로그인해 월드맵까지 간다.
# 사용: pwsh Server/tools/offscreen/offscreen_login.ps1 [-GameDir <4Leaf.exe 폴더>] [-Visible] [-NoSoundFix]
#   -Visible     창을 숨기지 않고 제자리에 둔 채 로그인한다.
#   -NoSoundFix  fix_sound_lock.ps1(클라 소리 잠금 메모리 수정)을 적용하지 않는다.
# 비밀번호는 Server/Program.cs 의 시드 줄에서 읽는다(출력하지 않는다).
# 서버(docker compose)가 먼저 떠 있어야 한다. 4Leaf.exe 가 이미 실행 중이면 실행은 건너뛴다.
param([string]$GameDir, [switch]$Visible, [switch]$NoSoundFix)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$serverDir = (Resolve-Path (Join-Path $here '..\..')).Path
if (-not $GameDir) { $GameDir = (Resolve-Path (Join-Path $serverDir '..')).Path }
$ctl = Join-Path $here 'winctl.ps1'

function Test-Window([string]$class) { [bool]((& $ctl 'wins' 2>$null) -match $class) }
function Wait-Window([string]$class, [int]$tries = 80) {
    for ($i = 0; $i -lt $tries; $i++) {
        if (Test-Window $class) { return $true }
        Start-Sleep -Milliseconds 250
    }
    throw "창이 뜨지 않았다: $class"
}
function Hide-All { if (-not $Visible) { & $ctl 'hideall' | Out-Null } }

if (-not (Get-Process -Name 4Leaf -ErrorAction SilentlyContinue)) {
    # 셸 실행으로 띄워 이 스크립트의 표준 출력 핸들을 물려주지 않는다.
    # 물려주면 4Leaf 가 살아 있는 동안 출력이 끝나지 않아, 이 스크립트를 파이프나 작업(Job)으로 부른 쪽이 멈춘다.
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = Join-Path $GameDir '4Leaf.exe'; $psi.WorkingDirectory = $GameDir; $psi.UseShellExecute = $true
    [void][System.Diagnostics.Process]::Start($psi)
}
# 처음 쓰는 효과음마다 멈추고 배경음악이 바뀔 때 가끔 튕기는 클라 소리 잠금 문제를 메모리에서 고친다(fix_sound_lock.ps1, 이미 고쳤으면 건너뛴다)
if (-not $NoSoundFix) { & (Join-Path $here 'fix_sound_lock.ps1') }

# 로그인 창
[void](Wait-Window 'DLoginDialog')
Hide-All
Start-Sleep -Milliseconds 1500  # 창이 막 떴을 때 입력하면 비밀번호 칸이 비어 '패스워드가 잘못되었습니다'가 뜬다
$seed = Get-Content (Join-Path $serverDir 'Program.cs') -Raw
$pw = ([regex]'CreateAccount\("test", "([^"]+)"').Match($seed).Groups[1].Value
if (-not $pw) { throw 'Program.cs 에서 시드 계정 비밀번호를 찾지 못했다' }
# ID 칸은 클라가 마지막으로 쓴 ID 를 기억하므로 지우고 시드 ID 를 넣는다(끝으로 이동 후 백스페이스)
$bs = (@('key 08') * 16) -join '; '
& $ctl "use DLoginDialog; click 305 137; wait 200; key 23; $bs; wait 200; type test; wait 200; click 305 160; wait 300; type $pw; wait 300; click 238 187" | Out-Null

# 아바타 선택 → OK. 막 뜬 창은 스스로 자리를 잡으면서 숨김이 풀리고 OK 도 먹지 않으므로 잠시 기다린 뒤 누르고,
# 창이 남아 있으면 다시 누른다.
[void](Wait-Window 'DAvatarDialog')
Start-Sleep -Milliseconds 1500
for ($i = 0; $i -lt 4 -and (Test-Window 'DAvatarDialog'); $i++) {
    Hide-All
    & $ctl 'use DAvatarDialog; click 284 280' | Out-Null
    Start-Sleep -Milliseconds 2500
}
if (Test-Window 'DAvatarDialog') { throw '아바타 선택 창이 닫히지 않았다' }
Start-Sleep -Milliseconds 2500
Hide-All
& $ctl 'wins'
