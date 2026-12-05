// NkHub · 装备详情增强（v0.28.0）
// 数据来源：
//   合成材料 ← build\data\databrief_tables.json（《数据摘要》2.3.1.3 装备的合成材料，206 条）
//   可出附魔 + 概率 ← build\data\enchant_game.json（客户端解包附魔表，权重归一化）
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NkHub
{
    public static class EquipExtra
    {
        static readonly object Gate = new object();
        static bool _loaded;
        static string _err = "";
        static readonly Dictionary<string, List<string>> _craft = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        static void Ensure()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                try
                {
                    string txt = Store.ReadStaticText("databrief_tables.json");
                    if (string.IsNullOrEmpty(txt)) { _err = "databrief_tables.json 缺失"; }
                    else
                    {
                        var root = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                        object raw;
                        if (root != null && root.TryGetValue("tables", out raw))
                        {
                            foreach (var it in (raw as System.Collections.IEnumerable) ?? new object[0])
                            {
                                var t = it as Dictionary<string, object>;
                                if (t == null) continue;
                                string title = Convert.ToString(t.ContainsKey("title") ? t["title"] : "") ?? "";
                                if (title.IndexOf("装备的合成材料", StringComparison.Ordinal) < 0) continue;
                                object rowsRaw;
                                if (!t.TryGetValue("data", out rowsRaw)) continue;
                                foreach (var r in (rowsRaw as System.Collections.IEnumerable) ?? new object[0])
                                {
                                    var cells = (r as System.Collections.IEnumerable);
                                    if (cells == null) continue;
                                    var list = cells.Cast<object>().Select(x => Convert.ToString(x) ?? "").ToList();
                                    if (list.Count < 2) continue;
                                    string name = (list[0] ?? "").Trim();
                                    string mat = (list[1] ?? "").Trim();
                                    if (name.Length == 0 || mat.Length == 0 || mat.IndexOf('*') < 0) continue;
                                    if (name.Length > 12) continue;
                                    _craft[name] = mat.Split(new[] { '+', '，', ',' }, StringSplitOptions.RemoveEmptyEntries)
                                                      .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { _err += ex.Message; }
                _loaded = true;
            }
        }

        // 槽位 → 游戏内「可附工具类型」token
        static readonly Dictionary<string, string[]> SlotTokens = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "头盔", new[] { "头" } },
            { "胸甲", new[] { "头" } },
            { "裤子", new[] { "裤" } },
            { "鞋子", new[] { "鞋" } },
            { "主手", new[] { "剑", "匕首", "战刃", "弓", "火铳", "龙枪", "刺剑", "镰刀", "杖", "龙爪" } },
            { "副手", new[] { "盾", "提灯", "箭袋", "典", "星仪", "命盘", "ring" } }
        };

        /// <summary>词条基名：去掉末尾的罗马数字等级（锋利Ⅳ → 锋利）</summary>
        static string BaseName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            return Regex.Replace(name, "[ⅠⅡⅢⅣⅤⅥⅦⅧⅨⅩ]+$", "");
        }

        public static object Detail(string name, string slot)
        {
            Ensure();
            var craft = new List<string>();
            if (!string.IsNullOrEmpty(name) && _craft.ContainsKey(name)) craft = _craft[name];

            var ench = new List<object>();
            string[] tokens;
            if (!string.IsNullOrEmpty(slot) && SlotTokens.TryGetValue(slot, out tokens))
            {
                var agg = new Dictionary<string, double>(StringComparer.Ordinal);
                var meta = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                double total = 0;
                foreach (var it in EnchantGame.All())
                {
                    string slots = it.ContainsKey("可附工具类型") ? Convert.ToString(it["可附工具类型"]) ?? "" : "";
                    bool hit = false;
                    foreach (var tk in tokens) if (slots.IndexOf("\"" + tk + "\"", StringComparison.Ordinal) >= 0) { hit = true; break; }
                    if (!hit) continue;
                    string nm = it.ContainsKey("显示名称") ? Convert.ToString(it["显示名称"]) ?? "" : "";
                    double w = 0;
                    try { w = Convert.ToDouble(it.ContainsKey("权重") ? it["权重"] : 0); } catch { }
                    if (w <= 0) continue;
                    string b = BaseName(nm);
                    agg[b] = (agg.ContainsKey(b) ? agg[b] : 0) + w;
                    total += w;
                    if (!meta.ContainsKey(b)) meta[b] = it;
                }
                foreach (var kv in agg.OrderByDescending(x => x.Value).Take(24))
                {
                    var m = meta[kv.Key];
                    ench.Add(new
                    {
                        name = kv.Key,
                        // 组内相对占比：该词条（含各等级）权重 / 该部位全部词条权重
                        // 注意：绝对掉率还需要「属性条数权重表」（本体未解包，暂缺），所以这里只给相对值
                        pct = total > 0 ? Math.Round(kv.Value / total * 100, 2) : 0,
                        pctLabel = "相对占比",
                        weight = kv.Value,
                        levelRange = m.ContainsKey("附魔等级范围") ? Convert.ToString(m["附魔等级范围"]) : "",
                        buff = m.ContainsKey("buff_list") ? Convert.ToString(m["buff_list"]) : "",
                        cost = m.ContainsKey("附魔耗材") ? Convert.ToString(m["附魔耗材"]) : ""
                    });
                }
            }
            return new
            {
                ok = true,
                name = name ?? "",
                slot = slot ?? "",
                craft,
                enchants = ench,
                pctNote = "相对占比来自本体附魔表（1113 条权重）；绝对掉率还需「属性条数权重表」，本体暂未解包，故不给绝对概率",
                craftCount = _craft.Count,
                enchantTotal = EnchantGame.Count,
                loadError = _err
            };
        }

        /// <summary>
        /// 本体实测（来自抓包）：按物品名聚合真实出现过的 附魔/宝石/耐久 组合。
        /// 数据源是 Store.Items（箱子抓包解析结果），只在运行时读，绝不写死进 exe。
        /// </summary>
        public static object Observed(string name)
        {
            var list = new List<object>();
            if (string.IsNullOrEmpty(name)) return new { ok = true, name = "", count = 0, variants = list };
            var groups = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            int total = 0;
            try
            {
                foreach (var it in Store.Items)
                {
                    if (it == null || it.name != name) continue;
                    total++;
                    var enc = (it.enchants ?? new List<EnchantInfo>()).Select(e => e != null ? e.name : "").Where(x => !string.IsNullOrEmpty(x)).OrderBy(x => x, StringComparer.Ordinal).ToList();
                    var gems = (it.gems ?? new List<GemInfo>()).Select(g => g != null ? g.name : "").Where(x => !string.IsNullOrEmpty(x)).OrderBy(x => x, StringComparer.Ordinal).ToList();
                    string key = string.Join("|", enc) + "#" + string.Join("|", gems) + "#" + it.durable;
                    Dictionary<string, object> rec;
                    if (!groups.TryGetValue(key, out rec))
                    {
                        rec = new Dictionary<string, object>
                        {
                            { "enchants", enc }, { "gems", gems }, { "durable", it.durable }, { "count", 0 }
                        };
                        groups[key] = rec;
                    }
                    rec["count"] = Convert.ToInt32(rec["count"]) + 1;
                }
            }
            catch (Exception ex) { return new { ok = false, message = ex.Message, name, count = 0, variants = list }; }
            foreach (var kv in groups.Values.OrderByDescending(x => Convert.ToInt32(x["count"])).Take(12)) list.Add(kv);
            return new { ok = true, name, count = total, variants = list };
        }
    }
}
