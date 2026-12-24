using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace FourLeafLauncher
{
    /// <summary>
    /// 실행 중인 4Leaf 의 Rare.dll 소리 잠금 결함 두 가지를 메모리에서만 고친다.
    /// 1) 소리 스레드가 잠금을 쥔 채 잠들어 처음 듣는 효과음마다 몇 초씩 멈춤.
    /// 2) 소리를 지우고 재생·정지할 때 잠그지 않아 배경음악이 바뀔 때 가끔 튕김.
    /// 원인은 Server/tools/offscreen/README.md 에 있다. 같은 일을 하는 fix_sound_lock.ps1 과 바꾸는 내용이 같아야 한다.
    /// </summary>
    internal static class SoundFix
    {
        public const string Unknown = "Rare.dll 이 알려진 판과 달라 바꾸지 않았다";

        // Rare.dll 기준 상대 주소
        private const uint SleepCall = 0x18DDE;    // push 50 ; call [Sleep]
        private const uint SoundTable = 0x2CB64;   // 소리 객체 가상 함수표. 앞 네 칸이 삭제·재생·정지·되감기
        private const uint EnterSlot = 0x1A000, LeaveSlot = 0x1A018, SleepSlot = 0x1A024;
        private static readonly uint[] Functions = { 0x191D0, 0x19340, 0x19400, 0x19470 };

        /// <summary>결과 문장을 돌려준다. Rare.dll 이 아직 올라오지 않았으면 null 이다.</summary>
        public static string Apply(Process game)
        {
            uint rare = 0;
            game.Refresh();
            foreach (ProcessModule m in game.Modules)
                if (string.Equals(m.ModuleName, "Rare.dll", StringComparison.OrdinalIgnoreCase)) rare = U(m.BaseAddress);
            if (rare == 0) return null;

            IntPtr h = OpenProcess(0x0400 | 0x0008 | 0x0010 | 0x0020, false, game.Id); // QUERY_INFORMATION, VM_OPERATION, VM_READ, VM_WRITE
            if (h == IntPtr.Zero) throw new Win32Exception();
            try { return Patch(h, game, rare); }
            finally { CloseHandle(h); }
        }

        private static string Patch(IntPtr h, Process game, uint rare)
        {
            // 바꿀 자리가 모두 원래 코드인지 먼저 확인한다
            byte[] site = Read(h, rare + SleepCall, 8);
            bool sleepFixed = site[0] == 0xE8;
            if (!sleepFixed && !site.SequenceEqual(Code(new byte[] { 0x6A, 0x32, 0xFF, 0x15 }, rare + SleepSlot))) return Unknown;
            byte[] table = Read(h, rare + SoundTable, 16);
            int original = 0;
            for (int i = 0; i < 4; i++) if (BitConverter.ToUInt32(table, i * 4) == rare + Functions[i]) original++;
            if (original == 0 && sleepFixed) return "이미 고쳐져 있다";
            if (original != 4) return Unknown;

            IntPtr memory = VirtualAllocEx(h, IntPtr.Zero, (IntPtr)4096, 0x3000, 0x40); // COMMIT|RESERVE, 실행·읽기·쓰기
            if (memory == IntPtr.Zero) throw new Win32Exception();
            uint cave = U(memory);

            // 소리 갱신 함수 안: edi = 소리 컨텍스트, [edi+8] = 임계 구역. "놓고 → 잠자고 → 다시 잡는다"
            Write(h, cave, Code(
                new byte[] { 0xFF, 0x77, 0x08, 0xFF, 0x15 }, rare + LeaveSlot,  // push [edi+8] ; call [LeaveCriticalSection]
                new byte[] { 0x6A, 0x32, 0xFF, 0x15 }, rare + SleepSlot,        // push 50 ; call [Sleep]
                new byte[] { 0xFF, 0x77, 0x08, 0xFF, 0x15 }, rare + EnterSlot,  // push [edi+8] ; call [EnterCriticalSection]
                new byte[] { 0xC3 }));

            // ecx = 소리 객체, [ecx+38] = 소리 컨텍스트. 삭제하면 객체가 없어지므로 임계 구역 주소는 ebx 에 들고 있는다
            var newTable = new byte[16];
            for (int i = 0; i < 4; i++)
            {
                uint at = cave + 0x40 * (uint)(i + 1);
                bool hasArg = i == 0; // 삭제만 인자를 하나 받는다
                byte[] head = Code(
                    new byte[] { 0x53, 0x51, 0x8B, 0x59, 0x38, 0x8B, 0x5B, 0x08 },   // push ebx ; push ecx ; mov ebx,[ecx+38] ; mov ebx,[ebx+8]
                    new byte[] { 0x53, 0xFF, 0x15 }, rare + EnterSlot,               // push ebx ; call [EnterCriticalSection]
                    hasArg ? new byte[] { 0x59, 0xFF, 0x74, 0x24, 0x08, 0xE8 } : new byte[] { 0x59, 0xE8 }); // pop ecx ; (push [esp+8]) ; call 원래 함수
                Write(h, at, Code(head, unchecked(rare + Functions[i] - (at + (uint)head.Length + 4)),
                    new byte[] { 0x50, 0x53, 0xFF, 0x15 }, rare + LeaveSlot,         // push eax ; push ebx ; call [LeaveCriticalSection]
                    hasArg ? new byte[] { 0x58, 0x5B, 0xC2, 0x04, 0x00 } : new byte[] { 0x58, 0x5B, 0xC3 })); // pop eax ; pop ebx ; ret
                BitConverter.GetBytes(at).CopyTo(newTable, i * 4);
            }

            // 반쯤 바뀐 명령을 실행하지 않도록 게임 스레드를 잠깐 멈춘다
            var threads = new List<IntPtr>();
            try
            {
                game.Refresh();
                foreach (ProcessThread t in game.Threads)
                {
                    IntPtr th = OpenThread(0x0002, false, t.Id);
                    if (th == IntPtr.Zero) continue;
                    threads.Add(th);
                    SuspendThread(th);
                }
                if (!sleepFixed) Write(h, rare + SleepCall, Code(new byte[] { 0xE8 }, unchecked(cave - (rare + SleepCall + 5)), new byte[] { 0x90, 0x90, 0x90 }));
                Write(h, rare + SoundTable, newTable);
            }
            finally { foreach (IntPtr th in threads) { ResumeThread(th); CloseHandle(th); } }
            return "고쳤다";
        }

        /// <summary>바이트 배열과 32비트 값을 이어 붙인다.</summary>
        private static byte[] Code(params object[] parts)
        {
            return parts.SelectMany(p => p is uint ? BitConverter.GetBytes((uint)p) : (byte[])p).ToArray();
        }

        private static uint U(IntPtr p) { return unchecked((uint)p.ToInt32()); }
        private static IntPtr P(uint a) { return new IntPtr(unchecked((int)a)); }

        private static byte[] Read(IntPtr h, uint at, int length)
        {
            var b = new byte[length];
            IntPtr n;
            if (!ReadProcessMemory(h, P(at), b, (IntPtr)length, out n)) throw new Win32Exception();
            return b;
        }

        private static void Write(IntPtr h, uint at, byte[] b)
        {
            uint old, ignore;
            IntPtr n;
            if (!VirtualProtectEx(h, P(at), (IntPtr)b.Length, 0x40, out old)) throw new Win32Exception();
            bool ok = WriteProcessMemory(h, P(at), b, (IntPtr)b.Length, out n);
            int error = Marshal.GetLastWin32Error();
            VirtualProtectEx(h, P(at), (IntPtr)b.Length, old, out ignore);
            FlushInstructionCache(h, P(at), (IntPtr)b.Length);
            if (!ok) throw new Win32Exception(error);
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenThread(uint access, bool inherit, int id);
        [DllImport("kernel32.dll")] private static extern uint SuspendThread(IntPtr h);
        [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr at, IntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualProtectEx(IntPtr h, IntPtr at, IntPtr size, uint protect, out uint old);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(IntPtr h, IntPtr at, byte[] b, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr h, IntPtr at, byte[] b, IntPtr size, out IntPtr written);
        [DllImport("kernel32.dll")] private static extern bool FlushInstructionCache(IntPtr h, IntPtr at, IntPtr size);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    }
}
