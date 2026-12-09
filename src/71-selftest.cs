// NkHub : 71-selftest.cs - split from 70-tools.cs on 2026-11-29 (no logic change).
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

                // v0.29：数值百科索引（nkwiki 抓取内化）——编号对齐 + 缺口表自带数据
                try { sb.AppendLine(WikiNum.SelfCheck()); }
                catch (Exception ex) { sb.AppendLine("wiki-num: FAIL " + ex.Message); }

                // v0.29.1：规则问答意图覆盖（模糊问法不能再一律回「答不了」）
                try { sb.AppendLine(AiRules.SelfTest()); }
                catch (Exception ex) { sb.AppendLine("ai-rules: FAIL " + ex.Message); }

                // v0.29.1：nkwiki 全站知识库（444 篇全文检索）
                try { sb.AppendLine(WikiSite.SelfCheck()); }
                catch (Exception ex) { sb.AppendLine("wiki-site: FAIL " + ex.Message); }

                // v0.30：联网搜索解析（不联网，只喂固定样本）
                try { sb.AppendLine("web-search: " + WebSearch.SelfTest()); }
                catch (Exception ex) { sb.AppendLine("web-search: FAIL " + ex.Message); }

                // v0.30.1：wiki 摘句质量——「钻石」不能被「跟宠经验」抢走
                try
                {
                    string w1 = WikiSite.Render("钻石怎么获得", 3);
                    string w2 = WikiSite.Render("海拉技能都有什么", 3);
                    bool ok1 = w1 == null || w1.IndexOf("钻石", StringComparison.Ordinal) >= 0;
                    bool ok2 = w2 != null && w2.IndexOf("海拉", StringComparison.Ordinal) >= 0;
                    sb.AppendLine("wiki-answer: " + (ok1 && ok2 ? "OK" : "FAIL") +
                                  " 钻石→" + (w1 == null ? "未收录" : (w1.Length > 40 ? w1.Substring(0, 40) + "…" : w1)) +
                                  " / 海拉→" + (w2 == null ? "未收录" : "有"));
                }
                catch (Exception ex) { sb.AppendLine("wiki-answer: FAIL " + ex.Message); }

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

                // 2026-12-09：TCP 乱序重组 / 漏段半包（Feed 层）。
                // 现象：150 格箱一条 0x0234 报文拆成十几段，网络一乱序/丢一段，旧逻辑把整条作废，
                // 用户要反复开箱才碰上一次完整的。这里断言：乱序能拼齐；真丢中间段时先落半包、
                // 后面的报文还能重新同步。
                try
                {
                    bool oldChest5 = Capture.CaptureChest;
                    bool oldAuto5 = Capture.AutoImportChest;
                    Capture.CaptureChest = true;
                    Capture.AutoImportChest = false;
                    long rescued0 = Capture.MsgRescued;
                    long gapPartial0 = Capture.MsgGapPartial;
                    var feed = typeof(Capture).GetMethod("Feed",
                        BindingFlags.NonPublic | BindingFlags.Static);
                    var forceSkip = typeof(Capture).GetMethod("ForceSkipGap",
                        BindingFlags.NonPublic | BindingFlags.Static);

                    Func<long, byte[]> vint2 = v =>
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
                    Func<int, string, long, byte[]> slotRec2 = (slot, id, cnt) =>
                    {
                        var rec = new List<byte>();
                        rec.Add(0x08); rec.AddRange(vint2(slot));
                        rec.Add(0x12); rec.AddRange(vint2(id.Length));
                        rec.AddRange(Encoding.ASCII.GetBytes(id));
                        rec.Add(0x18); rec.AddRange(vint2(cnt));
                        rec.Add(0x28); rec.AddRange(vint2(0));
                        var field = new List<byte>();
                        field.Add(0x12); field.AddRange(vint2(rec.Count));
                        field.AddRange(rec);
                        return field.ToArray();
                    };
                    Func<byte[], int[], byte[]> mkMsg2 = (content, coord) =>
                    {
                        var inner = new List<byte>();
                        inner.Add(0x08); inner.AddRange(vint2(28));   // 文件里 type=28 是 150 格
                        inner.AddRange(content);
                        var pay = new List<byte>();
                        pay.Add(0x0A); pay.AddRange(vint2(inner.Count));
                        pay.AddRange(inner);

                        var body = new List<byte>();
                        body.Add(0x0A); body.Add(0x08);               // 坐标子消息（f1，8 字节）
                        body.Add(0x08); body.AddRange(vint2(coord[0]));
                        body.Add(0x10); body.AddRange(vint2(coord[1]));
                        body.Add(0x18); body.AddRange(vint2(coord[2]));
                        body.Add(0x12); body.AddRange(vint2(pay.Count));
                        body.AddRange(pay);
                        int len = body.Count + 4;
                        var m = new List<byte>();
                        m.Add((byte)(((len >> 8) & 0xFF) ^ 0xA5));
                        m.Add((byte)((len & 0xFF) ^ 0xA5));
                        m.Add(0x91); m.Add(0xA7);
                        m.AddRange(body);
                        return m.ToArray();
                    };
                    Func<byte[], int, int, byte[]> slice2 = (src, from, count) =>
                    {
                        int n = Math.Min(count, src.Length - from);
                        if (n < 0) n = 0;
                        var r = new byte[n];
                        if (n > 0) Array.Copy(src, from, r, 0, n);
                        return r;
                    };

                    // 用例 1：一条报文拆 3 段，按 1 → 3 → 2 乱序喂，应一次拼出 3 个槽位
                    string key1 = "selftest-reorder-1";
                    foreach (var cc in Capture.Chests.Values
                        .Where(x => x.cx == 8677 && x.cy == 3 && x.cz == 5201).ToList())
                        Capture.Chests.Remove(cc.Sig);
                    Capture.Streams.Remove(key1);

                    var cR = new List<byte>();
                    cR.AddRange(slotRec2(0, "default:stone", 64));
                    cR.AddRange(slotRec2(1, "default:apple", 5));
                    cR.AddRange(slotRec2(2, "default:diamond", 1));
                    var msgR = mkMsg2(cR.ToArray(), new[] { 8677, 3, 5201 });
                    var r1 = slice2(msgR, 0, 45);
                    var r2 = slice2(msgR, 45, 40);
                    var r3 = slice2(msgR, 85, msgR.Length - 85);
                    feed.Invoke(null, new object[] { key1, r1, false, (uint)1000 });
                    feed.Invoke(null, new object[] { key1, r3, false, (uint)(1000 + 85) });
                    feed.Invoke(null, new object[] { key1, r2, false, (uint)(1000 + 45) });
                    var binR = Capture.Chests.Values.FirstOrDefault(c => c.cx == 8677 && c.cy == 3 && c.cz == 5201);
                    int sr = binR != null ? binR.Slots.Count : 0;
                    sb.AppendLine("msg-reorder: 1→3→2 乱序后 slots=" + sr + (sr == 3 ? "  OK" : "  FAIL"));
                    if (binR != null) Capture.Chests.Remove(binR.Sig);
                    Capture.Streams.Remove(key1);

                    // 用例 2：中间段永久丢失——必先把已收到的半包落库，后续完整报文还能解析
                    string key2 = "selftest-reorder-2";
                    foreach (var cc in Capture.Chests.Values
                        .Where(x => (x.cx == 8677 && x.cy == 4 && x.cz == 5201) ||
                                    (x.cx == 8677 && x.cy == 5 && x.cz == 5201)).ToList())
                        Capture.Chests.Remove(cc.Sig);
                    Capture.Streams.Remove(key2);

                    var cG = new List<byte>();
                    cG.AddRange(slotRec2(0, "default:stone", 64));
                    cG.AddRange(slotRec2(1, "default:apple", 5));
                    cG.AddRange(slotRec2(2, "default:diamond", 1));
                    var msgG = mkMsg2(cG.ToArray(), new[] { 8677, 4, 5201 });
                    feed.Invoke(null, new object[] { key2, slice2(msgG, 0, 45), false, (uint)2000 });
                    feed.Invoke(null, new object[] { key2, slice2(msgG, 85, msgG.Length - 85), false, (uint)2085 });
                    var sbGap = Capture.Streams[key2];
                    lock (sbGap) { forceSkip.Invoke(null, new object[] { sbGap }); }
                    int sg = 0;
                    var binG = Capture.Chests.Values.FirstOrDefault(c => c.cx == 8677 && c.cy == 4 && c.cz == 5201);
                    if (binG != null) sg = binG.Slots.Count;

                    var cC = new List<byte>();
                    cC.AddRange(slotRec2(0, "default:coal", 9));
                    var msgC = mkMsg2(cC.ToArray(), new[] { 8677, 5, 5201 });
                    feed.Invoke(null, new object[] { key2, msgC, false, (uint)(2000 + msgG.Length) });
                    int sc = 0;
                    var binC = Capture.Chests.Values.FirstOrDefault(c => c.cx == 8677 && c.cy == 5 && c.cz == 5201);
                    if (binC != null) sc = binC.Slots.Count;
                    sb.AppendLine("msg-gap-partial: 丢中间段后已收 slots=" + sg + "，后续报文 slots=" + sc +
                                  (sg >= 1 && sc == 1 ? "  OK" : "  FAIL"));
                    sb.AppendLine("msg-gap-counters: rescued+" + (Capture.MsgRescued - rescued0) +
                                  " gapPartial+" + (Capture.MsgGapPartial - gapPartial0) +
                                  (Capture.MsgRescued > rescued0 ? "  OK" : "  FAIL"));
                    if (binG != null) Capture.Chests.Remove(binG.Sig);
                    if (binC != null) Capture.Chests.Remove(binC.Sig);
                    Capture.Streams.Remove(key2);
                    Capture.CaptureChest = oldChest5;
                    Capture.AutoImportChest = oldAuto5;
                }
                catch (Exception ex) { sb.AppendLine("msg-reorder: FAIL " + ex.Message); }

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

                // 2026-12-10：抓包方向统计 + 「只有单向」判定
                // 真实案例：用户机只收到本机发出的包（上行为 N、下行为 0），界面却一直显示「抓包中」，
                // 用户只看到「识别不到箱子」。
                try
                {
                    bool oldRun = Capture.Running;
                    var oldStart = Capture.StartedAt;
                    long oIn = Capture.InFrames, oOut = Capture.OutFrames;

                    Capture.Running = true;
                    Capture.StartedAt = DateTime.Now.AddSeconds(-60);

                    Capture.InFrames = 0; Capture.OutFrames = 120;
                    bool onlyOut = Capture.OneWay;
                    string hintOut = Capture.OneWayHint;

                    Capture.InFrames = 120; Capture.OutFrames = 0;
                    bool onlyIn = Capture.OneWay;

                    Capture.InFrames = 120; Capture.OutFrames = 120;
                    bool both = Capture.OneWay;

                    Capture.StartedAt = DateTime.Now.AddSeconds(-5);   // 刚开始抓包不算单向
                    Capture.InFrames = 0; Capture.OutFrames = 120;
                    bool early = Capture.OneWay;

                    sb.AppendLine("capture-dir: 只上行=" + onlyOut + " 只下行=" + onlyIn +
                                  " 双向=" + both + " 刚启动=" + early +
                                  ((onlyOut && onlyIn && !both && !early && hintOut.Length > 0) ? "  OK" : "  FAIL"));

                    Capture.Running = oldRun;
                    Capture.StartedAt = oldStart;
                    Capture.InFrames = oIn; Capture.OutFrames = oOut;
                }
                catch (Exception ex) { sb.AppendLine("capture-dir: FAIL " + ex.Message); }

                // 2026-12-10：诊断包里的日志不能是 0 字节。
                // 曾经 ZipAddFile 用 File.OpenRead 打开「正被 StreamWriter 写着」的日志，
                // 共享冲突被 catch 吞掉，zip 里只留一个空条目 —— 最关键的现场就这么没了。
                try
                {
                    string tmp = Path.Combine(Store.DataDir, "nk-diag-share-" + Guid.NewGuid().ToString("N") + ".log");
                    var w = new StreamWriter(tmp, false, new UTF8Encoding(false)) { AutoFlush = false };
                    w.WriteLine("# NkHub capture  selftest");
                    w.WriteLine("00:00:00.000 C>S 10.0.0.2:1000->1.2.3.4:4001 len=20 hits=0");
                    w.Flush();      // 模拟「已经有一部分落盘、句柄还开着」

                    string zipPath = tmp + ".zip";
                    using (var fs = new FileStream(zipPath, FileMode.Create))
                    using (var z = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
                    {
                        var m = typeof(Store).GetMethod("ZipAddFile",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                        m.Invoke(null, new object[] { z, "capture.log", tmp });
                    }
                    long len = 0;
                    using (var fs = File.OpenRead(zipPath))
                    using (var z = new System.IO.Compression.ZipArchive(fs))
                    {
                        var e = z.GetEntry("capture.log");
                        if (e != null) len = e.Length;
                    }
                    w.Dispose();
                    sb.AppendLine("diag-zip: 句柄开着时打包日志 " + len + " 字节" + (len > 0 ? "  OK" : "  FAIL"));
                    try { File.Delete(tmp); File.Delete(zipPath); } catch { Diag.Swallowed++; }
                }
                catch (Exception ex) { sb.AppendLine("diag-zip: FAIL " + ex.Message); }

                // 2026-12-10：端到端——状态接口字段齐全 + 诊断包 info.txt 带分方向统计 + 正在写的日志能打进去
                try
                {
                    string st = Store.Ser.Serialize(Capture.StatusJson());
                    bool hasDir = st.Contains("\"inFrames\"") && st.Contains("\"outFrames\"")
                                  && st.Contains("\"inBytes\"") && st.Contains("\"outBytes\"");
                    bool hasOne = st.Contains("\"oneWay\"") && st.Contains("\"oneWayHint\"");
                    sb.AppendLine("status-json: 分方向字段=" + hasDir + " 单向字段=" + hasOne +
                                  ((hasDir && hasOne) ? "  OK" : "  FAIL"));

                    string dumpDir = Path.Combine(Store.DataDir, "dump");
                    Directory.CreateDirectory(dumpDir);
                    string fakeLog = Path.Combine(dumpDir, "capture_29991231_235959.log");
                    var fw = new StreamWriter(fakeLog, false, new UTF8Encoding(false)) { AutoFlush = false };
                    fw.WriteLine("# NkHub capture  selftest");
                    fw.WriteLine("00:00:00.000 C>S 10.0.0.2:1000->1.2.3.4:4001 len=20 hits=0");
                    fw.Flush();     // 模拟抓包日志：句柄开着、已落一部分

                    var rr = Store.ExportDiagnose(false);
                    string zipFile = rr == null ? "" : Convert.ToString(
                        rr.GetType().GetProperty("file").GetValue(rr, null) ?? "");
                    fw.Dispose();

                    string info = "", dumped = "";
                    long dumpLen = 0;
                    if (zipFile.Length > 0 && File.Exists(zipFile))
                    {
                        using (var fs2 = File.OpenRead(zipFile))
                        using (var z2 = new System.IO.Compression.ZipArchive(fs2))
                        {
                            var ie = z2.GetEntry("info.txt");
                            if (ie != null) using (var s2 = new StreamReader(ie.Open())) info = s2.ReadToEnd();
                            foreach (var e2 in z2.Entries)
                                if (e2.FullName.StartsWith("dump/", StringComparison.Ordinal))
                                {
                                    dumped = e2.FullName;
                                    dumpLen = e2.Length;
                                    break;
                                }
                        }
                    }
                    bool infoOk = info.Contains("tcp in :") && info.Contains("tcp out:") && info.Contains("oneWay:");
                    bool logOk = dumpLen > 0;
                    sb.AppendLine("diag-e2e: info 分方向=" + infoOk + " 日志条目=" + dumped + "(" + dumpLen + "B)" +
                                  ((infoOk && logOk) ? "  OK" : "  FAIL"));
                    try { File.Delete(fakeLog); if (zipFile.Length > 0) File.Delete(zipFile); } catch { Diag.Swallowed++; }
                }
                catch (Exception ex) { sb.AppendLine("diag-e2e: FAIL " + ex.Message); }

                // 2026-12-10：链路层帧 → IPv4 头偏移（Npcap 后端靠它，不能只认以太网）
                try
                {
                    var eth = new byte[14 + 20];
                    eth[12] = 0x08; eth[13] = 0x00; eth[14] = 0x45;      // 以太网 + IPv4
                    int o1 = Capture.LinkIpOffset(eth, eth.Length, 1);

                    var vlan = new byte[18 + 20];
                    vlan[12] = 0x81; vlan[13] = 0x00;                    // 802.1Q
                    vlan[16] = 0x08; vlan[17] = 0x00;
                    vlan[18] = 0x45;
                    int o2 = Capture.LinkIpOffset(vlan, vlan.Length, 1);

                    var arp = new byte[42];
                    arp[12] = 0x08; arp[13] = 0x06;                      // ARP，应当被拒
                    int o3 = Capture.LinkIpOffset(arp, arp.Length, 1);

                    var raw = new byte[20];
                    raw[0] = 0x45;
                    int o4 = Capture.LinkIpOffset(raw, raw.Length, 101);

                    var nullb = new byte[4 + 20];
                    nullb[4] = 0x45;
                    int o5 = Capture.LinkIpOffset(nullb, nullb.Length, 0);

                    bool ok = o1 == 14 && o2 == 18 && o3 < 0 && o4 == 0 && o5 == 4;
                    sb.AppendLine("link-offset: eth=" + o1 + " vlan=" + o2 + " arp=" + o3 +
                                  " raw=" + o4 + " null=" + o5 + (ok ? "  OK" : "  FAIL"));
                }
                catch (Exception ex) { sb.AppendLine("link-offset: FAIL " + ex.Message); }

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
}
