# Local compatibility fix for the 2003-01-21 Lime.dll. Run with -Restore to undo.
[CmdletBinding()]
param([string]$GameDir, [switch]$Restore, [switch]$WaitForExit, [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
if (!$GameDir) { $GameDir = Join-Path $PSScriptRoot '..\..\..' }
$root = (Resolve-Path -LiteralPath $GameDir).ProviderPath
$dll = Join-Path $root 'Lime.dll'
$backup = "$dll.orig"
$original = '871B212EB7F6EDBD0CC60D4A7E8D86B38BADB036F5022CCEDE4DD09B9BA36A02'
$fixed = 'DF2F1DAA08E0EAC26BCB28D8C1A7156A951424119F67F4260FCD9BD4CC31921C'
function Get-LimeHash([string]$Path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($Path))).Replace('-', '') }
    finally { $sha.Dispose() }
}

$before = Get-LimeHash $dll
$expected = if ($Restore) { $original } else { $fixed }
if (($before -eq $fixed -or ($Restore -and $before -ne $original) -or (Test-Path -LiteralPath $backup)) -and (!(Test-Path -LiteralPath $backup -PathType Leaf) -or (Get-LimeHash $backup) -ne $original)) {
    throw "Invalid or missing original backup: $backup"
}
if ($before -eq $expected) { 'Lime.dll is already in the requested state.'; return }
$known = $before -in @($original, $fixed)
if (!$known -and !$Restore) { throw "Unknown Lime.dll version: $before" }
$exe = Join-Path $root '4Leaf.exe'
$running = Get-Process -Name 4Leaf -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if ($running -and !$WaitForExit) {
    throw 'Exit 4Leaf.exe before changing Lime.dll.'
}
if ($CheckOnly) { return }
if (!(Test-Path -LiteralPath $backup) -and !$Restore) {
    [IO.File]::Copy($dll, $backup, $false)
}
if ((Get-LimeHash $backup) -ne $original) { throw "Invalid original backup: $backup" }
$bytes = [IO.File]::ReadAllBytes($backup)
if (!$Restore) {
    # LEdit::OnImeComposition shares a composing flag across edit controls.
    # Keep its existing relocation at RVA 144A5, loading the flag address into EAX.
    # EBP = byte length, ESI = edit control. The original dispatch compares
    # [esp+30h] against GCS_RESULTSTR, then updates the previous two bytes.
    $bytes[0x144A4] = 0xB8
    # Redirect the conditional branch to the guard in unused .text padding.
    ([byte[]](0xE9,0x88,0xFE,0x01,0,0x90)).CopyTo($bytes, 0x144B3)
    [byte[]]$guard = @(
        0x39,0xAE,0x58,1,0,0,             # cmp [esi+158h],ebp
        0x0F,0x87,0x73,2,0xFE,0xFF,       # ja 145BF: invalid cursor, reset and return
        0x83,0xBE,0x58,1,0,0,2,           # cmp [esi+158h],2
        0x73,6,                            # jae: keep existing composition
        0xC7,0,0,0,0,0,                    # otherwise clear stale flag before dispatch
        0x8B,0,                            # mov eax,[eax]
        0x81,0x7C,0x24,0x30,0,8,0,0,       # cmp [esp+30h],800h
        0x0F,0x85,0x6A,2,0xFE,0xFF,       # jne 145D5: compose
        0xE9,0x49,1,0xFE,0xFF              # jmp 144B9: commit
    )
    $guard.CopyTo($bytes, 0x34340)
    [BitConverter]::GetBytes([int](0x34340 + $guard.Length - 0x1000)).CopyTo($bytes, 0x208)
}
$tempFile = Join-Path $root ([IO.Path]::GetRandomFileName())
try {
    [IO.File]::WriteAllBytes($tempFile, $bytes)
    if ((Get-LimeHash $tempFile) -ne $expected) { throw 'Unexpected result hash.' }
    if ($running) {
        'Waiting for 4Leaf.exe to exit.'
        foreach ($game in $running) { $game.WaitForExit() }
        if (Get-Process -Name 4Leaf -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
            throw '4Leaf.exe was restarted. Exit the game and run the patch again.'
        }
        if ((Get-LimeHash $tempFile) -ne $expected -or (Get-LimeHash $backup) -ne $original) {
            throw 'Staged patch or backup changed while waiting.'
        }
    }
    if ((Get-LimeHash $dll) -ne $before) { throw 'Lime.dll changed during patching.' }
    # -Restore also replaces an unrecognized file, but keeps a copy of it.
    if (!$known) { [IO.File]::Copy($dll, "$dll.unknown", $true) }
    [IO.File]::Replace($tempFile, $dll, [System.Management.Automation.Language.NullString]::Value)
    "Lime.dll updated. SHA256: $expected. Original: $backup"
} finally {
    if (Test-Path -LiteralPath $tempFile) { Remove-Item -LiteralPath $tempFile }
}
