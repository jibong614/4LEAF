# 4Leaf.exe 창을 화면 밖에 둔 채 창 메시지로 조작하고 캡처하는 도구.
# 사용: winctl.ps1 <명령> [인자...]   (여러 명령은 ';' 로 구분한 한 문자열로도 줄 수 있다)
#   wins | use CLASS | hideall | info | move X Y | shot PATH | click X Y | dbl X Y | sdbl X Y | rclick X Y
#   hover X Y | drag X1 Y1 X2 Y2 | type TEXT | typeime TEXT | key VK(16진) | wait MS | waitfor CLASS [MS]
# 좌표는 대상 창의 캡처(shot) 그림 좌표다(창 테두리 포함, 메인 창은 800x600). 그 점 아래의 자식 창으로 보낸다.
# 자세한 설명은 같은 폴더의 README.md.
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Args2)

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class W {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "PostMessageA")] public static extern bool PostMessageA(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SendNotifyMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    // 보낸 메시지(sent) 큐에 한 번에 넣는다. 게시 메시지(WM_MOUSELEAVE)보다 먼저 처리된다.
    public static void Burst(IntPtr h, uint[] msgs, int[] wps, int[] xs, int[] ys) {
        for (int i = 0; i < msgs.Length; i++)
            SendNotifyMessage(h, msgs[i], (IntPtr)wps[i], (IntPtr)((ys[i] << 16) | (xs[i] & 0xFFFF)));
    }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
}
'@

# 4Leaf 프로세스의 최상위 창 목록: @{H; Class; Visible; Rect}
function Get-Wins {
    $p = Get-Process -Name 4Leaf -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $p) { throw '4Leaf.exe 가 실행 중이 아니다' }
    $targetPid = [uint32]$p.Id
    $list = New-Object System.Collections.Generic.List[object]
    $cb = [W+EnumProc] {
        param($wh, $l)
        $wpid = 0
        [void][W]::GetWindowThreadProcessId($wh, [ref]$wpid)
        if ($wpid -eq $targetPid) {
            $sb = New-Object System.Text.StringBuilder 256; [void][W]::GetClassName($wh, $sb, 256)
            $r = New-Object W+RECT; [void][W]::GetWindowRect($wh, [ref]$r)
            $list.Add([pscustomobject]@{ H = $wh; Class = $sb.ToString(); Visible = [W]::IsWindowVisible($wh); Rect = $r })
        }
        return $true
    }
    [void][W]::EnumWindows($cb, [IntPtr]::Zero)
    return $list
}
function Get-Target([string]$class = 'DMainFrame') {
    $w = Get-Wins | Where-Object { $_.Class -eq $class } | Select-Object -First 1
    if (-not $w) { throw "창을 찾지 못했다: $class" }
    return $w.H
}

function LParam([int]$x, [int]$y) { [IntPtr](($y -shl 16) -bor ($x -band 0xFFFF)) }

# 캡처 그림 좌표(창 좌상단 기준) -> 그 점 아래의 보이는 자식 창과 그 창의 클라이언트 좌표
function Resolve-Point([int]$x, [int]$y) {
    $r = New-Object W+RECT; [void][W]::GetWindowRect($h, [ref]$r)
    $sx = $r.L + $x; $sy = $r.T + $y
    $script:hit = $h
    $cb3 = [W+EnumProc] {
        param($ch, $l)
        if ([W]::IsWindowVisible($ch)) {
            $rr = New-Object W+RECT; [void][W]::GetWindowRect($ch, [ref]$rr)
            if ($sx -ge $rr.L -and $sx -lt $rr.R -and $sy -ge $rr.T -and $sy -lt $rr.B) { $script:hit = $ch }
        }
        return $true
    }
    [void][W]::EnumChildWindows($h, $cb3, [IntPtr]::Zero)
    $pt = New-Object W+POINT; $pt.X = $sx; $pt.Y = $sy
    [void][W]::ScreenToClient($script:hit, [ref]$pt)
    $script:tw = $script:hit
    return @($script:hit, $pt.X, $pt.Y)
}
function Post-Mouse([uint32]$msg, [int]$wp, [int]$x, [int]$y) {
    $t = Resolve-Point $x $y
    [void][W]::PostMessage($t[0], $msg, [IntPtr]$wp, (LParam $t[1] $t[2]))
}
$script:tw = [IntPtr]::Zero

$h = try { Get-Target } catch { [IntPtr]::Zero }
$cmds = ($Args2 -join ' ') -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ }
foreach ($c in $cmds) {
    $t = $c -split '\s+', 2
    $name = $t[0]
    $rest = if ($t.Count -gt 1) { $t[1] } else { '' }
    $a = $rest -split '\s+'
    switch ($name) {
        'wins' {
            Get-Wins | Where-Object { $_.Visible -and ($_.Rect.R - $_.Rect.L) -gt 0 } | ForEach-Object {
                "$($_.Class) hwnd=$($_.H) ($($_.Rect.L),$($_.Rect.T)) $($_.Rect.R - $_.Rect.L)x$($_.Rect.B - $_.Rect.T)" }
        }
        'use' { $h = Get-Target $a[0]; $script:tw = [IntPtr]::Zero; "use $($a[0]) hwnd=$h" }
        'hideall' {
            # 보이는 창을 모두 화면 밖으로: 메인은 (-10000,100), 나머지는 메인 기준 상대 위치 유지 대신 (-9000,100)
            Get-Wins | Where-Object { $_.Visible -and ($_.Rect.R - $_.Rect.L) -gt 0 -and $_.Rect.L -gt -5000 } | ForEach-Object {
                $nx = if ($_.Class -eq 'DMainFrame') { -10000 } else { -9000 }
                [void][W]::SetWindowPos($_.H, [IntPtr]::Zero, $nx, 100, 0, 0, 0x15); "hid $($_.Class)" }
        }
        'info' {
            $r = New-Object W+RECT; [void][W]::GetWindowRect($h, [ref]$r)
            $cr = New-Object W+RECT; [void][W]::GetClientRect($h, [ref]$cr)
            $sb = New-Object System.Text.StringBuilder 256; [void][W]::GetClassName($h, $sb, 256)
            "hwnd=$h class=$sb window=($($r.L),$($r.T))-($($r.R),$($r.B)) client=$($cr.R)x$($cr.B) foreground=$([W]::GetForegroundWindow() -eq $h)"
            $kids = New-Object System.Collections.Generic.List[string]
            $cb2 = [W+EnumProc] {
                param($ch, $l)
                $s1 = New-Object System.Text.StringBuilder 256; [void][W]::GetClassName($ch, $s1, 256)
                $rr = New-Object W+RECT; [void][W]::GetWindowRect($ch, [ref]$rr)
                $kids.Add("  child=$ch class=$s1 rect=($($rr.L),$($rr.T))-($($rr.R),$($rr.B)) visible=$([W]::IsWindowVisible($ch))")
                return $true
            }
            [void][W]::EnumChildWindows($h, $cb2, [IntPtr]::Zero)
            $kids
        }
        'move' {
            # SWP_NOSIZE(1) | SWP_NOZORDER(4) | SWP_NOACTIVATE(0x10)
            [void][W]::SetWindowPos($h, [IntPtr]::Zero, [int]$a[0], [int]$a[1], 0, 0, 0x15)
            "moved to $($a[0]),$($a[1])"
        }
        'shot' {
            $r = New-Object W+RECT; [void][W]::GetWindowRect($h, [ref]$r)
            $bw = $r.R - $r.L; $bh = $r.B - $r.T
            $bmp = New-Object System.Drawing.Bitmap $bw, $bh
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $hdc = $g.GetHdc()
            $ok = [W]::PrintWindow($h, $hdc, 2)
            $g.ReleaseHdc($hdc); $g.Dispose()
            $bmp.Save($rest, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
            "shot ${bw}x${bh} ok=$ok -> $rest"
        }
        'hover' { Post-Mouse 0x200 0 $a[0] $a[1]; "hover" }
        'click' {
            # 이동 -> 누름 -> 뗌 을 한 번에 넣는다(화면 밖이라 바로 오는 WM_MOUSELEAVE 보다 먼저 처리되게)
            $t1 = Resolve-Point $a[0] $a[1]; $x = $t1[1]; $y = $t1[2]; $script:tw = $t1[0]
            [W]::Burst($t1[0], [uint32[]](0x200, 0x200, 0x201, 0x202), [int[]](0, 0, 1, 0), [int[]]($x, $x, $x, $x), [int[]]($y, $y, $y, $y))
            "click $($a[0]),$($a[1]) -> hwnd $($script:tw)"
        }
        'dbl' {
            Post-Mouse 0x200 0 $a[0] $a[1]; Start-Sleep -Milliseconds 500
            Post-Mouse 0x201 1 $a[0] $a[1]; Start-Sleep -Milliseconds 60
            Post-Mouse 0x202 0 $a[0] $a[1]; Start-Sleep -Milliseconds 60
            Post-Mouse 0x203 1 $a[0] $a[1]; Start-Sleep -Milliseconds 60
            Post-Mouse 0x202 0 $a[0] $a[1]; "dbl $($a[0]),$($a[1]) -> hwnd $($script:tw)"
        }
        'sdbl' {
            # 거리 화면용 더블클릭: 이동->누름->뗌->더블->뗌 을 한 번에 넣는다
            $t1 = Resolve-Point $a[0] $a[1]; $x = $t1[1]; $y = $t1[2]
            [W]::Burst($t1[0], [uint32[]](0x200, 0x201, 0x202, 0x200, 0x203, 0x202), [int[]](0, 1, 0, 0, 1, 0), [int[]]($x, $x, $x, $x, $x, $x), [int[]]($y, $y, $y, $y, $y, $y))
            "sdbl $($a[0]),$($a[1])"
        }
        'rclick' {
            Post-Mouse 0x200 0 $a[0] $a[1]; Start-Sleep -Milliseconds 500
            Post-Mouse 0x204 2 $a[0] $a[1]; Start-Sleep -Milliseconds 80
            Post-Mouse 0x205 0 $a[0] $a[1]; "rclick"
        }
        'drag' {
            # 끌기: 누름 -> 이동 8번 -> 뗌 을 한 번에 넣는다(사이에 이탈 메시지가 끼지 않게)
            $x1 = [int]$a[0]; $y1 = [int]$a[1]; $x2 = [int]$a[2]; $y2 = [int]$a[3]
            $t1 = Resolve-Point $x1 $y1; $cx = $t1[1]; $cy = $t1[2]; $dx = $x2 - $x1; $dy = $y2 - $y1
            $m = New-Object System.Collections.Generic.List[uint32]; $w = New-Object System.Collections.Generic.List[int]
            $xs = New-Object System.Collections.Generic.List[int]; $ys = New-Object System.Collections.Generic.List[int]
            $m.Add(0x200); $w.Add(0); $xs.Add($cx); $ys.Add($cy)
            $m.Add(0x201); $w.Add(1); $xs.Add($cx); $ys.Add($cy)
            for ($i = 1; $i -le 8; $i++) { $m.Add(0x200); $w.Add(1); $xs.Add($cx + [int]($dx * $i / 8)); $ys.Add($cy + [int]($dy * $i / 8)) }
            $m.Add(0x202); $w.Add(0); $xs.Add($cx + $dx); $ys.Add($cy + $dy)
            [W]::Burst($t1[0], $m.ToArray(), $w.ToArray(), $xs.ToArray(), $ys.ToArray()); "drag"
        }
        'type' {
            if ($script:tw -eq [IntPtr]::Zero) { [void](Resolve-Point 400 300) }
            [System.Text.Encoding]::RegisterProvider([System.Text.CodePagesEncodingProvider]::Instance)
            # 클라는 CP949 창이다. 한글은 WM_IME_CHAR(선행<<8|후행)로 보낸다
            $enc = [System.Text.Encoding]::GetEncoding(949)
            foreach ($ch in $rest.ToCharArray()) {
                $bs = $enc.GetBytes([string]$ch)
                if ($bs.Length -eq 1) { [void][W]::PostMessageA($script:tw, 0x102, [IntPtr][int]$bs[0], [IntPtr]1) }
                else { [void][W]::PostMessageA($script:tw, 0x286, [IntPtr](([int]$bs[0] -shl 8) -bor [int]$bs[1]), [IntPtr]1) }  # WM_IME_CHAR
                Start-Sleep -Milliseconds 30
            }
            "typed $($rest.Length)"
        }
        'typeime' {
            # Lime LEdit(가입 양식 등)은 WM_IME_CHAR 를 버리고 WM_IME_COMPOSITION 만 받는다(Lime 100148D0 / 10014440).
            # 글자마다 시작(0x10D) -> 조합 중(0x10F, GCS_COMPSTR 8) -> 완성(0x10F, GCS_RESULTSTR 0x800) -> 끝(0x10E).
            # wParam = CP949 선행<<8 | 후행. 한 바이트 문자는 WM_CHAR 로 보낸다.
            if ($script:tw -eq [IntPtr]::Zero) { [void](Resolve-Point 400 300) }
            [System.Text.Encoding]::RegisterProvider([System.Text.CodePagesEncodingProvider]::Instance)
            $enc = [System.Text.Encoding]::GetEncoding(949)
            foreach ($ch in $rest.ToCharArray()) {
                $bs = $enc.GetBytes([string]$ch)
                if ($bs.Length -eq 1) { [void][W]::PostMessageA($script:tw, 0x102, [IntPtr][int]$bs[0], [IntPtr]1) }
                else {
                    $wp = [IntPtr](([int]$bs[0] -shl 8) -bor [int]$bs[1])
                    [void][W]::SendMessage($script:tw, 0x10D, [IntPtr]0, [IntPtr]0)
                    [void][W]::SendMessage($script:tw, 0x10F, $wp, [IntPtr]0x8)
                    [void][W]::SendMessage($script:tw, 0x10F, $wp, [IntPtr]0x800)
                    [void][W]::SendMessage($script:tw, 0x10E, [IntPtr]0, [IntPtr]0)
                }
                Start-Sleep -Milliseconds 30
            }
            "typeime $($rest.Length)"
        }
        'key' {
            if ($script:tw -eq [IntPtr]::Zero) { [void](Resolve-Point 400 300) }
            $vk = [Convert]::ToInt32($a[0], 16)
            [void][W]::PostMessage($script:tw, 0x100, [IntPtr]$vk, [IntPtr]1); Start-Sleep -Milliseconds 50
            [void][W]::PostMessage($script:tw, 0x101, [IntPtr]$vk, [IntPtr]0xC0000001L); "key $vk"
        }
        'wait' { Start-Sleep -Milliseconds ([int]$a[0]); "wait" }
        'waitfor' {
            # 대상 창 안에 그 클래스의 자식 창이 보일 때까지 기다린다(기본 30초). 화면 전환은 창이 보일 때 13~16초까지 걸려
            # 고정 대기로는 다음 입력이 아직 없는 화면(메인 창)으로 가 엉뚱한 곳으로 이동한다.
            $limit = if ($a.Count -gt 1 -and $a[1]) { [int]$a[1] } else { 30000 }
            $sw = [System.Diagnostics.Stopwatch]::StartNew(); $found = $false
            while (-not $found -and $sw.ElapsedMilliseconds -lt $limit) {
                $script:seen = $false
                $cb4 = [W+EnumProc] {
                    param($ch, $l)
                    $s4 = New-Object System.Text.StringBuilder 256; [void][W]::GetClassName($ch, $s4, 256)
                    if ($s4.ToString() -eq $a[0] -and [W]::IsWindowVisible($ch)) { $script:seen = $true }
                    return $true
                }
                [void][W]::EnumChildWindows($h, $cb4, [IntPtr]::Zero)
                $found = $script:seen
                if (-not $found) { Start-Sleep -Milliseconds 250 }
            }
            if ($found) { Start-Sleep -Milliseconds 1000; "waitfor $($a[0]) $($sw.ElapsedMilliseconds)ms" }
            else { throw "waitfor: $($a[0]) 이(가) $limit ms 안에 보이지 않았다" }
        }
        default { "unknown: $name" }
    }
}
