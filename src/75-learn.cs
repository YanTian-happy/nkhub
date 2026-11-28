// NkHub : 75-learn.cs - split from 70-tools.cs on 2026-11-29 (no logic change).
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
    /// <summary>
    /// v0.10.20：从 仓库管理中枢(v2.2/v2.5) 的 warehouse.db 自动收割名字对照表。
    /// 每次在那边开箱，它就把「宝石 id→名字 / 宝石词条 id→名字 / 物品 id→名字」写进库，
    /// 我们启动时扫一遍合并，覆盖面会随着使用自然涨到 100%。
    /// 只读它的库，不修改。
    /// </summary>
    public static class Learn
    {
        static string MapFile()
        {
            return System.IO.Path.Combine(Store.DataDir, "learned_maps.json");
        }

        public class Pack
        {
            public Dictionary<string, string> gemNames = new Dictionary<string, string>();
            public Dictionary<string, string> gemEffects = new Dictionary<string, string>();
            public Dictionary<string, string> items = new Dictionary<string, string>();
            public string updatedAt = "";
            public int harvests = 0;
        }

        public static Pack Data = new Pack();

        public static void Load()
        {
            try
            {
                string f = MapFile();
                if (!File.Exists(f)) { Data = new Pack(); }
                else
                {
                    var d = Store.Ser.Deserialize<Pack>(File.ReadAllText(f, Encoding.UTF8));
                    Data = d ?? new Pack();
                }
            }
            catch { Data = new Pack(); }
            if (Data.gemNames == null) Data.gemNames = new Dictionary<string, string>();
            if (Data.gemEffects == null) Data.gemEffects = new Dictionary<string, string>();
            if (Data.items == null) Data.items = new Dictionary<string, string>();

            // 叠加到运行期表（学习到的优先）
            Store.LearnedGemNames = Data.gemNames;
            Store.LearnedGemEffectNames = Data.gemEffects;
            foreach (var kv in Data.gemNames) Store.GemNames[kv.Key] = kv.Value;
            foreach (var kv in Data.gemEffects) Store.GemEffectNames[kv.Key] = kv.Value;
        }

        public static string Save()
        {
            try
            {
                Data.updatedAt = DateTime.Now.ToString("o");
                string f = MapFile();
                string tmp = f + ".tmp";
                File.WriteAllText(tmp, Store.Ser.Serialize(Data), new UTF8Encoding(false));
                if (File.Exists(f)) File.Delete(f);
                File.Move(tmp, f);
                return "已保存";
            }
            catch (Exception ex) { return "保存失败：" + ex.Message; }
        }

        /// <summary>找 warehouse.db：设置目录 → 常见位置</summary>
        public static string FindWarehouse()
        {
            try
            {
                var cands = new List<string>();
                string dl = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (Directory.Exists(dl))
                {
                    foreach (var d in Directory.GetDirectories(dl))
                    {
                        string nm = System.IO.Path.GetFileName(d);
                        if (nm.IndexOf("仓库", StringComparison.Ordinal) >= 0 ||
                            nm.IndexOf("box", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string p = System.IO.Path.Combine(d, "data", "warehouse.db");
                            if (File.Exists(p)) cands.Add(p);
                        }
                    }
                }
                string own = System.IO.Path.Combine(Store.DataDir, "warehouse.db");
                if (File.Exists(own)) cands.Add(own);

                if (cands.Count == 0) return "";
                cands.Sort((a, b) => File.GetLastWriteTime(b).CompareTo(File.GetLastWriteTime(a)));
                return cands[0];
            }
            catch { return ""; }
        }

        /// <summary>收割一次；返回新增条数</summary>
        public static object Harvest(string dbPath)
        {
            try
            {
                if (string.IsNullOrEmpty(dbPath)) dbPath = FindWarehouse();
                if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
                    return new { ok = false, message = "没找到 warehouse.db（在 仓库管理中枢 目录下 data\\warehouse.db）" };

                var db = new MiniSqlite(dbPath);
                var tables = db.ReadMaster();
                var tItems = tables.Find(t => t.Name == "chest_items");
                if (tItems == null) return new { ok = false, message = "库里没有 chest_items 表" };

                int newGemId = 0, newEff = 0, newItem = 0;
                int scanned = 0;
                var rows = db.WalkTable((int)tItems.RootPage);
                foreach (var r in rows)
                {
                    scanned++;
                    // 列：0 cx 1 cy 2 cz 3 slot 4 item_id 5 name 6 count 7 durable 8 attrs 9 gems ...
                    string iid = r.Str(4);
                    string iname = r.Str(5);
                    if (!string.IsNullOrEmpty(iid) && !string.IsNullOrEmpty(iname))
                    {
                        string norm = Store.NormalizeId(iid);
                        if (!Data.items.ContainsKey(norm)) { Data.items[norm] = iname; newItem++; }
                    }

                    string gj = r.Str(9);
                    if (string.IsNullOrEmpty(gj) || gj == "[]" || gj == "null") continue;
                    List<Dictionary<string, object>> arr = null;
                    try { arr = Store.Ser.Deserialize<List<Dictionary<string, object>>>(gj); }
                    catch { Diag.Swallowed++; }
                    if (arr == null) continue;
                    foreach (var g in arr)
                    {
                        object gidO, gnO;
                        if (g.TryGetValue("gem_id", out gidO) && g.TryGetValue("name", out gnO))
                        {
                            string gid = Convert.ToString(gidO), gn = Convert.ToString(gnO);
                            if (!string.IsNullOrEmpty(gid) && !string.IsNullOrEmpty(gn) && !Data.gemNames.ContainsKey(gid))
                            { Data.gemNames[gid] = gn; newGemId++; }
                        }
                        object effO;
                        if (!g.TryGetValue("effects", out effO)) continue;
                        var effs = Store.Ser.ConvertToType<List<Dictionary<string, object>>>(effO);
                        if (effs == null) continue;
                        foreach (var e in effs)
                        {
                            object eidO, enO;
                            if (!e.TryGetValue("id", out eidO) || !e.TryGetValue("name", out enO)) continue;
                            string eid = Convert.ToString(eidO), en = Convert.ToString(enO);
                            if (!string.IsNullOrEmpty(eid) && !string.IsNullOrEmpty(en) && !Data.gemEffects.ContainsKey(eid))
                            { Data.gemEffects[eid] = en; newEff++; }
                        }
                    }
                }

                Data.harvests++;
                string sv = Save();
                Load();   // 立即生效

                return new
                {
                    ok = true,
                    db = dbPath,
                    scanned,
                    newGemId, newEff, newItem,
                    totalGemId = Data.gemNames.Count,
                    totalEff = Data.gemEffects.Count,
                    totalItem = Data.items.Count,
                    message = string.Format("收割完成：新增 宝石{0} / 词条{1} / 物品{2}；累计 宝石{3} 词条{4} 物品{5}（{6}）",
                        newGemId, newEff, newItem, Data.gemNames.Count, Data.gemEffects.Count, Data.items.Count, sv)
                };
            }
            catch (Exception ex) { return new { ok = false, message = "收割失败：" + ex.Message }; }
        }
    }

    /// <summary>
    /// v0.11.01：从 仓库管理中枢(v2.2/v2.5) 的运行内存里抽取奶块原始数据表。
    /// 原理：v2.2 用标准 UPX 加壳，运行时会解压到内存，里面有三张制表符数据表：
    ///   ① 物品表  #道具英文名 道具中文称 …
    ///   ② 词条表  id szName szDesc …
    ///   ③ 数字表  #id 名字   （66445 -> default:gemstone_level_3_2）
    /// 三表 join 得到「数字 id -> 中文名」的完整链路。
    /// 抽完写到 modules\data\，重启后生效，之后完全不需要 v2.2。
    /// </summary>
    public static class TableDump
    {
        const uint PROC_VM_READ = 0x0010, PROC_QUERY = 0x0400;

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "OpenProcess")]
        static extern IntPtr OpenProcess2(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "ReadProcessMemory")]
        static extern bool ReadProcessMemory2(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "VirtualQueryEx")]
        static extern IntPtr VirtualQueryEx2(IntPtr h, IntPtr addr, out MBI2 mbi, IntPtr len);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CloseHandle")]
        static extern bool CloseHandle2(IntPtr h);

        [StructLayout(LayoutKind.Sequential)]
        struct MBI2
        {
            public IntPtr BaseAddress, AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State, Protect, Type;
        }

        static List<KeyValuePair<int, string>> FindAll()
        {
            var list = new List<KeyValuePair<int, string>>();
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    string n = "";
                    try { n = p.ProcessName; } catch { continue; }
                    if (n.IndexOf("box_viewer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("仓库管理", StringComparison.Ordinal) >= 0)
                        list.Add(new KeyValuePair<int, string>(p.Id, n));
                }
            }
            catch { Diag.Swallowed++; }
            // v2.2 优先：它带完整的原始数据表
            list.Sort((a, b) =>
            {
                bool a22 = a.Value.IndexOf("2.2", StringComparison.Ordinal) >= 0;
                bool b22 = b.Value.IndexOf("2.2", StringComparison.Ordinal) >= 0;
                if (a22 != b22) return a22 ? -1 : 1;
                return 0;
            });
            return list;
        }

        static byte[] ReadProcess(int pid, out long totalBytes)
        {
            totalBytes = 0;
            IntPtr h = OpenProcess2(PROC_VM_READ | PROC_QUERY, false, (uint)pid);
            if (h == IntPtr.Zero) return null;
            var ms = new MemoryStream();
            try
            {
                long addr = 0;
                int mbiSize = Marshal.SizeOf(typeof(MBI2));
                byte[] buf = new byte[4 * 1024 * 1024];
                while (addr < 0x7FFFFFFF0000L)
                {
                    MBI2 mbi;
                    if (VirtualQueryEx2(h, (IntPtr)addr, out mbi, (IntPtr)mbiSize) == IntPtr.Zero) break;
                    long size = (long)mbi.RegionSize;
                    if (size <= 0) break;
                    uint prot = mbi.Protect & 0xFF;
                    // v0.11.1：只要有读权限就读（PAGE_NOACCESS=0x01 / 0x00 才跳过）
                    bool readable = mbi.State == 0x1000 && (mbi.Protect & 0x100) == 0 &&
                                    prot != 0x00 && prot != 0x01;
                    if (readable && size < 512L * 1024 * 1024 && ms.Length < 512L * 1024 * 1024)
                    {
                        // v0.11.1：大区域要分段读完，否则只读到开头 4MB（物品表常在大块内存里）
                        long done = 0;
                        bool any = false;
                        while (done < size)
                        {
                            int chunk = (int)Math.Min(size - done, buf.Length);
                            IntPtr read;
                            if (!ReadProcessMemory2(h, (IntPtr)((long)mbi.BaseAddress + done), buf, (IntPtr)chunk, out read)
                                || (long)read <= 0) break;
                            ms.Write(buf, 0, (int)read);
                            any = true;
                            done += (long)read;
                            if (ms.Length > 600L * 1024 * 1024) break;
                        }
                        if (any) ms.WriteByte(0);   // 区域分隔，避免跨区拼串
                    }
                    addr = (long)mbi.BaseAddress + size;
                }
            }
            catch { Diag.Swallowed++; }
            finally { CloseHandle2(h); }
            totalBytes = ms.Length;
            return ms.ToArray();
        }

        static int IndexOf(byte[] hay, byte[] needle, int from)
        {
            if (needle.Length == 0) return -1;
            int last = hay.Length - needle.Length;
            for (int i = Math.Max(0, from); i <= last; i++)
            {
                if (hay[i] != needle[0]) continue;
                bool ok = true;
                for (int j = 1; j < needle.Length; j++)
                    if (hay[i + j] != needle[j]) { ok = false; break; }
                if (ok) return i;
            }
            return -1;
        }

        /// <summary>从 marker 开始解析一个制表符表，返回 表头 + 行</summary>
        static List<string[]> ParseTable(byte[] data, int start, int minCols, out string[] header, int maxRows = 60000)
        {
            header = null;
            var rows = new List<string[]>();
            int nl = Array.IndexOf(data, (byte)0x0A, start);
            if (nl < 0) return rows;
            header = Encoding.UTF8.GetString(data, start, nl - start).Split('\t');
            if (header.Length < minCols) return rows;
            int pos = nl + 1;
            int badStreak = 0;
            for (int k = 0; k < maxRows; k++)
            {
                int e = Array.IndexOf(data, (byte)0x0A, pos);
                if (e < 0) break;
                string line = Encoding.UTF8.GetString(data, pos, e - pos);
                pos = e + 1;
                if (line.Length == 0) { if (++badStreak > 8) break; continue; }
                var cols = line.Split('\t');
                if (cols.Length < header.Length)
                {
                    if (++badStreak > 8) break;     // 连续 8 行都不对才算表结束
                    continue;
                }
                badStreak = 0;
                rows.Add(cols);
            }
            return rows;
        }

        /// <summary>执行一次抽取并写盘</summary>
        public static object Run()
        {
            try
            {
                var cands = FindAll();
                if (cands.Count == 0)
                    return new { ok = false, message = "没有找到 仓库管理中枢(v2.2/v2.5) 在运行。先打开它（会加载游戏数据表），再来点这个按钮。" };

                string pname = "";
                long total = 0;
                byte[] blob = null;
                var tried = new List<string>();
                foreach (var c in cands)
                {
                    long t2;
                    byte[] b2 = ReadProcess(c.Key, out t2);
                    tried.Add(c.Value + "(" + (t2 / 1048576) + "MB)");
                    if (b2 == null || b2.Length == 0) continue;
                    // 快速判断：有没有物品表头
                    var probe = new byte[] { 0x23, 0xE9, 0x81, 0x93, 0xE5, 0x85, 0xB7 };
                    if (IndexOf(b2, probe, 0) >= 0) { pname = c.Value; total = t2; blob = b2; break; }
                    if (blob == null) { blob = b2; total = t2; pname = c.Value; }
                }
                if (blob == null || blob.Length == 0)
                    return new { ok = false, message = "读不到进程内存（试试用管理员身份运行奶块中枢）。已尝试：" + string.Join(", ", tried.ToArray()) };

                // ① 物品表
                var itemHdr = new byte[] { 0x23, 0xE9, 0x81, 0x93, 0xE5, 0x85, 0xB7, 0xE8, 0x8B, 0xB1, 0xE6, 0x96, 0x87, 0xE5, 0x90, 0x8D }; // "#道具英文名"
                int iItem = IndexOf(blob, itemHdr, 0);
                string[] itemHeader = null;
                var itemRows = new List<string[]>();
                if (iItem >= 0) itemRows = ParseTable(blob, iItem, 3, out itemHeader);

                // ② 词条表
                var buffHdr = Encoding.UTF8.GetBytes("id\tszName\tszDesc");
                int iBuff = IndexOf(blob, buffHdr, 0);
                string[] buffHeader = null;
                var buffRows = new List<string[]>();
                if (iBuff >= 0) buffRows = ParseTable(blob, iBuff, 3, out buffHeader, 2000);

                // ③ 数字表
                var numHdr = Encoding.UTF8.GetBytes("#id\t");
                int iNum = IndexOf(blob, numHdr, 0);
                string[] numHeader = null;
                var numRows = new List<string[]>();
                if (iNum >= 0) numRows = ParseTable(blob, iNum, 2, out numHeader, 100000);

                if (itemRows.Count == 0 && buffRows.Count == 0 && numRows.Count == 0)
                    return new { ok = false, message = "没找到数据表（v2.2 界面出来、能显示箱子后再试）。已尝试：" + string.Join(", ", tried.ToArray()) };

                // 物品表：英文 id -> 中文名
                var itemCn = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = 1; i < itemRows.Count; i++)   // 第0行是表头本身（marker 之前已解析）
                    if (itemRows[i].Length >= 2 && itemRows[i][0].Length > 0)
                        itemCn[itemRows[i][0]] = itemRows[i][1];

                // 词条表：
                var eff = new Dictionary<string, string>(StringComparer.Ordinal);
                if (buffHeader != null)
                {
                    int ni = Array.IndexOf(buffHeader, "id"), nn = Array.IndexOf(buffHeader, "szName");
                    if (ni >= 0 && nn >= 0)
                        foreach (var r in buffRows)
                            if (r.Length > Math.Max(ni, nn) && r[ni].Length > 0 && r[ni][0] >= '0' && r[ni][0] <= '9')
                                eff[r[ni]] = r[nn];
                }

                // 数字表 -> 中文名
                var numCn = new Dictionary<string, string>(StringComparer.Ordinal);
                var gems = new Dictionary<string, string>(StringComparer.Ordinal);
                if (numHeader != null)
                {
                    foreach (var r in numRows)
                    {
                        if (r.Length < 2) continue;
                        string num = r[0].Trim(), iid = r[1].Trim();
                        if (num.Length == 0 || !char.IsDigit(num[0])) continue;
                        string cn;
                        if (!itemCn.TryGetValue(iid, out cn) || string.IsNullOrEmpty(cn)) continue;
                        numCn[num] = cn;
                        if (iid.IndexOf("gemstone", StringComparison.OrdinalIgnoreCase) >= 0) gems[num] = cn;
                    }
                }

                // 写盘：modules\data（优先于内嵌，不用重新打包）
                string modDir = Program.ModulesDir();
                if (string.IsNullOrEmpty(modDir))
                {
                    modDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                          "NkHub", "modules");
                }
                string dd = Path.Combine(modDir, "data");
                Directory.CreateDirectory(dd);
                var utf = new UTF8Encoding(false);
                File.WriteAllText(Path.Combine(dd, "gem_effect_names.json"), Store.Ser.Serialize(eff), utf);
                File.WriteAllText(Path.Combine(dd, "gem_names.json"), Store.Ser.Serialize(gems), utf);
                File.WriteAllText(Path.Combine(dd, "num_names.json"), Store.Ser.Serialize(numCn), utf);

                // 物品字典补充
                int added = 0;
                try
                {
                    var meta = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                    string cur = Store.ReadStaticText("items_meta.json");
                    if (!string.IsNullOrEmpty(cur))
                    {
                        var d0 = Store.Ser.Deserialize<Dictionary<string, Dictionary<string, string>>>(cur);
                        if (d0 != null) meta = d0;
                    }
                    foreach (var kv in itemCn)
                    {
                        if (kv.Key.IndexOf(':') < 0 || string.IsNullOrEmpty(kv.Value)) continue;
                        if (!meta.ContainsKey(kv.Key))
                        {
                            string shortName = kv.Key.Substring(kv.Key.IndexOf(':') + 1);
                            meta[kv.Key] = new Dictionary<string, string> { { "name", kv.Value }, { "icon", shortName + ".png" } };
                            added++;
                        }
                    }
                    if (added > 0)
                        File.WriteAllText(Path.Combine(dd, "items_meta.json"), Store.Ser.Serialize(meta), utf);
                }
                catch { Diag.Swallowed++; }

                // 立即生效
                try { Store.LoadGemNameMaps(); Store.LoadMeta(); } catch { Diag.Swallowed++; }

                return new
                {
                    ok = true,
                    process = pname,
                    memMB = (int)(total / 1048576),
                    items = itemCn.Count,
                    effects = eff.Count,
                    gems = gems.Count,
                    numbers = numCn.Count,
                    addedItems = added,
                    dir = dd,
                    message = string.Format(
                        "抽取完成：物品 {0} / 词条 {1} / 宝石 {2} / 数字映射 {3}（新增物品 {4}）。已写入 modules\\data，重启后长期生效。",
                        itemCn.Count, eff.Count, gems.Count, numCn.Count, added)
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = "抽取失败：" + ex.Message };
            }
        }
    }
}
