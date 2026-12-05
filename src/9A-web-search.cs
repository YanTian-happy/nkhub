// NkHub · 轻度联网搜索（v0.30.0）
// 设计铁律：
//   1) 只把「用户问的那句话」发出去，换回 标题 + 摘要 + 链接；账号/箱子/聊天永不出站；
//   2) 两家源都只发 GET：360（中文攻略站覆盖好）→ 必应 RSS（兜底）。不抓正文，不爬站；
//   3) 5 分钟缓存 + 两次请求最小间隔 1.2 秒，连点也不会把人家站点刷爆；
//   4) 断网 / 改版 / 解析不到，一律降级成一句人话，异常不抛到界面。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace NkHub
{
    public static class WebSearch
    {
        // 搜索引擎按 UA 拦爬虫；这里用普通 Chrome UA（Net.GetTextAs 会覆盖 NkHub 默认 UA）
        const string Ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

        const int CacheSeconds = 300;   // 同一个问题 5 分钟内直接复用
        const int MinGapMs = 1200;      // 两次外发最小间隔
        const int MaxResults = 8;
        const int MaxSnippet = 200;

        class Hit
        {
            public string title = "";
            public string url = "";
            public string snippet = "";
            public string site = "";
            public string date = "";
        }

        class Entry
        {
            public DateTime at = DateTime.MinValue;
            public List<Hit> hits = new List<Hit>();
            public string source = "";
            public string error = "";
            public string searched = "";   // v0.30.1：实际发出去的检索词（可能补了「奶块」）
        }

        static readonly object _lock = new object();
        static readonly Dictionary<string, Entry> _cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        static DateTime _lastAt = DateTime.MinValue;

        // ==================== 对外入口 ====================

        /// <summary>给 /api/ai/websearch 用：结构化结果</summary>
        public static object Search(string q, int limit)
        {
            q = Normalize(q);
            if (q.Length == 0) return new { ok = false, error = "没有要搜的内容" };
            if (limit <= 0) limit = 5;
            if (limit > MaxResults) limit = MaxResults;

            var e = Query(q, limit);
            if (e.hits.Count == 0)
                return new
                {
                    ok = false, query = q,
                    error = "没搜到结果" + (e.error.Length > 0 ? "（" + e.error + "）" : ""),
                    hint = "换个说法试试；如果一直失败，可能是当前网络到搜索引擎不通"
                };

            var rows = new List<object>();
            foreach (var h in e.hits.Take(limit))
                rows.Add(new { title = h.title, url = h.url, snippet = h.snippet, site = h.site, date = h.date });

            Log(q, e.source, rows.Count);
            return new
            {
                ok = true, query = q, searched = e.searched, source = e.source, count = rows.Count,
                results = rows,
                note = "来自网络搜索，可能过期；奶块数值仍以本地表/本地工具为准"
            };
        }

        /// <summary>给模型工具用：返回一段给人看的文本，同时把来源塞进 sources（Chat 会带回去给界面）</summary>
        public static string ToolText(string q, int limit, List<object> sources)
        {
            q = Normalize(q);
            if (q.Length == 0) return "{\"ok\":false,\"error\":\"没有要搜的内容\"}";
            if (limit <= 0) limit = 5;
            if (limit > MaxResults) limit = MaxResults;

            var e = Query(q, limit);
            if (e.hits.Count == 0)
                return "{\"ok\":false,\"error\":\"没搜到结果\"}";

            Log(q, e.source, e.hits.Count);
            var sb = new StringBuilder();
            sb.Append("联网搜索：").Append(q).Append("（来源 ").Append(e.source)
              .Append("，共 ").Append(e.hits.Count).Append(" 条）\n");
            int i = 0;
            foreach (var h in e.hits.Take(limit))
            {
                i++;
                sb.Append(i).Append(". ").Append(h.title).Append('\n');
                sb.Append("   链接：").Append(h.url).Append('\n');
                if (h.snippet.Length > 0) sb.Append("   摘要：").Append(h.snippet).Append('\n');
                if (sources != null) sources.Add(new { title = h.title, url = h.url });
            }
            sb.Append("（以上是网络结果，可能过期或不准；奶块的具体数值仍以本地工具为准）");
            return sb.ToString();
        }

        // ==================== 取数（缓存 + 限速 + 双源）====================

        static Entry Query(string q, int limit)
        {
            lock (_lock)
            {
                Entry old;
                if (_cache.TryGetValue(q, out old) && (DateTime.Now - old.at).TotalSeconds < CacheSeconds)
                    return old;
            }

            // 两次外发之间至少隔 1.2 秒
            double wait = MinGapMs - (DateTime.Now - _lastAt).TotalMilliseconds;
            if (wait > 0) Thread.Sleep((int)Math.Min(wait, MinGapMs));
            _lastAt = DateTime.Now;

            var ent = new Entry();
            ent.at = DateTime.Now;

            // v0.30.1：游戏问题补「奶块」上下文，否则「建筑等级」会被搜成别的东西
            string sq = SearchText(q);
            ent.searched = sq;
            bool needBlock = sq != q;

            try
            {
                ent.hits = From360(sq, limit, needBlock);
                if (ent.hits.Count > 0) ent.source = "360 搜索";
            }
            catch (Exception ex) { ent.error = Short(ex); }

            if (ent.hits.Count == 0)
            {
                try
                {
                    var b = FromBing(sq, limit, needBlock);
                    if (b.Count > 0) { ent.hits = b; ent.source = "必应"; ent.error = ""; }
                }
                catch (Exception ex2) { if (ent.error.Length == 0) ent.error = Short(ex2); }
            }

            lock (_lock)
            {
                if (_cache.Count > 200) _cache.Clear();   // 防止长跑内存长大
                _cache[q] = ent;
            }
            return ent;
        }

        static string Short(Exception ex)
        {
            string m = ex.Message == null ? "" : ex.Message;
            if (m.IndexOf("超时", StringComparison.Ordinal) >= 0) return "连接超时";
            if (m.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0) return "连接超时";
            return m.Length > 40 ? m.Substring(0, 40) : m;
        }

        static void Log(string q, string source, int n)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(Store.DataDir, "web-search.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + source + "\t" + n + " 条\t" + q + "\r\n");
            }
            catch { Diag.Swallowed++; }
        }

        // ==================== 源一：360 搜索 ====================

        static readonly string[] GameWords =
        {
            "套装", "副本", "装备", "附魔", "宝石", "精灵", "技能", "建筑", "等级", "钻石", "材料", "掉落",
            "职业", "配方", "合成", "挖矿", "药水", "坐骑", "时装", "海拉", "世界", "家园", "领地",
            "任务", "声望", "刷怪", "伤害", "属性", "宠物", "公会", "竞技", "秘境", "强化", "箱子", "货架"
        };

        /// <summary>奶块相关的问题补上「奶块」再搜；和游戏无关的（天气/新闻）原样搜</summary>
        static string SearchText(string q)
        {
            if (q.IndexOf("奶块", StringComparison.Ordinal) >= 0) return q;
            foreach (var w in GameWords)
                if (q.IndexOf(w, StringComparison.Ordinal) >= 0) return "奶块 " + q;
            return q;
        }

        static List<Hit> From360(string q, int limit, bool needBlock)
        {
            string url = "https://www.so.com/s?q=" + Uri.EscapeDataString(q) + "&ie=utf-8";
            string html = Net.GetTextAs(url, 1024 * 1024, 8000, Ua);
            return ParseSo(html, q, limit, needBlock);
        }

        /// <summary>解析 360 结果页。结构变了不会崩，只是条数变 0</summary>
        static List<Hit> ParseSo(string html, string q, int limit, bool needBlock)
        {
            var list = new List<Hit>();
            if (string.IsNullOrEmpty(html)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // v0.30：必须按「结果条目容器」切段。整页 <h3> 还包含顶部导航和右侧热榜，
            // 那些也带 data-mdurl —— 之前就是被它们顶掉了真实结果。
            var boxes = Regex.Matches(html, "<li[^>]*class=\"res-list[^\"]*\"", RegexOptions.IgnoreCase);
            for (int k = 0; k < boxes.Count; k++)
            {
                int start = boxes[k].Index;
                int end = k + 1 < boxes.Count ? boxes[k + 1].Index : Math.Min(html.Length, start + 8000);
                if (end <= start) continue;
                string seg = html.Substring(start, end - start);

                var md = Regex.Match(seg, "<a\\s[^>]*\\bdata-mdurl=\"([^\"]+)\"", RegexOptions.Singleline);
                string url = md.Success ? md.Groups[1].Value : "";
                if (url.Length == 0) continue;                       // 图片/文库等没有真实地址
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;

                string host = HostOf(url);
                if (host.Length == 0 || host.IndexOf("so.com", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    host.IndexOf("360.com", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    host.IndexOf("360kan.com", StringComparison.OrdinalIgnoreCase) >= 0) continue;   // 站内导航/短视频票

                var h3 = Regex.Match(seg, "<h3[^>]*>(.*?)</h3>", RegexOptions.Singleline);
                string title = h3.Success ? Clean(h3.Groups[1].Value) : "";
                if (title.Length < 4) continue;
                if (title.IndexOf("换一换", StringComparison.Ordinal) >= 0) continue;
                if (seen.Contains(url)) continue;
                seen.Add(url);

                var h = new Hit();
                h.title = title;
                h.url = url;
                h.site = host;

                string sum = "";
                var m1 = Regex.Match(seg, "<span[^>]*class=\"res-list-summary\"[^>]*>(.*?)</span>", RegexOptions.Singleline);
                if (m1.Success) sum = m1.Groups[1].Value;
                else
                {
                    var m2 = Regex.Match(seg, "<p[^>]*class=\"res-desc[^\"]*\"[^>]*>(.*?)</p>", RegexOptions.Singleline);
                    if (m2.Success) sum = m2.Groups[1].Value;
                }
                h.snippet = Snip(sum);

                var d = Regex.Match(seg, "(\\d{4}年\\d{1,2}月\\d{1,2}日)");
                if (d.Success) h.date = d.Groups[1].Value;

                list.Add(h);
                if (list.Count >= MaxResults) break;
            }

            list = Relevance(list, q, needBlock, limit);
            return list;
        }

        // ==================== 源二：必应 RSS ====================

        static List<Hit> FromBing(string q, int limit, bool needBlock)
        {
            string url = "https://cn.bing.com/search?q=" + Uri.EscapeDataString(q) + "&format=rss&count=8";
            string xml = Net.GetTextAs(url, 512 * 1024, 6000, Ua);
            return ParseBing(xml, q, limit, needBlock);
        }

        static List<Hit> ParseBing(string xml, string q, int limit, bool needBlock)
        {
            var list = new List<Hit>();
            if (string.IsNullOrEmpty(xml)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var items = Regex.Matches(xml, "<item>(.*?)</item>", RegexOptions.Singleline);
            foreach (Match it in items)
            {
                string inner = it.Groups[1].Value;
                string url = TagText(inner, "link");
                string title = TagText(inner, "title");
                if (url.Length == 0 || title.Length < 4) continue;
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Contains(url)) continue;
                seen.Add(url);

                var h = new Hit();
                h.title = title;
                h.url = url;
                h.site = HostOf(url);
                h.snippet = Truncate(Clean(TagText(inner, "description")), MaxSnippet);
                h.date = BingDate(TagText(inner, "pubDate"));
                list.Add(h);
                if (list.Count >= MaxResults) break;
            }

            list = Relevance(list, q, needBlock, limit);
            return list;
        }

        /// <summary>pubDate 形如「周六, 28 11月 2026 16:24:00 GMT」→ 2026-11-28</summary>
        static string BingDate(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var m = Regex.Match(s, ",\\s*(\\d{1,2})\\s*(\\d{1,2}月)\\s*(\\d{4})");
            if (!m.Success) return "";
            int day, mon;
            if (!int.TryParse(m.Groups[1].Value, out day)) return "";
            if (!int.TryParse(m.Groups[2].Value.Replace("月", ""), out mon)) return "";
            if (mon < 1 || mon > 12) return "";
            return m.Groups[3].Value + "-" + (mon < 10 ? "0" : "") + mon + "-" + (day < 10 ? "0" : "") + day;
        }

        // ==================== 解析小工具 ====================

        /// <summary>
        /// 结果相关性：
        ///   - 检索词补过「奶块」时，结果必须提到奶块，否则一律丢掉（宁可说没搜到，也不拿 99.com 糊弄）；
        ///   - 用户自己问的就是奶块相关时，滤掉完全不提奶块的，但一条都没有就别硬滤。
        /// </summary>
        static List<Hit> Relevance(List<Hit> list, string q, bool needBlock, int limit)
        {
            if (needBlock)
            {
                list = list.Where(h => (h.title + " " + h.snippet).IndexOf("奶块", StringComparison.Ordinal) >= 0).ToList();
            }
            else if (q.IndexOf("奶块", StringComparison.Ordinal) >= 0 && list.Count > 0)
            {
                var kept = list.Where(h => (h.title + " " + h.snippet).IndexOf("奶块", StringComparison.Ordinal) >= 0).ToList();
                if (kept.Count > 0) list = kept;
            }
            return list.Take(limit > 0 ? limit : 5).ToList();
        }

        static string Normalize(string q)
        {
            q = (q ?? "").Trim();
            q = Regex.Replace(q, "\\s+", " ");
            if (q.Length > 60) q = q.Substring(0, 60);
            return q;
        }

        static string TagText(string s, string tag)
        {
            var m = Regex.Match(s, "<" + tag + "[^>]*>(.*?)</" + tag + ">", RegexOptions.Singleline);
            string v = m.Success ? m.Groups[1].Value : "";
            v = v.Replace("<![CDATA[", "").Replace("]]>", "");
            return Clean(v);
        }

        static string Snip(string s)
        {
            s = Clean(s);
            s = Regex.Replace(s, "^\\d{4}年\\d{1,2}月\\d{1,2}日\\s*[-–—]\\s*", "");
            s = Regex.Replace(s, "^(简介|详情|简介：)\\s*[:：]?\\s*", "");
            if (s.Length < 6) return "";        // 「简介：」这类没内容的别占一行
            return Truncate(s, MaxSnippet);
        }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            // 行内强调标签直接去掉：换成空格会把中文标题切碎（「奶块 毁灭 胸甲」）
            s = Regex.Replace(s, "</?(em|b|strong|i|font|span)\\b[^>]*>", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, "<[^>]*>", " ");
            s = HtmlDecode(s);
            s = Regex.Replace(s, "\\s+", " ");
            return s.Trim();
        }

        static string Truncate(string s, int n)
        {
            if (s == null) return "";
            if (s.Length <= n) return s;
            return s.Substring(0, n) + "…";
        }

        static string HtmlDecode(string s)
        {
            s = s.Replace("&nbsp;", " ").Replace("&lt;", "<").Replace("&gt;", ">")
                 .Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&apos;", "'");
            s = Regex.Replace(s, "&#(\\d{1,6});", delegate(Match m)
            {
                int n;
                if (int.TryParse(m.Groups[1].Value, out n) && n > 0 && n < 65536) return ((char)n).ToString();
                return m.Value;
            });
            return s.Replace("&amp;", "&");
        }

        static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return ""; }
        }

        // ==================== 自检（不联网，只喂样本）====================

        public static string SelfTest()
        {
            string html =
                "<li class=\"res-list\"><h3 class=\"res-title \" >\n" +
                "<a  href=\"https://www.so.com/link?m=xx\" data-mdurl=\"https://nkwiki.cc/a\" target=\"_blank\"><em>奶块</em>毁灭套攻略</a></h3>" +
                "<span class=\"g-c-gray\">2024年1月2日&nbsp;-&nbsp;</span>" +
                "<span class=\"res-list-summary\" data-result-summary>奶块毁灭套的合成材料与属性说明</span></li>" +
                "<li class=\"res-list\"><h3 class=\"res-title \" ><a data-mdurl=\"https://www.so.com/link?m=yy\">站内导航</a></h3></li>";

            string xml =
                "<?xml version=\"1.0\"?><rss><channel>" +
                "<item><title>奶块攻略站</title><link>https://nkwiki.cc/</link>" +
                "<description><![CDATA[副本攻略、装备图鉴]]></description>" +
                "<pubDate>周六, 28 11月 2026 16:24:00 GMT</pubDate></item>" +
                "<item><title>奶（汉语汉字）</title><link>https://baike.baidu.com/x</link><description>字典</description></item>" +
                "</channel></rss>";

            var s = ParseSo(html, "奶块毁灭套", 5, false);
            var b = ParseBing(xml, "奶块", 5, false);
            bool ok = s.Count == 1 && s[0].url == "https://nkwiki.cc/a" &&
                      s[0].title.IndexOf("毁灭套", StringComparison.Ordinal) >= 0 &&
                      s[0].snippet.IndexOf("合成材料", StringComparison.Ordinal) >= 0 &&
                      s[0].date == "2024年1月2日" &&
                      b.Count == 1 && b[0].url == "https://nkwiki.cc/" && b[0].date == "2026-11-28";
            return (ok ? "[OK]" : "[FAIL]") + " 360 解析 " + s.Count + " 条 / 必应解析 " + b.Count + " 条";
        }
    }
}
