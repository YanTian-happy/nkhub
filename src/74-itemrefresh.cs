// NkHub : 74-itemrefresh.cs - split from 70-tools.cs on 2026-11-29 (no logic change).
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
// ==================== 物品字典刷新（v0.10.03）====================
// 数据来源：游戏本地化文件 netcraft.mo（英文名→中文名）+ 游戏进程内存里的物品 id
// 输出：<exe目录>\modules\data\items_meta.json（优先级高于 exe 内嵌字典，无需重编译）
public static class ItemRefresh
{
    /// <summary>游戏安装目录（可在 settings 里改）</summary>
    public static string GameDir = @"D:\4399奶块";

    // ---------- gettext .mo 解析 ----------
    public static Dictionary<string, string> LoadMo(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return map;
        byte[] d = File.ReadAllBytes(path);
        if (d.Length < 28 || BitConverter.ToUInt32(d, 0) != 0x950412deu) return map;
        uint nstr = BitConverter.ToUInt32(d, 8);
        uint origOff = BitConverter.ToUInt32(d, 12);
        uint transOff = BitConverter.ToUInt32(d, 16);
        for (uint i = 0; i < nstr; i++)
        {
            int oi = (int)(origOff + i * 8), ti = (int)(transOff + i * 8);
            if (oi + 8 > d.Length || ti + 8 > d.Length) break;
            uint oLen = BitConverter.ToUInt32(d, oi), oOff = BitConverter.ToUInt32(d, oi + 4);
            uint tLen = BitConverter.ToUInt32(d, ti), tOff = BitConverter.ToUInt32(d, ti + 4);
            if (oOff + oLen > d.Length || tOff + tLen > d.Length) continue;
            string k = Encoding.UTF8.GetString(d, (int)oOff, (int)oLen);
            string v = Encoding.UTF8.GetString(d, (int)tOff, (int)tLen);
            if (k.Length > 0 && v.Length > 0 && !map.ContainsKey(k)) map[k] = v;
        }
        return map;
    }

    /// <summary>把 ore_zoisite 变成 "Ore Zoisite"（无中文名时的兜底显示）</summary>
    public static string PrettyName(string shortName)
    {
        if (string.IsNullOrEmpty(shortName)) return "";
        var sb = new StringBuilder();
        bool up = true;
        foreach (char c in shortName)
        {
            if (c == '_')
            {
                if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
                up = true;
                continue;
            }
            if (up && c >= 'a' && c <= 'z') { sb.Append((char)(c - 32)); up = false; }
            else { sb.Append(c); up = false; }
        }
        return sb.ToString().Trim();
    }

    /// <summary>归一化：只留字母数字并转小写，用于匹配 id 与英文名</summary>
    static string Norm(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.ToLowerInvariant())
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
        return sb.ToString();
    }

    // ---------- 进程内存扫描 ----------
    const uint PROCESS_VM_READ = 0x0010, PROCESS_QUERY_INFORMATION = 0x0400;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI mbi, IntPtr len);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    struct MBI
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    /// <summary>扫描游戏进程内存，收集所有物品 id</summary>
    public static HashSet<string> ScanIds(Action<string> log)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var rx = new Regex(@"(?:default|weaponry|farming|stairs|doors):[a-z0-9_]{2,48}", RegexOptions.Compiled);
        string[] names = { "netcraft", "netcraft2", "netcraft3", "netcraft_win", "NetCraft" };
        int procs = 0, regions = 0;
        foreach (string nm in names)
        {
            Process[] ps;
            try { ps = Process.GetProcessesByName(nm); } catch { continue; }
            foreach (Process p in ps)
            {
                IntPtr h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, (uint)p.Id);
                if (h == IntPtr.Zero) continue;
                procs++;
                try
                {
                    long addr = 0;
                    int mbiSize = Marshal.SizeOf(typeof(MBI));
                    byte[] buf = new byte[1024 * 1024];
                    while (addr < 0x7FFFFFFF0000L)
                    {
                        MBI mbi;
                        if (VirtualQueryEx(h, (IntPtr)addr, out mbi, (IntPtr)mbiSize) == IntPtr.Zero) break;
                        long size = (long)mbi.RegionSize;
                        if (size <= 0) break;
                        uint prot = mbi.Protect & 0xFF;
                        // 可读页：READONLY(02) / READWRITE(04) / WRITECOPY(08) / EXEC_READ(20) / EXEC_RW(40) / EXEC_WC(80)
                        bool readable = mbi.State == 0x1000 &&
                                        (mbi.Protect & 0x100) == 0 &&
                                        (prot == 0x02 || prot == 0x04 || prot == 0x08 ||
                                         prot == 0x20 || prot == 0x40 || prot == 0x80);
                        if (readable)
                        {
                            int chunk = (int)Math.Min(size, buf.Length);
                            IntPtr read;
                            if (ReadProcessMemory(h, mbi.BaseAddress, buf, (IntPtr)chunk, out read) && (long)read > 0)
                            {
                                string s = Encoding.UTF8.GetString(buf, 0, (int)read);
                                foreach (Match m in rx.Matches(s)) ids.Add(m.Value);
                            }
                        }
                        regions++;
                        addr = (long)mbi.BaseAddress + size;
                    }
                }
                catch { Diag.Swallowed++; }
                finally { CloseHandle(h); }
            }
        }
        if (log != null) log("已扫描游戏进程 " + procs + " 个，区域 " + regions + "，id " + ids.Count);
        return ids;
    }

    // ---------- 运行时就地解析（不扫内存）----------
    static Dictionary<string, string> _moIdx;
    static readonly object _moLock = new object();
    static readonly Dictionary<string, string> _resolveCache =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>自动找游戏目录下的 netcraft.mo</summary>
    public static string MoPath()
    {
        var cands = new List<string>();
        cands.Add(GameDir);
        try
        {
            // 从运行中的游戏进程反推安装目录
            foreach (string nm in new[] { "netcraft", "netcraft2", "netcraft3" })
            {
                Process[] ps;
                try { ps = Process.GetProcessesByName(nm); } catch { continue; }
                foreach (Process p in ps)
                {
                    try
                    {
                        string f = p.MainModule.FileName;
                        if (!string.IsNullOrEmpty(f)) cands.Add(Path.GetDirectoryName(f));
                    }
                    catch { Diag.Swallowed++; }
                }
            }
        }
        catch { Diag.Swallowed++; }
        foreach (string d0 in cands)
        {
            if (string.IsNullOrEmpty(d0)) continue;
            // 游戏 exe 在 bin\ 下，mo 在上一级的 tmp\locale\zh_CN\ ；两处都试
            foreach (string d in new[] { d0, Path.GetDirectoryName(d0) })
            {
                if (string.IsNullOrEmpty(d)) continue;
                try
                {
                    string p = Path.Combine(d, Path.Combine("tmp", Path.Combine("locale", Path.Combine("zh_CN", "netcraft.mo"))));
                    if (File.Exists(p)) return p;
                }
                catch { Diag.Swallowed++; }
            }
        }
        return Path.Combine(GameDir, Path.Combine("tmp", Path.Combine("locale", Path.Combine("zh_CN", "netcraft.mo"))));
    }

    static Dictionary<string, string> MoIndex()
    {
        lock (_moLock)
        {
            if (_moIdx != null) return _moIdx;
            var idx = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var mo = LoadMo(MoPath());
                foreach (var kv in mo)
                {
                    string n = Norm(kv.Key);
                    if (n.Length > 0 && !idx.ContainsKey(n)) idx[n] = kv.Value;
                }
            }
            catch { Diag.Swallowed++; }
            _moIdx = idx;
            return idx;
        }
    }

    /// <summary>按 id 现场解析中文名；解析不到返回 null。零内存扫描。</summary>
    public static string ResolveName(string itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return null;
        string cached;
        if (_resolveCache.TryGetValue(itemId, out cached)) return cached.Length == 0 ? null : cached;
        string result = null;
        try
        {
            int c = itemId.LastIndexOf(':');
            string shortName = c >= 0 && c < itemId.Length - 1 ? itemId.Substring(c + 1) : itemId;
            string v;
            if (MoIndex().TryGetValue(Norm(shortName), out v) && !string.IsNullOrEmpty(v)) result = v;
        }
        catch { Diag.Swallowed++; }
        _resolveCache[itemId] = result ?? "";
        return result;
    }

    /// <summary>清空缓存（刷新字典或改游戏目录后调用）</summary>
    public static void ResetRuntimeCache()
    {
        lock (_moLock)
        {
            _moIdx = null;
            _resolveCache.Clear();
        }
    }

    // ---------- 主流程 ----------
    /// <summary>重建字典，返回可读的结果摘要</summary>
    /// <param name="full">true=扫游戏内存枚举全部 id（慢，需游戏运行）；false=只按现有 id 重读 .mo 刷新名字（快，不扫内存）</param>
    public static string Run(bool full, Action<string> log)
    {
        var sb = new StringBuilder();
        if (log == null) log = delegate { };

        string mo = Path.Combine(GameDir, Path.Combine("tmp", Path.Combine("locale", Path.Combine("zh_CN", "netcraft.mo"))));
        var moMap = LoadMo(mo);
        if (moMap.Count == 0)
        {
            return "找不到或解析失败：\n" + mo + "\n\n请确认游戏装在 " + GameDir + "，或在设置里改「游戏目录」。";
        }
        log("本地化条目 " + moMap.Count);
        sb.AppendLine("本地化条目：" + moMap.Count);

        var moIdx = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in moMap)
        {
            string n = Norm(kv.Key);
            if (n.Length > 0 && !moIdx.ContainsKey(n)) moIdx[n] = kv.Value;
        }

        HashSet<string> ids;
        if (full)
        {
            ids = ScanIds(log);
            sb.AppendLine("游戏内存物品 id：" + ids.Count);
            if (ids.Count == 0)
            {
                sb.AppendLine("（游戏没运行？只能刷新已有条目的名字，无法发现新物品）");
            }
        }
        else
        {
            ids = new HashSet<string>(StringComparer.Ordinal);
            sb.AppendLine("模式：只刷新名字（不扫内存）");
        }

        // 读现有字典
        var meta = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        string cur = Store.ReadStaticText("items_meta.json");
        if (!string.IsNullOrEmpty(cur))
        {
            try
            {
                var d = Store.Ser.Deserialize<Dictionary<string, Dictionary<string, string>>>(cur);
                if (d != null) meta = d;
            }
            catch { Diag.Swallowed++; }
        }
        sb.AppendLine("现有字典：" + meta.Count);
        int before = meta.Count;

        // 合并
        int added = 0, corrected = 0;
        var work = ids.Count > 0 ? ids : new HashSet<string>(meta.Keys);
        foreach (string iid in work)
        {
            int ci = iid.LastIndexOf(':');
            if (ci <= 0 || ci >= iid.Length - 1) continue;
            string shortName = iid.Substring(ci + 1);
            string name;
            bool zh = moIdx.TryGetValue(Norm(shortName), out name);
            if (!zh) name = PrettyName(shortName);   // 没中文名就用英文派生名
            bool hasIcon = false;
            try { hasIcon = Program.PackHas("icons/" + shortName + ".png"); } catch { Diag.Swallowed++; }
            if (meta.ContainsKey(iid))
            {
                if (!zh) continue;                    // 没中文名就不要覆盖已有名字
                string old;
                if (meta[iid].TryGetValue("name", out old) && old != name) { meta[iid]["name"] = name; corrected++; }
                if (!meta[iid].ContainsKey("icon")) meta[iid]["icon"] = shortName + ".png";
            }
            else
            {
                if (!zh && !hasIcon) continue;        // 既没中文名也没图标 → 不进字典
                var v = new Dictionary<string, string>();
                v["name"] = name;
                v["icon"] = shortName + ".png";
                meta[iid] = v;
                added++;
            }
        }

        // 手工映射（少数 id 与图标/名字不对应的物品）
        int manual = 0;
        try
        {
            string mtxt = Store.ReadStaticText("items_manual.json");
            if (!string.IsNullOrEmpty(mtxt))
            {
                var mm = Store.Ser.Deserialize<Dictionary<string, Dictionary<string, string>>>(mtxt);
                if (mm != null)
                {
                    foreach (var kv in mm)
                    {
                        if (kv.Value == null) continue;
                        Dictionary<string, string> cur2;
                        if (meta.TryGetValue(kv.Key, out cur2))
                        {
                            string nv; if (kv.Value.TryGetValue("name", out nv)) cur2["name"] = nv;
                            string iv; if (kv.Value.TryGetValue("icon", out iv)) cur2["icon"] = iv;
                        }
                        else meta[kv.Key] = kv.Value;
                        manual++;
                    }
                }
            }
        }
        catch { Diag.Swallowed++; }
        if (manual > 0) sb.AppendLine("手工映射：" + manual + " 条");

        sb.AppendLine("新增：" + added + "  纠正：" + corrected);
        sb.AppendLine("合计：" + meta.Count + "（原 " + before + "）");

        // 写 modules\data\items_meta.json
        string dir = Program.ModulesDir();
        if (string.IsNullOrEmpty(dir))
        {
            sb.AppendLine("失败：拿不到模块目录");
            return sb.ToString();
        }
        string outDir = Path.Combine(dir, "data");
        try
        {
            Directory.CreateDirectory(outDir);
            string json = Store.Ser.Serialize(meta);
            string outPath = Path.Combine(outDir, "items_meta.json");
            File.WriteAllText(outPath, json, new UTF8Encoding(false));
            sb.AppendLine("已写入：" + outPath);
        }
        catch (Exception ex)
        {
            sb.AppendLine("写入失败：" + ex.Message);
        }

        // 重载
        ResetRuntimeCache();
        try { Store.LoadMeta(); sb.AppendLine("已重新载入"); } catch { Diag.Swallowed++; }

        return sb.ToString();
    }
}
}
