// NkHub : 73-digboost.cs - split from 70-tools.cs on 2026-11-29 (no logic change).
// NkHub · 工具模块（版本备份 / 内存探测 / 自检 / 快捷移动 / 强化 / 物品刷新 / 学习 / 表格导出）

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
#if !NET8_0_OR_GREATER
// .NET 8 没有 System.Web.Script.Serialization；用 src\JsonCompat.cs 里的替身
using System.Web.Script.Serialization;
#endif
using System.Windows.Forms;
using System.Security.Cryptography;

namespace NkHub
{
    /// <summary>v0.21.22：风险层——向 netcraft.exe 写入「全秒」补丁（只改内存，关游戏即恢复）</summary>
    public static class DigBoost
    {
        const uint PROCESS_VM_OPERATION = 0x0008;
        const uint PROCESS_VM_WRITE = 0x0020;
        const uint PROCESS_VM_READ = 0x0010;
        const uint PROCESS_QUERY_INFORMATION = 0x0400;
        const uint PAGE_EXECUTE_READWRITE = 0x40;
        const uint LIST_MODULES_ALL = 0x03;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, IntPtr size, uint prot, out uint old);
        [DllImport("psapi.dll", SetLastError = true)]
        static extern bool EnumProcessModulesEx(IntPtr h, IntPtr[] mods, int cb, out int needed, uint filter);

        class Site
        {
            public string Name;
            public int Rva;
            public byte[] Orig;
            public byte[] Fast;
            public bool IsFloat;
        }

        static Site FloatSite(string name, int rva, float orig, float fast)
        {
            return new Site
            {
                Name = name,
                Rva = rva,
                IsFloat = true,
                Orig = BitConverter.GetBytes(orig),
                Fast = BitConverter.GetBytes(fast)
            };
        }

        static readonly Site[] Sites = new Site[]
        {
            new Site { Name = "挖掘判定", Rva = 0x4B6CC2,
                Orig = new byte[] { 0x0F, 0x82, 0xE9, 0x01, 0x00, 0x00 },
                Fast = new byte[] { 0x90, 0x90, 0x90, 0x90, 0x90, 0x90 } },
            FloatSite("挖掘上限", 0x1B7401C, 0.3f, 0.0005f),
            FloatSite("冷却常量A", 0x44CD4D0, 0.3f, 0.0005f),
            FloatSite("冷却常量B", 0x44CD4D8, 0.3f, 0.0005f)
        };

        static bool FindGame(out int pid, out string title)
        {
            pid = 0;
            title = "";
            try
            {
                foreach (var p in Process.GetProcessesByName("netcraft"))
                {
                    string t = "";
                    try { t = p.MainWindowTitle ?? ""; } catch { Diag.Swallowed++; }
                    if (t.IndexOf("奶块 [", StringComparison.Ordinal) >= 0)
                    {
                        pid = p.Id;
                        title = t;
                        return true;
                    }
                }
            }
            catch { Diag.Swallowed++; }
            return false;
        }

        static IntPtr ModuleBase(IntPtr h)
        {
            try
            {
                var mods = new IntPtr[1024];
                int needed;
                if (!EnumProcessModulesEx(h, mods, mods.Length * IntPtr.Size, out needed, LIST_MODULES_ALL))
                    return IntPtr.Zero;
                return mods[0];
            }
            catch { return IntPtr.Zero; }
        }

        static byte[] Read(IntPtr h, IntPtr addr, int len)
        {
            var buf = new byte[len];
            IntPtr got;
            if (!ReadProcessMemory(h, addr, buf, new IntPtr(len), out got)) return null;
            if (got.ToInt64() != len) return null;
            return buf;
        }

        static bool Write(IntPtr h, IntPtr addr, byte[] data)
        {
            uint old;
            VirtualProtectEx(h, addr, new IntPtr(data.Length), PAGE_EXECUTE_READWRITE, out old);
            IntPtr written;
            bool ok = WriteProcessMemory(h, addr, data, new IntPtr(data.Length), out written);
            uint back;
            VirtualProtectEx(h, addr, new IntPtr(data.Length), old, out back);
            return ok && written.ToInt64() == data.Length;
        }

        static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>读取补丁状态（只读，不改任何东西）</summary>
        public static object Status()
        {
            int pid;
            string title;
            if (!FindGame(out pid, out title))
                return new
                {
                    ok = true,
                    enabled = false,
                    pid = 0,
                    windowTitle = "",
                    message = "没找到奶块游戏窗口，先打开游戏进入画面",
                    sites = new object[0]
                };

            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, pid);
                if (h == IntPtr.Zero)
                    return new { ok = true, enabled = false, pid = pid, windowTitle = title, message = "打不开游戏进程（需要管理员权限）", sites = new object[0] };

                IntPtr baseAddr = ModuleBase(h);
                if (baseAddr == IntPtr.Zero)
                    return new { ok = true, enabled = false, pid = pid, windowTitle = title, message = "找不到 netcraft.exe 模块", sites = new object[0] };

                var list = new List<object>();
                int fastCount = 0;
                foreach (var s in Sites)
                {
                    byte[] cur = Read(h, (IntPtr)((long)baseAddr + s.Rva), s.Orig.Length);
                    bool fast = Same(cur, s.Fast);
                    if (fast) fastCount++;
                    string val = cur == null
                        ? "?"
                        : (s.IsFloat ? BitConverter.ToSingle(cur, 0).ToString("0.00000") : BitConverter.ToString(cur).Replace("-", "").ToLower());
                    list.Add(new { name = s.Name, value = val, fast = fast });
                }
                bool all = fastCount == Sites.Length;
                return new
                {
                    ok = true,
                    enabled = all,
                    pid = pid,
                    windowTitle = title,
                    message = all ? "全秒已生效" : (fastCount == 0 ? "当前是原版" : "部分补丁生效，建议点一次「还原原版」再重开"),
                    sites = list.ToArray()
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = "读取失败：" + ex.Message };
            }
            finally
            {
                if (h != IntPtr.Zero) CloseHandle(h);
            }
        }

        /// <summary>开启/还原全秒补丁</summary>
        public static object Set(bool on)
        {
            int pid;
            string title;
            if (!FindGame(out pid, out title))
                return new { ok = false, message = "没找到奶块游戏窗口，先打开游戏进入画面" };

            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, pid);
                if (h == IntPtr.Zero)
                    return new { ok = false, message = "打不开游戏进程（需要管理员权限）" };

                IntPtr baseAddr = ModuleBase(h);
                if (baseAddr == IntPtr.Zero)
                    return new { ok = false, message = "找不到 netcraft.exe 模块" };

                int done = 0;
                foreach (var s in Sites)
                {
                    IntPtr addr = (IntPtr)((long)baseAddr + s.Rva);
                    byte[] cur = Read(h, addr, s.Orig.Length);
                    if (cur == null) return new { ok = false, message = "读取「" + s.Name + "」失败" };

                    byte[] want = on ? s.Fast : s.Orig;
                    if (Same(cur, want)) { done++; continue; }
                    if (on && !Same(cur, s.Orig))
                        return new { ok = false, message = "「" + s.Name + "」字节不符，游戏版本可能变了" };
                    if (!Write(h, addr, want))
                        return new { ok = false, message = "写入「" + s.Name + "」失败" };
                    done++;
                }
                return new { ok = true, message = on ? "已开启全秒（4/4）" : "已还原原版（4/4）" };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = "操作失败：" + ex.Message };
            }
            finally
            {
                if (h != IntPtr.Zero) CloseHandle(h);
            }
        }
    }
}
