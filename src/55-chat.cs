// NkHub · 聊天日志实时跟踪 ChatTail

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
using System.Threading.Tasks;
using System.Runtime.InteropServices;
#if !NET8_0_OR_GREATER
// .NET 8 没有 System.Web.Script.Serialization；用 src\JsonCompat.cs 里的替身
using System.Web.Script.Serialization;
#endif
using System.Windows.Forms;
using System.Security.Cryptography;

namespace NkHub
{

    // ==================== 聊天日志实时跟踪 ====================
    /// <summary>增量跟踪「奶块消息捕获器」输出的 txt，实时解析成消息流</summary>
    public static class ChatTail
    {
        static readonly object Lock = new object();
        static readonly Dictionary<string, long> Offsets = new Dictionary<string, long>();
        static readonly HashSet<string> Seen = new HashSet<string>();
        public static readonly List<ChatEntry> Entries = new List<ChatEntry>();
        static readonly Regex LineRx = new Regex(
            @"^\[(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\]\s+「(\d+)」(.+?)\s+<([^>]+)>:\s?(.*)$",
            RegexOptions.Compiled);

        public static string Poll(string dir, out int added)
        {
            added = 0;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return "目录不存在";
            int files = 0;
            var newly = new List<ChatEntry>();
            lock (Lock)
            {
                foreach (var f in Directory.GetFiles(dir, "*.txt", SearchOption.AllDirectories))
                {
                    files++;
                    string ch = Path.GetFileNameWithoutExtension(f).Contains("公屏") ? "公屏"
                              : Path.GetFileNameWithoutExtension(f).Contains("附近") ? "附近" : "其他";
                    long off;
                    if (!Offsets.TryGetValue(f, out off)) off = 0;
                    try
                    {
                        using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            if (fs.Length <= off) { Offsets[f] = fs.Length; continue; }
                            fs.Seek(off, SeekOrigin.Begin);
                            using (var sr = new StreamReader(fs, Encoding.UTF8))
                            {
                                string line;
                                while ((line = sr.ReadLine()) != null)
                                {
                                    if (line.Length == 0) continue;
                                    var m = LineRx.Match(line);
                                    DateTime t;
                                    if (!m.Success || !DateTime.TryParse(m.Groups[1].Value, out t)) continue;
                                    string uid = m.Groups[2].Value;
                                    string content = m.Groups[5].Value;
                                    string key = uid + "|" + content + "|" + m.Groups[1].Value;
                                    if (!Seen.Add(key)) continue;
                                    var entry = new ChatEntry
                                    {
                                        time = t,
                                        channel = ch,
                                        uid = uid,
                                        nick = m.Groups[3].Value.Trim(),
                                        server = m.Groups[4].Value,
                                        content = content
                                    };
                                    Entries.Add(entry);
                                    newly.Add(entry);
                                    added++;
                                }
                                Offsets[f] = fs.Position;
                            }
                        }
                    }
                    catch { /* 文件被占用等情况跳过 */ }
                }
                if (Entries.Count > 60000) Entries.RemoveRange(0, Entries.Count - 60000);
            }
            // v0.27：喂给聊天雷达（放在锁外，避免托盘/推送拖慢日志解析）
            for (int i = 0; i < newly.Count; i++) ChatRadar.Feed(newly[i]);
            return string.Format("{0} 个文件 · 新增 {1} 条 · 累计 {2} 条", files, added, Entries.Count);
        }

        public static object Json(string q, string channel, int limit)
        {
            return Json(q, channel, null, limit);
        }

        public static object Json(string q, string channel, string server, int limit)
        {
            List<ChatEntry> snap;
            lock (Lock) snap = Entries.ToList();

            // 合并实时抓包的聊天：抓到的消息不该因为数据源不同而看不到
            try
            {
                var live = Capture.LiveChatsSnapshot();
                if (live != null && live.Count > 0)
                {
                    var seen = new HashSet<string>();
                    foreach (var c in snap)
                        seen.Add(c.time.ToString("MMddHHmmss") + "|" + c.uid + "|" + c.content);
                    bool merged = false;
                    foreach (var c in live)
                    {
                        string k = c.time.ToString("MMddHHmmss") + "|" + c.uid + "|" + c.content;
                        if (seen.Add(k)) { snap.Add(c); merged = true; }
                    }
                    if (merged) snap.Sort((a, b) => a.time.CompareTo(b.time));
                }
            }
            catch { Diag.Swallowed++; }

            var qy = snap.AsEnumerable();
            if (!string.IsNullOrEmpty(channel) && channel != "all")
            {
                if (channel == "私聊")
                    qy = qy.Where(c => c.channel == "私聊" || c.channel == "队伍" || c.channel == "公会");
                else
                    qy = qy.Where(c => c.channel == channel);
            }
            if (!string.IsNullOrEmpty(server) && server != "all")
                qy = qy.Where(c => c.server == server);
            if (!string.IsNullOrEmpty(q))
                qy = qy.Where(c => c.content.Contains(q) || c.nick.Contains(q) || c.uid.Contains(q));

            var list = qy.Reverse().Take(limit).ToList();

            // 服务器分布（全量，不受当前筛选影响，供下拉框使用）
            var serverList = snap
                .Where(c => !string.IsNullOrEmpty(c.server) && c.server != "区服0")
                .GroupBy(c => c.server)
                .Select(g => new { name = g.Key, count = g.Count() })
                .OrderByDescending(x => x.count)
                .ToList();

            // 频道分布
            var chAns = new Dictionary<string, int>();
            foreach (var c in snap)
            {
                int n;
                chAns.TryGetValue(c.channel, out n);
                chAns[c.channel] = n + 1;
            }

            return new
            {
                total = snap.Count,
                filtered = qy.Count(),
                uniq = qy.Select(c => c.uid).Distinct().Count(),
                servers = serverList.Count,
                serverList = serverList,
                channels = chAns,
                counts = new
                {
                    pub = snap.Count(c => c.channel == "公屏"),
                    near = snap.Count(c => c.channel == "附近"),
                    priv = snap.Count(c => c.channel == "私聊" || c.channel == "队伍" || c.channel == "公会")
                },
                rows = list.Select(c => new
                {
                    t = c.time.ToString("MM-dd HH:mm:ss"),
                    ch = c.channel,
                    nick = c.nick,
                    uid = c.uid,
                    server = c.server,
                    content = c.content
                }).ToList()
            };
        }

    }

    // ==================== v0.27：聊天雷达 ====================
    /// <summary>雷达规则：关键词 / 正则 / 玩家（昵称或 UID）。命中后托盘气泡 + 提示音，可选语音与手机推送。</summary>
    public class RadarRule
    {
        public string id = "";
        public string kind = "kw";      // kw / re / player
        public string pattern = "";
        public string note = "";
        public bool enabled = true;
        public bool sound = true;
        public bool voice = false;
        public bool push = false;
        public int cooldown = 30;       // 秒
    }

    /// <summary>radar.json 落盘结构（只存规则和推送主题，命中记录不落盘）。</summary>
    public class RadarFile
    {
        public int version = 1;
        public string topic = "";       // ntfy 主题；空 = 不推送
        public List<RadarRule> rules = new List<RadarRule>();
    }

    /// <summary>一条命中记录（内存里只留最近 100 条）。</summary>
    public class RadarHit
    {
        public long seq;
        public string t = "";
        public string rule = "";
        public string pattern = "";
        public string channel = "";
        public string nick = "";
        public string uid = "";
        public string server = "";
        public string content = "";
        public string actions = "";
    }

    public static class ChatRadar
    {
        static readonly object Sync = new object();
        static RadarFile _file;
        static bool _loaded;
        static readonly List<RadarHit> _hits = new List<RadarHit>();
        static readonly Dictionary<string, DateTime> _lastFire = new Dictionary<string, DateTime>();
        static readonly Dictionary<string, int> _counts = new Dictionary<string, int>();
        static readonly Dictionary<string, Regex> _regex = new Dictionary<string, Regex>();
        static long _seq;
        static long _total;

        /// <summary>托盘气泡回调，由主窗口注入（没注入时只响不弹）。</summary>
        public static Action<string, string> Tray;

        [DllImport("user32.dll")]
        static extern bool MessageBeep(uint uType);

        static string FilePath()
        {
            try
            {
                if (string.IsNullOrEmpty(Store.DataDir)) return "";
                return System.IO.Path.Combine(Store.DataDir, "radar.json");
            }
            catch { return ""; }
        }

        static void EnsureLoaded()
        {
            if (_loaded) return;
            lock (Sync)
            {
                if (_loaded) return;
                _loaded = true;
                RadarFile f = null;
                try
                {
                    string p = FilePath();
                    if (!string.IsNullOrEmpty(p) && System.IO.File.Exists(p))
                        f = Store.ReadJsonSafe<RadarFile>(p);
                }
                catch { Diag.Swallowed++; }
                _file = Sanitize(f);
            }
        }

        static RadarFile Sanitize(RadarFile f)
        {
            var nf = new RadarFile();
            if (f == null) return nf;
            nf.topic = CleanTopic(f.topic);
            if (f.rules == null) return nf;
            int i = 0;
            foreach (var r in f.rules)
            {
                if (r == null) continue;
                var nr = new RadarRule();
                nr.id = string.IsNullOrEmpty(r.id) ? ("r" + (++i)) : r.id;
                nr.kind = (r.kind == "re" || r.kind == "player") ? r.kind : "kw";
                nr.pattern = (r.pattern ?? "").Trim();
                if (nr.pattern.Length == 0) continue;
                if (nr.pattern.Length > 120) nr.pattern = nr.pattern.Substring(0, 120);
                nr.note = (r.note ?? "").Trim();
                if (nr.note.Length > 40) nr.note = nr.note.Substring(0, 40);
                nr.enabled = r.enabled;
                nr.sound = r.sound;
                nr.voice = r.voice;
                nr.push = r.push;
                nr.cooldown = r.cooldown < 3 ? 3 : (r.cooldown > 3600 ? 3600 : r.cooldown);
                nf.rules.Add(nr);
                if (nf.rules.Count >= 40) break;
            }
            return nf;
        }

        /// <summary>ntfy 主题只允许 ASCII 字母数字和 - _，避免拼出非法 URL。</summary>
        static string CleanTopic(string s)
        {
            s = (s ?? "").Trim();
            var sb = new StringBuilder();
            foreach (char ch in s)
            {
                bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')
                          || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_';
                if (ok) sb.Append(ch);
                if (sb.Length >= 64) break;
            }
            return sb.ToString();
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return Convert.ToString(v);
            return "";
        }

        static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                try { return Convert.ToBoolean(v); } catch { return def; }
            }
            return def;
        }

        static int Int(Dictionary<string, object> d, string k, int def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                try { return Convert.ToInt32(v); } catch { return def; }
            }
            return def;
        }

        static bool RegexOk(string p)
        {
            try { new Regex(p); return true; } catch { return false; }
        }

        /// <summary>保存规则（整份替换）。返回给界面的提示文本。</summary>
        public static string Save(Dictionary<string, object> d)
        {
            EnsureLoaded();
            var nf = new RadarFile();
            nf.topic = CleanTopic(Str(d, "topic"));
            int bad = 0, idx = 0;
            object arr;
            if (d != null && d.TryGetValue("rules", out arr) && arr != null)
            {
                var list = Store.Ser.ConvertToType<List<object>>(arr);
                if (list != null)
                {
                    foreach (var o in list)
                    {
                        var dd = o as Dictionary<string, object>;
                        if (dd == null) continue;
                        var r = new RadarRule();
                        r.id = Str(dd, "id");
                        if (r.id.Length == 0) r.id = "r" + (++idx);
                        string kind = Str(dd, "kind");
                        r.kind = (kind == "re" || kind == "player") ? kind : "kw";
                        r.pattern = Str(dd, "pattern").Trim();
                        if (r.pattern.Length == 0) continue;
                        if (r.pattern.Length > 120) r.pattern = r.pattern.Substring(0, 120);
                        if (r.kind == "re" && !RegexOk(r.pattern)) { bad++; continue; }
                        r.note = Str(dd, "note").Trim();
                        if (r.note.Length > 40) r.note = r.note.Substring(0, 40);
                        r.enabled = Bool(dd, "enabled", true);
                        r.sound = Bool(dd, "sound", true);
                        r.voice = Bool(dd, "voice", false);
                        r.push = Bool(dd, "push", false);
                        r.cooldown = Int(dd, "cooldown", 30);
                        nf.rules.Add(r);
                        if (nf.rules.Count >= 40) break;
                    }
                }
            }
            RadarFile clean = Sanitize(nf);
            string p = FilePath();
            if (!string.IsNullOrEmpty(p)) Store.AtomicWrite(p, Store.Ser.Serialize(clean));
            lock (Sync) { _file = clean; _regex.Clear(); }
            string msg = "已保存 " + clean.rules.Count + " 条规则";
            if (bad > 0) msg += "（" + bad + " 条正则无效，已跳过）";
            return msg;
        }

        static bool Match(RadarRule r, string content, string nick, string uid)
        {
            if (r == null || string.IsNullOrEmpty(r.pattern)) return false;
            if (r.kind == "player")
                return (nick ?? "").IndexOf(r.pattern, StringComparison.OrdinalIgnoreCase) >= 0
                    || (uid ?? "").IndexOf(r.pattern, StringComparison.OrdinalIgnoreCase) >= 0;
            if (r.kind == "re")
            {
                Regex re;
                lock (Sync)
                {
                    if (!_regex.TryGetValue(r.pattern, out re))
                    {
                        try { re = new Regex(r.pattern, RegexOptions.Compiled); } catch { re = null; }
                        _regex[r.pattern] = re;
                    }
                }
                if (re == null) return false;
                try { return re.IsMatch(content ?? ""); } catch { return false; }
            }
            return (content ?? "").IndexOf(r.pattern, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>收到一条聊天就喂进来（抓包的公屏/私聊 和 日志跟踪 都会调）。</summary>
        public static void Feed(ChatEntry c)
        {
            if (c == null || string.IsNullOrEmpty(c.content)) return;
            EnsureLoaded();
            List<RadarRule> rules;
            lock (Sync) rules = _file.rules;
            if (rules == null || rules.Count == 0) return;
            for (int i = 0; i < rules.Count; i++)
            {
                RadarRule r = rules[i];
                if (r == null || !r.enabled) continue;
                if (!Match(r, c.content, c.nick, c.uid)) continue;
                Fire(r, c);
            }
        }

        static void Fire(RadarRule r, ChatEntry c)
        {
            DateTime now = DateTime.Now;
            string topic = "";
            lock (Sync)
            {
                DateTime last;
                if (_lastFire.TryGetValue(r.id, out last) && (now - last).TotalSeconds < r.cooldown) return;
                _lastFire[r.id] = now;
                if (_lastFire.Count > 400) _lastFire.Clear();
                int n;
                _counts.TryGetValue(r.id, out n);
                _counts[r.id] = n + 1;
                _total++;
                var hit = new RadarHit();
                hit.seq = ++_seq;
                hit.t = now.ToString("HH:mm:ss");
                hit.rule = r.id;
                hit.pattern = r.pattern;
                hit.channel = c.channel ?? "";
                hit.nick = c.nick ?? "";
                hit.uid = c.uid ?? "";
                hit.server = c.server ?? "";
                hit.content = c.content ?? "";
                var acts = new List<string>();
                acts.Add("托盘");
                if (r.sound) acts.Add("声音");
                if (r.voice) acts.Add("语音");
                if (_file != null) topic = _file.topic;
                if (r.push && !string.IsNullOrEmpty(topic)) acts.Add("推送");
                hit.actions = string.Join("/", acts.ToArray());
                _hits.Add(hit);
                if (_hits.Count > 100) _hits.RemoveAt(0);
            }

            string title = "聊天雷达 · " + (string.IsNullOrEmpty(r.note) ? r.pattern : r.note);
            string text = (string.IsNullOrEmpty(c.channel) ? "" : c.channel + " ") + (c.nick ?? "") + "：" + Clip(c.content, 90);
            var tray = Tray;
            if (tray != null) { try { tray(title, text); } catch { Diag.Swallowed++; } }
            if (r.sound) { try { MessageBeep(0x00000040); } catch { Diag.Swallowed++; } }
            if (r.push && !string.IsNullOrEmpty(topic))
            {
                string tp = topic, t2 = title, m2 = text;
                Task.Run(delegate { PushNtfy(tp, t2, m2); });
            }
            if (r.voice)
            {
                string say = (string.IsNullOrEmpty(r.note) ? r.pattern : r.note) + "，" + (c.nick ?? "") + "：" + Clip(c.content, 60);
                Task.Run(delegate { Speak(say); });
            }
        }

        static void PushNtfy(string topic, string title, string msg)
        {
            try
            {
                var payload = new Dictionary<string, object>();
                payload["topic"] = topic;
                payload["title"] = title;
                payload["message"] = msg;
                payload["tags"] = new string[] { "bell" };
                payload["priority"] = 4;
                Net.PostJson("https://ntfy.sh", Store.Ser.Serialize(payload), 8000);
            }
            catch { Diag.Swallowed++; }
        }

        static void Speak(string text)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (t == null) return;
                object v = Activator.CreateInstance(t);
                if (v == null) return;
                t.InvokeMember("Speak", BindingFlags.InvokeMethod, null, v, new object[] { text, 0 });
            }
            catch { Diag.Swallowed++; }
        }

        static string Clip(string s, int n)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        /// <summary>给界面的快照：规则 + 主题 + 新命中（seq &gt; after）。</summary>
        public static object Json(long after)
        {
            EnsureLoaded();
            lock (Sync)
            {
                var rules = new List<RadarRule>();
                if (_file != null && _file.rules != null) rules.AddRange(_file.rules);
                var hits = new List<RadarHit>();
                foreach (var h in _hits) if (h.seq > after) hits.Add(h);
                var stats = new List<object>();
                foreach (var kv in _counts) stats.Add(new { id = kv.Key, n = kv.Value });
                return new
                {
                    ok = true,
                    seq = _seq,
                    total = _total,
                    topic = _file == null ? "" : _file.topic,
                    rules = rules,
                    hits = hits,
                    stats = stats
                };
            }
        }

        public static void Clear()
        {
            lock (Sync)
            {
                _hits.Clear();
                _counts.Clear();
                _lastFire.Clear();
                _total = 0;
            }
        }

        /// <summary>自检用：只验证匹配逻辑，不碰托盘/声音/推送。</summary>
        public static string SelfCheck()
        {
            int ok = 0, bad = 0;
            var kw = new RadarRule();
            kw.kind = "kw"; kw.pattern = "唤潮奶3";
            if (Match(kw, "收 唤潮奶3 30钻", "", "")) ok++; else bad++;
            if (!Match(kw, "出 唤潮奶4", "", "")) ok++; else bad++;

            var pl = new RadarRule();
            pl.kind = "player"; pl.pattern = "老王";
            if (Match(pl, "随便说说", "老王", "123")) ok++; else bad++;
            if (!Match(pl, "随便说说", "小李", "456")) ok++; else bad++;

            var re = new RadarRule();
            re.kind = "re"; re.pattern = "\\d+钻";
            if (Match(re, "30钻收", "", "")) ok++; else bad++;
            if (!Match(re, "30块收", "", "")) ok++; else bad++;

            if (!RegexOk("[")) ok++; else bad++;
            if (RegexOk("\\d+")) ok++; else bad++;

            return "radar-match: " + ok + " OK / " + bad + " FAIL";
        }

        /// <summary>用一条假消息把规则跑一遍，验证托盘/声音/语音（不受冷却限制）。</summary>
        public static string Test(string ruleId)
        {
            EnsureLoaded();
            var c = new ChatEntry();
            c.time = DateTime.Now;
            c.channel = "公屏";
            c.uid = "100000";
            c.nick = "雷达测试";
            c.server = "本机";
            c.content = "雷达测试：收 唤潮奶3 30钻，出 唤潮奶3 25钻";
            int hit = 0;
            List<RadarRule> rules;
            lock (Sync) rules = _file.rules == null ? new List<RadarRule>() : new List<RadarRule>(_file.rules);
            foreach (var r in rules)
            {
                if (!string.IsNullOrEmpty(ruleId) && r.id != ruleId) continue;
                if (!Match(r, c.content, c.nick, c.uid)) continue;
                lock (Sync) { _lastFire.Remove(r.id); }
                Fire(r, c);
                hit++;
            }
            if (hit == 0)
            {
                var demo = new RadarRule();
                demo.id = "test";
                demo.kind = "kw";
                demo.pattern = "雷达测试";
                demo.note = "测试";
                demo.sound = true;
                lock (Sync) { _lastFire.Remove("test"); }
                Fire(demo, c);
                return "没有规则命中测试消息，已用内置示例触发一次（托盘 + 声音）";
            }
            return "已触发 " + hit + " 条规则";
        }
    }
}
