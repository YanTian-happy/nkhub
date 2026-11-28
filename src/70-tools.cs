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

    // ==================== 自检 ====================
    /// <summary>
    /// v0.21.2：本地版本库（历史版本 + 任选下载 + 回滚）。
    /// 启动后把当前 exe 存一份到 %APPDATA%\NkHub\versions（同版本已存在就跳过）；
    /// 回滚 = 生成一个临时 cmd，等本进程退出后覆盖 exe 再重启。
    /// 远程清单是可选的：更新源目录下放 versions.json 即可，没有就只显示本地版本。
    /// </summary>
    public static class Versions
    {
        public class Row
        {
            public string file;
            public string version;
            public long size;
            public string time;
            public bool current;
            public string url;     // 远程清单用
            public string notes;   // 远程清单用
        }

        public static string Dir
        {
            get
            {
                string d = Path.Combine(Store.DataDir, "versions");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        static string Safe(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in (s ?? ""))
                if (char.IsLetterOrDigit(ch) || ch == '.' || ch == '-') sb.Append(ch);
            return sb.Length > 0 ? sb.ToString() : "unknown";
        }

        public static string FileFor(string ver)
        {
            return Path.Combine(Dir, "nkhub-" + Safe(ver) + ".exe");
        }

        /// <summary>启动后自动备份当前版本（后台复制，不挡启动）</summary>
        public static void AutoBackup()
        {
            try
            {
                string src = Online.ExePath();
                if (string.IsNullOrEmpty(src) || !File.Exists(src)) return;
                string dst = FileFor(Online.Version);
                if (File.Exists(dst) && new FileInfo(dst).Length == new FileInfo(src).Length) return;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { File.Copy(src, dst, true); } catch { Diag.Swallowed++; }
                    // 2026-11-29：每个版本约 96MB，保留 5 个就 480MB；改成 3 个（当前版本永远不删）
                    try { Prune(3); } catch { Diag.Swallowed++; }
                });
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>
        /// v0.23.00：版本库保留策略。每个版本约 96~126MB，以前只增不删，用久了几个 GB。
        /// 默认保留最近 3 个（2026-11-29 从 5 下调），当前运行的版本永远不删。
        /// </summary>
        public static int Prune(int keep)
        {
            try
            {
                if (keep < 1) keep = 1;
                var files = Directory.GetFiles(Dir, "nkhub-*.exe")
                                     .Select(f => new FileInfo(f))
                                     .OrderByDescending(f => f.LastWriteTime)
                                     .ToList();
                string current = FileFor(Online.Version);
                int removed = 0;
                for (int i = 0; i < files.Count; i++)
                {
                    if (i < keep) continue;
                    if (string.Equals(files[i].FullName, current, StringComparison.OrdinalIgnoreCase)) continue;
                    try { files[i].Delete(); removed++; } catch { Diag.Swallowed++; }
                }
                return removed;
            }
            catch { return 0; }
        }

        public static object List()
        {
            var rows = new List<Row>();
            try
            {
                foreach (var f in Directory.GetFiles(Dir, "nkhub-*.exe"))
                {
                    var fi = new FileInfo(f);
                    string name = Path.GetFileNameWithoutExtension(f);
                    string ver = name.StartsWith("nkhub-", StringComparison.OrdinalIgnoreCase) ? name.Substring(6) : name;
                    rows.Add(new Row
                    {
                        file = fi.Name,
                        version = ver,
                        size = fi.Length,
                        time = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        current = ver == Online.Version
                    });
                }
            }
            catch { Diag.Swallowed++; }
            rows = rows.OrderByDescending(r => Online.CompareVersion(r.version, "0")).ToList();
            return new { ok = true, current = Online.Version, dir = Dir, exe = Online.ExePath(), rows = rows };
        }

        public static object Backup()
        {
            try
            {
                string src = Online.ExePath();
                if (string.IsNullOrEmpty(src) || !File.Exists(src))
                    return new { ok = false, message = "找不到当前 exe" };
                string dst = FileFor(Online.Version);
                File.Copy(src, dst, true);
                return new { ok = true, message = "已备份 v" + Online.Version, file = Path.GetFileName(dst) };
            }
            catch (Exception ex) { return new { ok = false, message = "备份失败：" + ex.Message }; }
        }

        /// <summary>回滚：写一个等待脚本，进程退出后覆盖 exe 并重启</summary>
        public static object Restore(string file)
        {
            try
            {
                string name = Path.GetFileName(file ?? "");
                string src = Path.Combine(Dir, name);
                if (!File.Exists(src)) return new { ok = false, message = "版本文件不存在：" + name };
                string exe = Online.ExePath();
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                    return new { ok = false, message = "找不到当前 exe 路径" };

                string tmp = Path.Combine(Path.GetTempPath(), "nkhub-rollback-" + Guid.NewGuid().ToString("N") + ".cmd");
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("timeout /t 2 /nobreak >nul");
                sb.AppendLine("taskkill /f /im \"" + Path.GetFileName(exe) + "\" >nul 2>&1");
                sb.AppendLine("timeout /t 1 /nobreak >nul");
                sb.AppendLine("copy /y \"" + src + "\" \"" + exe + "\" >nul");
                sb.AppendLine("start \"\" \"" + exe + "\"");
                sb.AppendLine("del \"%~f0\" >nul 2>&1");
                File.WriteAllText(tmp, sb.ToString(), Encoding.Default);

                var psi = new ProcessStartInfo("cmd.exe", "/c \"" + tmp + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Thread.Sleep(1500);
                    try { Capture.ExitApp(); } catch { try { Environment.Exit(0); } catch { Diag.Swallowed++; } }
                });
                return new { ok = true, message = "正在回滚到 " + name + " 并重启…" };
            }
            catch (Exception ex) { return new { ok = false, message = "回滚失败：" + ex.Message }; }
        }

        /// <summary>下载指定版本到本地版本库（更新源 versions.json 里的 url）</summary>
        public static object Download(string url, string version)
        {
            try
            {
                if (string.IsNullOrEmpty(url)) return new { ok = false, message = "没有下载地址" };
                string dst = FileFor(string.IsNullOrEmpty(version) ? "remote-" + DateTime.Now.ToString("yyyyMMddHHmmss") : version);
                using (var wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "NkHub/" + Online.Version);
                    wc.DownloadFile(url, dst);
                }
                return new { ok = true, message = "已下载 v" + version + "（可在列表里回滚）", file = Path.GetFileName(dst), size = new FileInfo(dst).Length };
            }
            catch (Exception ex) { return new { ok = false, message = "下载失败：" + ex.Message }; }
        }

        /// <summary>更新源上的历史版本清单（{updateBase}/versions.json，可选）</summary>
        public static object Remote()
        {
            var errs = new List<string>();
            foreach (var baseUrl in Online.Bases())
            {
                try
                {
                    string txt = Net.GetText(baseUrl + "/versions.json", Net.MaxJson, 12000);
                    var d = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                    if (d == null) throw new Exception("versions.json 格式不对");
                    object arr = null;
                    if (!d.TryGetValue("versions", out arr) || arr == null)
                        throw new Exception("versions.json 里没有 versions 数组");
                    var rows = Store.Ser.ConvertToType<List<Row>>(arr);
                    if (rows == null) rows = new List<Row>();
                    rows = rows.OrderByDescending(r => r == null ? -1 : Online.CompareVersion(r.version, "0")).ToList();
                    return new { ok = true, baseUrl = baseUrl, rows = rows };
                }
                catch (Exception ex) { errs.Add(ex.Message); }
            }
            if (errs.Count == 0) return new { ok = false, message = "还没在设置里填更新源地址" };
            return new { ok = false, message = "更新源没有 versions.json（可选文件）——" + string.Join("；", errs.ToArray()) };
        }
    }

    static class SelfTest
    {
        // .NET Framework 4.8 没有 Convert.FromHexString
        static byte[] Hx(string s)
        {
            if (s == null) return new byte[0];
            var r = new byte[s.Length / 2];
            for (int i = 0; i < r.Length; i++)
                r[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
            return r;
        }

        public static void Run()
        {
            var sb = new StringBuilder();
            string log = Path.Combine(Store.DataDir, "selftest.txt");
            try
            {
                Store.Init(AppDomain.CurrentDomain.BaseDirectory);
                sb.AppendLine("dataDir : " + Store.DataDir);
                sb.AppendLine("accounts: " + Store.Accounts.Count);
                foreach (var g in Store.Accounts.GroupBy(a => a.group))
                    sb.AppendLine("    " + g.Key + " " + g.Count());
                sb.AppendLine("chests  : " + Store.Chests.Count);
                sb.AppendLine("items   : " + Store.Items.Count +
                              "  总件数 " + Store.Items.Sum(i => (long)i.count).ToString("N0"));
                string msg = Store.LoadChat(Store.ChatDir);
                sb.AppendLine("chat    : " + msg);
                // v0.21：候选世界名表（内嵌 world_names.json）解析 + 推测值
                sb.AppendLine("worlds  : 候选表 " + Store.WorldNames.Count + " 条");
                foreach (int wid in new[] { 14, 21, 24, 27 })
                {
                    var g = Store.WorldNameOf(wid);
                    sb.AppendLine("    id " + wid + " → " +
                        (g != null ? g.show + "（推测 " + g.number + "）" : "表里没有") +
                        "；登记 " + Store.WorldNumberOf(wid) +
                        "；显示号 " + Store.WorldNumberOrGuess(wid) +
                        "；标签 " + Store.WorldLabelOf(wid));
                }

                // v0.27：聊天雷达匹配逻辑（关键词/玩家/正则/非法正则）
                sb.AppendLine(ChatRadar.SelfCheck());

                // v0.27：快捷键写法解析（Shift+Tab / Ctrl+Alt+X / 拒绝无修饰键的 Tab / F9）
                try
                {
                    uint hm, hv;
                    bool hk1 = Hotkeys.Parse("Shift+Tab", out hm, out hv) && hm == Hotkeys.MOD_SHIFT && hv == 0x09;
                    bool hk2 = Hotkeys.Parse("Ctrl+Alt+X", out hm, out hv)
                               && hm == (Hotkeys.MOD_CONTROL | Hotkeys.MOD_ALT) && hv == (uint)'X';
                    bool hk3 = !Hotkeys.Parse("Tab", out hm, out hv);
                    bool hk4 = Hotkeys.Parse("F9", out hm, out hv) && hv == 0x78;
                    sb.AppendLine("hotkey-parse: " + ((hk1 && hk2 && hk3 && hk4) ? "OK" : "FAIL") +
                                  " (" + ((hk1 ? 1 : 0) + (hk2 ? 1 : 0) + (hk3 ? 1 : 0) + (hk4 ? 1 : 0)) + "/4)");
                }
                catch (Exception ex) { sb.AppendLine("hotkey-parse: FAIL " + ex.Message); }

                // 抓包引擎离线自检：XOR + 物品串识别
                var fake = new List<byte>();
                fake.AddRange(new byte[] { 0x12, 0x1B });                       // protobuf tag+len
                fake.AddRange(Encoding.ASCII.GetBytes("default:t8_enchant_mineral_02"));
                fake.AddRange(new byte[] { 0x1A, 0x02, 0x39, 0x30 });           // 尾部字段
                var enc = fake.Select(b => (byte)(b ^ Capture.XorKey)).ToArray();
                var back = enc.Select(b => (byte)(b ^ Capture.XorKey)).ToArray();
                var ids = typeof(Capture)
                    .GetMethod("FindItemIds", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                    .Invoke(null, new object[] { back }) as List<string>;
                sb.AppendLine("xor-decrypt: " + (Encoding.ASCII.GetString(back).Contains("default:") ? "OK" : "FAIL"));
                sb.AppendLine("item-detect: " + (ids != null && ids.Count > 0
                                ? "OK → " + string.Join(",", ids.ToArray()) : "FAIL"));

                // v0.23.02：容器类型解析自检——合成 08 x 10 y 18 z 12 len 0a len 08 type(28)，
                // 走真实 ScanStreamItems 分支，断言 CurIsContainer 与 CurType=28（150 格海盗箱）
                try
                {
                    var sb2 = new Capture.StreamBuf();
                    var frame = new byte[] {
                        0x08, 0x64, 0x10, 0x05, 0x18, 0xC8, 0x01,   // x=100 y=5 z=200
                        0x12, 0x06, 0x0A, 0x04, 0x08, 0x1C, 0x00, 0x00 // 容器 payload，type=28
                    };
                    var scan = typeof(Capture).GetMethod("ScanStreamItems",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    scan.Invoke(null, new object[] { sb2, frame, 0, frame.Length });
                    sb.AppendLine("container-type: isContainer=" + sb2.CurIsContainer +
                                  " type=" + sb2.CurType + (sb2.CurType == 28 ? "  OK" : "  FAIL"));
                }
                catch (Exception ex) { sb.AppendLine("container-type: FAIL " + ex.Message); }

                // v0.23.11：空容器 12 00 也要认成容器，否则空储物箱永远不登记
                try
                {
                    var sb4 = new Capture.StreamBuf();
                    var f4 = new byte[] { 0x08, 0x64, 0x10, 0x05, 0x18, 0xC8, 0x01, 0x12, 0x00 };
                    var scan4 = typeof(Capture).GetMethod("ScanStreamItems",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    scan4.Invoke(null, new object[] { sb4, f4, 0, f4.Length });
                    sb.AppendLine("empty-container: isContainer=" + sb4.CurIsContainer +
                                  (sb4.CurIsContainer ? "  OK" : "  FAIL"));
                }
                catch (Exception ex) { sb.AppendLine("empty-container: FAIL " + ex.Message); }

                // 2026-11-26 回退：判据回到 60MB 版——空槽记录不再标 FullFrame（不做「完整快照」区分）
                try
                {
                    var sbE = new Capture.StreamBuf();
                    var fE = new byte[] {
                        0x08, 0x64, 0x10, 0x05, 0x18, 0xC8, 0x01,       // 坐标
                        0x12, 0x08, 0x08, 0x01, 0x12, 0x00, 0x18, 0x00, 0x28, 0x00  // 空槽位记录
                    };
                    var scanE = typeof(Capture).GetMethod("ScanStreamItems",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    scanE.Invoke(null, new object[] { sbE, fE, 0, fE.Length });
                    sb.AppendLine("empty-slot-frame: fullFrame=" + sbE.FullFrame + "（老语义固定 false）" +
                                  (sbE.FullFrame ? "  FAIL" : "  OK"));
                }
                catch (Exception ex) { sb.AppendLine("empty-slot-frame: FAIL " + ex.Message); }

                // 诊断：把 dump 里的一帧真实容器报文喂给 ScanStreamItems，看解析器认几件物品
                try
                {
                    string dd = Path.Combine(Store.DataDir, "dump");
                    var files = Directory.Exists(dd)
                        ? Directory.GetFiles(dd, "capture_*.log").OrderByDescending(File.GetLastWriteTime).ToArray()
                        : new string[0];
                    int shown = 0;
                    var scanD = typeof(Capture).GetMethod("ScanStreamItems",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    foreach (var fn in files)
                    {
                        if (shown >= 3) break;
                        if (new FileInfo(fn).Length < 10000) continue;
                        foreach (var line in File.ReadLines(fn))
                        {
                            var t = line.Trim();
                            if (!t.StartsWith("FULL ")) continue;
                            byte[] fr;
                            try { fr = Hx(t.Substring(5).Trim()); } catch { continue; }
                            var sbD = new Capture.StreamBuf();
                            scanD.Invoke(null, new object[] { sbD, fr, 0, fr.Length });
                            // 数真实物品 id 作为对照（空槽位记录 12 00 不算）
                            var chars = new char[fr.Length];
                            for (int k = 0; k < fr.Length; k++) chars[k] = (char)fr[k];
                            string txt = new string(chars);
                            int raw = 0;
                            foreach (var pre in new[] { "default:", "weaponry:", "farming:", "armory:" })
                                raw += (txt.Length - txt.Replace(pre, "").Length) / pre.Length;
                            sb.AppendLine("dump-frame: len=" + fr.Length + " rawRecords≈" + raw +
                                          " parsed=" + sbD.Items.Count + " isContainer=" + sbD.CurIsContainer);
                            shown++;
                            break;
                        }
                    }
                    if (shown == 0) sb.AppendLine("dump-frame: 没有可用 FULL 帧");
                }
                catch (Exception ex) { sb.AppendLine("dump-frame: FAIL " + ex.Message); }

                // v0.23.04：多格容器不再被当背包丢掉——构造 3 格、类型 28 的 StreamBuf 走真实 FlushStream，
                // 断言 Capture.Chests 里出现 3 格箱子；测完清掉，不写用户数据（临时关自动导入）。
                // 2026-11-26：箱子已改走报文级解析，这几条测的是旧字节流路径，测试期间临时打开它。
                bool oldViaMsg = Capture.ChestViaMessages;
                Capture.ChestViaMessages = false;
                try
                {
                    bool oldAuto = Capture.AutoImportChest;
                    Capture.AutoImportChest = false;
                    var sb3 = new Capture.StreamBuf();
                    sb3.CurHasPos = true; sb3.CurX = 8677; sb3.CurY = -5; sb3.CurZ = 5191;
                    sb3.CurType = 28;
                    sb3.Items[0] = new[] { "default:stone", "64" };
                    sb3.Items[1] = new[] { "default:apple", "5" };
                    sb3.Items[2] = new[] { "default:diamond", "1" };
                    var flush = typeof(Capture).GetMethod("FlushStream",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    flush.Invoke(null, new object[] { sb3 });
                    var got3 = Capture.Chests.Values.FirstOrDefault(c => c.cx == 8677 && c.cy == -5 && c.cz == 5191);
                    int slots3 = got3 != null ? got3.Slots.Count : 0;
                    sb.AppendLine("multi-slot-chest: slots=" + slots3 + (slots3 == 3 ? "  OK" : "  FAIL"));
                    if (got3 != null) Capture.Chests.Remove(got3.Sig);
                    Capture.AutoImportChest = oldAuto;
                }
                catch (Exception ex) { sb.AppendLine("multi-slot-chest: FAIL " + ex.Message); }

                // 2026-11-26 回退：60MB 版是「按坐标并集合并」——重开只剩 1 件时旧的 3 件仍在（不清空）
                try
                {
                    bool oldAuto2 = Capture.AutoImportChest;
                    Capture.AutoImportChest = false;
                    var flush2 = typeof(Capture).GetMethod("FlushStream",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    Func<int, int, string[], Capture.StreamBuf> mk = (slot, cnt, id) =>
                    {
                        var b = new Capture.StreamBuf();
                        b.CurHasPos = true; b.CurX = 8001; b.CurY = 5; b.CurZ = 8001;
                        b.CurType = 7;
                        b.Items[slot] = id;
                        return b;
                    };
                    var o1 = mk(0, 1, new[] { "default:stone", "64" });
                    o1.Items[1] = new[] { "default:apple", "5" };
                    o1.Items[2] = new[] { "default:diamond", "1" };
                    flush2.Invoke(null, new object[] { o1 });
                    var oc = Capture.Chests.Values.FirstOrDefault(c => c.cx == 8001 && c.cy == 5 && c.cz == 8001);
                    int before = oc != null ? oc.Slots.Count : 0;
                    System.Threading.Thread.Sleep(1600);
                    var o2 = mk(0, 1, new[] { "default:stone", "64" });
                    flush2.Invoke(null, new object[] { o2 });
                    int after = oc != null ? oc.Slots.Count : 0;
                    sb.AppendLine("reopen-union: 3件→" + before + " 件，重开1件→" + after + " 件（并集，老语义）" +
                                  (before == 3 && after == 3 ? "  OK" : "  FAIL"));
                    if (oc != null) Capture.Chests.Remove(oc.Sig);
                    Capture.AutoImportChest = oldAuto2;
                }
                catch (Exception ex) { sb.AppendLine("reopen-union: FAIL " + ex.Message); }

                // 2026-11-26 回退：0 件观测不落库、也不覆盖旧数据（60MB 版语义；空箱清空改看容量类型）
                try
                {
                    bool oldAuto3 = Capture.AutoImportChest;
                    Capture.AutoImportChest = false;
                    var flush3 = typeof(Capture).GetMethod("FlushStream",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    var o3 = new Capture.StreamBuf();
                    o3.CurHasPos = true; o3.CurX = 8002; o3.CurY = 5; o3.CurZ = 8002;
                    o3.CurType = 7;
                    o3.Items[0] = new[] { "default:stone", "64" };
                    o3.Items[1] = new[] { "default:apple", "5" };
                    o3.Items[2] = new[] { "default:diamond", "1" };
                    flush3.Invoke(null, new object[] { o3 });
                    var ec = Capture.Chests.Values.FirstOrDefault(c => c.cx == 8002 && c.cy == 5 && c.cz == 8002);
                    int e0 = ec != null ? ec.Slots.Count : 0;
                    System.Threading.Thread.Sleep(1600);
                    var o4 = new Capture.StreamBuf();
                    o4.CurHasPos = true; o4.CurX = 8002; o4.CurY = 5; o4.CurZ = 8002;
                    flush3.Invoke(null, new object[] { o4 });
                    int e1 = ec != null ? ec.Slots.Count : 0;
                    sb.AppendLine("empty-snapshot: 3件→" + e0 + " 件，0件观测→" + e1 + " 件（老语义不覆盖）" +
                                  (e0 == 3 && e1 == 3 ? "  OK" : "  FAIL"));
                    if (ec != null) Capture.Chests.Remove(ec.Sig);
                    Capture.AutoImportChest = oldAuto3;
                }
                catch (Exception ex) { sb.AppendLine("empty-snapshot: FAIL " + ex.Message); }
                Capture.ChestViaMessages = oldViaMsg;

                // 2026-11-26：报文级容器解析（msgid 0x0234 整块）——按实抓到的报文结构构造两条，
                // 断言坐标 / 容量 150 / 只认有物品的槽位 / 第二条更少时整箱覆盖。
                // 结构：header(len^A5, 91 A7) + body{ f1=坐标, f2=容器{ f1=内容{ f1=类型, f2×N=槽位 } } }
                try
                {
                    bool oldAuto4 = Capture.AutoImportChest;
                    Capture.AutoImportChest = false;
                    var scanC = typeof(Capture).GetMethod("ScanContainerMessages",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    Func<long, byte[]> vint = v =>
                    {
                        var l = new List<byte>();
                        do
                        {
                            byte bb = (byte)(v & 0x7F);
                            v >>= 7;
                            if (v != 0) bb |= 0x80;
                            l.Add(bb);
                        } while (v != 0);
                        return l.ToArray();
                    };
                    Func<int, string, long, byte[]> slotRec = (slot, id, cnt) =>
                    {
                        // 实报文的槽位记录：f1=slot，f2=itemId 字符串，f3=数量，f5=耐久
                        var rec = new List<byte>();
                        rec.Add(0x08); rec.AddRange(vint(slot));
                        rec.Add(0x12); rec.AddRange(vint(id.Length));
                        rec.AddRange(Encoding.ASCII.GetBytes(id));
                        rec.Add(0x18); rec.AddRange(vint(cnt));
                        rec.Add(0x28); rec.AddRange(vint(0));
                        // 内容层里槽位记录是一个 f2 长度域（实报文：12 <len> 08 <slot> …）
                        var field = new List<byte>();
                        field.Add(0x12); field.AddRange(vint(rec.Count));
                        field.AddRange(rec);
                        return field.ToArray();
                    };
                    // content = 类型 + 槽位；payload = 包一层 f1
                    Func<byte[], int, byte[]> mkMsg = (content, type) =>
                    {
                        var inner = new List<byte>();
                        inner.Add(0x08); inner.AddRange(vint(type));
                        inner.AddRange(content);
                        var pay = new List<byte>();
                        pay.Add(0x0A); pay.AddRange(vint(inner.Count));
                        pay.AddRange(inner);

                        var body = new List<byte>();
                        body.Add(0x0A); body.Add(0x08);
                        body.Add(0x08); body.AddRange(vint(8676));
                        body.Add(0x10); body.AddRange(vint(2));
                        body.Add(0x18); body.AddRange(vint(5191));
                        body.Add(0x12); body.AddRange(vint(pay.Count));
                        body.AddRange(pay);
                        int len = body.Count + 4;
                        var m = new List<byte>();
                        m.Add((byte)(((len >> 8) & 0xFF) ^ 0xA5));
                        m.Add((byte)((len & 0xFF) ^ 0xA5));
                        m.Add(0x91); m.Add(0xA7);
                        m.AddRange(body);
                        return m.ToArray();
                    };

                    // 第一份：槽 0 stone×64、槽 1 空、槽 2 apple×5
                    var c1 = new List<byte>();
                    c1.AddRange(slotRec(0, "default:stone", 64));
                    c1.AddRange(new byte[] { 0x12, 0x08, 0x08, 0x01, 0x12, 0x00, 0x18, 0x00, 0x28, 0x00 });
                    c1.AddRange(slotRec(2, "default:apple", 5));
                    var msg1 = mkMsg(c1.ToArray(), 28);

                    var sbA = new Capture.StreamBuf();
                    scanC.Invoke(null, new object[] { sbA, msg1, msg1.Length });
                    var bin1 = Capture.Chests.Values.FirstOrDefault(c => c.cx == 8676 && c.cy == 2 && c.cz == 5191);
                    int s1 = bin1 != null ? bin1.Slots.Count : 0;
                    int cap1 = bin1 != null ? bin1.Capacity : 0;

                    // 第二份：只剩槽 0 一件 → 整箱覆盖后应只有 1 格
                    var c2 = new List<byte>();
                    // 第二箱故意用精灵附魔装备 id：报文级路径不能把它当「玩家装备栏」丢掉
                    c2.AddRange(slotRec(0, "default:fairy_equip_ring_02", 1));
                    var msg2 = mkMsg(c2.ToArray(), 22);   // 实测 type=22 也是 30 格储物箱
                    var sbB = new Capture.StreamBuf();
                    scanC.Invoke(null, new object[] { sbB, msg2, msg2.Length });
                    int s2 = bin1 != null ? bin1.Slots.Count : 0;
                    int cap2 = bin1 != null ? bin1.Capacity : 0;

                    sb.AppendLine("msg-container: 第一条 slots=" + s1 + " cap=" + cap1 +
                                  "，覆盖后 slots=" + s2 + " cap=" + cap2 +
                                  ((s1 == 2 && cap1 == 150 && s2 == 1 && cap2 == 30) ? "  OK" : "  FAIL"));
                    if (bin1 != null) Capture.Chests.Remove(bin1.Sig);

                    // 2026-11-27：报文只到一半（尾段丢失）时，已完整的槽位也要先落库（并集），
                    // 否则 150 格箱会永远空白。把 msg1 尾部砍掉 20 字节再喂一遍。
                    var cut = new byte[msg1.Length - 20];
                    Array.Copy(msg1, cut, cut.Length);
                    var sbT = new Capture.StreamBuf();
                    scanC.Invoke(null, new object[] { sbT, cut, cut.Length });
                    var binT = Capture.Chests.Values.FirstOrDefault(c => c.cx == 8676 && c.cy == 2 && c.cz == 5191);
                    int st1 = binT != null ? binT.Slots.Count : 0;
                    sb.AppendLine("msg-partial: 尾段缺失时 slots=" + st1 +
                                  (st1 == 1 ? "  OK" : "  FAIL"));
                    if (binT != null) Capture.Chests.Remove(binT.Sig);
                    Capture.AutoImportChest = oldAuto4;
                }
                catch (Exception ex) { sb.AppendLine("msg-container: FAIL " + ex.Message); }

                // 2026-11-27：货架识别模块的独立用例（拆成 53-shelf.cs 之后，箱子/旧路径回归也要能单独跑）
                try
                {
                    var lpi = typeof(Capture).GetMethod("LooksLikePriceItem",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    var id = Encoding.ASCII.GetBytes("default:apple");
                    var good = new byte[id.Length + 2];
                    good[0] = 0x7A;
                    good[1] = (byte)id.Length;
                    Array.Copy(id, 0, good, 2, id.Length);

                    var txt = Encoding.ASCII.GetBytes("hello world");
                    var bad = new byte[txt.Length + 2];
                    bad[0] = 0x7A;
                    bad[1] = (byte)txt.Length;
                    Array.Copy(txt, 0, bad, 2, txt.Length);

                    bool okPrice = (bool)lpi.Invoke(null, new object[] { good, 0, good.Length });
                    bool okPlain = (bool)lpi.Invoke(null, new object[] { bad, 0, bad.Length });
                    sb.AppendLine("shelf-parse: 价格字段=" + okPrice + " 普通文本=" + okPlain +
                                  ((okPrice && !okPlain) ? "  OK" : "  FAIL"));
                }
                catch (Exception ex) { sb.AppendLine("shelf-parse: FAIL " + ex.Message); }

                sb.AppendLine();
                sb.AppendLine("RESULT: OK");
            }
            catch (Exception ex)
            {
                sb.AppendLine("RESULT: FAIL");
                sb.AppendLine(ex.ToString());
            }
            File.WriteAllText(log, sb.ToString(), Encoding.UTF8);
        }
    }

        // ==================== 宝石点数计算 ====================
        /// <summary>宝石点数配置：目标值 + 部位孔位 + 每孔宝石</summary>
        public static class GemCalc
        {
            public static string Path_ = "";
            static readonly object Lock = new object();

            public class Slot { public string part; public int idx; public string gem; public int points; }
            public class Part { public string name; public int sockets; public int minSockets; public int maxSockets; }
            public class Cfg
            {
                public Dictionary<string, int> targets;
                public List<string> cols;      // 可编辑的宝石列名
                public List<Part> parts;
                public List<Slot> slots;
            }

            /// <summary>各部位孔位规则：主手/副手/指环 1~3，胸/裤 固定 3，头/鞋 固定 2</summary>
            public static void ApplyRule(Part p)
            {
                int fix = -1;
                switch (p.name)
                {
                    case "胸": case "裤": fix = 3; break;
                    case "头": case "鞋": fix = 2; break;
                }
                if (fix > 0)
                {
                    p.sockets = fix; p.minSockets = fix; p.maxSockets = fix;
                }
                else
                {
                    p.minSockets = 1; p.maxSockets = 3;
                    if (p.sockets < 1) p.sockets = 1;
                    if (p.sockets > 3) p.sockets = 3;
                }
            }

            public static readonly string[] GemKinds =
                { "穿刺", "扩散", "突刺", "瞄准", "灼热", "会心", "触须" };

            public static void Init(string dataDir)
            {
                Path_ = System.IO.Path.Combine(dataDir, "gem_calc.json");
            }

            public static Cfg Default()
            {
                var c = new Cfg
                {
                    targets = new Dictionary<string, int>(),
                    parts = new List<Part>(),
                    slots = new List<Slot>()
                };
                foreach (var k in GemKinds) c.targets[k] = 30;
                c.cols = new List<string>(GemKinds);
                c.parts.Add(new Part { name = "副手", sockets = 2 });
                c.parts.Add(new Part { name = "主手", sockets = 3 });
                c.parts.Add(new Part { name = "头",   sockets = 2 });
                c.parts.Add(new Part { name = "胸",   sockets = 3 });
                c.parts.Add(new Part { name = "裤",   sockets = 3 });
                c.parts.Add(new Part { name = "鞋",   sockets = 2 });
                c.parts.Add(new Part { name = "指环", sockets = 3 });
                foreach (var p in c.parts) ApplyRule(p);
                return c;
            }

            public static Cfg Load()
            {
                lock (Lock)
                {
                    if (string.IsNullOrEmpty(Path_) || !File.Exists(Path_)) return Default();
                    try
                    {
                        var c = Store.Ser.Deserialize<Cfg>(File.ReadAllText(Path_, Encoding.UTF8));
                        if (c == null) return Default();
                        if (c.targets == null || c.targets.Count == 0)
                        {
                            c.targets = new Dictionary<string, int>();
                            foreach (var k in GemKinds) c.targets[k] = 30;
                        }
                        if (c.cols == null || c.cols.Count == 0) c.cols = new List<string>(GemKinds);
                        if (c.parts == null || c.parts.Count == 0) c.parts = Default().parts;
                        foreach (var p in c.parts) ApplyRule(p);
                        if (c.slots == null) c.slots = new List<Slot>();

                        // 目标表里缺的列补默认 30
                        foreach (var col in c.cols)
                            if (!c.targets.ContainsKey(col)) c.targets[col] = 30;
                        return c;
                    }
                    catch { return Default(); }
                }
            }

            public static string Save(Dictionary<string, object> d)
            {
                lock (Lock)
                {
                    try
                    {
                        var c = new Cfg
                        {
                            targets = new Dictionary<string, int>(),
                            cols = new List<string>(),
                            parts = new List<Part>(),
                            slots = new List<Slot>()
                        };

                        object tv;
                        if (d.TryGetValue("targets", out tv) && tv != null)
                        {
                            var td = Store.Ser.ConvertToType<Dictionary<string, int>>(tv);
                            if (td != null)
                                foreach (var kv in td)
                                    c.targets[kv.Key] = Math.Max(0, Math.Min(9999, kv.Value));
                        }
                        if (c.targets.Count == 0) foreach (var k in GemKinds) c.targets[k] = 30;

                        object pv;
                        if (d.TryGetValue("parts", out pv) && pv != null)
                        {
                            var pl = Store.Ser.ConvertToType<List<Part>>(pv);
                            if (pl != null)
                                foreach (var p in pl)
                                    if (!string.IsNullOrEmpty(p.name))
                                        c.parts.Add(new Part { name = p.name.Trim(), sockets = Math.Max(0, Math.Min(12, p.sockets)) });
                        }
                        object cv;
                        if (d.TryGetValue("cols", out cv) && cv != null)
                        {
                            var cl = Store.Ser.ConvertToType<List<string>>(cv);
                            if (cl != null)
                                foreach (var s in cl)
                                {
                                    string nm = (s ?? "").Trim();
                                    if (nm.Length == 0 || nm.Length > 12) continue;
                                    if (c.cols.Contains(nm)) continue;      // 去重
                                    c.cols.Add(nm);
                                    if (c.cols.Count >= 12) break;
                                }
                        }
                        if (c.cols.Count == 0) c.cols = new List<string>(GemKinds);

                        if (c.parts.Count == 0) c.parts = Default().parts;
                        foreach (var p in c.parts) ApplyRule(p);

                        object sv;
                        if (d.TryGetValue("slots", out sv) && sv != null)
                        {
                            var sl = Store.Ser.ConvertToType<List<Slot>>(sv);
                            if (sl != null)
                                foreach (var s in sl)
                                {
                                    if (string.IsNullOrEmpty(s.part)) continue;
                                    if (Array.IndexOf(GemKinds, s.gem) < 0) continue;   // 只接受合法宝石
                                    c.slots.Add(new Slot
                                    {
                                        part = s.part,
                                        idx = s.idx,
                                        gem = s.gem,
                                        points = Math.Max(0, Math.Min(999, s.points))
                                    });
                                }
                        }

                        string json = Store.Ser.Serialize(c);
                        string tmp = Path_ + ".tmp";
                        File.WriteAllText(tmp, json, new UTF8Encoding(false));
                        if (File.Exists(Path_)) File.Delete(Path_);
                        File.Move(tmp, Path_);
                        return "已保存 " + c.slots.Count + " 个孔位配置";
                    }
                    catch (Exception ex) { return "保存失败: " + ex.Message; }
                }
            }

            /// <summary>导出为 CSV 供对照 Excel</summary>
            public static string ToCsv()
            {
                var c = Load();
                var sb = new StringBuilder();
                sb.AppendLine("部位,孔位,宝石,点数");
                foreach (var p in c.parts)
                {
                    for (int i = 0; i < p.sockets; i++)
                    {
                        var s = c.slots.Find(x => x.part == p.name && x.idx == i);
                        sb.AppendLine(string.Format("{0},{1},{2},{3}",
                            p.name, i + 1, s != null ? s.gem : "", s != null ? s.points.ToString() : ""));
                    }
                }
                sb.AppendLine();
                sb.AppendLine("宝石,目标,实际,差值");
                foreach (var k in GemKinds)
                {
                    int tgt;
                    c.targets.TryGetValue(k, out tgt);
                    int actual = 0;
                    foreach (var s in c.slots) if (s.gem == k) actual += s.points;
                    sb.AppendLine(string.Format("{0},{1},{2},{3}", k, tgt, actual, Math.Max(0, tgt - actual)));
                }
                return sb.ToString();
            }
        }

        // ==================== 装备镶嵌数据表 ====================
        /// <summary>
        /// 来源：https://nkwiki.cc/tools/gemCalculator
        /// 规则：成品(待镶嵌)3 属性位；垫子(已镶嵌)3 孔 × 3 属性位；每颗宝石最多 10 点。
        /// 判定：垫子的每个属性必须被成品包含，且垫子总点数 &lt; 成品总点数。
        /// </summary>
        public static class GemInlay
        {
            public static string Path_ = "";
            static readonly object Lock = new object();

            public class Attr { public string name; public int points; }
            public class Gem { public List<Attr> attributes; }
            public class Cfg
            {
                public List<Gem> product;    // 成品（待镶嵌）
                public List<Gem> mats;       // 垫子（已镶嵌）
            }
            public class Verdict
            {
                public bool available;
                public string reason;
                public int totalPoints;
                public List<string> gemNames;
            }

            public static void Init(string dataDir)
            {
                Path_ = System.IO.Path.Combine(dataDir, "gem_inlay_state.json");
            }

            public static Cfg Default()
            {
                var c = new Cfg { product = new List<Gem>(), mats = new List<Gem>() };
                for (int i = 0; i < 3; i++)
                    c.product.Add(new Gem { attributes = EmptyAttrs() });
                for (int i = 0; i < 3; i++)
                    c.mats.Add(new Gem { attributes = EmptyAttrs() });
                return c;
            }

            static List<Attr> EmptyAttrs()
            {
                var l = new List<Attr>();
                for (int i = 0; i < 3; i++) l.Add(new Attr { name = "", points = 0 });
                return l;
            }

            public static Cfg Load()
            {
                lock (Lock)
                {
                    if (string.IsNullOrEmpty(Path_) || !File.Exists(Path_)) return Default();
                    try
                    {
                        var c = Store.Ser.Deserialize<Cfg>(File.ReadAllText(Path_, Encoding.UTF8));
                        if (c == null) return Default();
                        if (c.product == null || c.product.Count == 0) c.product = Default().product;
                        if (c.product.Count > 1) c.product.RemoveRange(1, c.product.Count - 1);
                        if (c.mats == null || c.mats.Count == 0) c.mats = Default().mats;
                        if (c.mats.Count > 3) c.mats.RemoveRange(3, c.mats.Count - 3);
                        Normalize(c.product);
                        Normalize(c.mats);
                        return c;
                    }
                    catch { return Default(); }
                }
            }

            static void Normalize(List<Gem> list)
            {
                foreach (var g in list)
                {
                    if (g.attributes == null) g.attributes = EmptyAttrs();
                    while (g.attributes.Count < 3) g.attributes.Add(new Attr { name = "", points = 0 });
                    if (g.attributes.Count > 3) g.attributes.RemoveRange(3, g.attributes.Count - 3);
                    foreach (var a in g.attributes)
                    {
                        if (a.name == null) a.name = "";
                        if (a.points < 0) a.points = 0;
                        if (a.points > 12) a.points = 12;
                    }
                }
            }

            public static string Save(Dictionary<string, object> d)
            {
                lock (Lock)
                {
                    try
                    {
                        var c = new Cfg { product = new List<Gem>(), mats = new List<Gem>() };
                        object pv, mv;
                        if (d.TryGetValue("product", out pv) && pv != null)
                        {
                            var pl = Store.Ser.ConvertToType<List<Gem>>(pv);
                            if (pl != null) c.product = pl;
                        }
                        if (d.TryGetValue("mats", out mv) && mv != null)
                        {
                            var ml = Store.Ser.ConvertToType<List<Gem>>(mv);
                            if (ml != null) c.mats = ml;
                        }
                        if (c.product.Count == 0) c.product = Default().product;
                        if (c.product.Count > 1) c.product.RemoveRange(1, c.product.Count - 1);
                        if (c.mats.Count == 0) c.mats = Default().mats;
                        if (c.mats.Count > 3) c.mats.RemoveRange(3, c.mats.Count - 3);   // 垫子最多 3 个
                        Normalize(c.product);
                        Normalize(c.mats);

                        string json = Store.Ser.Serialize(c);
                        string tmp = Path_ + ".tmp";
                        File.WriteAllText(tmp, json, new UTF8Encoding(false));
                        if (File.Exists(Path_)) File.Delete(Path_);
                        File.Move(tmp, Path_);
                        return "已保存";
                    }
                    catch (Exception ex) { return "保存失败: " + ex.Message; }
                }
            }

        }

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

    /// <summary>静默失败计数（v0.26）：源码里所有 <c>catch { }</c> 都改成 <c>catch { Diag.Swallowed++; }</c>，
    /// 不改变行为，只让「吞掉的异常」在 <c>/api/capture/status</c> 的 <c>swallowed</c> 字段可见，便于排障。</summary>
    public static class Diag
    {
        public static long Swallowed;
    }

}
