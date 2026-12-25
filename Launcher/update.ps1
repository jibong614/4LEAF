# 게임 DLL 업데이트를 만들고, 푸시하기 전에 미리 돌려 본다. updates.json 말고는 아무것도 바꾸지 않으며 커밋·푸시도 하지 않는다.
#
# 고친 DLL 로 새 단계 더하기(더한 뒤 점검까지 한다):
#   powershell -ExecutionPolicy Bypass -File Launcher\update.ps1 -Modified <고친 DLL> -Title "고친 내용"
# 점검만 하기(updates.json 이나 servers.ini 를 손으로 고쳤을 때):
#   powershell -ExecutionPolicy Bypass -File Launcher\update.ps1
#
#   -Name         게임 폴더의 파일 이름. 없으면 고친 DLL 의 파일 이름을 쓴다
#   -GameDir      원본 DLL 이나 그 백업(.orig, .bak, _old)이 있는 게임 폴더. 없으면 Launcher 의 위 폴더
#   -AllowRevert  앞 단계에서 고친 바이트를 원본으로 되돌리는 단계도 허용한다
param([string]$Modified, [string]$Title, [string]$Name, [string]$GameDir, [switch]$AllowRevert)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $here
if (-not $GameDir) { $GameDir = $root }
$GameDir = (Resolve-Path -LiteralPath $GameDir).ProviderPath
$listPath = Join-Path $here 'updates.json'
$utf8 = New-Object Text.UTF8Encoding $false

function Get-Sha([byte[]]$bytes) {
    $h = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($h.ComputeHash($bytes)).Replace('-', '') } finally { $h.Dispose() }
}
function ConvertFrom-Hex([string]$h) {
    if ($h -match '^00\*(\d+)$') { return , (New-Object byte[] ([int]$Matches[1])) }
    $b = New-Object byte[] ($h.Length / 2)
    for ($i = 0; $i -lt $b.Length; $i++) { $b[$i] = [Convert]::ToByte($h.Substring($i * 2, 2), 16) }
    return , $b
}
function ConvertTo-Hex([byte[]]$b, [switch]$Short) {
    if ($Short -and $b.Length -gt 8 -and -not ($b | Where-Object { $_ -ne 0 } | Select-Object -First 1)) { return "00*$($b.Length)" }
    [BitConverter]::ToString($b).Replace('-', '')
}
function Find-Original($entry) {
    $base = [IO.Path]::GetFileNameWithoutExtension($entry.name)
    foreach ($f in Get-ChildItem -LiteralPath $GameDir -File | Where-Object { $_.Name -like "$($entry.name)*" -or $_.Name -like "${base}_old*" }) {
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        if ((Get-Sha $bytes) -eq $entry.original) { return , $bytes }
    }
    throw "$($entry.name) 의 원본을 찾지 못했습니다. -GameDir 로 원본이나 백업(.orig)이 있는 게임 폴더를 지정하세요: $GameDir"
}
function Get-Latest($entry, [byte[]]$original) {
    $bytes = [byte[]]$original.Clone()
    foreach ($p in $entry.patches) { foreach ($e in $p.edits) { (ConvertFrom-Hex $e[2]).CopyTo($bytes, [Convert]::ToInt32($e[0], 16)) } }
    if ((Get-Sha $bytes) -ne $entry.patches[-1].result) { throw "$($entry.name): 지금 updates.json 의 단계를 적용한 결과가 적힌 SHA256 과 다릅니다. 먼저 바로잡으세요." }
    return , $bytes
}

# ── 새 단계 더하기 ──
if ($Modified) {
    if (-not $Title) { throw '-Title 에 고친 내용을 적으세요. 런처의 진행 창과 기록에 나옵니다.' }
    if ($Title -match '["\\\x00-\x1f]') { throw '-Title 에는 큰따옴표, 역슬래시, 줄바꿈을 쓸 수 없습니다.' }
    $new = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Modified).ProviderPath)
    if (-not $Name) { $Name = [IO.Path]::GetFileName($Modified) }
    $text = [IO.File]::ReadAllText($listPath, $utf8)
    $list = $text | ConvertFrom-Json
    $entry = $list.files | Where-Object { $_.name -eq $Name }
    if (-not $entry) { throw "updates.json 에 $Name 이 없습니다. -Name 으로 $(($list.files | ForEach-Object { $_.name }) -join ', ') 가운데 하나를 고르세요." }
    $original = Find-Original $entry
    $latest = Get-Latest $entry $original
    if ($new.Length -ne $latest.Length) { throw "파일 크기가 다릅니다($($latest.Length) → $($new.Length) 바이트). 크기를 바꾸는 수정은 배포할 수 없습니다." }

    # 바뀐 곳을 찾는다. 8바이트 안쪽으로 떨어진 곳은 한 줄로 묶는다
    $runs = New-Object Collections.ArrayList; $start = -1; $last = -1; $reverted = 0
    for ($i = 0; $i -lt $new.Length; $i++) {
        if ($new[$i] -eq $latest[$i]) { continue }
        if ($new[$i] -eq $original[$i]) { $reverted++ }
        if ($start -ge 0 -and $i - $last -gt 8) { [void]$runs.Add(@($start, $last)); $start = $i }
        elseif ($start -lt 0) { $start = $i }
        $last = $i
    }
    if ($start -lt 0) { throw "$Name 은 이미 배포한 마지막 단계와 같습니다." }
    [void]$runs.Add(@($start, $last))
    if ($reverted -and -not $AllowRevert) {
        throw "앞 단계에서 고친 $reverted 바이트가 원본으로 돌아가 있습니다. 원본이 아니라 런처로 패치한 $Name 에서 고쳐야 합니다. 일부러 되돌리는 것이면 -AllowRevert 를 붙이세요."
    }

    $lastPatch = $entry.patches[-1]
    if ($lastPatch.id -notmatch '^(.+-)(\d+)$') { throw "마지막 단계의 id 에 번호가 없습니다: $($lastPatch.id)" }
    $id = $Matches[1] + ([int]$Matches[2] + 1).ToString('0000')
    $lines = foreach ($r in $runs) {
        $n = $r[1] - $r[0] + 1
        $a = New-Object byte[] $n; $b = New-Object byte[] $n
        [Array]::Copy($latest, $r[0], $a, 0, $n); [Array]::Copy($new, $r[0], $b, 0, $n)
        '            ["{0:X}", "{1}", "{2}"]' -f $r[0], (ConvertTo-Hex $a -Short), (ConvertTo-Hex $b)
    }
    $nl = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $block = @(
        ',', '        {', "          `"id`": `"$id`",", "          `"title`": `"$Title`",", "          `"result`": `"$(Get-Sha $new)`",", '          "edits": [',
        ($lines -join ",$nl"), '          ]', '        }') -join $nl
    $block = ',' + $block.Substring(1)

    # 사람이 맞춰 둔 줄 모양을 지키려고 JSON 을 다시 만들지 않고 글자를 끼워 넣는다
    $at = $text.IndexOf('"' + $lastPatch.result + '"')
    $close = if ($at -ge 0) { ([regex]'\r?\n          \]\r?\n        \}').Match($text, $at) }
    if (-not $close -or -not $close.Success) { throw 'updates.json 의 줄 모양이 달라 끼워 넣을 자리를 찾지 못했습니다.' }
    $text = $text.Insert($close.Index + $close.Length, $block)
    $text = ([regex]'("revision":\s*)\d+').Replace($text, '${1}' + ($list.revision + 1), 1)

    $check = $text | ConvertFrom-Json
    $added = ($check.files | Where-Object { $_.name -eq $Name })
    if ($check.revision -ne $list.revision + 1 -or $added.patches.Count -ne $entry.patches.Count + 1 -or $added.patches[-1].id -ne $id) { throw 'updates.json 을 바르게 고치지 못해 쓰지 않았습니다.' }
    [void](Get-Latest $added $original)
    [IO.File]::WriteAllText($listPath, $text, $utf8)
    Write-Host "updates.json 에 $id 을 더했습니다($($runs.Count)곳, revision $($check.revision))."
    foreach ($r in $runs) { Write-Host ('  {0:X} ~ {1:X}' -f $r[0], $r[1]) }
    Write-Host '  무엇을 왜 고쳤는지 Launcher\PATCHES.md 에 적으세요.'
}

# ── 점검 ──
Write-Host "`n푸시하기 전 점검"
$list = [IO.File]::ReadAllText($listPath, $utf8) | ConvertFrom-Json
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('4leaf-update-' + [Guid]::NewGuid().ToString('N'))
$problems = New-Object Collections.ArrayList
function Write-Result([bool]$ok, [string]$text) {
    if ($ok) { Write-Host "  [확인] $text" -ForegroundColor Green } else { Write-Host "  [문제] $text" -ForegroundColor Red; [void]$problems.Add($text) }
}
try {
    foreach ($d in 'game', 'new', 'old') { New-Item -ItemType Directory -Path (Join-Path $tmp $d) | Out-Null }
    Copy-Item -LiteralPath $listPath, (Join-Path $root 'servers.ini') -Destination (Join-Path $tmp 'new')

    # 지금 배포된 목록과 비교한다. origin/main 은 마지막으로 받아 온 것이다
    Push-Location $root
    foreach ($f in 'Launcher/updates.json', 'servers.ini') { & cmd /c "git show origin/main:$f > `"$(Join-Path $tmp "old\$(Split-Path -Leaf $f)")`" 2>nul"; $published = $LASTEXITCODE -eq 0 }
    Pop-Location
    $downloadsChanged = $false
    if ($published) {
        $old = [IO.File]::ReadAllText((Join-Path $tmp 'old\updates.json'), $utf8) | ConvertFrom-Json
        $same = ($old | ConvertTo-Json -Depth 9 -Compress) -eq ($list | ConvertTo-Json -Depth 9 -Compress)
        $downloadsChanged = ($old.downloads | ConvertTo-Json -Depth 9 -Compress) -ne ($list.downloads | ConvertTo-Json -Depth 9 -Compress)
        Write-Result ($same -or $list.revision -gt $old.revision) "revision: 배포된 것 $($old.revision), 지금 $($list.revision)$(if ($same) { ' (바뀐 것 없음)' })"
        foreach ($o in $old.files) {
            $n = $list.files | Where-Object { $_.name -eq $o.name }
            $kept = [bool]$n -and $n.original -eq $o.original -and @($n.patches).Count -ge @($o.patches).Count
            for ($i = 0; $kept -and $i -lt @($o.patches).Count; $i++) { $kept = ($n.patches[$i] | ConvertTo-Json -Depth 5 -Compress) -eq ($o.patches[$i] | ConvertTo-Json -Depth 5 -Compress) }
            Write-Result $kept "$($o.name): 이미 배포한 단계가 그대로임"
        }
    } else { Write-Host '  배포된 목록(origin/main)을 읽지 못해 새로 설치하는 경우만 봅니다.' }

    $launcher = Join-Path $tmp '4Leaf.Launcher.exe'
    & (Join-Path $here 'build.ps1') -Out $launcher -Test
    function Test-Launcher([string]$what, [string[]]$sources) {
        $game = Join-Path $tmp ('game\' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $game | Out-Null
        [IO.File]::WriteAllText((Join-Path $game '4Leaf.exe'), '') # 있는지만 본다. 켜지 않는다
        Copy-Item -LiteralPath $launcher -Destination $game
        foreach ($f in $list.files) { [IO.File]::WriteAllBytes((Join-Path $game $f.name), (Find-Original $f)) }
        $consoleEncoding = [Console]::OutputEncoding
        try {
            [Console]::OutputEncoding = $utf8
            foreach ($s in $sources) {
                $graphics = if ($downloadsChanged) { '1' } else { '0' }
                # 창 프로그램이라 파이프로 이어야 끝날 때까지 기다린다
                $out = @(& (Join-Path $game '4Leaf.Launcher.exe') --install --no-shortcut --graphics $graphics --source (Join-Path $tmp $s) | ForEach-Object { $_ })
                if ($LASTEXITCODE -ne 0) { break }
            }
            $ok = $LASTEXITCODE -eq 0
        } finally { [Console]::OutputEncoding = $consoleEncoding }
        $right = $true
        foreach ($f in $list.files) { if ((Get-Sha ([IO.File]::ReadAllBytes((Join-Path $game $f.name)))) -ne $f.patches[-1].result) { $right = $false } }
        Write-Result ($ok -and $right) $what
        if (-not ($ok -and $right)) { $out | Where-Object { $_ -notlike '`[확인`]*' } | ForEach-Object { Write-Host "         $_" } }
        else { Write-Host "         $(($out | Where-Object { $_ -like '*servers.ini*' }) -replace '^\[확인\] ', '')" }
    }
    Test-Launcher '새로 설치하는 사람: 원본에서 마지막 단계까지' @('new')
    if ($published) { Test-Launcher '이미 쓰는 사람: 배포된 상태에서 새 단계만' @('old', 'new') }
} finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
if ($problems.Count) { Write-Host "`n문제가 $($problems.Count)개 있습니다. 푸시하지 마세요." -ForegroundColor Red; exit 1 }
Write-Host "`n점검을 통과했습니다. 실제 게임으로 확인한 뒤 커밋하고 main 에 푸시하면 배포됩니다." -ForegroundColor Green
