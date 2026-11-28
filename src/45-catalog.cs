// NkHub · 数据总览与图鉴（Catalog + 图鉴规则模型）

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

    // ==================== 数据总览 / 图鉴（v0.14.0）====================

    public class CatDef
    {
        public string key;
        public string name;
    }

    public class CatRule
    {
        public string cat;
        public string[] name;
        public string[] id;
    }

    public class CatRulesFile
    {
        public List<CatDef> categories;
        public List<CatRule> rules;
    }

    /// <summary>图鉴条目：只带浏览需要的字段，详情继续走已有的物品详情弹窗</summary>
    public class CatalogRow
    {
        public string itemId;
        public string name;
        public string icon;
        public string cat;
        public string catName;
        public bool noIcon;
        /// <summary>同名同图带序号的变体会并成一条，这里是变体数（1 = 没合并）</summary>
        public int variants = 1;
        public List<string> vids;
        public List<string> vnames;
    }

    /// <summary>
    /// v0.14.0：百宝箱「奶块数据总览」。
    /// 条目来自 items_meta.json（10522 条），分类来自 build\data\catalog_rules.json 的规则表，
    /// 规则按顺序首个命中生效。改分类不用重编译：
    ///   modules\data\catalog_rules.json  整体替换规则
    ///   modules\data\catalog_cats.json   单条纠正 { "default:xxx": "建材·方块" }
    /// </summary>
    public static class Catalog
    {
        public static readonly List<CatDef> Cats = new List<CatDef>();
        static readonly List<CatRule> Rules = new List<CatRule>();
        static readonly Dictionary<string, string> Fixups = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>用户拖拽改分类（itemId → 分类 key），与自定义分类一起存 %APPDATA%\NkHub\data\catalog_custom.json</summary>
        public static readonly Dictionary<string, string> Assigned = new Dictionary<string, string>(StringComparer.Ordinal);

        public class CatalogCustomFile
        {
            public List<CatDef> cats;
            public Dictionary<string, string> map;
        }
        static List<CatalogRow> _rows;
        static readonly object _gate = new object();

        static void EnsureRules()
        {
            if (Cats.Count > 0) return;
            try
            {
                string txt = Store.ReadStaticText("catalog_rules.json");
                if (!string.IsNullOrEmpty(txt))
                {
                    var f = Store.Ser.Deserialize<CatRulesFile>(txt);
                    if (f != null)
                    {
                        if (f.categories != null)
                            foreach (var c in f.categories)
                                if (c != null && !string.IsNullOrEmpty(c.key)) Cats.Add(c);
                        if (f.rules != null)
                            foreach (var r in f.rules)
                                if (r != null && !string.IsNullOrEmpty(r.cat)) Rules.Add(r);
                    }
                }
            }
            catch { Diag.Swallowed++; }
            if (Cats.Count == 0) Cats.Add(new CatDef { key = "other", name = "其他" });
            if (!Cats.Exists(c => c.key == "other")) Cats.Add(new CatDef { key = "other", name = "其他" });

            try
            {
                string fx = Store.ReadStaticText("catalog_cats.json");
                if (!string.IsNullOrEmpty(fx))
                {
                    var d = Store.Ser.Deserialize<Dictionary<string, string>>(fx);
                    if (d != null)
                        foreach (var kv in d)
                            if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                                Fixups[kv.Key] = kv.Value;
                }
            }
            catch { Diag.Swallowed++; }

            // 用户自定义分类与拖拽结果（改分类的编辑按钮用）
            try
            {
                string cp = Path.Combine(Store.DataDir, "catalog_custom.json");
                if (File.Exists(cp))
                {
                    var cf = Store.Ser.Deserialize<CatalogCustomFile>(File.ReadAllText(cp, Encoding.UTF8));
                    if (cf != null)
                    {
                        if (cf.cats != null)
                            foreach (var c in cf.cats)
                                if (c != null && !string.IsNullOrEmpty(c.key) && !Cats.Exists(x => x.key == c.key))
                                Cats.Add(c);
                        if (cf.map != null)
                            foreach (var kv in cf.map)
                                if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                                    Assigned[kv.Key] = kv.Value;
                    }
                }
            }
            catch { Diag.Swallowed++; }
            if (!Cats.Exists(c => c.key == "noicon"))
                Cats.Add(new CatDef { key = "noicon", name = "无图标" });
        }

        static string CatKeyOf(string val)
        {
            if (string.IsNullOrEmpty(val)) return null;
            foreach (var c in Cats)
                if (string.Equals(c.key, val, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.name, val, StringComparison.Ordinal)) return c.key;
            return null;
        }

        static bool IsWordChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
        }

        /// <summary>
        /// 按「词边界」包含匹配。普通 Contains 会把 spring 里的 ring 当成戒指
        /// （实测：2019 生肖字卡全被分进饰品），所以英文模式必须卡边界。
        /// </summary>
        static bool Hit(string hay, string pat)
        {
            if (string.IsNullOrEmpty(hay) || string.IsNullOrEmpty(pat)) return false;
            int from = 0;
            while (from <= hay.Length)
            {
                int i = hay.IndexOf(pat, from, StringComparison.OrdinalIgnoreCase);
                if (i < 0) return false;
                bool leftOk = i == 0 || !IsWordChar(pat[0]) || !IsWordChar(hay[i - 1]);
                int end = i + pat.Length;
                bool rightOk = end >= hay.Length || !IsWordChar(pat[pat.Length - 1]) || !IsWordChar(hay[end]);
                if (leftOk && rightOk) return true;
                from = i + 1;
            }
            return false;
        }

        static string Classify(string itemId, string name)
        {
            string id = (itemId ?? "").ToLowerInvariant();
            string nm = (name ?? "").ToLowerInvariant();
            string asg;
            if (itemId != null && Assigned.TryGetValue(itemId, out asg) && !string.IsNullOrEmpty(asg)) return asg;
            string fix;
            if (itemId != null && Fixups.TryGetValue(itemId, out fix))
            {
                string k = CatKeyOf(fix);
                if (k != null) return k;
            }
            for (int i = 0; i < Rules.Count; i++)
            {
                var r = Rules[i];
                if (r.id != null)
                    for (int j = 0; j < r.id.Length; j++)
                    {
                        if (Hit(id, r.id[j])) return r.cat;
                    }
                if (r.name != null)
                    for (int j = 0; j < r.name.Length; j++)
                    {
                        if (Hit(nm, r.name[j])) return r.cat;
                    }
            }
            return "other";
        }

        static readonly Regex TailNum = new Regex(
            @"[\s·・\-_.#]*(?:\d+|[一二三四五六七八九十百千零〇两]+|[ⅠⅡⅢⅣⅤⅥⅦⅧⅨⅩ]+)\s*$",
            RegexOptions.Compiled);

        /// <summary>去掉名字末尾的序号：暗彩虹草地05 → 暗彩虹草地；"T8 农作植物 01 02 05" → "T8 农作植物"</summary>
        static string BaseName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t0 = s.Trim();
            string cur = t0, prev;
            do
            {
                prev = cur;
                cur = TailNum.Replace(prev, "").Trim();
            } while (cur.Length > 0 && cur != prev);
            return cur.Length > 0 ? cur : t0;
        }

        /// <summary>名字是否全是 ASCII（= 没有中文译名，排序时沉底）</summary>
        static bool AsciiOnly(string s)
        {
            if (string.IsNullOrEmpty(s)) return true;
            for (int i = 0; i < s.Length; i++) if (s[i] > 127) return false;
            return true;
        }

        /// <summary>全量条目（首次访问建索引后缓存）</summary>
        public static List<CatalogRow> All()
        {
            lock (_gate)
            {
                if (_rows != null) return _rows;
                EnsureRules();
                var list = new List<CatalogRow>(Store.Meta.Count);
                foreach (var kv in Store.Meta)
                {
                    string nm = (kv.Value != null && !string.IsNullOrEmpty(kv.Value.name)) ? kv.Value.name : kv.Key;
                    string icon = Store.IconOf(kv.Key);
                    string cat = Classify(kv.Key, nm);
                    if (icon == "no_icon.png" && !Assigned.ContainsKey(kv.Key)) cat = "noicon";
                    CatDef def = Cats.Find(c => c.key == cat);
                    if (def == null) def = Cats[Cats.Count - 1];
                    list.Add(new CatalogRow
                    {
                        itemId = kv.Key,
                        name = nm,
                        icon = icon,
                        cat = def.key,
                        catName = def.name,
                        noIcon = icon == "no_icon.png"
                    });
                }
                var order = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < Cats.Count; i++) order[Cats[i].key] = i;
                list.Sort((a, b) =>
                {
                    int ca = order.ContainsKey(a.cat) ? order[a.cat] : 9999;
                    int cb = order.ContainsKey(b.cat) ? order[b.cat] : 9999;
                    if (ca != cb) return ca.CompareTo(cb);
                    bool ua = AsciiOnly(a.name), ub = AsciiOnly(b.name);
                    if (ua != ub) return ua ? 1 : -1;          // 有中文名的排前面，未翻译的沉底
                    int n = string.Compare(a.name, b.name, StringComparison.CurrentCulture);
                    return n != 0 ? n : string.Compare(a.itemId, b.itemId, StringComparison.Ordinal);
                });
                _rows = list;
                return _rows;
            }
        }

        static List<CatalogRow> _groups;

        static List<CatalogRow> GroupRows(List<CatalogRow> src)
        {
            var groups = new List<CatalogRow>();
            var byKey = new Dictionary<string, CatalogRow>(StringComparer.Ordinal);
            for (int i = 0; i < src.Count; i++)
            {
                var e = src[i];
                string bn = BaseName(e.name);
                string gk = e.cat + "\u0001" + bn;   // 分类 + 去序号名字；换色变体图标不同也要并
                CatalogRow g;
                if (!byKey.TryGetValue(gk, out g))
                {
                    g = new CatalogRow
                    {
                        itemId = e.itemId, name = bn, icon = e.icon, cat = e.cat, catName = e.catName,
                        noIcon = e.noIcon, variants = 1
                    };
                    g.vids = new List<string> { e.itemId };
                    g.vnames = new List<string> { e.name };
                    byKey[gk] = g;
                    groups.Add(g);
                }
                else
                {
                    g.variants++;
                    if (g.vids.Count < 60) { g.vids.Add(e.itemId); g.vnames.Add(e.name); }
                }
            }
            return groups;
        }

        /// <summary>全量合并结果（分类计数用，避免筛选后别的分类变成 0）</summary>
        static List<CatalogRow> GroupAll()
        {
            lock (_gate)
            {
                if (_groups != null) return _groups;
                _groups = GroupRows(All());
                return _groups;
            }
        }

        public static object Query(string cat, string q, int page, int size)
        {
            var all = All();
            if (size <= 0) size = 120;
            if (size > 500) size = 500;
            if (page < 1) page = 1;
            string kw = (q ?? "").Trim();
            string sel = string.IsNullOrEmpty(cat) ? "all" : cat;
            var allGroups = GroupAll();
            List<CatalogRow> view;
            int rawCount;
            if (kw.Length == 0)
            {
                view = allGroups;
                rawCount = all.Count;
            }
            else
            {
                var hit = new List<CatalogRow>();
                for (int i = 0; i < all.Count; i++)
                {
                    var e = all[i];
                    if (e.name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0
                        && e.itemId.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hit.Add(e);
                }
                view = GroupRows(hit);
                rawCount = hit.Count;
            }

            var shown = new List<CatalogRow>();
            for (int i = 0; i < view.Count; i++)
                if (sel == "all" || string.Equals(view[i].cat, sel, StringComparison.Ordinal)) shown.Add(view[i]);

            int pages = (shown.Count + size - 1) / size;
            if (pages < 1) pages = 1;
            if (page > pages) page = pages;
            int skip = (page - 1) * size;
            var rows = new List<CatalogRow>();
            for (int i = skip; i < shown.Count && rows.Count < size; i++) rows.Add(shown[i]);

            int noIconCount = 0;
            for (int j = 0; j < all.Count; j++) if (all[j].noIcon) noIconCount++;
            var counts = new List<object>();
            for (int i = 0; i < Cats.Count; i++)
            {
                int n = 0;
                for (int j = 0; j < allGroups.Count; j++) if (allGroups[j].cat == Cats[i].key) n++;
                counts.Add(new { key = Cats[i].key, name = Cats[i].name, count = n });
            }
            return new
            {
                ok = true,
                total = shown.Count,
                items = rawCount,
                allCount = all.Count,
                noIconCount = noIconCount,
                page = page,
                size = size,
                pages = pages,
                cat = sel,
                q = kw,
                cats = counts,
                rows = rows
            };
        }
    }
}
