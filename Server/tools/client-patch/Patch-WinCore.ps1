# 가지고 있는 4LEAF 클라이언트의 원본 WinCore.dll 에 로컬 서버용 수정을 적용한다(수정본 파일은 배포하지 않는다).
# 사용: powershell -ExecutionPolicy Bypass -File Patch-WinCore.ps1 [-GameDir <4Leaf.exe 폴더>] [-Restore]
#   -GameDir  클라이언트 폴더. 없으면 이 스크립트가 <클라 폴더>\Server\tools\client-patch 에 있다고 보고 찾는다.
#   -Restore  패치 전에 만든 백업(WinCore.dll.orig)으로 되돌린다.
#
# 수정 내용(파일 오프셋 기준, 원본 2003-01-21 판 73,778 바이트):
#   - 섹션 헤더: .text 가상 크기 0x7232 → 0x7400, .data 가상 크기 0x1544 → 0x2000 (뒤에 붙인 코드·표 자리)
#   - 0x2488(VA 0x21002488) DWindow::DefWindowProc 에서 WM_IME_STARTCOMPOSITION~WM_IME_COMPOSITION(0x10D~0x10F)이
#     DefWindowProcA 로 넘어가지 않게 0을 반환하고, WM_IME_SETCONTEXT(0x281)의 ISC_SHOWUICOMPOSITIONWINDOW(0x80000000) 비트를 꺼서
#     Windows 10/11 좌측 상단 기본 IME 조합창 팝업·지연을 막는다(0x8300).
#   - 0x24C0(VA 0x210024C0) 함수 머리 `sub esp,0x3F8` 와 0x2530(VA 0x21002530) 함수를
#     .text 끝의 빈 공간(0x8240, 0x82C0)에 넣은 코드로 돌린다. 원래 명령은 새 코드 끝에서 그대로 실행한다.
# 원본이 아닌 파일(다른 판, 이미 다른 수정이 된 파일)에는 적용하지 않는다.
param([string]$GameDir, [switch]$Restore, [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'

$OrigSha       = '3A1EF6C02FA961DFF3E14AFB061989CFAEE6DF5BAA16934D93E22A2FE9664FBC'
$PrevPatchShas = @(
    'C92217A62564BEB3C2A0A9AA308802F9A3B304313343101AF1B681A6ACB326C8',
    '79FD3F0185092EE4C3EFDBF641FAA54EFF0795B726C8CF512BAF6C7FA7C3BE93'
)
$PatchSha      = '77057A83B6BA4F1D2F839A9FB502ED2568358151240870B1571E5D6D239B4B7A'
$Patches = @(
    @(0x1E8,  '3272', '0074'),
    @(0x238,  '4415', '0020'),
    @(0x2488, '8B46088B4E048B16', 'E9735E0000909090'),
    @(0x24C0, '81ECF8030000', 'E97B5D000090'),
    @(0x2530, '8B4424046AEB50FF1554920021C3', 'E98B5D0000909090909090909090'),
    @(0x8240, ('00' * 106), '565753E8000000005B81C3B89300008D93000A00008B4C241085C9743F8BF333FF8B063BC1742485C0750685FF75028BFE83C6083BF272E98B44241485C0741C85FF7418890F894704EB118B44241485C07506C706000000008946045B5F5E81ECF8030000E91CA2FFFF'),
    @(0x82C0, ('00' * 45), '8B4C240485C9741EE8000000005A81C2339300008D82000A0000390A740B83C2083BD072F59033C0C38B4204C3'),
    @(0x8300, ('00' * 49), '8B46088B4E048B1681FA0D010000720881FA0F010000761281FA81020000750525FFFFFF7FE966A1FFFF31C05F5EC20400')
)

function ConvertFrom-Hex([string]$h) { [byte[]]($h -split '(?<=\G..)' | Where-Object { $_ } | ForEach-Object { [Convert]::ToByte($_, 16) }) }
function Get-Sha([string]$path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToUpperInvariant() }

if (-not $GameDir) {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    $GameDir = Resolve-Path (Join-Path $here '..\..\..') -ErrorAction SilentlyContinue
}
$dll = Join-Path $GameDir 'WinCore.dll'
$bak = Join-Path $GameDir 'WinCore.dll.orig'
if (-not (Test-Path -LiteralPath $dll)) { throw "WinCore.dll 을 찾지 못했다: $dll (-GameDir 로 4Leaf.exe 가 있는 폴더를 지정)" }
$exe = (Resolve-Path (Join-Path $GameDir '4Leaf.exe') -ErrorAction SilentlyContinue).Path
if ($exe -and (Get-Process -Name 4Leaf -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $exe })) {
    throw '이 폴더의 4Leaf.exe 가 실행 중이다. 게임을 끈 뒤 다시 실행'
}

$sha = Get-Sha $dll
$legacy = Join-Path $GameDir 'WinCore_old.dll'
if (-not (Test-Path -LiteralPath $bak -PathType Leaf) -or (Get-Sha $bak) -ne $OrigSha) {
    if ((Test-Path -LiteralPath $legacy -PathType Leaf) -and (Get-Sha $legacy) -eq $OrigSha) {
        $bak = $legacy
    } elseif ($sha -ne $OrigSha -or (Test-Path -LiteralPath $bak)) {
        throw "유효한 WinCore.dll 원본 백업을 확인하세요: $bak 또는 $legacy"
    }
}
$known = $sha -eq $OrigSha -or $sha -eq $PatchSha -or $PrevPatchShas -contains $sha
if (-not $known -and -not $Restore) {
    throw "지원하지 않는 WinCore.dll 버전입니다: $sha"
}
if ($Restore) {
    if ($sha -eq $OrigSha -or $CheckOnly) { return }
    # 모르는 파일도 원본 백업으로 되돌린다. 지금 파일은 따로 남긴다
    if (-not $known) { Copy-Item -LiteralPath $dll -Destination "$dll.unknown" -Force }
    Copy-Item -LiteralPath $bak -Destination $dll -Force
    "WinCore.dll 을 원본으로 되돌렸다 ($bak)"
    return
}
if ($sha -eq $PatchSha) { 'WinCore.dll 은 이미 패치되어 있다'; return }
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
"WinCore.dll 패치 완료 (원본 백업: $bak)"
