# 실행 중인 4Leaf.exe 의 Rare.dll 소리 스레드 잠금 문제 두 가지를 메모리에서만 고친다(게임 파일은 건드리지 않는다).
# 사용: pwsh Server/tools/offscreen/fix_sound_lock.ps1      (4Leaf 가 떠 있어야 한다. 여러 번 실행해도 한 번만 고친다)
#
# 1. 처음 쓰는 효과음마다 멈춤
# 원인: Rare.dll 소리 스레드(10018B30)는 "EnterCriticalSection → 소리 갱신(10018DC0) → LeaveCriticalSection" 을 쉬지 않고 반복하는데,
#   소리 갱신 끝의 Sleep(50)(10018DDE)이 잠금을 쥔 채로 잔다. 그래서 메인 스레드가 처음 쓰는 효과음을 열 때
#   (Rare_OpenSound → 10018E14 EnterCriticalSection) 잠금이 놓이는 아주 짧은 틈을 잡을 때까지 몇 초~수십 초 멈춘다.
#   (Vista 이후 Windows 의 임계 구역은 기다리는 스레드에 차례를 넘겨주지 않는다.) 증상: 로그인 뒤 처음 누르는 OUT 확인 창,
#   로그인 버튼, 마을 나가기 등이 늦게 반응한다. 같은 소리는 캐시되므로 두 번째부터는 빠르다.
# 고침: 10018DDE 의 `push 50; call [Sleep]`(8B) 을 작은 코드로의 call 로 바꿔
#   "LeaveCriticalSection → Sleep(50) → EnterCriticalSection" 으로 잔다. 소리 갱신 자체와 잠금 순서는 그대로다.
#
# 2. 배경음악이 바뀔 때 가끔 튕김 (Rare.dll 접근 위반)
# 원인: 소리 스레드는 잠금을 쥐고 스트림을 해독하지만(100198A0 → MP3 해독), 메인 스레드의 삭제(100191D0)·재생(10019340)·
#   정지(10019400)·되감기(10019470)는 잠그지 않는다. 화면을 옮겨 곡이 바뀌면 4Leaf 가 Rare_CloseSound 로 앞 곡을 지우는데,
#   그 순간 해독 중이면 소리 스레드가 이미 풀린 메모리를 읽는다.
# 고침: 소리 객체 가상 함수표(1002CB64)의 네 칸을 "잠금 → 원래 함수 → 잠금 풀기" 코드로 바꾼다. 임계 구역은 같은 스레드가
#   다시 잡을 수 있으므로 소리 스레드가 스스로 정지를 부르는 경우(10019A68)도 그대로 된다.
#   1번을 고치지 않으면 이 잠금도 오래 기다리므로 둘을 함께 적용한다.
param([int]$WaitSeconds = 20, [int]$ProcessId = 0)   # ProcessId: 특정 프로세스만(시험용)
$ErrorActionPreference = 'Stop'
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class SoundLockFix {
  [DllImport("kernel32.dll", SetLastError=true)] public static extern IntPtr OpenProcess(uint a, bool i, uint id);
  [DllImport("kernel32.dll", SetLastError=true)] public static extern IntPtr OpenThread(uint a, bool i, uint id);
  [DllImport("kernel32.dll")] public static extern uint SuspendThread(IntPtr h);
  [DllImport("kernel32.dll")] public static extern uint ResumeThread(IntPtr h);
  [DllImport("kernel32.dll", SetLastError=true)] public static extern IntPtr VirtualAllocEx(IntPtr p, IntPtr a, UIntPtr n, uint t, uint pr);
  [DllImport("kernel32.dll", SetLastError=true)] public static extern bool VirtualProtectEx(IntPtr p, IntPtr a, UIntPtr n, uint pr, out uint old);
  [DllImport("kernel32.dll", SetLastError=true)] public static extern bool ReadProcessMemory(IntPtr p, IntPtr a, byte[] b, int n, out IntPtr r);
  [DllImport("kernel32.dll", SetLastError=true)] public static extern bool WriteProcessMemory(IntPtr p, IntPtr a, byte[] b, int n, out IntPtr r);
  [DllImport("kernel32.dll")] public static extern bool FlushInstructionCache(IntPtr p, IntPtr a, UIntPtr n);
  [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
}
'@

# 4Leaf 와 Rare.dll 이 올라올 때까지 기다린다(실행 직후에 불러도 된다)
$rare = $null
for ($i = 0; $i -lt $WaitSeconds * 10 -and -not $rare; $i++) {
    $p = if ($ProcessId) { Get-Process -Id $ProcessId -ErrorAction SilentlyContinue } else { Get-Process -Name 4Leaf -ErrorAction SilentlyContinue | Select-Object -First 1 }
    if ($p) { $rare = $p.Modules | Where-Object { $_.ModuleName -ieq 'Rare.dll' } | Select-Object -First 1 }
    if (-not $rare) { Start-Sleep -Milliseconds 100 }
}
if (-not $rare) { throw '4Leaf.exe 또는 Rare.dll 을 찾지 못했다' }

$B = [int64]$rare.BaseAddress   # Rare.dll 은 Lime.dll 과 기준 주소(0x10000000)가 겹쳐 재배치된다
$site = $B + 0x18DDE            # push 50 ; call [Sleep]
$table = $B + 0x2CB64           # 소리 객체 가상 함수표
$slots = @(@(0x0, 0x191D0, 1), @(0x4, 0x19340, 0), @(0x8, 0x19400, 0), @(0xC, 0x19470, 0))   # 칸, 원래 함수, 인자 수: 삭제·재생·정지·되감기
$enter = $B + 0x1A000; $leave = $B + 0x1A018; $sleep = $B + 0x1A024   # 가져오기 주소 칸(IAT)

$h = [SoundLockFix]::OpenProcess(0x1F0FFF, $false, [uint32]$p.Id)
if ($h -eq [IntPtr]::Zero) { throw "OpenProcess 실패 ($([Runtime.InteropServices.Marshal]::GetLastWin32Error()))" }
function U32([int64]$v) { [BitConverter]::GetBytes([uint32]($v -band 4294967295L)) }   # 음수(뒤로 뛰는 call)는 2의 보수로
function Read-Mem([int64]$a, [int]$n) { $b = New-Object byte[] $n; $r = [IntPtr]::Zero; if (-not [SoundLockFix]::ReadProcessMemory($h, [IntPtr]$a, $b, $n, [ref]$r)) { throw ('읽기 실패 0x{0:X}' -f $a) }; , $b }
function Write-Mem([int64]$a, [byte[]]$b) {
    $old = [uint32]0; $n = [UIntPtr][uint64]$b.Length; $r = [IntPtr]::Zero
    [void][SoundLockFix]::VirtualProtectEx($h, [IntPtr]$a, $n, 0x40, [ref]$old)
    $ok = [SoundLockFix]::WriteProcessMemory($h, [IntPtr]$a, $b, $b.Length, [ref]$r)
    [void][SoundLockFix]::VirtualProtectEx($h, [IntPtr]$a, $n, $old, [ref]$old)
    [void][SoundLockFix]::FlushInstructionCache($h, [IntPtr]$a, $n)
    if (-not $ok) { throw ('쓰기 실패 0x{0:X}' -f $a) }
}
try {
    # 바꿀 자리가 모두 원래 코드인지 먼저 확인한다(하나라도 다르면 아무것도 고치지 않는다)
    $cur = Read-Mem $site 8
    $doSleep = $cur[0] -ne 0xE8
    $orig = [byte[]](@(0x6A, 0x32, 0xFF, 0x15) + (U32 $sleep))
    if ($doSleep -and [BitConverter]::ToString($cur) -ne [BitConverter]::ToString($orig)) { throw "fix_sound_lock: 예상과 다른 코드라 고치지 않는다: $([BitConverter]::ToString($cur))" }
    $now = Read-Mem $table 16
    $same = @($slots | Where-Object { [BitConverter]::ToUInt32($now, $_[0]) -eq $B + $_[1] }).Count
    if ($same -eq 0 -and -not $doSleep) { 'fix_sound_lock: 이미 고쳐져 있다'; return }
    if ($same -ne $slots.Count) { throw 'fix_sound_lock: 소리 함수표가 예상과 달라 고치지 않는다' }

    $cave = [SoundLockFix]::VirtualAllocEx($h, [IntPtr]::Zero, [UIntPtr][uint64]4096, 0x3000, 0x40)   # MEM_COMMIT|RESERVE, RWX
    $C = [int64]$cave
    if ($C -eq 0 -or $C -ge 4294967296) { throw ('fix_sound_lock: 32비트 주소 안에 코드 자리를 잡지 못했다 (0x{0:X})' -f $C) }
    # 소리 갱신 함수 안에서 edi = 소리 컨텍스트, [edi+8] = 임계 구역
    Write-Mem $C ([byte[]](
        @(0xFF, 0x77, 0x08) + @(0xFF, 0x15) + (U32 $leave) +   # push [edi+8] ; call [LeaveCriticalSection]
        @(0x6A, 0x32)       + @(0xFF, 0x15) + (U32 $sleep) +   # push 50      ; call [Sleep]
        @(0xFF, 0x77, 0x08) + @(0xFF, 0x15) + (U32 $enter) +   # push [edi+8] ; call [EnterCriticalSection]
        @(0xC3)))                                              # ret
    # ecx = 소리 객체, [ecx+38] = 소리 컨텍스트. 삭제하면 객체가 없어지므로 임계 구역 주소는 ebx 에 들고 있는다
    $newTable = [byte[]]::new(16)
    for ($i = 0; $i -lt $slots.Count; $i++) {
        $slot, $func, $argc = $slots[$i]
        $at = $C + 0x40 * ($i + 1)
        $code = @(0x53, 0x51, 0x8B, 0x59, 0x38, 0x8B, 0x5B, 0x08) +       # push ebx ; push ecx ; mov ebx,[ecx+38] ; mov ebx,[ebx+8]
            @(0x53, 0xFF, 0x15) + (U32 $enter) + @(0x59)                  # push ebx ; call [EnterCriticalSection] ; pop ecx
        if ($argc) { $code += @(0xFF, 0x74, 0x24, 0x08) }                 # push [esp+8] (받은 인자)
        $code += @(0xE8) + (U32 ($B + $func - ($at + $code.Count + 5)))   # call 원래 함수
        $code += @(0x50, 0x53, 0xFF, 0x15) + (U32 $leave) + @(0x58, 0x5B) # push eax ; push ebx ; call [LeaveCriticalSection] ; pop eax ; pop ebx
        $code += if ($argc) { @(0xC2, 0x04, 0x00) } else { @(0xC3) }      # ret 4 / ret
        Write-Mem $at ([byte[]]$code)
        (U32 $at).CopyTo($newTable, $slot)
    }

    # 고치는 동안 4Leaf 스레드를 멈춰 반쯤 바뀐 명령을 실행하지 않게 한다
    $threads = foreach ($t in (Get-Process -Id $p.Id).Threads) { $th = [SoundLockFix]::OpenThread(0x0002, $false, [uint32]$t.Id); if ($th -ne [IntPtr]::Zero) { [void][SoundLockFix]::SuspendThread($th); $th } }
    try {
        if ($doSleep) { Write-Mem $site ([byte[]](@(0xE8) + (U32 ($C - ($site + 5))) + @(0x90, 0x90, 0x90))) }
        Write-Mem $table $newTable
    }
    finally { foreach ($th in $threads) { [void][SoundLockFix]::ResumeThread($th); [void][SoundLockFix]::CloseHandle($th) } }
    'fix_sound_lock: 고쳤다 (Rare.dll 0x{0:X}, 코드 0x{1:X})' -f $B, $C
}
finally { [void][SoundLockFix]::CloseHandle($h) }
