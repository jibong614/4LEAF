# 주사위 게임 화면 보정: 공개 DirectDraw 대체 프로그램 cnc-ddraw(MIT, https://github.com/FunkyFr3sh/cnc-ddraw)를 클라이언트 폴더에 넣는다.
# 주사위 게임(Dice.dll)은 800x600 16비트 전체 화면을 요구해, 요즘 Windows 에서는 "SetDisplayMode FAILED",
# "Can't recognize color depth" 창이 뜬 뒤 색이 깨진다. cnc-ddraw 를 넣으면 창 모드로 제 색이 나온다.
# 사용: powershell -ExecutionPolicy Bypass -File Install-CncDdraw.ps1 [-GameDir <4Leaf.exe 폴더>] [-Restore]
#   -GameDir  클라이언트 폴더. 없으면 이 스크립트가 <클라 폴더>\Server\tools\client-patch 에 있다고 보고 찾는다.
#   -Restore  넣은 ddraw.dll/ddraw.ini 를 지우고, 넣기 전에 있던 파일(.orig)이 있으면 되돌린다.
#
# 공식 배포본 v7.1.0.0 의 zip 과 ddraw.dll SHA256 이 맞을 때만 넣는다(이 판으로 실클라를 확인했다).
# ddraw.ini [ddraw] 에는 windowed=true, maintas=true, hook=2 를 넣는다. hook=2(Detours)가 꼭 필요하다:
# Dice.dll 은 UPX 압축이라 기본값(hook=4, 가져오기 표 후킹)으로는 GetClientRect/ClientToScreen 을 잡지 못해
# 그림이 창 시작 위치만큼 오른쪽 아래로 밀려 그려진다.
# game_handles_close=true로 창의 X를 주잔이 처리하게 한다. 기본값은 4Leaf 프로세스를 종료한다.
param([string]$GameDir, [switch]$Restore)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$Version = 'v7.1.0.0'
$ZipUrl  = 'https://github.com/FunkyFr3sh/cnc-ddraw/releases/download/v7.1.0.0/cnc-ddraw.zip'
$ZipSha  = '0B13AB89A64C9918189B1DADD449EF6ED3CB3B7B19CABD96D8ADBD95505BB908'
$DllSha  = '85E0F7D530DFDA134793A57CB3E76B0287DCC96892EE57162DD68F47283B03A9'
$Settings = [ordered]@{ windowed = 'true'; maintas = 'true'; hook = '2'; game_handles_close = 'true' }

function Get-Sha([string]$path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToUpperInvariant() }

# [ddraw] 구역에 필요한 값이 모두 있는가
function Test-IniOk([string]$text) {
    $section = $null; $found = @{}
    foreach ($raw in ($text -split "`r?`n")) {
        $l = $raw.Trim()
        if ($l.StartsWith('[')) { $section = $l; continue }
        if ($section -ne '[ddraw]' -or $l.StartsWith(';')) { continue }
        $eq = $l.IndexOf('=')
        if ($eq -gt 0) { $k = $l.Substring(0, $eq).Trim(); if (-not $found.ContainsKey($k)) { $found[$k] = $l.Substring($eq + 1).Trim() } }
    }
    foreach ($k in $Settings.Keys) { if ($found[$k] -ne $Settings[$k]) { return $false } }
    return $true
}

# [ddraw] 구역(첫 구역)의 키 값을 바꾸고, 없는 키는 구역 머리 바로 아래에 넣는다
function Set-IniSettings([string]$text) {
    $nl = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.AddRange([string[]]($text -split "`r?`n"))
    $head = -1
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i].Trim() -ieq '[ddraw]') { $head = $i; break } }
    if ($head -lt 0) { $lines.Insert(0, '[ddraw]'); $head = 0 }
    $end = $lines.Count
    for ($i = $head + 1; $i -lt $lines.Count; $i++) { if ($lines[$i].TrimStart().StartsWith('[')) { $end = $i; break } }
    foreach ($k in $Settings.Keys) {
        $at = -1
        for ($i = $head + 1; $i -lt $end; $i++) { if ($lines[$i].TrimStart() -like "$k=*") { $at = $i; break } }
        if ($at -ge 0) { $lines[$at] = "$k=$($Settings[$k])" } else { $lines.Insert($head + 1, "$k=$($Settings[$k])"); $end++ }
    }
    return ($lines -join $nl)
}

if (-not $GameDir) {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    $GameDir = Resolve-Path (Join-Path $here '..\..\..') -ErrorAction SilentlyContinue
}
$exe = (Resolve-Path (Join-Path $GameDir '4Leaf.exe') -ErrorAction SilentlyContinue).Path
if (-not $exe) { throw "4Leaf.exe 를 찾지 못했다: $GameDir (-GameDir 로 4Leaf.exe 가 있는 폴더를 지정)" }
if (Get-Process -Name 4Leaf -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $exe }) {
    throw '이 폴더의 4Leaf.exe 가 실행 중이다. 게임을 끈 뒤 다시 실행'
}
$dll = Join-Path $GameDir 'ddraw.dll'
$ini = Join-Path $GameDir 'ddraw.ini'

if ($Restore) {
    if ((Test-Path -LiteralPath $dll) -and (Get-Sha $dll) -eq $DllSha) { Remove-Item -LiteralPath $dll; 'ddraw.dll(cnc-ddraw)을 지웠다' }
    if (Test-Path -LiteralPath "$dll.orig") { Move-Item -LiteralPath "$dll.orig" -Destination $dll -Force; '예전 ddraw.dll 을 되돌렸다' }
    if (Test-Path -LiteralPath "$ini.orig") { Move-Item -LiteralPath "$ini.orig" -Destination $ini -Force; '예전 ddraw.ini 를 되돌렸다' }
    elseif (Test-Path -LiteralPath $ini) { Remove-Item -LiteralPath $ini; 'ddraw.ini 를 지웠다' }
    return
}

# 받기와 확인
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('4leaf-cncddraw-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $zip = Join-Path $tmp 'cnc-ddraw.zip'
    Invoke-WebRequest -UseBasicParsing -Uri $ZipUrl -OutFile $zip
    $sha = Get-Sha $zip
    if ($sha -ne $ZipSha) { throw "받은 cnc-ddraw 가 확인한 배포본($Version)과 다르다(SHA256 $sha). 아무 파일도 바꾸지 않았다" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $x = Join-Path $tmp 'x'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $x)
    $newDll = Join-Path $x 'ddraw.dll'
    $newIni = Join-Path $x 'ddraw.ini'
    if (-not (Test-Path -LiteralPath $newDll) -or -not (Test-Path -LiteralPath $newIni)) { throw 'cnc-ddraw 압축 안에 ddraw.dll/ddraw.ini 가 없다' }
    if ((Get-Sha $newDll) -ne $DllSha) { throw 'cnc-ddraw 의 ddraw.dll 이 확인한 판과 다르다. 아무 파일도 바꾸지 않았다' }

    # ddraw.dll (다른 ddraw.dll 이 있으면 ddraw.dll.orig 로 보관)
    if ((Test-Path -LiteralPath $dll) -and (Get-Sha $dll) -eq $DllSha) { 'ddraw.dll(cnc-ddraw)은 이미 들어 있다' }
    else {
        if ((Test-Path -LiteralPath $dll) -and -not (Test-Path -LiteralPath "$dll.orig")) { Move-Item -LiteralPath $dll -Destination "$dll.orig"; '기존 ddraw.dll 을 ddraw.dll.orig 로 보관했다' }
        Copy-Item -LiteralPath $newDll -Destination $dll -Force
        "ddraw.dll(cnc-ddraw $Version)을 넣었다"
    }

    # ddraw.ini (이미 필요한 값이 있으면 cnc-ddraw 가 저장한 창 크기 등과 함께 그대로 둔다)
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $iniSource = if (Test-Path -LiteralPath $ini) { $ini } else { $newIni }
    $iniText = [IO.File]::ReadAllText($iniSource, $utf8)
    if ((Test-Path -LiteralPath $ini) -and (Test-IniOk $iniText)) { 'ddraw.ini 는 이미 창 모드와 닫기 설정을 갖추었다' }
    else {
        if ((Test-Path -LiteralPath $ini) -and -not (Test-Path -LiteralPath "$ini.orig")) { Copy-Item -LiteralPath $ini -Destination "$ini.orig"; '기존 ddraw.ini 를 ddraw.ini.orig 로 보관했다' }
        [IO.File]::WriteAllText($ini, (Set-IniSettings $iniText), $utf8)
        'ddraw.ini 를 넣었다 (' + (($Settings.Keys | ForEach-Object { "$_=$($Settings[$_])" }) -join ', ') + ')'
    }
} finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
