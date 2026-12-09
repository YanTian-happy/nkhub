// NkHub ; HTTP routes part (67-routes-misc.cs) - split out of BuildRoutes() 2026-11-29, call order unchanged.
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
        static void BuildRoutesMisc()
        {
            // ---- 退出程序 ----

            // ---- 连点（v0.17.0）----
            // ---- v0.21.10：快捷存取（实验性，SendInput 真实输入）----
            // ---- 风险层：全秒补丁（v0.21.22，取代原连点）----
            Map("*", "/api/digboost/status", ctx => DigBoost.Status());
            Map("POST", "/api/digboost/enable", ctx => DigBoost.Set(true));
            Map("POST", "/api/digboost/disable", ctx => DigBoost.Set(false));

            // ---- 数值百科（v0.29.0）----
            // 数据：build\data\wiki_num.json（nkwiki「奶块数值百科」380 条索引 + 说明正文 + 本地缺的 2 张表）
            // 抓取/内化：tools\fetch-wiki-num.ps1 + tools\gen-wiki-num.py；只读，不镜像网站。
            Map("*", "/api/wiki/num", ctx => WikiNum.Index(Q(ctx, "q"), Q(ctx, "chapter"),
                                                          Convert.ToInt32(Q(ctx, "limit", "20"))));
            Map("*", "/api/wiki/num/article", ctx => WikiNum.Article(Q(ctx, "number"),
                                                          Convert.ToInt32(Q(ctx, "id", "0"))));
            Map("*", "/api/wiki/num/chapters", ctx => WikiNum.Chapters());

            // ---- v0.18.0 收尾：旧 else-if 链里最后 16 条接口搬进路由表 ----
            // 到这里旧链已经清空，Handle() 里只剩静态页 / 图标 / 模块代理 / 模块管理，
            // 其余一律走表；表里没有的就是真 404。
            Map("*", "/api/overview", ctx => new
            {
                version = Online.Version,
                accounts = Store.Accounts.Count,
                groups = Store.Groups().Count,
                chests = Store.Chests.Count,
                items = Store.Items.Count,
                itemTypes = Store.Items.Select(i => i.itemId).Distinct().Count(),
                totalCount = Store.Items.Sum(i => (long)i.count),
                chats = Store.Chats.Count,
                lastSync = Store.Chests.Count > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(
                        (long)(Store.Chests.Max(c => c.lastSeen) * 1000)).ToLocalTime()
                      .ToString("yyyy-MM-dd HH:mm")
                    : "-"
            });

            Map("POST", "/api/items/refresh", ctx =>
            {
                // v0.10.05：body.full=true 才扫内存；默认只刷新名字
                var body = ReadJson(ctx);
                bool full = false;
                object fv;
                if (body != null && body.TryGetValue("full", out fv) && fv != null)
                    bool.TryParse(Convert.ToString(fv), out full);
                string summary;
                try { summary = ItemRefresh.Run(full, null); }
                catch (Exception ex) { summary = "失败：" + ex.Message; }
                return new { ok = !summary.StartsWith("失败") && !summary.Contains("找不到"), message = summary, full = full };
            });

            Map("POST", "/api/diagnose", ctx => Store.ExportDiagnose());

            Map("POST", "/api/login/prep", ctx =>
            {
                var d = ReadJson(ctx);
                string acc = d.ContainsKey("account") ? Convert.ToString(d["account"]) : "";
                string pwd = d.ContainsKey("password") ? Convert.ToString(d["password"]) : "";
                bool auto = d.ContainsKey("auto") && Convert.ToBoolean(d["auto"]);
                bool dryRun = d.ContainsKey("dryRun") && Convert.ToBoolean(d["dryRun"]);
                // v4.56：instance=new 强制开新实例（多账号并行）；默认复用该账号已绑定的实例
                bool forceNew = d.ContainsKey("instance") && Convert.ToString(d["instance"]).ToLower() == "new";
                if (string.IsNullOrEmpty(acc))
                    return new { ok = false, message = "这个账号还没填登录账号" };
                if (auto)
                {
                    // v4.55：自动上号走窗口消息投递（公告 → 点开始游戏 → 登录框），不复制剪贴板、不抢焦点
                    bool typed = false;
                    string how = "";
                    try { typed = AutoLoginSequence(acc, pwd, dryRun, forceNew, out how); }
                    catch (Exception ex) { how = "自动上号异常：" + ex.Message; }
                    return new
                    {
                        ok = typed,
                        typed, dryRun,
                        message = string.IsNullOrEmpty(how) ? "自动上号没有结果" : how
                    };
                }

                string text = string.IsNullOrEmpty(pwd) ? acc : (acc + "\t" + pwd);
                bool copied = false, focused = false;
                try
                {
                    // 剪贴板必须在 STA 线程里操作，而且要在同一个线程里判断是否成功
                    // 2026-12-07：改走 NkHubNative.Clip（Win32 直写，不依赖 OLE，抢不到会短退避重试）
                    var th = new Thread(() =>
                    {
                        try { copied = NkHubNative.Clip.TrySetText(text); }
                        catch { copied = false; }
                    });
                    th.SetApartmentState(ApartmentState.STA);
                    th.Start(); th.Join(2000);
                }
                catch { Diag.Swallowed++; }
                try
                {
                    foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft"))
                    {
                        IntPtr h = pr.MainWindowHandle;
                        if (h != IntPtr.Zero) { SetForegroundWindow(h); focused = true; break; }
                    }
                }
                catch { Diag.Swallowed++; }
                return new
                {
                    ok = true,
                    copied, focused,
                    message = copied
                        ? ("已复制 " + (string.IsNullOrEmpty(pwd) ? "账号" : "账号+密码") +
                           (focused ? "，并切到游戏窗口，粘贴即可登录" : "（游戏没开，先启动奶块）"))
                        : "复制失败，请手动复制"
                };
            });

            Map("*", "/api/events", ctx =>
            {
                // SSE 要自己写响应头并保持连接，不能再让调度器补 JSON
                HandleSse(ctx);
                return RouteHandled;
            });

            // v0.11.01：从 仓库管理中枢 内存抽取奶块原始数据表
            Map("POST", "/api/tables/dump", ctx => TableDump.Run());

            Map("*", "/api/village", ctx =>
            {
                // v4.25：玩家村庄查询（搬自 naikuai_chat_monitor 的 QueryVillage）
                // POST https://nkg{zone}.huya.com/village_contribute  form: uid=<玩家UID>
                string uid = (Q(ctx, "uid") ?? "").Trim();
                int zone = 0;
                int.TryParse(Q(ctx, "zone", "0"), out zone);
                if (!System.Text.RegularExpressions.Regex.IsMatch(uid, @"^\d{1,15}$"))
                    return new { ok = false, message = "UID 只接受纯数字" };
                if (zone < 1 || zone > 40)
                    return new { ok = false, message = "区服编号必须在 1~40 之间" };
                try
                {
                    string url = "https://nkg" + zone + ".huya.com/village_contribute";
                    using (var wc = new System.Net.WebClient())
                    {
                        wc.Encoding = Encoding.UTF8;
                        wc.Headers[System.Net.HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
                        wc.Headers[System.Net.HttpRequestHeader.UserAgent] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
                        string resp = wc.UploadString(url, "uid=" + uid);
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(resp);
                        object arr;
                        if (d != null && d.TryGetValue("contributes", out arr))
                            return new { ok = true, uid = uid, zone = zone, rows = arr };
                        return new { ok = false, message = "接口没有返回村庄数据", raw = (resp ?? "").Length > 200 ? resp.Substring(0, 200) : resp };
                    }
                }
                catch (Exception ex)
                {
                    return new { ok = false, message = "查询失败：" + ex.Message };
                }
            });

            Map("*", "/api/catalog", ctx =>
            {
                // v0.14.0：百宝箱「奶块数据总览」——全物品图鉴（分类 + 搜索 + 分页）
                int page = 1, size = 120;
                int.TryParse(Q(ctx, "page", "1"), out page);
                int.TryParse(Q(ctx, "size", "120"), out size);
                return Catalog.Query(Q(ctx, "cat", "all"), Q(ctx, "q", ""), page, size);
            });

            Map("*", "/api/item/search", ctx =>
            {
                // v4.23：跨全部箱子搜索 —— 物品名 / 宝石名 / 宝石词条 / 附魔名
                string kw = (Q(ctx, "q") ?? "").Trim();
                int limit = 200;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 200;
                var rows = new List<object>();
                if (kw.Length > 0)
                {
                    var chestLabel = new Dictionary<string, string>();
                    foreach (var c in Store.Chests)
                    {
                        string cc = c.cx + "," + c.cy + "," + c.cz;
                        if (!chestLabel.ContainsKey(cc)) chestLabel[cc] = c.label ?? "";
                    }
                    foreach (var it in Store.Items)
                    {
                        string nm = string.IsNullOrEmpty(it.name) ? Store.NameOf(it.itemId) : it.name;
                        if (nm == null) nm = "";
                        bool nameHit = nm.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                                    || (it.itemId ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
                        var gemHits = new List<string>();
                        if (it.gems != null)
                        {
                            foreach (var g in it.gems)
                            {
                                if (g == null) continue;
                                bool gh = (g.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
                                var effs = new List<string>();
                                if (g.effects != null)
                                {
                                    foreach (var e in g.effects)
                                    {
                                        if (e == null) continue;
                                        string etext = (e.name ?? "") + e.level;
                                        if ((e.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                                            || etext.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) gh = true;
                                        effs.Add(etext);
                                    }
                                }
                                if (gh)
                                    gemHits.Add((g.name ?? "宝石") +
                                        (effs.Count > 0 ? "（" + string.Join("、", effs.ToArray()) + "）" : ""));
                            }
                        }
                        var enchHits = new List<string>();
                        if (it.enchants != null)
                            foreach (var e in it.enchants)
                                if (e != null && (e.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                                    enchHits.Add(e.name);
                        if (!nameHit && gemHits.Count == 0 && enchHits.Count == 0) continue;

                        string coord = it.cx + "," + it.cy + "," + it.cz;
                        string label;
                        chestLabel.TryGetValue(coord, out label);
                        rows.Add(new
                        {
                            itemId = it.itemId,
                            name = nm,
                            icon = Store.IconOf(it.itemId),
                            coord = coord,
                            chestLabel = label ?? "",
                            slot = it.slot,
                            count = it.count,
                            match = nameHit ? "name" : (gemHits.Count > 0 ? "gem" : "enchant"),
                            gemText = string.Join(" / ", gemHits.ToArray()),
                            enchText = string.Join("、", enchHits.ToArray())
                        });
                    }
                }
                return rows.Take(limit).ToList();
            });

            Map("*", "/api/rank", ctx =>
            {
                // v3.53：装备/武器/工具/戒指/宝石一律不可堆叠，前端据此不显示组数
                string kw = Q(ctx, "q");
                int limit = 300;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 300;
                var q = Store.Items.GroupBy(i => i.itemId).Select(g => new
                {
                    itemId = g.Key,
                    name = string.IsNullOrEmpty(g.First().name)
                        ? (Store.Lookup(g.Key) != null ? Store.Lookup(g.Key).name : "")
                        : g.First().name,
                    icon = Store.IconOf(g.Key),
                    total = g.Sum(x => (long)x.count),
                    slots = g.Count(),
                    chests = g.Select(x => x.cx + "," + x.cy + "," + x.cz).Distinct().Count(),
                    gems = g.Count(x => x.gemCount > 0),
                    // 供前端「箱子类物品」分类过滤用
                    isChest = g.Any(x => x.isChest > 0),
                    gemCount = g.Sum(x => (long)x.gemCount),
                    enchantCount = g.Sum(x => x.enchants != null ? x.enchants.Count : 0),
                    stackable = Store.IsStackable(g.Key, g.Max(x => x.count))
                });
                if (kw.Length > 0) q = q.Where(x => x.name.Contains(kw) || x.itemId.Contains(kw));
                return q.OrderByDescending(x => x.total).Take(limit).ToList();
            });

            // ---- v0.23.00：插件安装 / 界面插件 ----
            Map("POST", "/api/modules/install", ctx =>
            {
                var d = ReadJson(ctx);
                string b64 = d.ContainsKey("data") ? Convert.ToString(d["data"]) : "";
                int comma = b64.IndexOf(',');
                if (comma >= 0) b64 = b64.Substring(comma + 1);      // 去掉 dataURL 前缀
                byte[] bytes = null;
                try { bytes = Convert.FromBase64String(b64); } catch { Diag.Swallowed++; }
                return Modules.Install(bytes, d.ContainsKey("name") ? Convert.ToString(d["name"]) : "");
            });
            Map("GET", "/api/plugins/ui", ctx => new { ok = true, rows = UiPlugins.List(), dir = UiPlugins.Root() });
            Map("POST", "/api/plugins/ui/install", ctx =>
            {
                var d = ReadJson(ctx);
                string b64 = d.ContainsKey("data") ? Convert.ToString(d["data"]) : "";
                int comma = b64.IndexOf(',');
                if (comma >= 0) b64 = b64.Substring(comma + 1);
                byte[] bytes = null;
                try { bytes = Convert.FromBase64String(b64); } catch { Diag.Swallowed++; }
                return UiPlugins.Install(bytes);
            });
            Map("POST", "/api/plugins/ui/open", ctx =>
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + UiPlugins.Root() + "\""); } catch { Diag.Swallowed++; }
                return new { ok = true, message = "已打开插件目录", dir = UiPlugins.Root() };
            });
        }
    }
}
