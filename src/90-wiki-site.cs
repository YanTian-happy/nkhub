// NkHub · nkwiki 全站知识库（v0.30.1：从「倒原文」改成「说一句」）
// 数据：F:\DSH工作区\_nkwiki\crawl-site.ps1 抓取 nkwiki.cc 全部 23 个分类（444 篇）→ wiki_site.json
// 用途：机制/攻略/技能/获取方式这类「表里没有」的问题，先在本地全文里检索，只给命中句 + 出处，不编、不倒流水账。
// 规则（v0.30.1，离线用 build\data\wiki_site.json 逐条对拍过）：
//   1) 稀有度权重 w = ln(1 + 总篇数/该词篇数)：「技能」这类烂大街词权重≈1.4，「钻石」「建筑」≈5；
//   2) 标题必须沾边（标题命中记双分），否则不答 —— 这是把「跟宠经验」挡在「钻石」外面的关键；
//   3) 极稀有的词（≤8 篇）必须真的出现在标题里，防止「等级」把「附魔属性等级」顶上来；
//   4) 摘句：按句切、按权重挑，小标题接上下一段，限 110 字；命中分数不够就返回 null（让上层去联网）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NkHub
{
    public static class WikiSite
    {
        static readonly object Gate = new object();
        static bool _loaded;
        static string _err = "";
        static List<Dictionary<string, object>> _arts = new List<Dictionary<string, object>>();
        static readonly Dictionary<string, int> _df = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        const double MinScore = 2.0;      // 低于这个分不答（交给联网）
        const double KeepRatio = 0.5;     // 只保留接近最高分的
        const int MaxLine = 110;

        // 虚词/语气词：检索前丢掉（「都有什么」「怎么」这类会把无关文章顶上来）
        static readonly string[] Stop =
        {
            "都有什么", "有什么", "怎么获得", "怎么", "怎样", "如何", "多少", "哪些", "哪个", "哪里", "什么",
            "一下", "请问", "我想", "知道", "可以", "有没有", "是不是", "都有", "有没",
            "的", "了", "吗", "呢", "吧", "啊", "呀", "嘛", "我", "你", "它", "这", "那", "给", "把", "被", "让"
        };

        static void Ensure()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                try
                {
                    string txt = Store.ReadStaticText("wiki_site.json");
                    if (!string.IsNullOrEmpty(txt)) txt = txt.TrimStart('\uFEFF');
                    if (string.IsNullOrEmpty(txt)) { _err = "wiki_site.json 缺失"; }
                    else
                    {
                        var root = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                        object raw;
                        if (root != null && root.TryGetValue("articles", out raw))
                            foreach (var it in (raw as System.Collections.IEnumerable) ?? new object[0])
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

        public static int Count { get { Ensure(); return _arts.Count; } }

        public class Hit
        {
            public Dictionary<string, object> art;
            public int score;
            public double weight;
            public string line = "";
        }

        static string TextOf(Dictionary<string, object> a)
        {
            object v;
            return a != null && a.TryGetValue("text", out v) && v != null ? Convert.ToString(v) : "";
        }
        static string TitleOf(Dictionary<string, object> a)
        {
            object v;
            return a != null && a.TryGetValue("title", out v) && v != null ? Convert.ToString(v) : "";
        }
        static string CatOf(Dictionary<string, object> a)
        {
            object v;
            return a != null && a.TryGetValue("cat", out v) && v != null ? Convert.ToString(v) : "";
        }

        // ==================== 分词 ====================

        class Q
        {
            public List<string> terms = new List<string>();
            public HashSet<string> heads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>terms=检索用的所有片段；heads=用户原话里的整词/词头（只拿它做硬性要求）</summary>
        static Q Terms(string q)
        {
            var r = new Q();
            string s = q ?? "";
            foreach (var w in Stop) s = s.Replace(w, " ");
            s = Regex.Replace(s, "[^\\u4e00-\\u9fa5A-Za-z0-9]+", " ");

            foreach (Match m in Regex.Matches(s, "[A-Za-z0-9]{2,}"))
            {
                string w = m.Value.ToLowerInvariant();
                r.terms.Add(w);
                r.heads.Add(w);
            }
            foreach (Match m in Regex.Matches(s, "[\\u4e00-\\u9fa5]{2,}"))
            {
                string run = m.Value;
                if (run.Length <= 6) { r.terms.Add(run); r.heads.Add(run); }
                if (run.Length >= 4)
                {
                    for (int i = 0; i + 2 <= run.Length; i++) r.terms.Add(run.Substring(i, 2));
                    r.heads.Add(run.Substring(0, 2));          // 词头：「海拉技能」里的「海拉」
                }
                if (run.Length >= 5)
                    for (int i = 0; i + 3 <= run.Length; i++) r.terms.Add(run.Substring(i, 3));
            }
            r.terms = r.terms.Where(x => x.Length >= 2).Distinct().ToList();
            return r;
        }

        static int Df(string term)
        {
            int n;
            if (_df.TryGetValue(term, out n)) return n;
            n = 0;
            foreach (var a in _arts)
                if (TitleOf(a).IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    TextOf(a).IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) n++;
            _df[term] = n;
            return n;
        }

        // ==================== 摘句 ====================

        class Line { public string text = ""; public double score; public int cover; }

        static Line PickLine(string text, Dictionary<string, double> w)
        {
            var res = new Line();
            if (string.IsNullOrEmpty(text)) return res;
            var segs = Regex.Split(text, "[。！？；\\r\\n]+|\\s{2,}");
            int best = -1;
            double bestScore = -1;

            for (int i = 0; i < segs.Length; i++)
            {
                string seg = (segs[i] ?? "").Trim();
                if (seg.Length < 2) continue;
                double sc = 0;
                int cover = 0;
                foreach (var kv in w)
                    if (seg.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0) { sc += kv.Value; cover++; }
                if (cover == 0) continue;
                if (seg.Length < 6) sc *= 0.7;
                if (seg.Length > 200) sc *= 0.6;
                if (Regex.IsMatch(seg, "^\\d+(\\.\\d+)*")) sc *= 0.45;                 // 目录行
                if (Regex.IsMatch(seg, "^第[一二三四五六七八九十百]+章")) sc *= 0.45;   // 章节面包屑
                if (sc > bestScore) { bestScore = sc; best = i; res.cover = cover; }
            }
            if (best < 0) return res;

            string line = segs[best].Trim();
            // 小标题接上下一段，别只答「传说之剑Ⅳ阶/Ⅴ阶」
            if (line.Length < 25 && best + 1 < segs.Length)
            {
                string nx = (segs[best + 1] ?? "").Trim();
                if (nx.Length > 0) line = line + " " + nx;
            }
            line = Regex.Replace(line, "<[^>]*>", " ");
            line = Regex.Replace(line, "\\s+", " ").Trim();

            if (line.Length > MaxLine)
            {
                int at = -1;
                foreach (var kv in w.OrderByDescending(x => x.Value))
                {
                    int i = line.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase);
                    if (i >= 0 && (at < 0 || i < at)) at = i;
                }
                if (at < 0) at = 0;
                int start = Math.Max(0, at - 30);
                int len = Math.Min(MaxLine, line.Length - start);
                line = (start > 0 ? "…" : "") + line.Substring(start, len) + (start + len < line.Length ? "…" : "");
            }

            res.text = line;
            res.score = bestScore;
            return res;
        }

        // ==================== 检索 ====================

        public static List<Hit> Best(string q, int n)
        {
            Ensure();
            var empty = new List<Hit>();
            var qt = Terms(q);
            if (qt.terms.Count == 0 || _arts.Count == 0) return empty;

            var w = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in qt.terms)
            {
                int df = Df(t);
                if (df > 0) w[t] = Math.Log(1.0 + (double)_arts.Count / df);
            }
            if (w.Count == 0) return empty;

            // 极稀有的词（建筑/钻石这类）必须真的出现在标题里，否则「等级」会把别的文章顶上来
            string must = null;
            double mustW = -1;
            int mustDf = int.MaxValue;
            foreach (var kv in w)
            {
                if (!qt.heads.Contains(kv.Key)) continue;
                if (kv.Value > mustW) { mustW = kv.Value; must = kv.Key; mustDf = Df(kv.Key); }
            }
            bool requireMust = must != null && mustDf <= 8;

            var hits = new List<Hit>();
            foreach (var a in _arts)
            {
                string title = TitleOf(a);
                double titleScore = 0;
                foreach (var kv in w)
                    if (title.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0) titleScore += kv.Value * 2.0;
                if (titleScore <= 0) continue;                          // 标题不沾边 → 不答
                if (requireMust && title.IndexOf(must, StringComparison.OrdinalIgnoreCase) < 0) continue;

                var ln = PickLine(TextOf(a), w);
                if (ln.text.Length == 0) continue;
                hits.Add(new Hit
                {
                    art = a,
                    weight = titleScore + ln.score * 0.5,
                    line = ln.text
                });
            }
            if (hits.Count == 0) return empty;

            var ordered = hits.OrderByDescending(h => h.weight).ToList();
            double top = ordered[0].weight;
            if (top < MinScore) return empty;

            double floor = Math.Max(MinScore, top * KeepRatio);
            return ordered.Where(h => h.weight >= floor)
                          .Take(n <= 0 ? 3 : n)
                          .Select(h => { h.score = (int)Math.Round(h.weight); return h; })
                          .ToList();
        }

        // ==================== 对外输出 ====================

        /// <summary>给规则问答：一句结论 + 出处；没把握返回 null（不硬答）</summary>
        public static string Render(string q, int n)
        {
            var hits = Best(q, n);
            if (hits.Count == 0) return null;
            var sb = new StringBuilder();
            int i = 0;
            foreach (var h in hits)
            {
                if (string.IsNullOrEmpty(h.line)) continue;
                i++;
                if (i > 1) sb.Append("\n");
                sb.Append(i).Append(". ").Append(h.line)
                  .Append("\n   出处：").Append(TitleOf(h.art)).Append("（").Append(CatOf(h.art)).Append("）");
            }
            return i == 0 ? null : sb.ToString();
        }

        public static object Search(string q, int limit)
        {
            var hits = Best(q, limit);
            return new
            {
                ok = hits.Count > 0,
                count = hits.Count,
                items = hits.Select(h => new
                {
                    title = TitleOf(h.art),
                    cat = CatOf(h.art),
                    score = h.score,
                    line = h.line
                }).ToList()
            };
        }

        public static string SelfCheck()
        {
            try
            {
                Ensure();
                if (_arts.Count == 0) return "wiki-site: FAIL (" + _err + ")";
                var good = Best("海拉 机制", 3);
                var bad = Best("钻石怎么获得", 3);
                return "wiki-site: OK (" + _arts.Count + " 篇 / 海拉命中 " + good.Count +
                       " / 钻石→" + (bad.Count > 0 ? TitleOf(bad[0].art) : "未收录") + ")";
            }
            catch (Exception ex) { return "wiki-site: FAIL " + ex.Message; }
        }
    }
}
