# 가지고 있는 4LEAF 클라이언트의 원본 4Leaf.dll 에 캐릭터 닉네임 표시 패치를 적용한다(수정본 파일은 배포하지 않는다).
# 사용: powershell -ExecutionPolicy Bypass -File Patch-4Leaf.ps1 [-GameDir <4Leaf.exe 폴더>] [-Restore]
#   -GameDir  클라이언트 폴더. 없으면 이 스크립트가 <클라 폴더>\Server\tools\client-patch 에 있다고 보고 찾는다.
#   -Restore  패치 전에 만든 백업(4Leaf.dll.orig)으로 되돌린다.
#
# 수정 내용(파일 오프셋 기준, 원본 4Leaf.dll):
#   - 섹션 헤더: .text 가상 크기 0xAE43A → 0xAEC00 (뒤에 붙인 코드 자리)
#   - 0x12AE(VA 0x400012AE) 메인 메시지 루프가 메시지를 1개만 꺼내고 LTickManager::UpdateTick(Sleep)으로
#     빠져 Windows 10/11 신규 IME(TSF3) 한글 입력이 밀리던 문제를, 한 틱당 최대 64개까지 즉시 비우도록 수정(0xAF4A0).
#   - 0x27C8A(VA 0x40027C8A) `call 0x40009010`(DAvatarDialog 선택 아바타 복사)을
#     .text 끝 빈 공간(0xAF440, VA 0x400AF440)의 래퍼로 돌린다.
#   - 래퍼는 원래 0x40009010을 호출해 MainFrame+0x1D8(아바타)/+0x258(장비)을 채운 뒤,
#     선택된 캐릭터 이름(MainFrame+0x1D9, CP949)을 최대 15바이트(2바이트 한글 깨짐 방지)+NUL로
#     MainFrame+0x19C(채팅방/주사위/회전/방장 비교용 ID 버퍼)에 복사한다.
#   - 0xBE10: 로그인 대화상자의 창 프로시저에 News 클릭 처리를 추가한다(0xAF500).
#     News 영역을 클릭하면 제목과 툴팁 본문을 기존 DMsgBox(Information)로 표시한다.
#     한글 바이트를 유지하면서 최대 56바이트씩 줄을 나누고, 14줄씩 표시한다.
#     나머지 메시지는 원래 함수의 프롤로그를 실행한 뒤 기존 처리로 돌아간다.
#   - 가입 화면은 아이디, 비밀번호, 이름, 성별만 받는다. 그 외 입력을 끄고 요청에서 비운다.
#   - 0xAF780: 가입 화면을 열 때 해당 입력칸의 배경만 회색으로 바꾸고 필수 표시를 지운다.
#     가입 양식 배경의 크기·팔레트를 확인한 뒤 메모리에서만 색을 바꾼다.
#   - 0xAFB00: 채팅방 외형 갱신을 지원한다고 알리고, 해당 패킷에서는 입장·퇴장 문구를 생략한다.
# 원본이 아닌 파일(다른 판, 이미 다른 수정이 된 파일)에는 적용하지 않는다.
param([string]$GameDir, [switch]$Restore, [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'

$OrigSha       = 'A784158C04E5BF1EFCAAF67A2889F62D966CCC123A1FE2903961E9EDAB6E6234'
$PrevPatchShas = @(
    '7260541BB5A30AC8D2C7995A05F880985AD854AC0C0754C9DB86762D57A17454'
    '8AD242A2C6EF5225FF17591D884551D7BA7BC8CAB56D2F3367A3AE9DD313F48F'
    '4D35827B9CA0465A84FD60690AEDB565741EC508D6D210C898A59D4075B18863'
    '58D4C4BFE16F08EB03B8FA49A65B2DB973BD276C8267FDA4EC0F6F78AC1E7FAF'
    'E59BECB7748279894CD714A598A5FEDBA5EB53E38D9E50447B29895853479E1D'
    'FF7197FC91FB2B57D4154CB3680B95C2D2904F949746CA018E5EE9723DBCF640'
    'C62227E146E1E163D15CEF55FEE948C193B5DC502C847D5DFA50B1975EF7EE5A'
    'B8F722685CC07675B26940698E10FB9290645C3C3CFCB232590BCB32F0A604D4'
)
$PatchSha      = 'DA072AC33D7F02916691D365D7B60A346B4813965A3FFAEA50BC40298227B6F8'
$Patches = @(
    @(0x200,   '3AE4', '00EC'),
    @(0xAFB00, ('00' * 60), '804D0B808B16508D450BE99C79F7FF837D10540F84F779F8FF8B450C8D4D88E91479F8FF837D1005750789FEE9657BF8FF8B8B6C020000E97C7AF8FF'),
    @(0x12AE,  '6A016A006A00', 'E9EDE10A0090'),
    @(0xBE10,  '558BEC6AFF', 'E9EB360A00'),
    @(0x123CF, '8D4C2424C7842488000000FFFFFFFF', 'E9A5D2090090909090909090909090'),
    @(0x12D08, '8B8DD0000000', 'E943C9090090'),
    @(0x27C8A, 'E88113FEFF', 'E8B1770800'),
    @(0x274A5, '8B16508D450B', 'E95686080090'),
    @(0x37432, '8B450C8D4D88', 'E9D886070090'),
    @(0x375B2, '8B8B6C020000', 'E96D85070090'),
    @(0xAF440, ('00' * 91), 'FF742408FF742408E8C39BF5FF56578DB5D1FEFFFF8DBD94FEFFFF31C98A040E84C074283C81721983F90D771F8A540E0184D2741788040F88540F0183C102EBDC83F90F730688040F41EBD1C6040F004183F91072F65F5EC20800'),
    @(0xAF4A0, ('00' * 89), 'C745D4400000006A016A006A008D4DB46A0051FFD685C07436837DB81274358B55B452FFD783C40485C0740F8B108D4DB45189C1FF520884C0750F8D55B452FFD38D45B450E8EAA3FFFFFF4DD475B8E9FE1DF5FFE9441EF5FF'),
    @(0xAF500, ('00' * 332), '8B4424048138020200000F85260100008B50080FB7C23DCC0000000F82150100003D600100000F830A010000C1EA1083FA560F82FE00000083FA700F83F50000008B812005000085C00F84E70000005356575589CD5089C1E8000000005B81EB5DF50A00FF9334050B0089C6588D504C81EC0004000089E731C98A0284C0742683F91773213C80721883F9167318807A01007412668B0266AB83C20283C102EBD9AA4241EBD485F67453803E00744EBA0E00000085C97407B00AAAAA83EA0231C98A0684C074363C0D74233C0A74253C807212807E0100741883F937731766A583C102EBDC83F938730BA441EBD346EBD046EB09464A7405B00AAAEBC2C6070089E06A008D9340F60A00525055E85E5DF5FF83C41085F6740E803E00740989E7BA0E000000EB9881C4000400005D5F5E5B31C0C20400558BEC6AFFE9D5C7F5FF496E666F726D6174696F6E00'),
    @(0xAF650, ('00' * 262), '85C00F94C231C089442434894424388DBC24C4000000B97F000000F3AB889424CE000000E9283AF6FF5657E8000000005F81EF80F60A008DB7BEF60A00AD85C074270F98C2909025FFFFFF7F8B0C0385C974EA6A0084D27508FF97C0020B00EBDCFF975C030B00EBD4E9C2000000D0000000D4000000E0000000E4000000E8000000EC000000F0000000F4000000F8000000FC00000000010000040100000801000014010000180100001C0100002001000024010000380100003C0100004001000044010000580100005C0100006001000064010000680100006C0100007001000074010000780100007C0100000C010080280100802C010080480100804C01008000000000'),
    @(0xAF780, ('00' * 592), '558B83B800000085C00F84EB0000008B405085C00F84E00000008338280F85D70000008178040E0200000F85CA000000817808830100000F85BD00000081780C010008000F85B0000000837810000F85A60000008B482085C9740C81F9000100000F85930000008B882004000081E1FFFFFF0081F9FFFFFF00757F8B882404000081E1FFFFFF0081F9FFE5DA00756B8B88A402000081E1FFFFFF0081F9CFCDCA0075578DA828040000E8000000005E81C6580000000FB7460269C0100200000FB7168D7C050001D70FB756060FB74E04668B460884C07404380775028827474975F20FB74E0429CF81EF100200004A75DB83C60A66833E0075BB5D5F5E8D4C2424E93A01000009002A010C000C0000FF0900F8000C000C0000FF0900DE000C000C0000FF0900C6000C000C0000FF0900AD000C000C0000FF09002F000C000C0000FF6A002B014C001100FE9FC5002B014C001100FE9F5B00F8002D001100FE9F2E01F80013001100FE9F7001F80012001100FE9FB101F80013001100FE9FA100F70017001100FE9FD100F7001B001100FE9F4B00E00039001100FE9F8F00E00039001100FE9FD300E00039001100FE9F1601E00039001100FE9F3D00C60053001100FE9F9900C600B6001100FE9F5401C600B2001100FE9F5300AE00C5001100FE9F4B003100BC001100FE9F2801310051001100FE9F3F00960083001100FE9FD700960088001100FE9F3F007D0088001100FE9FD7007D0088001100FE9F7D00630083001100FE9F1501630088001100FE9F5C004A0053011100FE9F00000000C7842488000000FFFFFFFFE90E2AF6FF')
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
$known = $sha -eq $OrigSha -or $sha -eq $PatchSha -or $PrevPatchShas -contains $sha
if (-not $known -and -not $Restore) {
    throw "지원하지 않는 4Leaf.dll 버전입니다: $sha"
}
if ($Restore) {
    if ($sha -eq $OrigSha -or $CheckOnly) { return }
    # 모르는 파일도 원본 백업으로 되돌린다. 지금 파일은 따로 남긴다
    if (-not $known) { Copy-Item -LiteralPath $dll -Destination "$dll.unknown" -Force }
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
