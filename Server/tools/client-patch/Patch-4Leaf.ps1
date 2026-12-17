# 가지고 있는 4LEAF 클라이언트의 원본 4Leaf.dll 에 캐릭터 닉네임 표시 패치를 적용한다(수정본 파일은 배포하지 않는다).
# 사용: powershell -ExecutionPolicy Bypass -File Patch-4Leaf.ps1 [-GameDir <4Leaf.exe 폴더>] [-Restore]
#   -GameDir  클라이언트 폴더. 없으면 이 스크립트가 <클라 폴더>\Server\tools\client-patch 에 있다고 보고 찾는다.
#   -Restore  패치 전에 만든 백업(4Leaf.dll.orig)으로 되돌린다.
#
# 수정 내용(파일 오프셋 기준, 원본 4Leaf.dll):
#   - 섹션 헤더: .text 가상 크기 0xAE43A → 0xAE500 (뒤에 붙인 코드 자리)
#   - 0x12AE(VA 0x400012AE) 메인 메시지 루프가 메시지를 1개만 꺼내고 LTickManager::UpdateTick(Sleep)으로
#     빠져 Windows 10/11 신규 IME(TSF3) 한글 입력이 밀리던 문제를, 한 틱당 최대 64개까지 즉시 비우도록 수정(0xAF4A0).
#   - 0x27C8A(VA 0x40027C8A) `call 0x40009010`(DAvatarDialog 선택 아바타 복사)을
#     .text 끝 빈 공간(0xAF440, VA 0x400AF440)의 래퍼로 돌린다.
#   - 래퍼는 원래 0x40009010을 호출해 MainFrame+0x1D8(아바타)/+0x258(장비)을 채운 뒤,
#     선택된 캐릭터 이름(MainFrame+0x1D9, CP949)을 최대 15바이트(2바이트 한글 깨짐 방지)+NUL로
#     MainFrame+0x19C(채팅방/주사위/회전/방장 비교용 ID 버퍼)에 복사한다.
# 원본이 아닌 파일(다른 판, 이미 다른 수정이 된 파일)에는 적용하지 않는다.
param([string]$GameDir, [switch]$Restore, [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'

$OrigSha       = 'A784158C04E5BF1EFCAAF67A2889F62D966CCC123A1FE2903961E9EDAB6E6234'
$PrevPatchShas = @(
    '7260541BB5A30AC8D2C7995A05F880985AD854AC0C0754C9DB86762D57A17454'
)
$PatchSha      = '8AD242A2C6EF5225FF17591D884551D7BA7BC8CAB56D2F3367A3AE9DD313F48F'
$Patches = @(
    @(0x200,   '3AE4', '00E5'),
    @(0x12AE,  '6A016A006A00', 'E9EDE10A0090'),
    @(0x27C8A, 'E88113FEFF', 'E8B1770800'),
    @(0xAF440, ('00' * 91), 'FF742408FF742408E8C39BF5FF56578DB5D1FEFFFF8DBD94FEFFFF31C98A040E84C074283C81721983F90D771F8A540E0184D2741788040F88540F0183C102EBDC83F90F730688040F41EBD1C6040F004183F91072F65F5EC20800'),
    @(0xAF4A0, ('00' * 89), 'C745D4400000006A016A006A008D4DB46A0051FFD685C07436837DB81274358B55B452FFD783C40485C0740F8B108D4DB45189C1FF520884C0750F8D55B452FFD38D45B450E8EAA3FFFFFF4DD475B8E9FE1DF5FFE9441EF5FF')
)

function ConvertFrom-Hex([string]$h) { [byte[]]($h -split '(?<=\G..)' | Where-Object { $_ } | ForEach-Object { [Convert]::ToByte($_, 16) }) }
function Get-Sha([string]$path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToUpperInvariant() }

if (-not $GameDir) {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    $GameDir = Resolve-Path (Join-Path $here '..\..\..') -ErrorAction SilentlyContinue
}
$dll = Join-Path $GameDir '4Leaf.dll'
$bak = Join-Path $GameDir '4Leaf.dll.orig'
if (-not (Test-Path -LiteralPath $dll)) { throw "4Leaf.dll 을 찾지 못했다: $dll (-GameDir 로 4Leaf.exe 가 있는 폴더를 지정)" }
$exe = (Resolve-Path (Join-Path $GameDir '4Leaf.exe') -ErrorAction SilentlyContinue).Path
if ($exe -and (Get-Process -Name 4Leaf -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $exe })) {
    throw '이 폴더의 4Leaf.exe 가 실행 중이다. 게임을 끈 뒤 다시 실행'
}

$sha = Get-Sha $dll
$legacy = Join-Path $GameDir '4Leaf_old.dll'
if (-not (Test-Path -LiteralPath $bak -PathType Leaf) -or (Get-Sha $bak) -ne $OrigSha) {
    if ((Test-Path -LiteralPath $legacy -PathType Leaf) -and (Get-Sha $legacy) -eq $OrigSha) {
        $bak = $legacy
    } elseif ($sha -ne $OrigSha -or (Test-Path -LiteralPath $bak)) {
        throw "유효한 4Leaf.dll 원본 백업을 확인하세요: $bak 또는 $legacy"
    }
}
if ($sha -ne $OrigSha -and $sha -ne $PatchSha -and $PrevPatchShas -notcontains $sha) {
    throw "지원하지 않는 4Leaf.dll 버전입니다: $sha"
}
if ($Restore) {
    if ($sha -eq $OrigSha -or $CheckOnly) { return }
    Copy-Item -LiteralPath $bak -Destination $dll -Force
    "4Leaf.dll 을 원본으로 되돌렸다 ($bak)"
    return
}
if ($sha -eq $PatchSha) { '4Leaf.dll 은 이미 패치되어 있다'; return }
$src = if ($sha -eq $OrigSha) { $dll } else { $bak }
$bytes = [IO.File]::ReadAllBytes($src)
foreach ($p in $Patches) {
    $off = [int]$p[0]; $old = ConvertFrom-Hex $p[1]; $new = ConvertFrom-Hex $p[2]
    if ($old.Length -ne $new.Length) { throw ('패치 표 오류 0x{0:X}' -f $off) }
    for ($i = 0; $i -lt $old.Length; $i++) {
        if ($bytes[$off + $i] -ne $old[$i]) { throw ('원본 바이트가 다르다 0x{0:X}' -f ($off + $i)) }
        $bytes[$off + $i] = $new[$i]
    }
}
if ($CheckOnly) {
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        if ([BitConverter]::ToString($hash.ComputeHash($bytes)).Replace('-', '') -ne $PatchSha) {
            throw '패치 결과 해시가 맞지 않습니다.'
        }
    } finally { $hash.Dispose() }
    return
}
$tmp = Join-Path $GameDir ([IO.Path]::GetRandomFileName())
try {
    [IO.File]::WriteAllBytes($tmp, $bytes)
    if ((Get-Sha $tmp) -ne $PatchSha) { throw '패치 결과 해시가 맞지 않습니다.' }
    if (-not (Test-Path -LiteralPath $bak)) { Copy-Item -LiteralPath $dll -Destination $bak }
    if ((Get-Sha $bak) -ne $OrigSha -or (Get-Sha $dll) -ne $sha) { throw '패치 중 원본이 변경되었습니다.' }
    [IO.File]::Replace($tmp, $dll, [System.Management.Automation.Language.NullString]::Value)
} finally {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp }
}
"4Leaf.dll 패치 완료 (원본 백업: $bak)"
