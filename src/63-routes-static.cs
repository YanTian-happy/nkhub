// NkHub ; HTTP routes part (63-routes-static.cs) - split out of BuildRoutes() 2026-11-29, call order unchanged.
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
        static void BuildRoutesStatic()
        {
            // ---- 静态数据：职业数值 / 魔灵 / 传说装备 ----
            Map("*", "/api/jobbase", ctx => new
            {
                source = Store.JobBase.source,
                jobs = Store.JobBase.jobs
            });
            Map("*", "/api/summon", ctx => new
            {
                source = Store.Summon.source,
                infusion = Store.Summon.infusion,
                speed = Store.Summon.speed,
                families = Store.Summon.families,
                legends = Store.Summon.legends
            });
            Map("*", "/api/legendary", ctx => new
            {
                source = Store.Legend.source,
                fetchedAt = Store.Legend.fetchedAt,
                ringSkills = Store.Legend.ringSkills,
                stages = Store.Legend.stages,
                skills = Store.Legend.skills
            });

            // ---- 宝石：效果词条 / 模拟 / 镶嵌 ----
            Map("*", "/api/gem/effects", ctx =>
            {
                // 合并：wiki 全量定义（70 条）+ 箱子数据里出现的词条（兜底）
                var list = new List<object>();
                var seen = new HashSet<string>();
                foreach (var g in Store.GemDefs)
                {
                    seen.Add(g.name);
                    list.Add(new
                    {
                        name = g.name,
                        label = g.label,
                        tier = g.tier,
                        kind = g.kind,             // job / common
                        job = g.job,
                        category = g.category,
                        desc = g.desc
                    });
                }
                foreach (var it in Store.Items)
                {
                    if (it.gems == null) continue;
                    foreach (var gem in it.gems)
                    {
                        if (gem.effects == null) continue;
                        foreach (var e in gem.effects)
                        {
                            if (string.IsNullOrEmpty(e.name) || !seen.Add(e.name)) continue;
                            list.Add(new
                            {
                                name = e.name, label = e.name, tier = 0,
                                kind = "common", job = "", category = "未收录", desc = ""
                            });
                        }
                    }
                }
                return list;
            });
            Map("*", "/api/gem/inlay", ctx => GemInlay.Load());
            Map("POST", "/api/gem/inlay/save", ctx =>
                new { ok = true, message = GemInlay.Save(ReadJson(ctx)) });
            Map("*", "/api/gem/inlay/meta", ctx =>
            {
                string metaTxt2 = Store.ReadStaticText("gem_inlay.json");
                if (!string.IsNullOrEmpty(metaTxt2))
                {
                    try { return Store.Ser.Deserialize<Dictionary<string, object>>(metaTxt2); }
                    catch { return new { error = "读取失败" }; }
                }
                return new { error = "gem_inlay.json 不存在" };
            });
            Map("*", "/api/gem/calc", ctx => GemCalc.Load());
            Map("POST", "/api/gem/calc/save", ctx =>
                new { ok = true, message = GemCalc.Save(ReadJson(ctx)) });
            Map("*", "/api/gem/calc/csv", ctx =>
            {
                Write(ctx, GemCalc.ToCsv(), "text/csv; charset=utf-8");
                return RouteHandled;
            });

            // ---- 界面背景图 ----
            Map("POST", "/api/bg/save", ctx =>
            {
                var d = ReadJson(ctx);
                string dataUrl = d != null && d.ContainsKey("dataUrl") ? Convert.ToString(d["dataUrl"]) : "";
                try
                {
                    int comma = dataUrl.IndexOf(',');
                    if (comma < 0) throw new Exception("图片数据无效");
                    var imgBytes = Convert.FromBase64String(dataUrl.Substring(comma + 1));
                    string dst = Path.Combine(Store.DataDir, "bg.jpg");
                    using (var ms = new MemoryStream(imgBytes))
                    using (var img = System.Drawing.Image.FromStream(ms))
                    using (var bmp = new System.Drawing.Bitmap(img.Width, img.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp))
                            g.DrawImage(img, 0, 0, img.Width, img.Height);
                        bmp.Save(dst, System.Drawing.Imaging.ImageFormat.Jpeg);
                    }
                    return new { ok = true, message = "背景已保存" };
                }
                catch (Exception ex) { return new { ok = false, message = "保存失败：" + ex.Message }; }
            });

            // ---- 屏蔽词 / 快捷短语（都是 DataDir 下的小 JSON）----
            Map("GET", "/api/chat/blockwords", ctx =>
            {
                string bf = Path.Combine(Store.DataDir, "blockwords.json");
                var bw = Store.ReadJsonSafe<List<string>>(bf);
                return bw != null ? (object)bw : new List<string>();
            });
            Map("POST", "/api/chat/blockwords/save", ctx =>
            {
                var d = ReadJson(ctx);
                var list = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("list", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) list.Add(Convert.ToString(o));
                }
                Store.AtomicWrite(Path.Combine(Store.DataDir, "blockwords.json"),
                    Store.Ser.Serialize(list));
                return new { ok = true, count = list.Count };
            });
            Map("GET", "/api/phrases", ctx =>
            {
                string pf = Path.Combine(Store.DataDir, "phrases.json");
                var pw = Store.ReadJsonSafe<List<string>>(pf);
                return pw != null ? (object)pw : new List<string>();
            });
            Map("POST", "/api/phrases/save", ctx =>
            {
                var d = ReadJson(ctx);
                var list = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("list", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) list.Add(Convert.ToString(o));
                }
                Store.AtomicWrite(Path.Combine(Store.DataDir, "phrases.json"),
                    Store.Ser.Serialize(list));
                return new { ok = true, count = list.Count };
            });
        }
    }
}
