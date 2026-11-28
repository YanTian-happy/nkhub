// NkHub : 72-gemcalc.cs - split from 70-tools.cs on 2026-11-29 (no logic change).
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
}
