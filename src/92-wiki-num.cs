// NkHub · nkwiki「奶块数值百科」索引（v0.29.0）
// 数据：build\data\wiki_num.json
//   抓取：tools\fetch-wiki-num.ps1（GET /api/v1/categories/tree → /api/v1/articles?categoryId=）
//   内化：tools\gen-wiki-num.py（只收 索引 + 说明正文 + 本地缺的表）
// 为什么不整站镜像：网页版是《数据摘要》8.6.26.10，本地 databrief_tables.json 来自 8.6.26.11 docx
//   （371 表 / 7783 行），两边 347 个编号重合、抽查逐值一致；网页版反而旧一个版本。
//   所以这里只收：① 380 条索引（章节/编号/标题/说明正文/对应本地表编号）② 本地真没有的 2 张表
//   （2.6.2.1 / 2.6.2.2 破甲和冲撞宝石增益比例）。表数据不重复存。
// 原则：只读、只查；查不到就返回空，不猜。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NkHub
{
    public static class WikiNum
    {
        static readonly object Gate = new object();
        static bool _loaded;
        static string _err = "";
        static Dictionary<string, object> _root;
        static readonly List<Dictionary<string, object>> _arts = new List<Dictionary<string, object>>();

        static Dictionary<string, object> G(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return null;
            var x = d[k] as Dictionary<string, object>;
            if (x != null) return x;
            try { return Store.Ser.Deserialize<Dictionary<string, object>>(Store.Ser.Serialize(d[k])); }
            catch { return null; }
        }

        static List<object> L(object raw)
        {
            var outList = new List<object>();
            if (raw == null) return outList;
            var en = raw as System.Collections.IEnumerable;
            if (en == null || raw is string) { outList.Add(raw); return outList; }
            foreach (var x in en) outList.Add(x);
            return outList;
        }

        static string S(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return "";
            return Convert.ToString(d[k]) ?? "";
        }

        static int I(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return 0;
            try { return Convert.ToInt32(Convert.ToDouble(d[k])); } catch { return 0; }
        }

        /// <summary>命中项：分数 + 条目（不改写共享字典，避免并发写）</summary>
        public struct Hit
        {
            public int score;
            public Dictionary<string, object> art;
        }

        public static void Ensure()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                try
                {
                    string txt = Store.ReadStaticText("wiki_num.json");
                    if (string.IsNullOrEmpty(txt)) _err = "wiki_num.json 缺失";
                    else
                    {
                        _root = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                        object raw;
                        if (_root != null && _root.TryGetValue("articles", out raw))
                            foreach (var it in L(raw))
                            {
                                var d = it as Dictionary<string, object>;
                                if (d != null) _arts.Add(d);
                            }
                    }
                }
                catch (Exception ex) { _err = ex.Message; }
                _loaded = true;
            }
        }

        /// <summary>去掉空白/标点，用于标题匹配（Roman 数字与汉字都保留）</summary>
        static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                if (char.IsWhiteSpace(c)) continue;
                if (c == '：' || c == ':' || c == '，' || c == ',' || c == '。' || c == '、' ||
                    c == '（' || c == '）' || c == '(' || c == ')' || c == '-' || c == '—' || c == '·') continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>标题正文（去掉开头的编号），避免用编号里的数字把不相关的条目也算成命中</summary>
        static string NormBody(string title)
        {
            string s = System.Text.RegularExpressions.Regex.Replace(title ?? "", @"^\s*\d+(\.\d+)+", "");
            return Norm(s);
        }

        static bool HasTable(Dictionary<string, object> a)
        {
            var t = G(a, "table");
            if (t == null) return false;
            var rows = L(t.ContainsKey("rows") ? t["rows"] : null);
            return rows.Count > 0;
        }

        static object Brief(Dictionary<string, object> a)
        {
            return new
            {
                id = I(a, "id"),
                number = S(a, "number"),
                title = S(a, "title"),
                chapter = S(a, "chapter"),
                local = S(a, "local"),
                hasTable = HasTable(a),
                notesLen = L(a.ContainsKey("notes") ? a["notes"] : null).Count
            };
        }

        static Dictionary<string, object> FindByNumber(string number)
        {
            if (string.IsNullOrEmpty(number)) return null;
            foreach (var a in _arts) if (S(a, "number") == number) return a;
            // 前缀兜底：只在前缀恰好命中一条时采用（避免把 4.0.4 拆成 7 条）
            var hit = _arts.Where(a => S(a, "number").StartsWith(number + ".", StringComparison.Ordinal)).ToList();
            return hit.Count == 1 ? hit[0] : null;
        }

        static List<Hit> Match(string q, string chapter)
        {
            var list = new List<Hit>();
            string nq = Norm(q);
            foreach (var a in _arts)
            {
                string ch = S(a, "chapter");
                if (!string.IsNullOrEmpty(chapter) && ch.IndexOf(chapter, StringComparison.Ordinal) < 0) continue;
                string num = S(a, "number");
                string title = S(a, "title");
                int score = 0;
                if (!string.IsNullOrEmpty(nq))
                {
                    if (num.Length > 0 && nq == Norm(num)) score = 100;
                    else if (num.Length > 0 && Norm(num).StartsWith(nq, StringComparison.Ordinal)) score = 80;
                    else
                    {
                        string nt = NormBody(title);
                        if (nt.Length > 0 && nt.IndexOf(nq, StringComparison.Ordinal) >= 0) score = 70;
                        else
                        {
                            // 逐字命中比例（问句里夹着标题的情况，如「锋利Ⅰ加多少」）
                            int hit = 0;
                            foreach (var c in nt.ToCharArray())
                                if (nq.IndexOf(c) >= 0) hit++;
                            double ratio = nt.Length > 0 ? (double)hit / nt.Length : 0;
                            if (hit >= 3 && ratio >= 0.6) score = (int)(30 + ratio * 30);
                        }
                    }
                }
                if (score == 0) continue;
                list.Add(new Hit { score = score, art = a });
            }
            return list.OrderByDescending(h => h.score).ThenBy(h => S(h.art, "number")).ToList();
        }

        /// <summary>GET /api/wiki/num?q=&chapter=&limit= —— 按编号/标题/正文搜索引</summary>
        public static object Index(string q, string chapter, int limit)
        {
            Ensure();
            if (_arts.Count == 0)
                return new { ok = false, error = _err.Length > 0 ? _err : "wiki_num.json 没内容", hint = "跑 tools\\gen-wiki-num.py 重新生成" };
            if (limit <= 0) limit = 20;
            if (limit > 100) limit = 100;
            var hits = Match(q, chapter);
            var items = hits.Take(limit).Select(h => Brief(h.art)).ToList();
            return new
            {
                ok = true,
                total = hits.Count,
                count = items.Count,
                q = q ?? "",
                docVersion = S(_root, "docVersion"),
                source = S(_root, "source"),
                items = items
            };
        }

        /// <summary>GET /api/wiki/num/article?number=4.0.4.4 或 ?id=421</summary>
        public static object Article(string number, int id)
        {
            Ensure();
            Dictionary<string, object> a = null;
            if (id > 0) a = _arts.FirstOrDefault(x => I(x, "id") == id);
            if (a == null) a = FindByNumber((number ?? "").Trim());
            if (a == null)
                return new { ok = false, error = "索引里没有这一条", need = new[] { "number（如 4.0.4.4）", "或 id" } };
            var table = G(a, "table");
            object tableOut = null;
            if (table != null)
            {
                var rows = L(table.ContainsKey("rows") ? table["rows"] : null);
                tableOut = new
                {
                    caption = S(table, "caption"),
                    rows = rows.Select(r => L(r).Select(x => Convert.ToString(x) ?? "").ToList()).ToList()
                };
            }
            return new
            {
                ok = true,
                id = I(a, "id"),
                number = S(a, "number"),
                title = S(a, "title"),
                chapter = S(a, "chapter"),
                local = S(a, "local"),
                notes = L(a.ContainsKey("notes") ? a["notes"] : null),
                table = tableOut,
                trust = "exact",
                source = "nkwiki 数值百科（抓取内化，见 build\\data\\wiki_num.json）"
            };
        }

        public static object Chapters()
        {
            Ensure();
            return new
            {
                ok = true,
                docVersion = S(_root, "docVersion"),
                count = _arts.Count,
                chapters = L(_root != null && _root.ContainsKey("chapters") ? _root["chapters"] : null)
                    .Select(x => x as Dictionary<string, object>)
                    .Where(x => x != null)
                    .Select(x => new { name = S(x, "name"), count = I(x, "count") }).ToList(),
                note = S(_root, "note")
            };
        }

        public static string SelfCheck()
        {
            try
            {
                Ensure();
                if (_arts.Count == 0) return "wiki-num: FAIL (" + _err + ")";
                var a = FindByNumber("4.0.4.4");
                var t = FindByNumber("2.6.2.2");
                bool ok = a != null && S(a, "local") == "4.0.4.4" && t != null && HasTable(t) && S(t, "local").Length == 0;
                return "wiki-num: " + (ok ? "OK" : "FAIL") + " (索引 " + _arts.Count + " 条" +
                       (a != null ? " / 4.0.4.4→本地表 " + S(a, "local") : " / 缺 4.0.4.4") +
                       (t != null ? " / 2.6.2.2 自带表" : " / 缺 2.6.2.2") + ")";
            }
            catch (Exception ex) { return "wiki-num: FAIL " + ex.Message; }
        }

        /// <summary>规则问答用：从问句里找一条最像的百科条目；score 返回匹配强度（0=没命中）</summary>
        public static Dictionary<string, object> Best(string q, out int score)
        {
            score = 0;
            try
            {
                Ensure();
                if (_arts.Count == 0 || string.IsNullOrEmpty(q) || q.Trim().Length < 2) return null;
                var m = System.Text.RegularExpressions.Regex.Match(q, @"\d+\.\d+(?:\.\d+)*");
                if (m.Success)
                {
                    var byNum = FindByNumber(m.Value);
                    if (byNum != null) { score = 100; return byNum; }
                }
                var hits = Match(q, "");
                if (hits.Count == 0) return null;
                score = hits[0].score;
                return hits[0].art;
            }
            catch { score = 0; return null; }
        }

        /// <summary>把命中条目渲染成问答文本（表格最多 8 行）</summary>
        public static string Render(Dictionary<string, object> a, int maxRows)
        {
            if (a == null) return "";
            var sb = new StringBuilder();
            string number = S(a, "number");
            sb.Append("数值百科 ").Append(number.Length > 0 ? number + " " : "").Append(S(a, "title"))
              .Append("（").Append(S(a, "chapter")).Append("）");
            foreach (var it in L(a.ContainsKey("notes") ? a["notes"] : null))
            {
                string n = Convert.ToString(it) ?? "";
                if (n.Length > 0) sb.Append("\n说明：").Append(n);
            }
            var table = G(a, "table");
            if (table != null)
            {
                string caption = S(table, "caption");
                if (caption.Length > 0) sb.Append("\n").Append(caption);
                var rows = L(table.ContainsKey("rows") ? table["rows"] : null);
                int i = 0;
                foreach (var r in rows)
                {
                    if (maxRows > 0 && i >= maxRows) { sb.Append("\n…（还有 ").Append(rows.Count - i).Append(" 行）"); break; }
                    sb.Append("\n").Append(string.Join(" | ", L(r).Select(x => Convert.ToString(x) ?? "").ToArray()));
                    i++;
                }
            }
            else
            {
                string local = S(a, "local");
                sb.Append(local.Length > 0 ? "\n表格：见本地表 " + local + "（数据摘要 8.6.26.11）" : "\n（这条没有表格）");
            }
            return sb.ToString();
        }
    }
}
