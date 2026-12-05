// NkHub · 游戏本体附魔表（v0.28.0）
// 数据来源：客户端解包《附魔表带数据.xlsx》（1113 条，含 #id / 显示名 / 类型 / 等级范围 / 权重 /
// buff_list / 附魔耗材 / 价值量 / 可附工具类型 / 修理耗材 / 修理经验 / 底图 / 重点 / 公告）。
// 这是「奶块本体数据」，比玩家整理值权威；内嵌在 exe 里，可用 modules\data\enchant_game.json 覆盖。
using System;
using System.Collections.Generic;
using System.Linq;

namespace NkHub
{
    public static class EnchantGame
    {
        static readonly object Gate = new object();
        static List<Dictionary<string, object>> _items;
        static string _err = "";

        public static void Ensure()
        {
            if (_items != null) return;
            lock (Gate)
            {
                if (_items != null) return;
                try
                {
                    string txt = Store.ReadStaticText("enchant_game.json");
                    if (string.IsNullOrEmpty(txt)) { _err = "enchant_game.json 缺失"; _items = new List<Dictionary<string, object>>(); return; }
                    var root = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                    object raw;
                    var list = new List<Dictionary<string, object>>();
                    if (root != null && root.TryGetValue("items", out raw))
                        foreach (var it in (raw as System.Collections.IEnumerable) ?? new object[0])
                        {
                            var d = it as Dictionary<string, object>;
                            if (d != null) list.Add(d);
                        }
                    _items = list;
                }
                catch (Exception ex)
                {
                    _err = ex.Message;
                    _items = new List<Dictionary<string, object>>();
                }
            }
        }

        static string S(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return "";
            return Convert.ToString(d[k]) ?? "";
        }

        public static List<Dictionary<string, object>> All() { Ensure(); return _items; }

        public static int Count { get { Ensure(); return _items.Count; } }
        public static string LoadError { get { Ensure(); return _err; } }

        /// <summary>按关键词（名称 / buff 文本 / 耗材）与类型筛选</summary>
        public static object Query(string q, int limit, string type)
        {
            Ensure();
            q = (q ?? "").Trim();
            var list = new List<object>();
            int total = 0;
            foreach (var it in _items)
            {
                if (!string.IsNullOrEmpty(type) && S(it, "类型") != type) continue;
                if (q.Length > 0)
                {
                    string hay = S(it, "显示名称") + " " + S(it, "buff_list") + " " + S(it, "附魔耗材") + " " + S(it, "可附工具类型");
                    if (hay.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }
                total++;
                if (list.Count >= (limit <= 0 ? 200 : limit)) continue;
                list.Add(new
                {
                    id = S(it, "#id"),
                    name = S(it, "显示名称"),
                    type = S(it, "类型"),
                    levelRange = S(it, "附魔等级范围"),
                    weight = S(it, "权重"),
                    buff = S(it, "buff_list"),
                    cost = S(it, "附魔耗材"),
                    value = S(it, "价值量"),
                    slots = S(it, "可附工具类型"),
                    repairCost = S(it, "修理耗材"),
                    repairExp = S(it, "修理经验"),
                    rare = S(it, "是否重点附魔"),
                    announce = S(it, "是否公告")
                });
            }
            return new
            {
                ok = true,
                source = "客户端解包《附魔表带数据.xlsx》",
                total = Count,
                matched = total,
                returned = list.Count,
                loadError = _err,
                items = list
            };
        }

        /// <summary>名称 → 各等级条数，用于前端做词条选择</summary>
        public static object Index()
        {
            Ensure();
            var map = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            foreach (var it in _items)
            {
                string name = S(it, "显示名称");
                if (name.Length == 0) continue;
                List<object> l;
                if (!map.TryGetValue(name, out l)) { l = new List<object>(); map[name] = l; }
                l.Add(new { id = S(it, "#id"), levelRange = S(it, "附魔等级范围"), weight = S(it, "权重"),
                            buff = S(it, "buff_list"), slots = S(it, "可附工具类型") });
            }
            return new { ok = true, count = Count, names = map.Count, map };
        }
    }
}
