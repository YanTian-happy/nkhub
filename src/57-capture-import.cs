// NkHub · 57-capture-import.cs（2026-11-29 从 50-capture.cs 拆出，逻辑未改）
// NkHub · 抓包引擎 Capture（原始套接字 → 箱子/货架/背包报文重建）

using System;
using System.Collections.Concurrent;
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
    public static partial class Capture
{
        // ==================== 2026-11-27：落库入口按来源拆分（模块独立性） ====================
        // 每个来源只走自己的入口，身份启发式不再互相串：
        //   报文级箱子（msgid 0x0234）→ EmitChestSnapshot  ：零启发式，坐标 + 槽位 + 容量
        //   旧字节流（ScanStreamItems）→ EmitLegacyContainer：玩家装备栏 / 礼包 / 背包 / 货架
        //   货架                       → EmitShelf（单独文件）
        // 约束由 tools\module-guard.py 检查：报文级模块不得出现 LegacyIdentityOk / EmitLegacyContainer。

        static DateTime _lastAutoImport = DateTime.MinValue;
        static readonly object _autoLock = new object();

        /// <summary>坐标合理性校验：只排除明显不是坐标的值，不再按地图写死范围</summary>
        static bool PlausibleCoord(long x, long y, long z)
        {
            return x > -1000000 && x < 1000000
                && y > -4096 && y < 4096
                && z > -1000000 && z < 1000000;
        }

        /// <summary>field19 里的 durable / gems 暂存（每次 ParseOneItem 重置）</summary>
        static int LastDurable = 0;
        static string LastGems = "";
        static string LastPriceItem = "";     // v0.18.0：货架售价物品
        static long LastPriceCnt = 0;         // v0.18.0：货架售价数量
        static int LastState = 0;             // v0.19：货架状态位（field13）
        static readonly List<string> GemPayloads = new List<string>();   // v0.10.18：field19 每出现一次 = 一颗宝石
        static readonly List<int> EnchIds = new List<int>();   // v0.10.13：field6 重复 = 词条 id

        // ==================== 2026-11-26：报文级容器解析（对齐「仓库管理中枢 v2.5」） ====================
        // 依据（本机 dump 实测）：
        //   报文 = [2B 长度 ^0xA5][2B msgid ^0xA5][body]，容器 msgid = 0x0234（解密后第 3、4 字节 91 A7）
        //   body.f1 = 坐标 { f1=cx f2=cy f3=cz }
        //   body.f2 = 容器整块：f1 = 容量类型 { f1=type }（28=150 格，7/8=30 格）
        //                        f2 × N = 槽位 { f1=slot，f2=物品，f3=数量，f5=耐久 }
        //                         物品 { f2=itemId，f3=数量，f5=耐久，f6=词条id…，f19=宝石 }
        //                         空槽位（12 00）= 该格没东西
        //   一条报文就是一份完整快照，先收齐整条再解析，天然不丢半截、也不串箱。

        static bool ReadVarint(byte[] b, ref int i, int n, out long val)
        {
            val = 0;
            int shift = 0;
            while (i < n)
            {
                byte c = b[i++];
                val |= (long)(c & 0x7F) << shift;
                if ((c & 0x80) == 0) return true;
                shift += 7;
                if (shift > 63) return false;
            }
            return false;
        }

        /// <summary>v3.91：把 code|suit|lvl|raw 写进物品</summary>
        /// <summary>v0.10.13：词条 id 列表 → 名字（名字取自 enchant_map.json）</summary>
        static void ApplyEnchants(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            try
            {
                var list = new List<EnchantInfo>();
                foreach (var seg in val.Split(','))
                {
                    int eid;
                    if (!int.TryParse(seg, out eid)) continue;
                    string nm;
                    if (!Store.EnchantMap.TryGetValue(eid.ToString(), out nm) || string.IsNullOrEmpty(nm))
                        nm = "#" + eid;
                    list.Add(new EnchantInfo { id = eid, name = nm });
                }
                if (list.Count > 0) it.enchants = list;
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>v0.10.12：把 "uid|id:lvl,id:lvl" 解析成宝石列表（名字待映射）</summary>
        static void ApplyGems(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            try
            {
                // v0.10.18：多颗宝石用 ";" 分隔
                var all = new List<GemInfo>();
                foreach (var one in val.Split(';'))
                {
                    var gi = ApplyOneGem(one);
                    if (gi != null) all.Add(gi);
                }
                if (all.Count > 0)
                {
                    it.gems = all;
                    it.gemCount = all.Count;
                }
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>v0.10.18：单颗宝石 "uid|id:lvl,id:lvl" → GemInfo</summary>
        static GemInfo ApplyOneGem(string val)
        {
            if (string.IsNullOrEmpty(val)) return null;
            try
            {
                var parts = val.Split('|');
                if (parts.Length < 2) return null;
                long uid;
                long.TryParse(parts[0], out uid);
                var list = new List<GemInfo>();
                foreach (var seg in parts[1].Split(','))
                {
                    if (string.IsNullOrEmpty(seg)) continue;
                    var kv2 = seg.Split(':');
                    if (kv2.Length != 2) continue;
                    int eid, elvl;
                    if (!int.TryParse(kv2[0], out eid)) continue;
                    int.TryParse(kv2[1], out elvl);
                    string gname, ename;
                    Store.GemNames.TryGetValue(uid.ToString(), out gname);
                    Store.GemEffectNames.TryGetValue(eid.ToString(), out ename);
                    if (list.Count == 0)
                    {
                        list.Add(new GemInfo
                        {
                            gem_id = (int)uid,
                            name = gname ?? "",
                            effects = new List<GemEffect> { new GemEffect { id = eid, level = elvl, name = ename ?? "" } }
                        });
                    }
                    else
                    {
                        list[0].effects.Add(new GemEffect { id = eid, level = elvl, name = ename ?? "" });
                    }
                }
                return list.Count > 0 ? list[0] : null;
            }
            catch { return null; }
        }

        static void ApplyElf(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            var p = val.Split('|');
            if (p.Length < 3) return;
            it.elfCode = p[0];
            int suit, lvl;
            int.TryParse(p[1], out suit);
            int.TryParse(p[2], out lvl);
            it.elfSuit = suit;
            it.elfLevel = lvl;
            it.elfRaw = p.Length > 3 ? p[3] : "";
        }

        public static object ImportToStore()
        {
            List<CapturedChest> snapshot;
            lock (Lock) snapshot = Chests.Values.ToList();
            if (snapshot.Count == 0)
                return new { ok = false, message = "还没抓到箱子，先开一次箱子", importable = 0, skipped = 0 };

            int added = 0, updated = 0, items = 0, skipped = 0;
            double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            // v0.12.5：把「这次真的变了哪些箱子」算出来一起推给界面。
            // 之前事件只有 3 个数字，前端只能整表重拉 /api/chests + 明细，150 件的箱子要等两轮 400ms。
            var changedChests = new List<object>();
            var seenChests = new List<object>();

            lock (Store.ChestLock)
            {
                foreach (var c in snapshot)
                {
                    if (!c.HasCoord) { skipped++; continue; }
                    string label = c.Name;
                    if (string.IsNullOrEmpty(label)) label = MatchChest(c).Item2;

                    var chest = Store.Chests.FirstOrDefault(x => x.cx == c.cx && x.cy == c.cy && x.cz == c.cz);
                    bool isNewChest = false;
                    string oldLabel = null;
                    int oldCapacity = 0;
                    if (chest == null)
                    {
                        chest = new Chest { cx = c.cx, cy = c.cy, cz = c.cz, firstSeen = now };
                        Store.Chests.Add(chest);
                        added++;
                        isNewChest = true;
                    }
                    else
                    {
                        updated++;
                        oldLabel = chest.label;
                        oldCapacity = chest.capacity;
                    }

                    if (!string.IsNullOrEmpty(label)) chest.label = label;
                    // v3.71：先比对新旧内容，只有真的变了才刷新时间，
                    // 否则每次导入把所有箱子时间刷成同一个 → 排序永远是乱的。
                    bool changed = chest.itemEntries != c.Slots.Count;
                    if (!changed && chest.itemEntries > 0)
                    {
                        int same = 0;
                        foreach (var kv in c.Slots)
                        {
                            long cc2; long.TryParse(kv.Value[1], out cc2);
                            var old = Store.Items.FirstOrDefault(x =>
                                x.cx == c.cx && x.cy == c.cy && x.cz == c.cz && x.slot == kv.Key);
                            if (old != null && old.itemId == kv.Value[0] && old.count == (int)cc2) same++;
                            else { changed = true; break; }
                        }
                    }
                    // v4.35：0 件的空观测默认不清空（防部分帧 / 假空箱）
                    // v0.23.06：但已经确认容器类型（7/8/28）时，空就是真空箱——清掉旧物品并广播
                    if (c.Slots.Count == 0 && chest.itemEntries > 0)
                    {
                        if (c.Capacity > 0 || c.LastFull)
                        {
                            Store.Items.RemoveAll(i => i.cx == c.cx && i.cy == c.cy && i.cz == c.cz);
                            chest.itemEntries = 0;
                            chest.slotCount = 0;
                            changed = true;
                        }
                        else { skipped++; continue; }
                    }
                    // v4.36：槽位数与物品数在导入末尾按实际库记录回填，避免部分帧把统计改小
                    // v4.29：认出摊位方块 → 直接记成 8 格货架（capacity=8 时列表默认隐藏）
                    if (c.Stall && chest.capacity != 150 && chest.capacity != 30) chest.capacity = 8;
                    // v0.23.02：抓包解析到真实容器类型时覆盖容量（7/8=30，28=150），
                    // 以前只有库导入才有容量，实时抓的箱子 capacity=0 会被前端按格数瞎猜
                    if (c.Capacity > 0) chest.capacity = c.Capacity;
                    // v3.72：只要本次观测到它，就用「抓到它的时刻」刷新，
                    // 不要求内容变化——否则同一个箱子反复开也不会排到前面。
                    // 每个箱子用各自的 c.Last，所以时间不会全变成一样。
                    chest.lastSeen = c.Last > new DateTime(2000, 1, 1)
                        ? new DateTimeOffset(c.Last).ToUnixTimeSeconds() : now;
                    if (changed) chest.syncCount++;
                    if (chest.firstSeen <= 0)
                        chest.firstSeen = c.First > new DateTime(2000, 1, 1)
                            ? new DateTimeOffset(c.First).ToUnixTimeSeconds() : now;

                    // v0.12.5：变了 / 新出现的箱子才带上完整摘要（通常就 1 个），
                    // 只是「又开了一次」的箱子只带坐标+时间，够界面重排就够了。
                    // 注意：上面只比了 itemId/count，宝石、附魔、耐久变了它是看不出来的，
                    // 所以「刚抓到的箱子」（c.Last 就是这一刻）也一律算变——重新开同一个箱子时
                    // 明细必须重拉，否则界面会留着上一次的宝石/耐久。
                    bool fresh = c.Last > DateTime.Now.AddSeconds(-3);
                    bool needSummary = isNewChest || changed || fresh ||
                                       !string.Equals(oldLabel, chest.label) || oldCapacity != chest.capacity;

                    // v3.55 增量合并（借鉴仓库管理中枢）：
                    //   按 (坐标,槽位) 就地更新，而不是整箱删除重建；
                    //   本次观测里消失的槽位才移除，避免来回开箱丢数据。
                    var existing = Store.Items
                        .Where(i => i.cx == c.cx && i.cy == c.cy && i.cz == c.cz)
                        .GroupBy(i => i.slot)
                        .ToDictionary(g => g.Key, g => g.First());

                    // v3.90: snapshot before merge, used to compute "last change"
                    var oldSnap = existing.ToDictionary(
                        kv => kv.Key, kv => kv.Value.itemId + "|" + kv.Value.count);

                    foreach (var kv in c.Slots)
                    {
                        long cnt;
                        long.TryParse(kv.Value[1], out cnt);
                        var meta = Store.Lookup(kv.Value[0]);
                        ChestItem it;
                        string elfVal;
                        c.Elf.TryGetValue(kv.Key, out elfVal);
                        int durVal = 0;
                        c.Dur.TryGetValue(kv.Key, out durVal);
                        string gemVal;
                        c.Gems.TryGetValue(kv.Key, out gemVal);
                        string enchVal;
                        c.Ench.TryGetValue(kv.Key, out enchVal);
                        // v0.15.6：宝石明细按槽位缓存，槽位里的物品换掉后旧明细必须作废，
                        // 否则会把上一件装备的宝石套到现在的材料上（历史脏数据就是这么来的）。
                        // 另外不能镶宝石的物品（材料/矿石/破損装备）一律不套宝石明细。
                        bool gemOk = Store.ItemCanCarryGems(kv.Value[0]);
                        if (existing.TryGetValue(kv.Key, out it))
                        {
                            if (!string.Equals(it.itemId, kv.Value[0], StringComparison.Ordinal))
                            {
                                c.Gems.Remove(kv.Key);   // 丢弃上一件物品残留的宝石明细
                                it.gems = null;
                                it.gemCount = 0;
                                gemVal = null;
                            }
                            it.itemId = kv.Value[0];
                            it.count = (int)cnt;
                            it.name = meta != null ? (meta.name ?? "") : "";
                            // v0.10.08：新数据没有附魔/宝石时，保留已有的（否则每次重启都会被清空）
                            if (!string.IsNullOrEmpty(elfVal)) ApplyElf(it, elfVal);
                            if (durVal > 0) it.durable = durVal;                       // v0.10.12
                            if (gemOk) ApplyGems(it, gemVal);
                            else { it.gems = null; it.gemCount = 0; }                  // v0.15.6
                            ApplyEnchants(it, enchVal);                                // v0.10.13
                            existing.Remove(kv.Key);
                        }
                        else
                        {
                            var ni = new ChestItem
                            {
                                cx = c.cx, cy = c.cy, cz = c.cz,
                                slot = kv.Key,
                                itemId = kv.Value[0],
                                count = (int)cnt,
                                name = meta != null ? (meta.name ?? "") : ""
                            };
                            ApplyElf(ni, elfVal);
                            if (durVal > 0) ni.durable = durVal;
                            if (gemOk) ApplyGems(ni, gemVal);                          // v0.15.6
                            ApplyEnchants(ni, enchVal);
                            Store.Items.Add(ni);
                        }
                        items++;
                    }

                    // v3.90: compute latest change (largest delta) before removing stale slots
                    // v3.91：观测可能是「部分帧」（只发了一部分槽位），
                    // 这种情况下消失的槽位不算被拿走，否则会刷出一堆假 removed。
                    bool fullObs = c.LastFull || c.Slots.Count >= oldSnap.Count;
                    try
                    {
                        string bestKind = null, bestItem = null;
                        int bestSlot = 0, bestCount = 0, bestMag = 0;
                        foreach (var kv in c.Slots)
                        {
                            long cnt; long.TryParse(kv.Value[1], out cnt);
                            string nv = kv.Value[0] + "|" + cnt;
                            string ov;
                            if (!oldSnap.TryGetValue(kv.Key, out ov))
                            {
                                if (Math.Abs((int)cnt) > bestMag)
                                {
                                    bestMag = Math.Abs((int)cnt);
                                    bestKind = "added"; bestSlot = kv.Key;
                                    bestItem = kv.Value[0]; bestCount = (int)cnt;
                                }
                            }
                            else if (ov != nv)
                            {
                                int oldCnt = 0;
                                int.TryParse(ov.Substring(ov.LastIndexOf('|') + 1), out oldCnt);
                                int delta = (int)cnt - oldCnt;
                                if (Math.Abs(delta) > bestMag)
                                {
                                    bestMag = Math.Abs(delta);
                                    bestKind = "changed"; bestSlot = kv.Key;
                                    bestItem = kv.Value[0]; bestCount = delta;
                                }
                            }
                        }
                        // v3.90：观测可能是「部分帧」（只发了一部分槽位），
                        // 这种情况下消失的槽位不算被拿走，否则会刷出一堆假 removed。
                        foreach (var kv in oldSnap)
                        {
                            if (!fullObs) break;
                            if (c.Slots.ContainsKey(kv.Key)) continue;
                            int oldCnt = 0;
                            int.TryParse(kv.Value.Substring(kv.Value.LastIndexOf('|') + 1), out oldCnt);
                            if (Math.Abs(oldCnt) > bestMag)
                            {
                                bestMag = Math.Abs(oldCnt);
                                bestKind = "removed"; bestSlot = kv.Key;
                                bestItem = kv.Value.Substring(0, kv.Value.LastIndexOf('|'));
                                bestCount = oldCnt;
                            }
                        }
                        if (bestKind != null)
                        {
                            var bm = Store.Lookup(bestItem);
                            chest.lastKind = bestKind;
                            chest.lastSlot = bestSlot;
                            chest.lastItemId = bestItem;
                            chest.lastName = bm != null ? (bm.name ?? "") : bestItem;
                            chest.lastCount = bestCount;
                            chest.lastAt = c.Last > new DateTime(2000, 1, 1)
                                ? new DateTimeOffset(c.Last).ToUnixTimeSeconds() : now;
                        }
                    }
                    catch { Diag.Swallowed++; }
                    // 剩下的就是本次没见到的槽位（箱子被清空/移动）
                    // v4.36：部分帧（只收到一部分槽位）不删除已有物品，否则多帧抓同一个箱子会互相覆盖、物品越来越少
                    if (fullObs)
                    {
                        foreach (var gone in existing.Values) Store.Items.Remove(gone);
                    }
                    // v4.36：统计值按库里实际记录数回填（部分帧不会把「29 件」改成「1 件」）
                    int realCount = 0;
                    foreach (var it in Store.Items)
                        if (it.cx == c.cx && it.cy == c.cy && it.cz == c.cz) realCount++;
                    chest.slotCount = realCount;
                    chest.itemEntries = realCount;
                    // v4.36：摘要/seen 放到统计回填之后再生成，事件里带的是准确数量
                    if (needSummary) changedChests.Add(Store.ChestSummary(chest));
                    seenChests.Add(new { coord = chest.cx + "," + chest.cy + "," + chest.cz, t = (long)(chest.lastSeen * 1000) });
                }
            }

            if (added + updated == 0)
                return new { ok = false, message = "所有箱子都没有坐标，无法放进箱子内容", importable = 0, skipped };

            // v3.75：先让界面拿到数据，磁盘写盘放到后台（1MB JSON 同步写要 300-400ms）
            string save = "后台保存";
            ThreadPool.QueueUserWorkItem(_ => { try { Store.SaveChests(); } catch { Diag.Swallowed++; } });
            try
            {
                // 2026-11-29：半包（只收到一部分槽位、且 1.5 秒内还在增长）标记为 partial，
                // 界面只更新侧栏计数，不再重拉明细 —— 等半包稳定/整条收齐后再刷新一次。
                bool anyPartial = snapshot.Any(x => !x.LastFull &&
                    (DateTime.Now - x.LastPartialAt).TotalMilliseconds < 1500);
                Server.ImportCount++;
                Server.LastImport = DateTime.Now.ToString("HH:mm:ss.fff") + " (+" + added + "/~" + updated + " " + items + "件)";
                Server.Broadcast("chest_import", new { added = added, updated = updated, items = items, changed = changedChests, seen = seenChests, partial = anyPartial });
            }
            catch { Diag.Swallowed++; }
            return new
            {
                ok = true,
                added,
                updated,
                items,
                skipped,
                chests = Store.Chests.Count,
                save,
                message = "已导入箱子内容：新增 " + added + " 个、更新 " + updated + " 个，物品 " + items + " 条" +
                          (skipped > 0 ? "（" + skipped + " 个没坐标已跳过）" : "")
            };
        }

        /// <summary>用内容指纹在 warehouse.db 快照里反查这是哪个箱子</summary>
        static Tuple<string, string, int> MatchChest(CapturedChest cap)
        {
            if (cap.Slots.Count == 0 || Store.Items.Count == 0) return Tuple.Create("", "", 0);

            // 按坐标聚合快照
            var byChest = Store.Items
                .GroupBy(i => i.cx + "," + i.cy + "," + i.cz)
                .ToDictionary(g => g.Key, g => g.ToDictionary(i => i.slot, i => i.itemId));

            string bestCoord = "";
            string bestLabel = "";
            double bestScore = 0;

            foreach (var kv in byChest)
            {
                var dbSlots = kv.Value;
                if (dbSlots.Count == 0) continue;
                int hit = 0;
                foreach (var s in cap.Slots)
                {
                    string id;
                    if (dbSlots.TryGetValue(s.Key, out id) && id == s.Value[0]) hit++;
                }
                double score = (double)hit / cap.Slots.Count;
                if (score > bestScore) { bestScore = score; bestCoord = kv.Key; }
            }

            if (bestScore < 0.5) return Tuple.Create("", "", (int)(bestScore * 100));

            var chest = Store.Chests.FirstOrDefault(c => c.cx + "," + c.cy + "," + c.cz == bestCoord);
            if (chest != null) bestLabel = chest.label;
            return Tuple.Create(bestCoord, bestLabel ?? "", (int)(bestScore * 100));
        }

        /// <summary>v0.10.09：按坐标忘掉抓包容器 —— 删除箱子时必须调用，
        /// 否则 captured.json 里还留着，下次 ImportToStore 会把箱子「复活」</summary>
        public static int ForgetCoord(int cx, int cy, int cz)
        {
            int n = 0;
            lock (Lock)
            {
                var keys = Chests.Where(kv => kv.Value.cx == cx && kv.Value.cy == cy && kv.Value.cz == cz)
                                 .Select(kv => kv.Key).ToList();
                foreach (var k in keys) { Chests.Remove(k); n++; }
                if (n > 0) _dirty = true;
            }
            if (n > 0) Save(true);
            return n;
        }

        /// <summary>v0.10.09：解析诊断 —— 打开后把每次解析出的槽位写 parse.log</summary>
        public static bool ParseLog = false;
        /// <summary>v0.10.11：单独开关——记录每条物品记录的原始字节</summary>
        public static bool ParseItemRawLog = false;
        static readonly object _plLock = new object();

        static void LogParse(int px, int py, int pz, Dictionary<int, string[]> slots, bool shelf)
        {
            if (!ParseLog) return;
            try
            {
                var sb2 = new StringBuilder();
                sb2.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ')
                   .Append(px).Append(',').Append(py).Append(',').Append(pz)
                   .Append(shelf ? " SHELF" : "")
                   .Append(" slots=").Append(slots.Count);
                foreach (var kv in slots.OrderBy(k => k.Key))
                    sb2.Append(" [").Append(kv.Key).Append('=').Append(kv.Value[0]).Append('x').Append(kv.Value[1]).Append(']');
                sb2.AppendLine();
                lock (_plLock)
                {
                    File.AppendAllText(Path.Combine(Store.DataDir, "parse.log"), sb2.ToString(), new UTF8Encoding(false));
                }
            }
            catch { Diag.Swallowed++; }
        }
}
}
