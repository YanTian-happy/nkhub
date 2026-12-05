#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""netcraft 内存抓取器（v0.28.0）
用法：
    python tools\\scan-game-memory.py                 # 扫一次（自动挑最大的 netcraft 进程）
    python tools\\scan-game-memory.py --watch         # 常驻：每 2 秒扫一次，命中就 dump 并退出
    python tools\\scan-game-memory.py --needle 圣殿骑士 --needle 锋利

原理：游戏把配置表（item.txt / items_enchant.txt …）从 MPQ 读进内存后解析成对象；
名称与文本在内存里是明文 UTF-8，所以按字符串定位即可，不需要 MPQ listfile。
"""
import ctypes, ctypes.wintypes as wt, sys, os, time, json, subprocess

k32 = ctypes.WinDLL("kernel32", use_last_error=True)
READ = {0x01, 0x02, 0x04, 0x08, 0x20, 0x40, 0x80}
DEFAULT_NEEDLES = ["圣殿骑士", "传说火枪", "锋利", "骑士头盔", "item.txt"]

class MBI(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p), ("AllocationProtect", wt.DWORD),
                ("RegionSize", ctypes.c_size_t), ("State", wt.DWORD), ("Protect", wt.DWORD), ("Type", wt.DWORD)]

def pids(explicit=None):
    if explicit:
        return explicit
    out = []
    try:
        txt = subprocess.check_output(["tasklist", "/FI", "IMAGENAME eq netcraft.exe", "/FO", "CSV", "/NH"],
                                      stderr=subprocess.DEVNULL).decode("mbcs", "ignore")
        for line in txt.splitlines():
            parts = [p.strip('"') for p in line.split('","')]
            if len(parts) >= 2 and parts[1].isdigit():
                out.append(int(parts[1]))
    except Exception:
        pass
    return out

def regions(h):
    a = 0; m = MBI()
    while k32.VirtualQueryEx(h, ctypes.c_void_p(a), ctypes.byref(m), ctypes.sizeof(m)):
        b = m.BaseAddress or 0; s = m.RegionSize
        if m.State == 0x1000 and m.Protect in READ and 0 < s <= 512 * 1024 * 1024:
            yield b, s
        a = b + s
        if a <= 0: break

def rd(h, addr, size):
    buf = ctypes.create_string_buffer(size); n = ctypes.c_size_t(0)
    if k32.ReadProcessMemory(h, ctypes.c_void_p(addr), buf, ctypes.c_size_t(size), ctypes.byref(n)):
        return buf.raw[:n.value]
    return b""

def scan_once(needles, dump_dir, explicit=None, max_dump=6):
    os.makedirs(dump_dir, exist_ok=True)
    total = 0
    for pid in pids(explicit):
        h = k32.OpenProcess(0x400 | 0x10, False, pid)
        if not h:
            continue
        found = {}
        for base, size in regions(h):
            d = rd(h, base, size)
            if not d:
                continue
            for nd in needles:
                nb = nd.encode("utf-8")
                i = d.find(nb)
                if i < 0:
                    continue
                found.setdefault(nd, []).append(base + i)
                if len(found[nd]) <= max_dump:
                    lo = max(0, i - 2048); hi = min(len(d), i + 8192)
                    fn = os.path.join(dump_dir, "hit_%s_%x_%x.bin" % (nd.replace("/", "_"), pid, base + i))
                    open(fn, "wb").write(d[lo:hi])
        k32.CloseHandle(h)
        if found:
            print("pid %d 命中: %s" % (pid, {k: len(v) for k, v in found.items()}))
            total += sum(len(v) for v in found.values())
    return total

def main():
    args = sys.argv[1:]
    watch = "--watch" in args
    needles = []
    i = 0
    while i < len(args):
        if args[i] == "--needle" and i + 1 < len(args):
            needles.append(args[i + 1]); i += 2
        else:
            i += 1
    if not needles:
        needles = DEFAULT_NEEDLES
    dump_dir = os.environ.get("NKHUB_MEMDUMP") or os.path.join(os.environ.get("TEMP", r"F:\DSH工作区"), "nkhub_memdump")
    if not watch:
        n = scan_once(needles, dump_dir)
        print("命中总数:", n, "→", dump_dir)
        return
    print("常驻监听中（每 2 秒一次）… 现在去游戏里打开背包/箱子，命中会自动 dump 并退出")
    for round_ in range(150):
        n = scan_once(needles, dump_dir)
        if n:
            print("第 %d 轮命中 %d 处，已 dump → %s" % (round_ + 1, n, dump_dir))
            return
        time.sleep(2)
    print("超时未命中")

if __name__ == "__main__":
    main()
