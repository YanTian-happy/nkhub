// NkHub · 43-store-account.cs（2026-11-29 从 40-store.cs 拆出，逻辑未改）
﻿// NkHub · 数据仓库 Store（JSON 落盘 / 账号 / 货架 / 村庄 / 世界号 / 背包）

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
    public static partial class Store
{
        // ---- 账号增删改 ----
        static readonly object AccLock = new object();

        // ---- 账号密码落盘加密（防止直接打开 JSON 就能看到密码）----
        /// <summary>
        /// v0.13：旧版固定密钥 AES（密钥硬编码在源码里，等于没有保护）。
        /// 仅用于解密历史遗留的 enc: 数据，新数据一律走 DPAPI。
        /// </summary>
        static readonly byte[] AccKey = new byte[] {
            0x4E, 0x6B, 0x48, 0x75, 0x62, 0x32, 0x30, 0x32,
            0x36, 0x41, 0x63, 0x63, 0x53, 0x74, 0x6F, 0x72,
            0x65, 0x4B, 0x65, 0x79, 0x46, 0x6F, 0x72, 0x4E,
            0x6B, 0x48, 0x75, 0x62, 0x41, 0x45, 0x53, 0x32
        };

        /// <summary>
        /// v0.13：加密单个字段。使用 Windows DPAPI，密文绑定当前 Windows 账户——
        /// 把 accounts.json 拷到别的电脑或别的用户下都无法解密，不再依赖硬编码密钥。
        /// 新格式前缀 dpapi:；兼容旧 enc: 明文。
        /// </summary>
        public static string Enc(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            if (plain.StartsWith("enc:") || plain.StartsWith("dpapi:")) return plain;
            try
            {
                var raw = Encoding.UTF8.GetBytes(plain);
                var prot = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
                return "dpapi:" + Convert.ToBase64String(prot);
            }
            catch
            {
                // DPAPI 不可用时退回旧 AES，至少不落明文
                try
                {
                    using (var aes = new AesCryptoServiceProvider())
                    {
                        aes.Key = AccKey;
                        aes.GenerateIV();
                        var iv = aes.IV;
                        using (var ms = new MemoryStream())
                        {
                            ms.Write(iv, 0, iv.Length);
                            using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                            {
                                var b = Encoding.UTF8.GetBytes(plain);
                                cs.Write(b, 0, b.Length);
                            }
                            return "enc:" + Convert.ToBase64String(ms.ToArray());
                        }
                    }
                }
                catch { return plain; }
            }
        }

        /// <summary>
        /// 解密单个字段。支持 dpapi:（新）、enc:（旧 AES）与历史明文。
        /// </summary>
        public static string Dec(string cipher)
        {
            if (string.IsNullOrEmpty(cipher)) return "";
            try
            {
                if (cipher.StartsWith("dpapi:"))
                {
                    var prot = Convert.FromBase64String(cipher.Substring(6));
                    var raw = ProtectedData.Unprotect(prot, null, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(raw);
                }
            }
            catch { return ""; }

            if (!cipher.StartsWith("enc:")) return cipher;   // 历史明文，原样返回
            try
            {
                var data = Convert.FromBase64String(cipher.Substring(4));
                if (data.Length <= 16) return "";
                using (var aes = new AesCryptoServiceProvider())
                {
                    aes.Key = AccKey;
                    var iv = new byte[16];
                    Array.Copy(data, 0, iv, 0, 16);
                    aes.IV = iv;
                    using (var ms = new MemoryStream(data, 16, data.Length - 16))
                    using (var cs = new CryptoStream(
                        ms, aes.CreateDecryptor(), CryptoStreamMode.Read))
                    using (var sr = new StreamReader(cs, Encoding.UTF8))
                        return sr.ReadToEnd();
                }
            }
            catch { return ""; }
        }

        // ---- 反馈中心 ----
        static readonly object FbLock = new object();

        public static string SaveAccounts()
        {
            try
            {
                // v3.34：登录层已移除，账号直接存 data\accounts.json（单用户）
                string path = Path.Combine(DataDir, "accounts.json");
                // 保留原文件的 source 字段
                object src = "";
                if (File.Exists(path))
                {
                    try
                    {
                        var old = Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                        object s;
                        if (old != null && old.TryGetValue("source", out s)) src = s;
                    }
                    catch { Diag.Swallowed++; }
                }
                // 落盘前加密密码字段（内存中保持明文以便显示/复制）
                var toWrite = Accounts.Select(a => new Account {
                    group = a.group, name = a.name, account = a.account,
                    password = Enc(a.password), secondPwd = Enc(a.secondPwd),
                    roleName = a.roleName, job = a.job, level = a.level,
                    mount = a.mount, progress = a.progress, farmSpot = a.farmSpot,
                    focus = a.focus, daily = a.daily, t5 = a.t5, t6 = a.t6,
                    t7 = a.t7, t8 = a.t8, note = a.note
                }).ToList();
                AtomicWrite(path, Ser.Serialize(new { source = src, accounts = toWrite }));
                return "已保存";
            }
            catch (Exception ex) { return "保存失败: " + ex.Message; }
        }

        /// <summary>新增或更新账号（按 group+name 唯一）</summary>
        /// <summary>
        /// 批量导入账号。
        /// mode=append 追加（同 group+name 视为新条目，不覆盖）
        /// mode=replace 先清空再写入
        /// 返回各分类统计与被跳过的重复数。
        /// </summary>
        public static object ImportAccounts(List<Account> incoming, string mode)
        {
            lock (AccLock)
            {
                if (Accounts == null) Accounts = new List<Account>();
                int before = Accounts.Count;
                int added = 0, dup = 0;

                if (mode == "replace") { Accounts.Clear(); }

                foreach (var a in incoming)
                {
                    if (a == null) continue;
                    if (string.IsNullOrEmpty(a.group)) a.group = "未分类";
                    if (string.IsNullOrEmpty(a.name)) a.name = a.account;

                    if (mode != "replace")
                    {
                        // 同分类 + 同登录账号 视为重复
                        bool exists = Accounts.Any(x => x.group == a.group &&
                            ((!string.IsNullOrEmpty(a.account) && x.account == a.account) ||
                             (string.IsNullOrEmpty(a.account) && x.name == a.name)));
                        if (exists) { dup++; continue; }
                    }
                    Accounts.Add(a);
                    added++;
                }

                string msg = SaveAccounts();
                var groups = Accounts.GroupBy(x => x.group)
                    .Select(g => new { name = g.Key, count = g.Count() })
                    .OrderByDescending(x => x.count).ToList();

                return new
                {
                    ok = true,
                    message = string.Format("导入完成：新增 {0} 个，跳过重复 {1} 个，当前共 {2} 个 · {3}",
                                            added, dup, Accounts.Count, msg),
                    added, dup, total = Accounts.Count, before,
                    groups
                };
            }
        }

        /// <summary>新增或更新账号（按 group+name 唯一）</summary>
        public static string UpsertAccount(Dictionary<string, object> d)
        {
            string name = GetStr(d, "name").Trim();
            if (name.Length == 0) return "名称不能为空";
            lock (AccLock)
            {
                var acc = new Account
                {
                    group = GetStr(d, "group").Trim(),
                    name = name,
                    account = GetStr(d, "account").Trim(),
                    password = GetStr(d, "password"),
                    secondPwd = GetStr(d, "secondPwd"),
                    roleName = GetStr(d, "roleName").Trim(),
                    job = GetStr(d, "job").Trim(),
                    level = GetStr(d, "level").Trim(),
                    mount = GetStr(d, "mount").Trim(),
                    progress = GetStr(d, "progress").Trim(),
                    farmSpot = GetStr(d, "farmSpot").Trim(),
                    focus = GetStr(d, "focus").Trim(),
                    daily = GetStr(d, "daily").Trim(),
                    t5 = GetStr(d, "t5").Trim(),
                    t6 = GetStr(d, "t6").Trim(),
                    t7 = GetStr(d, "t7").Trim(),
                    t8 = GetStr(d, "t8").Trim(),
                    note = GetStr(d, "note").Trim()
                };
                if (acc.group.Length == 0) acc.group = "未分组";

                string origName = GetStr(d, "origName");
                int idx = -1;
                if (origName.Length > 0)
                    idx = Accounts.FindIndex(a => a.name == origName && a.group == GetStr(d, "origGroup"));
                if (idx < 0) idx = Accounts.FindIndex(a => a.name == name && a.group == acc.group);

                if (idx >= 0) Accounts[idx] = acc; else Accounts.Add(acc);
                string msg = SaveAccounts();
                return (idx >= 0 ? "已更新：" : "已添加：") + acc.name + "（" + msg + "）";
            }
        }

        public static string DeleteAccount(string name, string group)
        {
            lock (AccLock)
            {
                int n = Accounts.RemoveAll(a => a.name == name && (group.Length == 0 || a.group == group));
                if (n == 0) return "未找到该账号";
                return "已删除 " + n + " 个账号（" + SaveAccounts() + "）";
            }
        }

        /// <summary>重命名/新增分组（把旧分组下所有账号改到新分组）</summary>
        public static string RenameGroup(string from, string to)
        {
            to = (to ?? "").Trim();
            if (to.Length == 0) return "新分组名不能为空";
            lock (AccLock)
            {
                int n = 0;
                foreach (var a in Accounts)
                    if (a.group == from) { a.group = to; n++; }
                if (n == 0) return "该分组下没有账号";
                return "已将 " + n + " 个账号移到「" + to + "」（" + SaveAccounts() + "）";
            }
        }

        /// <summary>删除分组（组内账号一并删除需显式确认）</summary>
        public static string DeleteGroup(string group, bool withAccounts)
        {
            lock (AccLock)
            {
                int n;
                if (withAccounts)
                {
                    n = Accounts.RemoveAll(a => a.group == group);
                    return "已删除分组「" + group + "」及 " + n + " 个账号（" + SaveAccounts() + "）";
                }
                n = 0;
                foreach (var a in Accounts)
                    if (a.group == group) { a.group = "未分组"; n++; }
                if (n == 0) return "该分组下没有账号";
                return "已把 " + n + " 个账号移到「未分组」（" + SaveAccounts() + "）";
            }
        }

        /// <summary>所有分组（含空分组记录）</summary>
        public static List<string> Groups()
        {
            var set = new List<string>();
            lock (AccLock)
            {
                foreach (var a in Accounts)
                    if (!string.IsNullOrEmpty(a.group) && !set.Contains(a.group)) set.Add(a.group);
            }
            foreach (var g in KnownGroups)
                if (!set.Contains(g)) set.Add(g);
            return set;
        }

        public static readonly List<string> KnownGroups = new List<string> { "主号", "挂机号", "江团号" };

        static string GetStr(Dictionary<string, object> d, string k)
        {
            object o;
            return (d.TryGetValue(k, out o) && o != null) ? Convert.ToString(o) : "";
        }

        public static void LoadChests()
        {
            string p = Path.Combine(DataDir, "chests.json");
            var d = ReadJsonSafe<Dictionary<string, object>>(p);
            if (d == null) return;
            try
            {
                object arr;
                if (d.TryGetValue("chests", out arr))
                    Chests = Ser.ConvertToType<List<Chest>>(arr) ?? new List<Chest>();
                if (d.TryGetValue("items", out arr))
                    Items = Ser.ConvertToType<List<ChestItem>>(arr) ?? new List<ChestItem>();
                LearnDurability();
                CleanStaleGemDetails();
            }
            catch (Exception ex)
            {
                DiagLog("箱子数据转换失败：" + ex.Message);
                Chests = new List<Chest>();
                Items = new List<ChestItem>();
            }
        }

        /// <summary>v0.15.6：这个物品有没有宝石孔位（能带宝石明细）。
        /// 只有装备（weaponry:/armory:）和宝石本体（gemstone_level_*）可以；
        /// 材料、矿石、陈旧/破损装备都不行。</summary>
        public static bool ItemCanCarryGems(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return false;
            string id = itemId.Trim().ToLowerInvariant();
            if (id.StartsWith("weaponry:", StringComparison.Ordinal) ||
                id.StartsWith("armory:", StringComparison.Ordinal)) return true;
            int colon = id.IndexOf(':');
            string shortId = colon >= 0 ? id.Substring(colon + 1) : id;
            return shortId.StartsWith("gemstone_level_", StringComparison.Ordinal);
        }

        /// <summary>v0.15.6：清理历史脏数据 —— 宝石明细是按「坐标 + 槽位」缓存的，
        /// 槽位里的装备被换成材料后旧明细会残留（材料于是显示宝石）。
        /// 启动时把「不可镶宝石却带宝石」的记录清掉，下一步由 ImportToStore 从源头阻断。</summary>
        public static int CleanStaleGemDetails()
        {
            int cleaned = 0;
            try
            {
                lock (ChestLock)
                {
                    foreach (var it in Items)
                    {
                        if (it.gems == null || it.gems.Count == 0) continue;
                        if (ItemCanCarryGems(it.itemId)) continue;
                        it.gems = null;
                        it.gemCount = 0;
                        cleaned++;
                    }
                }
                if (cleaned > 0) SaveChests();
            }
            catch { Diag.Swallowed++; }
            return cleaned;
        }

        /// <summary>
        /// v3.40：打包诊断材料（抓包日志 + captured.json + chests.json + info.txt），
        /// 方便用户把「抓到的箱子不对」的现场发过来。不含账号/密码。
        /// </summary>
        public static object ExportDiagnose(bool openFolder = true)
        {
            try
            {
                string dir = Path.Combine(DataDir, "diagnose");
                Directory.CreateDirectory(dir);
                // v0.23.00：诊断包只留最近 3 个（一个 10MB+，以前从来不删）
                try
                {
                    var old = Directory.GetFiles(dir, "nkhub-diag-*.zip")
                                       .OrderByDescending(f => f).Skip(3).ToList();
                    foreach (var f in old) { try { File.Delete(f); } catch { Diag.Swallowed++; } }
                }
                catch { Diag.Swallowed++; }
                string name = "nkhub-diag-" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip";
                string zipPath = Path.Combine(dir, name);
                // 2026-12-10：打包前先把抓包日志刷到磁盘。以前队列/StreamWriter 缓冲里还压着几 KB，
                // 诊断包里的 capture_*.log 经常是 0 字节，等于没有现场。
                bool dumpFlushed = Capture.FlushDump(2000);
                using (var fs = new FileStream(zipPath, FileMode.Create))
                using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
                {
                    ZipAddFile(zip, "captured.json", Path.Combine(DataDir, "captured.json"));
                    ZipAddFile(zip, "chests.json", Path.Combine(DataDir, "chests.json"));
                    ZipAddFile(zip, "capture.log", Path.Combine(DataDir, "capture.log"));
                    try
                    {
                        string dumpDir = Path.Combine(DataDir, "dump");
                        if (Directory.Exists(dumpDir))
                        {
                            var logs = Directory.GetFiles(dumpDir, "capture_*.log")
                                                .OrderByDescending(f => f).Take(2).ToList();
                            int i = 0;
                            foreach (var f in logs)
                            {
                                i++;
                                ZipAddFile(zip, "dump/" + i + "_" + Path.GetFileName(f), f);
                            }
                        }
                    }
                    catch { Diag.Swallowed++; }
                    var sb = new StringBuilder();
                    sb.AppendLine("NkHub v" + Online.Version);
                    sb.AppendLine("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    sb.AppendLine("captureRunning: " + Capture.Running);
                    sb.AppendLine("packets: " + Capture.Packets + "  tcpFrames: " + Capture.TcpFrames + "  matched: " + Capture.Matched);
                    // 2026-12-10：分方向统计。「上行为 N、下行为 0」= 抓包单向，箱子永远进不来
                    sb.AppendLine("tcp in : frames=" + Capture.InFrames + "  bytes=" + Capture.InBytes + "   (服务器 → 本机)");
                    sb.AppendLine("tcp out: frames=" + Capture.OutFrames + "  bytes=" + Capture.OutBytes + "   (本机 → 服务器)");
                    sb.AppendLine("localIp: " + (Capture.LocalIp ?? "") + "  elapsedSec: " + Capture.ElapsedSeconds);
                    sb.AppendLine("backend: " + (Capture.Backend ?? "") + "  note: " + (Capture.BackendNote ?? ""));
                    sb.AppendLine("oneWay: " + Capture.OneWay);
                    if (Capture.OneWay) sb.AppendLine("oneWayHint: " + Capture.OneWayHint);
                    sb.AppendLine("dump: dropped=" + Capture.DumpDropped + "  written=" + Capture.DumpWritten +
                                  "  flushed=" + dumpFlushed +
                                  "  error=" + (string.IsNullOrEmpty(Capture.DumpError) ? "(无)" : Capture.DumpError));
                    sb.AppendLine("frameErrors: " + Capture.FrameErrors +
                                  (string.IsNullOrEmpty(Capture.LastFrameError) ? "" : "  last=" + Capture.LastFrameError));
                    sb.AppendLine("filterIp: " + Capture.FilterIp + ":" + Capture.FilterPort);
                    sb.AppendLine("capturedChests: " + Capture.Chests.Count);
                    sb.AppendLine("storeChests: " + Chests.Count + "  storeItems: " + Items.Count);
                    sb.AppendLine("serverName(setting): " + (Capture.ServerName ?? ""));
                    try
                    {
                        var unknown = new Dictionary<string, int>();
                        foreach (var it in Items)
                        {
                            if (string.IsNullOrEmpty(it.itemId)) continue;
                            if (Store.Lookup(it.itemId) != null) continue;
                            int c;
                            unknown.TryGetValue(it.itemId, out c);
                            unknown[it.itemId] = c + 1;
                        }
                        var lines = new List<string>();
                        lines.Add("store items: " + Items.Count + ", unknown ids: " + unknown.Count);
                        foreach (var kv in unknown.OrderByDescending(k => k.Value).Take(200))
                            lines.Add(kv.Key + "  x" + kv.Value);
                        ZipAddText(zip, "unknown-items.txt", string.Join("\r\n", lines.ToArray()));
                    }
                    catch { Diag.Swallowed++; }
                    try
                    {
                        var lines = new List<string>();
                        lines.Add("frames\tbytes\thits\tfirst\tlast\tremote\tkey");
                        List<Capture.FlowStat> snap;
                        lock (Capture.Flows) snap = Capture.Flows.Values.ToList();
                        foreach (var f in snap.OrderByDescending(x => x.frames))
                            lines.Add(f.frames + "\t" + f.bytes + "\t" + f.hits + "\t" +
                                      f.first.ToString("HH:mm:ss") + "\t" + f.last.ToString("HH:mm:ss") + "\t" +
                                      f.remote + "\t" + f.key);
                        ZipAddText(zip, "flows.txt", string.Join("\r\n", lines.ToArray()));
                    }
                    catch { Diag.Swallowed++; }
                    ZipAddText(zip, "info.txt", sb.ToString());
                }
                try { if (openFolder) Process.Start("explorer.exe", "/select,\"" + zipPath + "\""); } catch { Diag.Swallowed++; }
                return new { ok = true, file = zipPath, message = "诊断包已生成，已为你打开所在文件夹" };
            }
            catch (Exception ex) { return new { ok = false, message = "生成诊断包失败：" + ex.Message }; }
        }

        static void ZipAddFile(System.IO.Compression.ZipArchive zip, string entry, string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                // 2026-12-10：日志是 StreamWriter 一直开着的，File.OpenRead 只给了 FileShare.Read，
                // 打开必然共享冲突 → 被 catch 吞掉，结果 zip 里留下一个 0 字节的空条目。
                // 这里必须 FileShare.ReadWrite，并且「先能打开再建条目」，避免再产生空条目。
                using (var src = new FileStream(path, FileMode.Open, FileAccess.Read,
                                                FileShare.ReadWrite | FileShare.Delete))
                {
                    var e = zip.CreateEntry(entry, System.IO.Compression.CompressionLevel.Optimal);
                    using (var es = e.Open())
                        src.CopyTo(es);
                }
            }
            catch { Diag.Swallowed++; }
        }

        static void ZipAddText(System.IO.Compression.ZipArchive zip, string entry, string text)
        {
            try
            {
                var e = zip.CreateEntry(entry, System.IO.Compression.CompressionLevel.Optimal);
                using (var es = e.Open())
                {
                    var b = Encoding.UTF8.GetBytes(text ?? "");
                    es.Write(b, 0, b.Length);
                }
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>
        /// 把 Store.Chests / Store.Items 写回 data\chests.json（v3.38）。
        /// 之前这个文件只有「读」，没有任何写入路径，所以抓包结果永远进不了「箱子内容」。
        /// </summary>
        static readonly object _saveLock = new object();

        /// <summary>
        /// v0.12.5：箱子的列表摘要。/api/chests 和 chest_import 增量事件共用这一份形状——
        /// 之前两处各写一遍，前端按事件数据合并时字段对不上就会掉数据。
        /// </summary>
        public static object ChestSummary(Chest c)
        {
            return new
            {
                coord = c.cx + "," + c.cy + "," + c.cz,
                cx = c.cx, cy = c.cy, cz = c.cz,
                label = c.label,
                color = c.color ?? "",
                slotCount = c.slotCount,
                capacity = c.capacity,
                shelf = c.capacity == 8,
                itemEntries = c.itemEntries,
                syncCount = c.syncCount,
                lastSeenMs = (long)(c.lastSeen * 1000),
                lastSeen = c.lastSeen > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)(c.lastSeen * 1000))
                      .ToLocalTime().ToString("MM-dd HH:mm")
                    : "",
                lastKind = c.lastKind ?? "",
                lastSlot = c.lastSlot,
                lastName = c.lastName ?? "",
                lastItemId = c.lastItemId ?? "",
                lastCount = c.lastCount,
                lastAtMs = (long)(c.lastAt * 1000)
            };
        }

        public static string SaveChests()
        {
            lock (_saveLock)
            try
            {
                string p = Path.Combine(DataDir, "chests.json");
                string json;
                lock (ChestLock)
                {
                    json = Ser.Serialize(new { chests = Chests, items = Items });
                }
                AtomicWrite(p, json);
                return "已保存";
            }
            catch (Exception ex) { return "保存失败：" + ex.Message; }
        }
}
}
