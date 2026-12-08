#!/usr/bin/env python3
"""Mini static analyzer for 4Leaf client binaries (x86-32, MSVC6).
usage: an.py <dll> <cmd> [args]      (<dll>: name under /game, or absolute path e.g. /work/Dice_unpacked.dll)
  strs [minlen]                 C strings in .rdata/.data with referencing functions
  func <addr> [maxins] [end]    annotated disassembly of a function (jump tables expanded)
  range <lo> <hi>               disassemble an address range
  xref <addr>...                instructions referencing an address (imm/disp)
  callers <addr>...             direct call/jmp sites
  vcalls <off> [lo hi] [nb]     indirect calls `call [reg+off]` (virtual sends) with preceding instructions
  calls <import-substr> [nb]    call sites of an import (with function + preceding pushes)
  dump <addr>... <n>            n dwords at each address (vtables)
  funcs | vtables | imports
Caches (disassembly, function list) are written to /work.
"""
import sys, os, re, struct, pickle, bisect
import pefile
from capstone import Cs, CS_ARCH_X86, CS_MODE_32

GAME = '/game'
dll = sys.argv[1]
cmd = sys.argv[2]
args = sys.argv[3:]

pe = pefile.PE(dll if dll.startswith('/') else os.path.join(GAME, dll))
BASE = pe.OPTIONAL_HEADER.ImageBase
img = pe.get_memory_mapped_image()
secs = {s.Name.rstrip(b'\0').decode(): (BASE + s.VirtualAddress, BASE + s.VirtualAddress + max(s.Misc_VirtualSize, s.SizeOfRawData)) for s in pe.sections}
TEXT = secs['.text']

def rd(va, n):
    o = va - BASE
    return img[o:o + n]

def u32(va):
    return struct.unpack('<I', rd(va, 4))[0]

def in_sec(va, name):
    s = secs.get(name)
    return s and s[0] <= va < s[1]

def in_text(va):
    return TEXT[0] <= va < TEXT[1]

# imports
IMP = {}
if hasattr(pe, 'DIRECTORY_ENTRY_IMPORT'):
    for d in pe.DIRECTORY_ENTRY_IMPORT:
        for i in d.imports:
            nm = i.name.decode() if i.name else 'ord%d' % i.ordinal
            IMP[i.address] = d.dll.decode().split('.')[0] + '!' + nm
EXP = {}
if hasattr(pe, 'DIRECTORY_ENTRY_EXPORT'):
    for e in pe.DIRECTORY_ENTRY_EXPORT.symbols:
        EXP[BASE + e.address] = (e.name or b'').decode()

def cstr(va, maxlen=200):
    try:
        b = rd(va, maxlen)
    except Exception:
        return None
    z = b.find(b'\0')
    if z < 2:
        return None
    s = b[:z]
    if any(c < 0x20 and c not in (9, 10, 13) for c in s):
        return None
    try:
        t = s.decode('cp949')
    except Exception:
        return None
    # mostly printable
    return t

CACHE = '/work/cache_%s.pkl' % os.path.basename(dll)
if os.path.exists(CACHE):
    INS = pickle.load(open(CACHE, 'rb'))
else:
    md = Cs(CS_ARCH_X86, CS_MODE_32)
    md.skipdata = True
    code = rd(TEXT[0], TEXT[1] - TEXT[0])
    INS = []
    for i in md.disasm_lite(code, TEXT[0]):
        INS.append(i)  # (addr,size,mnem,op)
    pickle.dump(INS, open(CACHE, 'wb'))
ADDRS = [i[0] for i in INS]

def idx_of(va):
    k = bisect.bisect_left(ADDRS, va)
    return k

HEX = re.compile(r'0x[0-9a-f]+')

# function starts: call targets + exports + vtable entries
def build_funcs():
    fs = set(EXP)
    for a, s, m, o in INS:
        if m == 'call' and o.startswith('0x'):
            t = int(o, 16)
            if in_text(t):
                fs.add(t)
    # pointer arrays in .rdata/.data
    for sn in ('.rdata', '.data'):
        if sn not in secs: continue
        lo, hi = secs[sn]
        va = lo
        while va + 4 <= hi:
            try:
                p = u32(va)
            except Exception:
                break
            if in_text(p):
                # only accept if instruction boundary
                k = idx_of(p)
                if k < len(ADDRS) and ADDRS[k] == p:
                    # prev byte padding or ret
                    fs.add(p)
            va += 4
    return sorted(fs)

FCACHE = '/work/funcs_%s.pkl' % os.path.basename(dll)
if os.path.exists(FCACHE):
    FUNCS = pickle.load(open(FCACHE, 'rb'))
else:
    FUNCS = build_funcs()
    pickle.dump(FUNCS, open(FCACHE, 'wb'))

def func_of(va):
    k = bisect.bisect_right(FUNCS, va) - 1
    return FUNCS[k] if k >= 0 else None

def ann(op):
    notes = []
    for h in HEX.findall(op):
        v = int(h, 16)
        if v in IMP:
            notes.append(IMP[v])
        elif v in EXP:
            notes.append('exp:' + EXP[v])
        elif BASE <= v < BASE + 0x200000 and not in_text(v):
            s = cstr(v)
            if s:
                notes.append(repr(s[:80]))
    return notes

def jumptable(op):
    m = re.search(r'dword ptr \[(\w+)\*4 \+ (0x[0-9a-f]+)\]', op)
    if not m:
        return None
    t = int(m.group(2), 16)
    out = []
    va = t
    while True:
        try:
            p = u32(va)
        except Exception:
            break
        if not in_text(p):
            break
        out.append(p)
        va += 4
        if len(out) > 400: break
    return t, out

def bytetable(ins_list, k):
    # look back for movzx reg, byte ptr [reg + TABLE]
    for j in range(max(0, k - 4), k):
        a, s, m, o = ins_list[j]
        mm = re.search(r'byte ptr \[(\w+) \+ (0x[0-9a-f]+)\]', o)
        if m == 'movzx' and mm:
            return int(mm.group(2), 16)
    return None

def dis_func(start, maxins=1500, end=None):
    k = idx_of(start)
    if end is None:
        nf = bisect.bisect_right(FUNCS, start)
        end = FUNCS[nf] if nf < len(FUNCS) else TEXT[1]
    out = []
    n = 0
    while k < len(INS) and INS[k][0] < end and n < maxins:
        a, s, m, o = INS[k]
        line = '%08X  %-6s %s' % (a, m, o)
        notes = ann(o)
        if m == 'call' and o.startswith('0x'):
            t = int(o, 16)
            if t in EXP: notes.append('exp:' + EXP[t])
        if notes:
            line += '   ; ' + ' | '.join(notes)
        out.append(line)
        if m == 'jmp':
            jt = jumptable(o)
            if jt:
                tbl, tg = jt
                bt = bytetable(INS, k)
                if bt is not None:
                    # byte index table: case -> idx
                    nidx = len(tg)
                    cases = {}
                    v = 0
                    while v < 1024:
                        b = rd(bt + v, 1)[0]
                        if b >= nidx: break
                        cases.setdefault(b, []).append(v)
                        v += 1
                    for i, t in enumerate(tg):
                        out.append('            case(idx %d) %s -> %08X' % (i, compress(cases.get(i, [])), t))
                    # tables are after code; extend end
                else:
                    for i, t in enumerate(tg):
                        out.append('            case %d -> %08X' % (i, t))
                end = max(end, max(tg) + 1) if tg else end
        k += 1
        n += 1
    return out

def compress(vals):
    if not vals: return '-'
    rs = []
    s = p = vals[0]
    for v in vals[1:]:
        if v == p + 1:
            p = v; continue
        rs.append((s, p)); s = p = v
    rs.append((s, p))
    return ','.join(str(a) if a == b else '%d..%d' % (a, b) for a, b in rs[:12]) + ('...' if len(rs) > 12 else '')

if cmd == 'func':
    a = int(args[0], 16)
    mx = int(args[1]) if len(args) > 1 else 1500
    end = int(args[2], 16) if len(args) > 2 else None
    print('\n'.join(dis_func(a, mx, end)))
elif cmd == 'funcs':
    for f in FUNCS: print('%08X %s' % (f, EXP.get(f, '')))
elif cmd == 'xref':
    for a0 in args:
        tgt = '0x%x' % int(a0, 16)
        for a, s, m, o in INS:
            if re.search(re.escape(tgt) + r'\b', o):
                print('%08X [fn %08X] %s %s' % (a, func_of(a) or 0, m, o))
elif cmd == 'strs':
    mn = int(args[0]) if args else 3
    refs = {}
    for a, s, m, o in INS:
        for h in HEX.findall(o):
            v = int(h, 16)
            if BASE <= v < BASE + 0x200000 and not in_text(v):
                refs.setdefault(v, set()).add(func_of(a) or 0)
    for v in sorted(refs):
        st = cstr(v)
        if st and len(st) >= mn:
            print('%08X %-60s fn=%s' % (v, repr(st)[:120], ','.join('%08X' % f for f in sorted(refs[v]))[:200]))
elif cmd == 'calls':
    sub = args[0]
    nb = int(args[1]) if len(args) > 1 else 10
    targets = {a for a, n in IMP.items() if sub in n}
    for k, (a, s, m, o) in enumerate(INS):
        if m == 'call':
            hs = HEX.findall(o)
            if hs and int(hs[-1], 16) in targets:
                print('--- %08X [fn %08X] %s' % (a, func_of(a) or 0, IMP[int(hs[-1], 16)]))
                for j in range(max(0, k - nb), k + 1):
                    aa, ss, mm, oo = INS[j]
                    nt = ann(oo)
                    print('    %08X %-6s %s%s' % (aa, mm, oo, ('   ; ' + ' | '.join(nt)) if nt else ''))
elif cmd == 'vtables':
    for sn in ('.rdata',):
        lo, hi = secs[sn]
        va = lo
        run = []
        while va + 4 <= hi:
            p = u32(va)
            if in_text(p):
                run.append((va, p))
            else:
                if len(run) >= 4:
                    print('VT %08X n=%d: %s' % (run[0][0], len(run), ' '.join('%08X' % x[1] for x in run)))
                run = []
            va += 4
elif cmd == 'imports':
    for a, n in sorted(IMP.items()): print('%08X %s' % (a, n))
elif cmd == 'dump':
    for a0 in args[:-1]:
        a = int(a0, 16); n = int(args[-1])
        print('%08X: %s' % (a, ' '.join('%08X' % u32(a + 4 * i) for i in range(n))))
elif cmd == 'range':
    lo = int(args[0], 16); hi = int(args[1], 16)
    print(chr(10).join(dis_func(lo, 100000, hi)))
elif cmd == 'callers':
    for a0 in args:
        t = int(a0, 16)
        for k, (a, s_, m, o) in enumerate(INS):
            if m in ('call', 'jmp') and o == '0x%x' % t:
                print('%08X [fn %08X] %s %s' % (a, func_of(a) or 0, m, o))
elif cmd == 'vcalls':
    # vcalls <hexoff> [lo hi] [nb]: indirect calls via [reg + off] with preceding instructions
    off = '0x%x' % int(args[0], 16)
    lo = int(args[1], 16) if len(args) > 1 else TEXT[0]
    hi = int(args[2], 16) if len(args) > 2 else TEXT[1]
    nb = int(args[3]) if len(args) > 3 else 10
    pat = re.compile(r'^dword ptr \[e[a-z]{2} \+ ' + off + r'\]$')
    for k, (a, s_, m, o) in enumerate(INS):
        if lo <= a < hi and m == 'call' and pat.match(o):
            print('--- %08X [fn %08X] call %s' % (a, func_of(a) or 0, o))
            for j in range(max(0, k - nb), k):
                aa, ss, mm, oo = INS[j]
                nt = ann(oo)
                print('    %08X %-6s %s%s' % (aa, mm, oo, ('   ; ' + ' | '.join(nt)) if nt else ''))
