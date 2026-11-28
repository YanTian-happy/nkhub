// NkHub · 58-capture-chat.cs（2026-11-29 从 50-capture.cs 拆出，逻辑未改）
// NkHub · 抓包引擎 Capture（原始套接字 → 箱子/货架/背包报文重建）

using System;
using System.Collections.Concurrent;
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
    public static partial class Capture
{
        // ---- 聊天抓包 ----
        static readonly Regex CtServer = new Regex(@"^<([^<>]{2,20})>$", RegexOptions.Compiled);

        /// <summary>扫描下行流里的聊天消息（消息头 A5 xx xx xx 08 07）</summary>
        /// <summary>已记录的服务器 IP → 名称映射（可在数据采集页手动补充）</summary>
        public static readonly Dictionary<string, string> ServerIpMap = new Dictionary<string, string>
        {
            { "118.196.12.190", "应许之地" }
        };

        static string GuessServerByIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return "";
            string nm;
            return ServerIpMap.TryGetValue(ip, out nm) ? nm : "";
        }
        /// <summary>当前连接的目标服务器名（用于聊天消息的服务器归属）</summary>
        public static string CurrentServerName = "";

        // v4.59：区服自动识别。聊天报文内层 f10 就是官方 zone_id（捕获器同款做法：
        // 它的诊断串是「[区服诊断] f10=%d → %s」，并自带 MapServerName / MapPlayerServer 两张表）。
        // 以前的注释「f1~f10 无 server」看错：f10=8 就是无尽之海，只是一直没拿来用。
        static readonly Dictionary<int, string> ZoneNames = new Dictionary<int, string>
        {
            { 1, "应许之地" }, { 2, "魔女小樱" }, { 3, "拉普达" },   { 4, "怨灵武士" },
            { 5, "阿努比斯" }, { 6, "生命之树" }, { 7, "遗忘之境" }, { 8, "无尽之海" },
            { 9, "缥缈之峰" }, { 10, "绽放之花" }, { 11, "铭心之界" }, { 12, "旷野之原" },
            { 13, "参天之林" }, { 14, "暗涌之泉" }, { 17, "轻云之月" }, { 18, "流风之雪" }
        };
        static readonly object _zoneLock = new object();

        /// <summary>v4.59：zone_id → 区服名；0 或未知返回空串</summary>
        public static string ZoneNameById(long id)
        {
            if (id <= 0 || id > 9999) return "";
            string nm;
            lock (_zoneLock) { return ZoneNames.TryGetValue((int)id, out nm) ? nm : ""; }
        }

        /// <summary>v4.59：serverlist_all 拉到内置表里没有的区服时补进来</summary>
        static void LearnZoneName(int id, string name)
        {
            if (id <= 0 || string.IsNullOrEmpty(name)) return;
            lock (_zoneLock) { if (!ZoneNames.ContainsKey(id)) ZoneNames[id] = name; }
        }

        /// <summary>v4.59：玩家 UID → 最近一次识别到的区服（f10 缺失时兜底）</summary>
        static readonly Dictionary<string, string> PlayerServer = new Dictionary<string, string>();

        static void RememberPlayerServer(string uid, string server)
        {
            if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(server)) return;
            lock (PlayerServer)
            {
                PlayerServer[uid] = server;
                if (PlayerServer.Count > 5000) PlayerServer.Clear();   // 有界，防止无限涨
            }
        }

        static string CachedPlayerServer(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return "";
            lock (PlayerServer)
            {
                string s;
                return PlayerServer.TryGetValue(uid, out s) ? s : "";
            }
        }

        /// <summary>v4.59：区服归属 = 报文 f10 → 该玩家上次识别 → 正文区服名 → 设置值 → 连接目标</summary>
        static string ResolveServer(string uid, long zoneId, string content)
        {
            string server = ZoneNameById(zoneId);
            if (server.Length > 0) { RememberPlayerServer(uid, server); return server; }
            server = CachedPlayerServer(uid);
            if (server.Length > 0) return server;
            if (!string.IsNullOrEmpty(content))
            {
                foreach (var s in ServerNames())
                    if (content.Contains(s)) return s;
            }
            server = (Capture.ServerName ?? "").Trim();
            if (server.Length > 0) return server;
            // v4.59：不再用连接 IP 兜底——IP 映射表把「无尽之海」判成「应许之地」过，
            // 宁可显示「未知」也不要给错区服。
            return "";
        }

        /// <summary>
        /// 频道编号 → 名称。
        /// 已逆向确认：f1=4 → 公屏。
        /// 其他值保留为「频道N」而不是猜成「附近」，方便后续识别私聊/队伍/公会。
        /// 抓到新值后可在 ChannelMap 里补上。
        /// </summary>
        static readonly Dictionary<int, string> ChannelMap = new Dictionary<int, string>
        {
            { 4, "公屏" },
            { 3, "附近" },
            { 5, "私聊" },
            { 6, "队伍" },
            { 7, "公会" }
        };

        static string ChannelName(int ch)
        {
            string nm;
            if (ChannelMap.TryGetValue(ch, out nm)) return nm;
            if (ch < 0) return "公屏";
            // 未知频道：记录原始编号，不猜测
            return "频道" + ch;
        }
        /// <summary>
        /// v4.03：XMPP 抓包。游戏用的是 Openfire（yworld.openfire.com），
        /// 聊天 stanza 是明文 &lt;message&gt;，附近/队伍等频道都从这里走。
        /// </summary>
        static void FeedXmpp(string key, byte[] payload)
        {
            XmppBuf xb;
            lock (XmppStreams)
            {
                if (!XmppStreams.TryGetValue(key, out xb)) { xb = new XmppBuf(); XmppStreams[key] = xb; }
            }
            lock (xb)
            {
                int old = xb.Buf.Length;
                if (old > 512 * 1024) xb.Buf = new byte[0];
                var nb = new byte[xb.Buf.Length + payload.Length];
                Buffer.BlockCopy(xb.Buf, 0, nb, 0, xb.Buf.Length);
                Buffer.BlockCopy(payload, 0, nb, xb.Buf.Length, payload.Length);
                xb.Buf = nb;

                string txt = Encoding.UTF8.GetString(xb.Buf);
                int scan = Math.Max(0, txt.Length - 200000);
                while (true)
                {
                    int a = txt.IndexOf("<message", scan, StringComparison.Ordinal);
                    if (a < 0) break;
                    int b = txt.IndexOf("</message>", a, StringComparison.Ordinal);
                    if (b < 0) break;
                    string stanza = txt.Substring(a, b - a + 10);
                    ParseXmppMessage(stanza);
                    scan = b + 10;
                }
                // 只保留尾部，防止无限增长
                if (xb.Buf.Length > 256 * 1024)
                {
                    var keep = new byte[64 * 1024];
                    Buffer.BlockCopy(xb.Buf, xb.Buf.Length - keep.Length, keep, 0, keep.Length);
                    xb.Buf = keep;
                }
            }
        }

        /// <summary>解析一条 XMPP message stanza</summary>
        static void ParseXmppMessage(string stanza)
        {
            try
            {
                string from = Attr(stanza, "from");
                string type = Attr(stanza, "type");
                var bm = System.Text.RegularExpressions.Regex.Match(stanza, "<body[^>]*>(.*?)</body>",
                    System.Text.RegularExpressions.RegexOptions.Singleline);
                if (!bm.Success) return;
                string body = bm.Groups[1].Value;
                body = body.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&")
                           .Replace("&quot;", "\"").Replace("&apos;", "'");
                string nick = from.Contains("/") ? from.Substring(from.IndexOf('/') + 1) : from;
                string uid = from.Contains("@") ? from.Substring(0, from.IndexOf('@')) : from;

                // 频道：先记录原始 type，等样本确认后再映射
                string channel = type == "chat" ? "私聊" : type == "groupchat" ? "队伍" : "附近";
                ChatEntry ce;
                lock (ChatLock)
                {
                    if (ChatDup(uid, channel, body)) return;
                    if (LiveChats.Count > 20000) LiveChats.RemoveAt(0);
                    ce = new ChatEntry
                    {
                        time = DateTime.Now,
                        channel = channel,
                        uid = uid,
                        nick = nick,
                        // v4.59：XMPP 附近没有 f10，用该玩家上次识别到的区服兜底
                        server = ResolveServer(uid, 0, body),
                        content = body.Trim()
                    };
                    LiveChats.Add(ce);
                }
                ChatRadar.Feed(ce);
                AddRawCandidate(-100, body, stanza.Length > 40 ? stanza.Substring(0, Math.Min(160, stanza.Length)) : stanza);
            }
            catch { Diag.Swallowed++; }
        }

        static string Attr(string s, string name)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s, name + "=['\"]([^'\"]*)['\"]");
            return m.Success ? m.Groups[1].Value : "";
        }

        static void ScanChat(StreamBuf sb, byte[] buf, int total)
        {
            int i = Math.Max(0, sb.ChatScanned - 4);
            while (i < total - 10)
            {
                // v4.04：聊天头是 A5 ?? 8B A7 + 顶层 protobuf。
                // 以前写死「08 07」（公屏的消息类型），附近是 08 01 → 全部被跳过。
                if (buf[i] != 0xA5 || buf[i + 2] != 0x8B || buf[i + 3] != 0xA7) { i++; continue; }

                // 消息体从 4 字节头之后开始
                int bodyStart = i + 4;
                int next = FindChatHeader(buf, bodyStart, total);
                int bodyEnd = (next > bodyStart) ? next : total;
                if (bodyEnd - bodyStart >= 4) ParseChatPayload(buf, bodyStart, bodyEnd);
                i = (next > bodyStart) ? next : total;
            }
            sb.ChatScanned = total;
        }

        static int FindChatHeader(byte[] b, int from, int end)
        {
            for (int i = Math.Max(0, from); i < end - 6; i++)
                if (b[i] == 0xA5 && b[i + 2] == 0x8B && b[i + 3] == 0xA7) return i;
            return -1;
        }

        /// <summary>从聊天 payload 精确解析：f2{f1=频道, f2{f2=正文}, f3=UID, f4=昵称}</summary>
        static void ParseChatPayload(byte[] b, int start, int end)
        {
            var top = ParseFields(b, start, end);
            byte[] inner = GetBytes(top, 2);
            if (inner == null)
            {
                try { AddRawCandidate(-2, "", Hex(b, Math.Min(end - start, 48))); } catch { Diag.Swallowed++; }
                return;
            }

            var ip = ParseFields(inner, 0, inner.Length);
            int ch = (int)GetInt(ip, 1, -1);
            // v4.02：把原始频道理出来，便于确认「附近」到底是哪个编号
            try
            {
                byte[] probe = GetBytes(ip, 2);
                string preview = "";
                if (probe != null)
                {
                    var sp0 = ParseFields(probe, 0, probe.Length);
                    var body0 = GetBytes(sp0, 2);
                    preview = body0 != null ? Utf8(body0) : "";
                }
                AddRawCandidate(ch, preview, Hex(b, Math.Min(end - start, 48)));
            }
            catch { Diag.Swallowed++; }
            byte[] sub = GetBytes(ip, 2);
            byte[] uidB = GetBytes(ip, 3);
            byte[] nickB = GetBytes(ip, 4);

            string content = "";
            if (sub != null)
            {
                var sp = ParseFields(sub, 0, sub.Length);
                byte[] body = GetBytes(sp, 2);
                if (body != null) content = Utf8(body);
                if (content.Length == 0)
                {
                    byte[] t0 = GetBytes(sp, 1);
                    if (t0 != null) content = Utf8(t0);
                }
            }

            // v4.05：只有正文为空时才退回启发式。
            // 以前「纯数字/纯英文」也会触发，结果 "1" 被替换成昵称。
            if (content.Trim().Length == 0)
            {
                var strs = new List<string>();
                CollectStrings(b, start, end, 0, strs);
                string best = "";
                foreach (var s in strs) if (HasChinese(s) && s.Length > best.Length) best = s;
                if (best.Length == 0) return;
                content = best;
            }

            string uid = uidB != null ? Utf8(uidB) : "";
            string nick = nickB != null ? Utf8(nickB) : "";
            // v4.59：区服就在报文里——内层 f10 = 官方 zone_id（见 ZoneNames）。
            // 公屏 f10 等于所在区服；附近是跨服频道，f10 是每个发言玩家各自的区服。
            long zoneId = GetInt(ip, 10, 0);
            string server = ResolveServer(uid, zoneId, content);

            // 频道：报文 f1 字段。已确认 ch=4 为公屏；
            // 其他值不再一律当成「附近」，保留真实编号便于后续识别私聊/队伍。
            string channel = ChannelName(ch);

            ChatEntry ce2;
            lock (ChatLock)
            {
                if (ChatDup(uid, channel, content)) return;
                if (LiveChats.Count > 20000) LiveChats.RemoveAt(0);
                ce2 = new ChatEntry
                {
                    time = DateTime.Now,
                    channel = channel,
                    uid = uid,
                    nick = nick,
                    server = server,
                    content = content.Trim()
                };
                LiveChats.Add(ce2);
            }
            ChatRadar.Feed(ce2);
        }

        /// <summary>v4.11：全服实时状态（官方 serverlist_all）</summary>
        public class SrvStat
        {
            public string name, zone, ip;
            public int port, online, status, zoneId;   // v4.25：zoneId 对应 nkg{N}.huya.com
        }

        public static List<SrvStat> ServerStats = new List<SrvStat>();
        public static string ServerStatsAt = "";
        static readonly object _srvStatLock = new object();

        public static void RefreshServerStats()
        {
            try
            {
                using (var wc = new System.Net.WebClient())
                {
                    wc.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                    wc.Encoding = Encoding.UTF8;
                    string json = wc.DownloadString("https://next.huya.com/serverlist_all");
                    var list = Store.Ser.Deserialize<List<Dictionary<string, object>>>(json);
                    var rows = new List<SrvStat>();
                    if (list != null)
                    {
                        foreach (var d in list)
                        {
                            var st = new SrvStat();
                            object v;
                            if (d.TryGetValue("name", out v)) st.name = Convert.ToString(v);
                            if (d.TryGetValue("zone", out v)) st.zone = Convert.ToString(v);
                            if (d.TryGetValue("game_server_ip", out v)) st.ip = Convert.ToString(v);
                            if (d.TryGetValue("game_server_port", out v)) st.port = Convert.ToInt32(v);
                            if (d.TryGetValue("online_num", out v)) st.online = Convert.ToInt32(v);
                            if (d.TryGetValue("status", out v)) st.status = Convert.ToInt32(v);
                            if (d.TryGetValue("zone_id", out v)) st.zoneId = Convert.ToInt32(v);
                            if (!string.IsNullOrEmpty(st.name) && st.name != "区服0") rows.Add(st);
                            LearnZoneName(st.zoneId, st.name);   // v4.59：官方表兜底补全区服名
                        }
                    }
                    rows.Sort((a, b) => b.online.CompareTo(a.online));
                    lock (_srvStatLock)
                    {
                        ServerStats = rows;
                        ServerStatsAt = DateTime.Now.ToString("HH:mm:ss");
                    }
                }
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>v4.11：给 Server 用的全服状态视图</summary>
        public static object ServerStatsView()
        {
            RefreshServerStats();
            List<SrvStat> rows;
            lock (_srvStatLock) rows = ServerStats.ToList();
            var known = new HashSet<string>(ServerNames());   // v4.11：只保留 12 个正式区服
            return new
            {
                ok = true,
                updated = ServerStatsAt,
                rows = rows.Where(x => known.Contains(x.name)).Select(x => new
                {
                    name = x.name,
                    zone = x.zone,
                    zoneId = x.zoneId,
                    online = x.online,
                    ip = x.ip,
                    port = x.port,
                    onlineFlag = x.online > 0
                }).ToList()
            };
        }

        /// <summary>v4.10：已采集的聊天（含历史），供「历史记录搜索」</summary>
        public static List<ChatEntry> ChatsSince()
        {
            var list = new List<ChatEntry>();
            try { list.AddRange(Store.Chats); } catch { Diag.Swallowed++; }
            try { lock (ChatLock) list.AddRange(LiveChats); } catch { Diag.Swallowed++; }
            return list.OrderByDescending(c => c.time).ToList();
        }

        /// <summary>v4.10：区服列表（供区服状态面板）</summary>
        public static List<string> ServerNamesList()
        {
            var l = ServerNames().ToList();
            l.Sort(StringComparer.Ordinal);
            return l;
        }

        static HashSet<string> _srvNames;
        static HashSet<string> ServerNames()
        {
            if (_srvNames != null) return _srvNames;
            // v4.59：补全官方 16 个正式区服（与 ZoneNames 的 zone_id 表一致）
            var set = new HashSet<string> {
                "应许之地","魔女小樱","拉普达","怨灵武士","阿努比斯","生命之树","遗忘之境","无尽之海",
                "缥缈之峰","绽放之花","铭心之界","旷野之原","参天之林","暗涌之泉","轻云之月","流风之雪"
            };
            // v4.11：不再把占位名「区服0」当成真实区服
            try
            {
                foreach (var c in Store.Chats)
                    if (!string.IsNullOrEmpty(c.server) && c.server != "区服0") set.Add(c.server);
            }
            catch { Diag.Swallowed++; }
            _srvNames = set;
            return set;
        }
        static Dictionary<int, List<object>> ParseFields(byte[] b, int start, int end)
        {
            var res = new Dictionary<int, List<object>>();
            int i = start;
            // v4.59：原来写 i < end-2，末尾只剩 2 字节的字段（比如区服 f10）永远读不到。
            // protobuf 最小字段是 tag+1 字节，所以允许 i = end-2。
            while (i < end - 1)
            {
                byte tag = b[i];
                int f = tag >> 3, wt = tag & 7;
                if (f == 0 || f > 200) { i++; continue; }
                if (wt == 0)
                {
                    long v; int p = i + 1;
                    if (!ReadVarint(b, ref p, end, out v)) break;
                    Add(res, f, v); i = p;
                }
                else if (wt == 2)
                {
                    long L; int p = i + 1;
                    if (!ReadVarint(b, ref p, end, out L) || L < 0 || p + L > end) break;
                    var seg = new byte[(int)L];
                    Buffer.BlockCopy(b, p, seg, 0, (int)L);
                    Add(res, f, seg);
                    i = p + (int)L;
                }
                else if (wt == 5) i += 5;
                else if (wt == 1) i += 9;
                else break;
            }
            return res;
        }

        static void Add(Dictionary<int, List<object>> d, int f, object v)
        {
            List<object> list;
            if (!d.TryGetValue(f, out list)) { list = new List<object>(); d[f] = list; }
            list.Add(v);
        }

        static byte[] GetBytes(Dictionary<int, List<object>> d, int f)
        {
            List<object> l;
            if (!d.TryGetValue(f, out l) || l.Count == 0) return null;
            return l[0] as byte[];
        }

        static long GetInt(Dictionary<int, List<object>> d, int f, long def)
        {
            List<object> l;
            if (!d.TryGetValue(f, out l) || l.Count == 0) return def;
            var v = l[0];
            return (v is long) ? (long)v : def;
        }

        static string Utf8(byte[] b)
        {
            try { return new UTF8Encoding(false, true).GetString(b).Trim(); }
            catch { return ""; }
        }

        static void CollectStrings(byte[] b, int start, int end, int depth, List<string> outp)
        {
            if (depth > 3) return;
            int i = start;
            while (i < end - 2)
            {
                byte tag = b[i];
                int f = tag >> 3, wt = tag & 7;
                if (f == 0 || f > 60) { i++; continue; }
                if (wt == 0)
                {
                    long v; int p = i + 1;
                    if (!ReadVarint(b, ref p, end, out v)) return;
                    i = p;
                }
                else if (wt == 2)
                {
                    long L; int p = i + 1;
                    if (!ReadVarint(b, ref p, end, out L) || L < 0) return;
                    if (p + L > end) return;
                    int segEnd = p + (int)L;
                    string s = TryUtf8(b, p, (int)L);
                    if (s != null) { outp.Add(s); i = segEnd; continue; }
                    CollectStrings(b, p, segEnd, depth + 1, outp);
                    i = segEnd;
                }
                else if (wt == 5) { i += 5; }
                else if (wt == 1) { i += 9; }
                else return;
            }
        }

        static string TryUtf8(byte[] b, int off, int len)
        {
            if (len <= 0 || len > 400) return null;
            try
            {
                string s = new UTF8Encoding(false, true).GetString(b, off, len);
                if (s.Length == 0) return null;
                int printable = s.Count(c => !char.IsControl(c));
                if (printable != s.Length) return null;
                if (!HasChinese(s) && !(s.Length >= 4 && s.All(char.IsDigit))) return null;
                return s;
            }
            catch { return null; }
        }

        static bool HasChinese(string s)
        {
            foreach (char c in s) if (c >= 0x4E00 && c <= 0x9FFF) return true;
            return false;
        }

        public static object LiveChatsJson(string q, int limit, string channel, string server)
        {
            List<ChatEntry> snap;
            lock (ChatLock) snap = LiveChats.ToList();
            var qy = snap.AsEnumerable();
            if (!string.IsNullOrEmpty(q))
                qy = qy.Where(c => c.content.Contains(q) || c.nick.Contains(q) || c.uid.Contains(q));
            // v0.14.0：应用内采集原来不支持频道/区服筛选，选了「附近」还是全量
            if (!string.IsNullOrEmpty(channel) && channel != "all")
                qy = qy.Where(c => c.channel == channel);
            if (!string.IsNullOrEmpty(server) && server != "all")
                qy = qy.Where(c => c.server == server);
            var list = qy.Reverse().Take(limit).ToList();
            return new
            {
                total = snap.Count,
                filtered = qy.Count(),
                uniq = qy.Select(c => c.uid).Where(x => x.Length > 0).Distinct().Count(),
                servers = qy.Select(c => c.server).Where(x => x.Length > 0).Distinct().Count(),
                counts = new
                {
                    pub = snap.Count(c => c.channel == "公屏"),
                    near = snap.Count(c => c.channel == "附近")
                },
                rows = list.Select(c => new
                {
                    t = c.time.ToString("MM-dd HH:mm:ss"),
                    ch = c.channel,
                    nick = c.nick,
                    uid = c.uid,
                    server = (c.server == "区服0" ? "" : c.server),
                    content = c.content
                }).ToList()
            };
        }

        /// <summary>取实时抓包聊天的快照（供 ChatTail 合并用）</summary>
        public static List<ChatEntry> LiveChatsSnapshot()
        {
            lock (ChatLock) return LiveChats.ToList();
        }
}
}
