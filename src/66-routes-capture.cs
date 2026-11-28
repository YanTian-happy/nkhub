// NkHub ; HTTP routes part (66-routes-capture.cs) - split out of BuildRoutes() 2026-11-29, call order unchanged.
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
using System.Web.Script.Serialization;
#endif
using System.Windows.Forms;
using System.Security.Cryptography;
namespace NkHub
{
    public partial class Server
    {
        static void BuildRoutesCapture()
        {
            // ---- 抓包控制 ----
            Map("*", "/api/capture/status", ctx => Capture.StatusJson());

            // ---- 聊天：诊断 / 历史 / 原始候选 ----
            Map("*", "/api/chat/diag", ctx =>
            {
                var servers = new List<object>();
                try
                {
                    var names = Capture.ServerNamesList();
                    var cur = (Capture.ServerName ?? "").Trim();
                    foreach (var n in names)
                        servers.Add(new { name = n, online = n == cur });
                }
                catch { Diag.Swallowed++; }
                return new
                {
                    ok = true,
                    running = Capture.Running,
                    remote = Capture.FilterIp ?? "",
                    packets = Capture.Packets,
                    frames = Capture.TcpFrames,
                    chats = Capture.LiveChats.Count,
                    servers,
                    currentServer = Capture.ServerName ?? "",
                    dataDir = Store.DataDir,
                    chCounts = Capture.RawChCounts.Select(kv => new { ch = kv.Key, count = kv.Value }).ToList(),
                    status = Capture.Status ?? ""
                };
            });
            Map("*", "/api/chat/history", ctx =>
            {
                string q = Q(ctx, "q");
                int limit = 500; int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0 || limit > 5000) limit = 500;
                var all = Capture.ChatsSince();
                var filtered = string.IsNullOrEmpty(q)
                    ? all
                    : all.Where(c => (c.nick ?? "").Contains(q) || (c.content ?? "").Contains(q) ||
                                     (c.uid ?? "").Contains(q)).ToList();
                return new { ok = true, total = all.Count, matched = filtered.Count, rows = filtered.Take(limit).ToList() };
            });

            // ---- 聊天：消息流 / 载入 / 轮询 / 日志跟踪 / 实时 ----
            Map("*", "/api/chat", ctx =>
            {
                string ch = Q(ctx, "channel", "all");
                string kw = Q(ctx, "q");
                int limit = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 2000;
                var q = Store.Chats.AsEnumerable();
                if (ch != "all") q = q.Where(c => c.channel == ch);
                if (kw.Length > 0)
                    q = q.Where(c => c.content.Contains(kw) || c.nick.Contains(kw) || c.uid.Contains(kw));
                var list = q.ToList();
                return new
                {
                    total = Store.Chats.Count,
                    filtered = list.Count,
                    uniq = list.Select(c => c.uid).Distinct().Count(),
                    servers = list.Select(c => c.server).Distinct().Count(),
                    rows = list.Take(limit).Select(c => new
                    {
                        t = c.time.ToString("MM-dd HH:mm:ss"),
                        ch = c.channel, nick = c.nick, uid = c.uid,
                        server = c.server, content = c.content
                    }).ToList()
                };
            });
            Map("*", "/api/chat/poll", ctx =>
            {
                // v3.48：按「新消息条数」等待。after = 上次刷新时间，need = 阈值（20/10/5/1）
                long after = 0; long.TryParse(Q(ctx, "after"), out after);
                int need = 1; int.TryParse(Q(ctx, "need"), out need);
                if (need < 1) need = 1; if (need > 200) need = 200;
                int wait = 20; int.TryParse(Q(ctx, "timeout"), out wait);
                if (wait < 1) wait = 1; if (wait > 55) wait = 55;
                DateTime deadline = DateTime.Now.AddSeconds(wait);
                long latest = Capture.ChatLatestMs();
                int cnt = Capture.ChatCountAfter(after);
                while (cnt < need && DateTime.Now < deadline)
                {
                    Thread.Sleep(300);
                    latest = Capture.ChatLatestMs();
                    cnt = Capture.ChatCountAfter(after);
                }
                return new { ok = true, changed = cnt > 0, latest = latest, newCount = cnt };
            });
            Map("*", "/api/chat/tail", ctx =>
            {
                int lim = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out lim);
                if (lim <= 0) lim = 2000;
                string dir = Q(ctx, "dir", "");
                if (string.IsNullOrWhiteSpace(dir)) dir = Store.ChatDir;
                int added;
                string msg = ChatTail.Poll(dir, out added);
                return new
                {
                    ok = true,
                    message = msg,
                    added = added,
                    total = ChatTail.Json(Q(ctx, "q", ""), Q(ctx, "channel", "all"), Q(ctx, "server", "all"), lim)
                };
            });
            Map("*", "/api/chat/live", ctx =>
            {
                int lim = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out lim);
                if (lim <= 0) lim = 2000;
                return Capture.LiveChatsJson(Q(ctx, "q"), lim, Q(ctx, "channel", "all"), Q(ctx, "server", "all"));
            });

            // ---- v0.27：聊天雷达（规则 + 命中）----
            Map("*", "/api/chat/radar", ctx =>
            {
                long after = 0;
                long.TryParse(Q(ctx, "after"), out after);
                return ChatRadar.Json(after);
            });
            Map("POST", "/api/chat/radar/save", ctx => new { ok = true, message = ChatRadar.Save(ReadJson(ctx)) });
            Map("POST", "/api/chat/radar/clear", ctx => { ChatRadar.Clear(); return new { ok = true }; });
            Map("POST", "/api/chat/radar/test", ctx =>
            {
                var d = ReadJson(ctx);
                string id = (d != null && d.ContainsKey("id")) ? Convert.ToString(d["id"]) : "";
                return new { ok = true, message = ChatRadar.Test(id) };
            });

            // ---- v0.28：游戏栏小窗（kind=radar/status/chests/shelves/chat/accounts/search）----
            Map("*", "/widget", ctx =>
            {
                Write(ctx, WidgetHtml, "text/html; charset=utf-8");
                return RouteHandled;
            });

            // ---- v0.27：快速搜索面板（无边框置顶窗加载这一页，Ctrl+Shift+Space 呼出）----
            Map("*", "/palette", ctx =>
            {
                Write(ctx, PaletteHtml, "text/html; charset=utf-8");
                return RouteHandled;
            });

            // ---- v0.20：货架（商品 + 售价 + 世界/坐标 + 在售状态 + 属性）----
            Map("*", "/api/shelves", ctx =>
            {
                string kw = (Q(ctx, "q") ?? "").Trim();
                List<ShelfRec> snap;
                lock (Store.ShelfLock) snap = Store.Shelves.OrderByDescending(s => s.last).ToList();
                var rows = new List<object>();
                int itemTotal = 0, saleTotal = 0, soldTotal = 0;
                foreach (var s in snap)
                {
                    var its = new List<object>();
                    bool kwHit = kw.Length == 0;
                    foreach (var it in (s.items ?? new List<ShelfItemRec>()))
                    {
                        string nm = string.IsNullOrEmpty(it.name) ? Store.NameOf(it.itemId) : it.name;
                        string pnm = string.IsNullOrEmpty(it.priceName) ? Store.NameOf(it.priceItem) : it.priceName;
                        if (string.IsNullOrEmpty(nm)) nm = it.itemId ?? "";
                        if (string.IsNullOrEmpty(pnm)) pnm = it.priceItem ?? "";
                        if (!kwHit &&
                            (S(nm).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                             S(it.itemId).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                             S(pnm).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)) kwHit = true;
                        bool canGem = Store.ItemCanCarryGems(it.itemId);
                        its.Add(new
                        {
                            slot = it.slot,
                            itemId = it.itemId,
                            name = nm,
                            icon = Store.IconOf(it.itemId),
                            count = it.count,
                            priceItem = it.priceItem,
                            priceName = pnm,
                            priceIcon = Store.IconOf(it.priceItem),
                            priceCount = it.priceCount,
                            sold = it.state == 2,                       // v0.19：field13 == 2 → 已售出
                            priceText = it.priceCount > 0 ? ("× " + it.priceCount + " " + pnm) : "",
                            // v0.20：具体属性（与箱子明细同一套字段）
                            durable = it.durable,
                            durableWorn = it.durable,
                            hasDurability = it.durable > 0 ||
                                Store.DurabilityMax.ContainsKey((it.itemId ?? "").ToLowerInvariant()),
                            durableMax = Store.MaxDurability(it.itemId),
                            gems = canGem ? (it.gems != null ? it.gems.Count : 0) : 0,
                            gemList = canGem ? Store.EnrichGems(it.gems ?? new List<GemInfo>()) : new List<GemInfo>(),
                            enchants = (it.enchants ?? new List<EnchantInfo>()).Select(e => new
                            {
                                id = e.id,
                                name = e.name,
                                text = Store.EnchantText(e.name, it.itemId)
                            }).ToList()
                        });
                    }
                    if (!kwHit) continue;
                    itemTotal += its.Count;
                    foreach (var it in (s.items ?? new List<ShelfItemRec>()))
                    {
                        if (it.state == 2) soldTotal++; else saleTotal++;
                    }
                    // v0.21：世界显示 = 登记值优先，没有登记就用候选表推测（只是显示，不落盘）
                    int wnoReg = Store.WorldNumberOf(s.world);
                    var wname = Store.WorldNameOf(s.world);
                    rows.Add(new
                    {
                        coord = s.x + "," + s.y + "," + s.z,
                        x = s.x, y = s.y, z = s.z,
                        world = s.world,          // v0.20：抓包时所在世界 ID（0 = 未知）
                        worldNo = wnoReg > 0 ? wnoReg : (wname != null ? wname.number : 0),
                        worldNoSrc = wnoReg > 0 ? "reg" : (wname != null && wname.number > 0 ? "guess" : ""),
                        worldName = wname != null ? (wname.show ?? "") : "",
                        worldZone = wname != null ? (wname.zone ?? "") : "",
                        first = (long)(s.first * 1000),
                        last = (long)(s.last * 1000),
                        lastText = s.last > 0
                            ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s.last * 1000)).ToLocalTime().ToString("MM-dd HH:mm")
                            : "",
                        hits = s.hits,
                        items = its
                    });
                }
                return new
                {
                    ok = true,
                    rows = rows,
                    stats = new
                    {
                        shelves = rows.Count,
                        items = itemTotal,
                        sale = saleTotal,
                        sold = soldTotal
                    }
                };
            });
            Map("POST", "/api/shelves/delete", ctx =>
            {
                var d = ReadJson(ctx);
                string coord = Convert.ToString(d.ContainsKey("coord") ? d["coord"] : "");
                var p = coord.Split(',');
                int sx, sy, sz;
                if (p.Length != 3 || !int.TryParse(p[0], out sx) || !int.TryParse(p[1], out sy) || !int.TryParse(p[2], out sz))
                    return new { ok = false, message = "坐标格式不对" };
                int removed;
                lock (Store.ShelfLock) removed = Store.Shelves.RemoveAll(x => x.x == sx && x.y == sy && x.z == sz);
                Store.SaveShelves();
                return new { ok = true, removed = removed, message = removed > 0 ? "已删除" : "没找到这个货架" };
            });

            // ---- v0.20.1：世界 ID → 显示世界号 对照 ----
            Map("*", "/api/worldmap", ctx =>
            {
                var rows = new List<object>();
                lock (Store.WorldNoLock)
                    foreach (var w in Store.WorldNos.OrderBy(x => x.number))
                        if (w != null)
                            rows.Add(new
                            {
                                worldId = w.worldId,
                                number = w.number,
                                // v0.21：候选表给的推测值，供界面提示「表里是 19」并核对
                                guessNumber = (Store.WorldNameOf(w.worldId) ?? new WorldNameRec()).number,
                                guessName = (Store.WorldNameOf(w.worldId) ?? new WorldNameRec()).show ?? "",
                                shelves = Store.Shelves.Count(s => s.world == w.worldId)
                            });
                // 把抓包看到、但还没登记的世界 ID 也列出来，方便补录（v0.21：带上候选表的推测）
                var known = new HashSet<int>();
                lock (Store.WorldNoLock) foreach (var w in Store.WorldNos) if (w != null) known.Add(w.worldId);
                var missing = Store.Shelves.Where(s => s.world > 0 && !known.Contains(s.world))
                    .GroupBy(s => s.world)
                    .Select(g =>
                    {
                        var gn = Store.WorldNameOf(g.Key);
                        return new
                        {
                            worldId = g.Key,
                            number = 0,
                            guessNumber = gn != null ? gn.number : 0,
                            guessName = gn != null ? (gn.show ?? "") : "",
                            shelves = g.Count()
                        };
                    })
                    .OrderByDescending(x => x.shelves).ToList();
                var all = rows.Cast<object>().Concat(missing).ToList();
                return new { ok = true, rows = all, guessCount = Store.WorldNames.Count };
            });
            Map("POST", "/api/worldmap/set", ctx =>
            {
                var d = ReadJson(ctx);
                int wid = 0, num = 0;
                try { wid = Convert.ToInt32(d.ContainsKey("worldId") ? d["worldId"] : 0); } catch { Diag.Swallowed++; }
                try { num = Convert.ToInt32(d.ContainsKey("number") ? d["number"] : 0); } catch { Diag.Swallowed++; }
                if (wid < 1 || wid > 999) return new { ok = false, message = "世界 ID 不对" };
                if (num < 1 || num > 999) return new { ok = false, message = "世界号要填 1~999" };
                lock (Store.WorldNoLock)
                {
                    var rec = Store.WorldNos.FirstOrDefault(x => x != null && x.worldId == wid);
                    if (rec == null) Store.WorldNos.Add(new WorldNoRec { worldId = wid, number = num });
                    else rec.number = num;
                }
                return new { ok = true, save = Store.SaveWorldNos(), message = "世界 " + num + " 已登记" };
            });

            // ---- 箱子：列表 / 批量删 / 仓库导入 ----
            Map("*", "/api/chests", ctx =>
            {
                string kw = Q(ctx, "q");
                var q = Store.Chests.AsEnumerable();
                if (kw.Length > 0) q = q.Where(c => S(c.label).Contains(kw));
                // v3.57：最近开过的箱子排最前面（原来按 cz/cx 固定排序）
                // v0.12.5：字段定义统一到 Store.ChestSummary，事件增量与这个接口必须同形
                return q.OrderByDescending(c => c.lastSeen)
                         .Select(c => Store.ChestSummary(c)).ToList();
            });
            Map("POST", "/api/chest/delete-batch", ctx =>
            {
                var d = ReadJson(ctx);
                var coords = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("coords", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) coords.Add(Convert.ToString(o));
                }
                int removed = 0;
                lock (Store.ChestLock)
                {
                    foreach (var c in coords)
                    {
                        var p = c.Split(',');
                        int cx, cy, cz;
                        if (p.Length != 3 || !int.TryParse(p[0], out cx) ||
                            !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz)) continue;
                        Store.Items.RemoveAll(i => i.cx == cx && i.cy == cy && i.cz == cz);
                        removed += Store.Chests.RemoveAll(x => x.cx == cx && x.cy == cy && x.cz == cz);
                        // v0.10.09：同步清掉抓包缓存，否则下次导入又「复活」
                        try { Capture.ForgetCoord(cx, cy, cz); } catch { Diag.Swallowed++; }
                    }
                }
                string sv = Store.SaveChests();
                try { Server.Broadcast("chest_import", new { added = 0, updated = 0, items = 0 }); } catch { Diag.Swallowed++; }
                return new { ok = true, removed, message = "已删除 " + removed + " 个箱子" };
            });

            // ---- 箱子：改名/颜色/容量、清抓包缓存、删除、明细 ----
            Map("POST", "/api/chest/update", ctx =>
            {
                var d = ReadJson(ctx);
                string coord = d.ContainsKey("coord") ? Convert.ToString(d["coord"]) : "";
                var p = coord.Split(',');
                int cx, cy, cz;
                if (p.Length != 3 || !int.TryParse(p[0], out cx) || !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz))
                    return new { ok = false, message = "坐标格式不对" };
                Chest chest;
                lock (Store.ChestLock)
                    chest = Store.Chests.FirstOrDefault(x => x.cx == cx && x.cy == cy && x.cz == cz);
                if (chest == null) return new { ok = false, message = "找不到这个箱子" };
                if (d.ContainsKey("label")) chest.label = (Convert.ToString(d["label"]) ?? "").Trim();
                if (d.ContainsKey("color")) chest.color = (Convert.ToString(d["color"]) ?? "").Trim();
                if (d.ContainsKey("capacity")) chest.capacity = Convert.ToInt32(d["capacity"]);   // v4.27
                string save;
                try { save = Store.SaveChests(); } catch { save = "保存失败"; }
                // v0.23.01：改名/颜色/容量也广播 chest_import，让前端侧栏和当前明细立刻刷新，
                // 而不是只存盘等下一次抓包导入/箱子页手动刷新。
                try
                {
                    Server.Broadcast("chest_import", new { changed = new object[] { Store.ChestSummary(chest) } });
                }
                catch { Diag.Swallowed++; }
                return new { ok = true, save = save, message = "已保存" };
            });
            Map("POST", "/api/chest/delete", ctx =>
            {
                var d = ReadJson(ctx);
                string coord = d.ContainsKey("coord") ? Convert.ToString(d["coord"]) : "";
                var p = coord.Split(',');
                int cx, cy, cz;
                if (p.Length != 3 || !int.TryParse(p[0], out cx) || !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz))
                    return new { ok = false, message = "坐标格式不对" };
                int removed = 0, items = 0;
                lock (Store.ChestLock)
                {
                    removed = Store.Chests.RemoveAll(x => x.cx == cx && x.cy == cy && x.cz == cz);
                    items = Store.Items.RemoveAll(i => i.cx == cx && i.cy == cy && i.cz == cz);
                }
                string save = removed > 0 ? Store.SaveChests() : "";
                return new
                {
                    ok = removed > 0,
                    message = removed > 0
                        ? ("已删除该箱子（含 " + items + " 条物品），" + save)
                        : "找不到这个箱子"
                };
            });
            Map("*", "/api/chest/items", ctx =>
            {
                string coord = Q(ctx, "coord");
                var p = coord.Split(',');
                int cx, cy, cz;
                if (!(p.Length == 3 && int.TryParse(p[0], out cx)
                      && int.TryParse(p[1], out cy) && int.TryParse(p[2], out cz)))
                    return new List<object>();
                return Store.Items.Where(i => i.cx == cx && i.cy == cy && i.cz == cz)
                    .OrderBy(i => i.slot).Select(i => new
                    {
                        slot = i.slot,
                        name = string.IsNullOrEmpty(i.name) ? Store.NameOf(i.itemId) : i.name,
                        count = i.count,
                        // v0.15.6：不可镶宝石的物品（材料/矿石/破損装备）不输出宝石，
                        // 防止历史残留明细在界面上显示成「材料带宝石」
                        gems = Store.ItemCanCarryGems(i.itemId) ? i.gemCount : 0,
                        // v0.10.16：存量数据的宝石名可能是空的，输出时按映射补上
                        gemList = Store.ItemCanCarryGems(i.itemId)
                            ? Store.EnrichGems(i.gems) : new List<GemInfo>(),
                        enchants = (i.enchants ?? new List<EnchantInfo>()).Select(e => new
                        {
                            id = e.id,
                            name = e.name,
                            text = Store.EnchantText(e.name, i.itemId)
                        }).ToList(),
                        // v0.10.13：field5 原值输出（与 仓库管理中枢 v2.2 一致：数字越大越破）
                        durable = i.durable,
                        durableWorn = i.durable,
                        // v3.44：只有「磨损过」或「这个 id 学过上限」才算有耐久，
                        // 否则材料也会显示 65,535/65,535 100%（旧行为）
                        hasDurability = i.durable > 0 || Store.DurabilityMax.ContainsKey((i.itemId ?? "").ToLowerInvariant()),
                        durableMax = Store.MaxDurability(i.itemId),
                        isChest = i.isChest,
                        elfCode = i.elfCode ?? "",
                        elfSuit = i.elfSuit,
                        elfLevel = i.elfLevel,
                        elfName = i.elfSuit > 0 ? Store.ElfSuitName(i.elfSuit) : "",
                        elfRaw = i.elfRaw ?? "",
                        itemId = i.itemId,
                        icon = Store.IconOf(i.itemId)
                    }).ToList();
            });
        }
    }
}
