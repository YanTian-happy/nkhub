// NkHub · 56-capture-persist.cs（2026-11-29 从 50-capture.cs 拆出，逻辑未改）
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
        // ---- 持久化 ----
        static string _storePath = "";
        static volatile bool _dirty;

        public static void InitStorage(string baseDir)
        {
            string dir = Store.DataDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            _storePath = Path.Combine(dir, "captured.json");
            Load();
        }

        static void Load()
        {
            try
            {
                if (_storePath.Length == 0) return;
                var d = Store.ReadJsonSafe<Dictionary<string, object>>(_storePath);
                if (d == null) return;
                object arr;
                if (!d.TryGetValue("containers", out arr)) return;
                var list = arr as System.Collections.IEnumerable;
                if (list == null) return;
                int n = 0;
                foreach (var o in list)
                {
                    var m = o as Dictionary<string, object>;
                    if (m == null) continue;
                    var cc = new CapturedChest
                    {
                        Sig = Str(m, "key"),
                        Name = Str(m, "name"),
                        cx = Int(m, "x"), cy = Int(m, "y"), cz = Int(m, "z"),
                        CoordHits = Int(m, "hits"),
                        HasCoord = Str(m, "hasCoord") == "True",
                        Capacity = Int(m, "cap")     // v0.23.02：老数据没有就是 0
                    };
                    // 老数据没有 hasCoord 字段：坐标非 0 就当成有效，避免升级后全显示「未知」
                    if (!cc.HasCoord && (cc.cx != 0 || cc.cy != 0 || cc.cz != 0)) cc.HasCoord = true;
                    DateTime dt;
                    if (DateTime.TryParse(Str(m, "first"), out dt)) cc.First = dt;
                    if (DateTime.TryParse(Str(m, "last"), out dt)) cc.Last = dt;
                    object do2;
                    if (m.TryGetValue("dur", out do2) && do2 is System.Collections.IEnumerable)
                    {
                        foreach (var di in (System.Collections.IEnumerable)do2)
                        {
                            var dm = di as Dictionary<string, object>;
                            if (dm == null) continue;
                            int dv = Int(dm, "val");
                            if (dv > 0) cc.Dur[Int(dm, "slot")] = dv;
                        }
                    }
                    object eo2;
                    if (m.TryGetValue("ench", out eo2) && eo2 is System.Collections.IEnumerable)
                    {
                        foreach (var ei in (System.Collections.IEnumerable)eo2)
                        {
                            var em = ei as Dictionary<string, object>;
                            if (em == null) continue;
                            string ev = Str(em, "val");
                            if (!string.IsNullOrEmpty(ev)) cc.Ench[Int(em, "slot")] = ev;
                        }
                    }
                    object go2;
                    if (m.TryGetValue("gems", out go2) && go2 is System.Collections.IEnumerable)
                    {
                        foreach (var gi in (System.Collections.IEnumerable)go2)
                        {
                            var gm = gi as Dictionary<string, object>;
                            if (gm == null) continue;
                            string gv = Str(gm, "val");
                            if (!string.IsNullOrEmpty(gv)) cc.Gems[Int(gm, "slot")] = gv;
                        }
                    }
                    object eo;
                    if (m.TryGetValue("elf", out eo) && eo is System.Collections.IEnumerable)
                    {
                        foreach (var ei in (System.Collections.IEnumerable)eo)
                        {
                            var em = ei as Dictionary<string, object>;
                            if (em == null) continue;
                            string eval = Str(em, "val");
                            if (!string.IsNullOrEmpty(eval)) cc.Elf[Int(em, "slot")] = eval;
                        }
                    }
                    object so;
                    if (m.TryGetValue("slots", out so) && so is System.Collections.IEnumerable)
                    {
                        foreach (var si in (System.Collections.IEnumerable)so)
                        {
                            var sm = si as Dictionary<string, object>;
                            if (sm == null) continue;
                            int slot = Int(sm, "slot");
                            cc.Slots[slot] = new[] { Str(sm, "id"), Int(sm, "count").ToString() };
                        }
                    }
                    if (cc.Sig.Length > 0 && cc.Slots.Count > 0) { Chests[cc.Sig] = cc; n++; }
                }
                Status = n > 0 ? ("已载入 " + n + " 个历史箱子") : Status;
            }
            catch { /* 损坏则忽略 */ }
        }

        static string Str(Dictionary<string, object> m, string k)
        {
            object v; return (m.TryGetValue(k, out v) && v != null) ? Convert.ToString(v) : "";
        }
        static int Int(Dictionary<string, object> m, string k)
        {
            object v; if (!m.TryGetValue(k, out v) || v == null) return 0;
            int x; int.TryParse(Convert.ToString(v), out x); return x;
        }

        public static void Save(bool force = false)
        {
            if (_storePath.Length == 0) return;
            if (!_dirty && !force) return;
            try
            {
                List<object> list;
                lock (Lock)
                {
                    list = Chests.Values.Select(c => (object)new
                    {
                        key = c.Sig,
                        name = c.Name,
                        x = c.cx, y = c.cy, z = c.cz,
                        hasCoord = c.HasCoord,
                        cap = c.Capacity,          // v0.23.02：容器容量（150/30/0）
                        first = c.First.ToString("o"),
                        last = c.Last.ToString("o"),
                        hits = c.CoordHits,
                        slots = c.Slots.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, id = k.Value[0], count = long.Parse(k.Value[1]) })
                                 .ToList(),
                        // v0.10.08：附魔/宝石信息也要落盘，否则重启后装备详情全空
                        elf = c.Elf.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, val = k.Value }).ToList(),
                        // v0.10.12：耐久（已损耗）与宝石载荷也要落盘
                        dur = c.Dur.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, val = k.Value }).ToList(),
                        gems = c.Gems.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, val = k.Value }).ToList(),
                        ench = c.Ench.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, val = k.Value }).ToList()
                    }).ToList();
                }
                var json = Store.Ser.Serialize(new { version = 1, savedAt = DateTime.Now.ToString("o"), containers = list });
                Store.AtomicWrite(_storePath, json);
                _dirty = false;
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>v3.54：按连接统计流量，用来判断「开箱数据走哪条连接」</summary>
        public class FlowStat
        {
            public string key;
            public string remote;      // 对端 ip:port（只保留服务器一侧）
            public long frames, bytes, hits;
            public DateTime first, last;
        }

        public static readonly Dictionary<string, FlowStat> Flows = new Dictionary<string, FlowStat>();

        public class Candidate
        {
            public int id;
            public string time;
            public string dir;
            public int length;
            public int itemHits;
            public string sample;      // 提取到的 default: 串
            public string hexHead;
        }

        /// <summary>
        /// v3.47：开机即抓包。新手不用理解 IP/端口/开关，直接全量抓，箱子聊天一起收。
        /// 失败（没管理员权限等）只记状态，不弹窗、不影响启动。
        /// </summary>
        public static string AutoStart()
        {
            try
            {
                if (!AutoCaptureChest && !AutoCaptureChat) return "已关闭开机抓包";
                if (Running) return "已在抓包";
                CaptureChest = AutoCaptureChest;
                CaptureChat = AutoCaptureChat;
                return Start("", 0, true);
            }
            catch (Exception ex) { return "自动抓包失败：" + ex.Message; }
        }

        /// <summary>
        /// v0.14.0：两个插件共用一个抓包，各自决定要不要收数据。
        /// 前端切开关时立刻生效——不再需要重启程序才是新范围。
        /// </summary>
        public static string ApplyModuleSwitches(bool chest, bool chat)
        {
            CaptureChest = chest;
            CaptureChat = chat;
            if (!chest && !chat)
            {
                if (Running) Stop();
                Status = "已停止（两个插件都关了）";
                return "两个插件都关闭，抓包已停止";
            }
            if (Running)
            {
                Status = "抓包中（" + (CaptureChest ? "箱子" : "") +
                         (CaptureChat ? (CaptureChest ? "＋聊天" : "聊天") : "") + "）";
                return "抓包范围已切换：" + Status;
            }
            return Start("", 0, true);
        }

        public static string Start(string serverIp, int port, bool all)
        {
            if (Running) return "已在运行";
            // 上一次异常退出可能留下了写线程，先收干净再开新的
            try
            {
                if (_dumpQ != null) _dumpQ.CompleteAdding();
                if (_dumpTh != null) _dumpTh.Join(1000);
                lock (_dumpLock) { try { if (_dump != null) _dump.Dispose(); } catch { Diag.Swallowed++; } _dump = null; _dumpQ = null; _dumpTh = null; }
            }
            catch { Diag.Swallowed++; }
            FilterIp = serverIp ?? "";
            FilterPort = port;
            AllTraffic = all;
            // 记录当前目标服务器名（聊天报文本身不含服务器字段，用连接目标归属）
            CurrentServerName = GuessServerByIp(FilterIp);

            try
            {
                // 2026-12-10：先试 Npcap（链路层，双向可靠），没有就回落原始套接字。
                // 原始套接字现在会给每块本机网卡各开一个，避免「多网卡抓错网卡」导致的单向。
                string localIp = LocalIpFor(FilterIp.Length > 0 ? FilterIp : "223.5.5.5");
                LocalIp = localIp;
                if (!TryStartNpcap())
                    StartRawSockets(localIp);
            }
            catch (Exception ex)
            {
                Status = "启动失败: " + ex.Message;
                CloseCaptureBackend();
                return "启动失败（需要管理员权限）: " + ex.Message;
            }

            LearnDir = Path.Combine(Store.DataDir, "dump");
            Directory.CreateDirectory(LearnDir);
            // v0.23.00：启动前先按「≤200MB / 旧日志 ≤9 份」清理，加上本次新日志刚好不超过 10 份
            PruneDumps(80L * 1024 * 1024, 6);
            string fp = Path.Combine(LearnDir,
                "capture_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
            try
            {
                var w = new StreamWriter(fp, false, new UTF8Encoding(false)) { AutoFlush = false };
                w.WriteLine("# NkHub capture  " + DateTime.Now);
                w.WriteLine("# filterIp=" + FilterIp + " port=" + FilterPort + " all=" + AllTraffic);
                w.Flush();
                var q = new BlockingCollection<string>(new ConcurrentQueue<string>(), 20000);
                lock (_dumpLock) { _dump = w; _dumpQ = q; _dumpError = ""; _dumpDropped = 0; _dumpWritten = 0; }
                _dumpTh = new Thread(() => DumpLoop(w, q)) { IsBackground = true, Name = "nk-dump" };
                _dumpTh.Start();
            }
            catch (Exception ex)
            {
                try { if (_dump != null) { _dump.Dispose(); _dump = null; } } catch { Diag.Swallowed++; }
                _dumpError = "日志打开失败：" + ex.Message;
            }

            lock (Lock) { Cand.Clear(); _candId = 0; }
            lock (Flows) Flows.Clear();
            Packets = TcpFrames = Matched = Bytes = 0;
            InFrames = OutFrames = InBytes = OutBytes = 0;
            StartedAt = DateTime.Now;
            Running = true;
            Status = "抓包中（" + (CaptureChest ? "箱子" : "") + (CaptureChat ? (CaptureChest ? "＋聊天" : "聊天") : "") + "）";

            // v3.70：空闲流冲刷（箱子只有最后一帧时也要落库）
            _flushTh = new Thread(() =>
            {
                while (Running)
                {
                    Thread.Sleep(120);   // v0.12.3：原来 700ms，大箱子（150格）落盘要等一整拍，体感明显延迟
                    try
                    {
                        List<StreamBuf> snapshot;
                        lock (Lock) snapshot = Streams.Values.ToList();
                        foreach (var sb in snapshot)
                        {
                            lock (sb)
                            {
                                FlushStreamIfIdle(sb, false);
                                CheckPendingGap(sb);   // 2026-12-09：TCP 缺口等太久就强制跳过
                            }
                        }
                    }
                    catch { Diag.Swallowed++; }
                }
            }) { IsBackground = true, Name = "nk-flush" };
            _flushTh.Start();

            if (Backend == "npcap")
            {
                _th = new Thread(NpcapLoop) { IsBackground = true, Name = "nk-capture" };
                _th.Start();
            }
            // 原始套接字后端在 StartRawSockets 里已按网卡各自起好线程了

            return "已开始 · 输出 " + fp;
        }

        public static string Stop()
        {
            if (!Running) return "未在运行";
            Running = false;
            try { CloseCaptureBackend(); } catch { Diag.Swallowed++; }
            // 先让写线程把队列排干，再关文件；不阻塞调用方太久
            try { Dump("# stop " + DateTime.Now); } catch { Diag.Swallowed++; }
            try { if (_dumpQ != null) _dumpQ.CompleteAdding(); } catch { Diag.Swallowed++; }
            try { if (_dumpTh != null) _dumpTh.Join(2000); } catch { Diag.Swallowed++; }
            lock (_dumpLock)
            {
                try { if (_dump != null) { _dump.Flush(); _dump.Dispose(); } } catch { Diag.Swallowed++; }
                _dump = null;
                _dumpTh = null;
                _dumpQ = null;
            }
            Status = "已停止";
            return "已停止";
        }

        /// <summary>接收线程只做入队，不碰磁盘</summary>
        static void Dump(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            var q = _dumpQ;
            if (q == null) return;
            try { if (!q.TryAdd(line)) Interlocked.Increment(ref _dumpDropped); }
            catch (InvalidOperationException) { Interlocked.Increment(ref _dumpDropped); }
        }

        static void DumpLoop(StreamWriter w, BlockingCollection<string> q)
        {
            int n = 0;
            int lastFlush = Environment.TickCount;
            try
            {
                while (true)
                {
                    string line;
                    if (!q.TryTake(out line, 300))
                    {
                        if (q.IsCompleted) break;
                        w.Flush();
                        lastFlush = Environment.TickCount;
                        continue;
                    }
                    // 2026-12-10：诊断打包前的「排空屏障」，见 FlushDump
                    if (line == FlushMark)
                    {
                        w.Flush();
                        lastFlush = Environment.TickCount;
                        var ev = _flushBarrier;
                        if (ev != null) { try { ev.Set(); } catch { Diag.Swallowed++; } }
                        continue;
                    }
                    w.WriteLine(line);
                    Interlocked.Increment(ref _dumpWritten);
                    // 2026-12-10：行数 + 时间双驱动。原来只在满 200 行或队列空闲时 Flush，
                    // 队列一直有货的时候磁盘上的日志会落后好几 KB（诊断包里的日志甚至是 0 字节）。
                    if (++n % 200 == 0 || Environment.TickCount - lastFlush >= 1000)
                    {
                        w.Flush();
                        lastFlush = Environment.TickCount;
                    }
                }
                w.Flush();
            }
            catch (Exception ex)
            {
                _dumpError = "日志写入失败，已自动关闭：" + ex.Message;
                DiagLog(_dumpError);
            }
        }

        // ---- 2026-12-10：诊断打包前的排空屏障 ----
        const string FlushMark = "\u0001NKFLUSH";
        static volatile ManualResetEventSlim _flushBarrier;

        /// <summary>
        /// 把队列里积压的日志全部落盘（诊断打包、退出前调用）。
        /// 以前直接读文件，日志还压在 StreamWriter 缓冲里 → 诊断包里的 capture_*.log 是 0 字节。
        /// </summary>
        public static bool FlushDump(int timeoutMs = 1500)
        {
            var q = _dumpQ;
            var w = _dump;
            if (q == null || w == null) return false;
            var ev = new ManualResetEventSlim(false);
            _flushBarrier = ev;
            bool ok = false;
            try
            {
                if (q.TryAdd(FlushMark)) ok = ev.Wait(timeoutMs);
                if (!ok)
                {
                    // 队列满或写线程已退出：至少把已经进了 StreamWriter 缓冲的刷下去
                    lock (_dumpLock)
                    {
                        try { w.Flush(); ok = true; } catch { Diag.Swallowed++; }
                    }
                }
            }
            catch { Diag.Swallowed++; }
            finally
            {
                _flushBarrier = null;
                try { ev.Dispose(); } catch { Diag.Swallowed++; }
            }
            return ok;
        }

        /// <summary>日志保留：最新一份永远保留，其余按数量/体积上限删最旧的</summary>
        static void PruneDumps(long maxBytes, int maxFiles)
        {
            try
            {
                var dir = new DirectoryInfo(LearnDir);
                if (!dir.Exists) return;
                var files = dir.GetFiles("capture_*.log")
                               .OrderByDescending(f => f.LastWriteTime).ToList();
                long total = files.Sum(f => f.Length);
                int remaining = files.Count;
                foreach (var f in files.Skip(1).Reverse())
                {
                    if (remaining <= maxFiles && total <= maxBytes) break;
                    try { total -= f.Length; f.Delete(); remaining--; } catch { Diag.Swallowed++; }
                }
            }
            catch { Diag.Swallowed++; }
        }

        static void DiagLog(string msg)
        {
            try
            {
                string p = Path.Combine(Store.DataDir, "capture.log");
                if (File.Exists(p) && new FileInfo(p).Length > 2 * 1024 * 1024)
                {
                    try { File.Delete(p); } catch { Diag.Swallowed++; }
                }
                File.AppendAllText(p, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + "\n",
                    new UTF8Encoding(false));
            }
            catch { Diag.Swallowed++; }
        }

        static string LocalIpFor(string dst)
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect(dst, 53);
                    return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                }
            }
            catch { return "0.0.0.0"; }
        }

        /// <summary>
        /// 处理一个 IPv4/TCP 帧。两个抓包后端共用同一套解析：
        ///   · 原始套接字给的是裸 IP 包 → ip = 0
        ///   · Npcap 给的是链路层帧 → ip = LinkIpOffset(...)（以太网/802.1Q/裸 IP/回环都能算）
        /// 2026-12-10 从 Loop() 里抽出来，两种后端才不会各写一套解析（以前只有原始套接字一种）。
        /// </summary>
        static void ProcessPacket(byte[] buf, int ip, int n)
        {
            Interlocked.Increment(ref Packets);
            Interlocked.Add(ref Bytes, n);
            if (n < ip + 20) return;

            // v0.23.00：单帧解析异常不再打死接收线程（以前一个 IOException 就让它静默退出，
            // Running 还是 true，界面一直显示「抓包中」却收不到东西）
            try
            {
            if ((buf[ip] >> 4) != 4) return;                 // 只处理 IPv4
            int ihl = (buf[ip] & 0x0F) * 4;
            if (buf[ip + 9] != 6) return;                    // 只处理 TCP
            string src = new IPAddress(new[] { buf[ip + 12], buf[ip + 13], buf[ip + 14], buf[ip + 15] }).ToString();
            string dst = new IPAddress(new[] { buf[ip + 16], buf[ip + 17], buf[ip + 18], buf[ip + 19] }).ToString();

            if (!AllTraffic)
            {
                if (FilterIp.Length > 0 && src != FilterIp && dst != FilterIp) return;
            }

            int tcp = ip + ihl;
            if (n < tcp + 20) return;
            int sport = (buf[tcp] << 8) | buf[tcp + 1];
            int dport = (buf[tcp + 2] << 8) | buf[tcp + 3];
            int off = ((buf[tcp + 12] >> 4) & 0x0F) * 4;
            int plen = n - tcp - off;
            if (plen <= 0) return;
            // 2026-12-10：分方向计数（放在端口过滤之前——要反映「套接字到底收到了什么」，
            // 而不是「过滤后留下了什么」。单向抓包就是靠这两个数发现的）
            bool fromLocal = IsLocalIp(src);
            if (fromLocal) { Interlocked.Increment(ref OutFrames); Interlocked.Add(ref OutBytes, plen); }
            else { Interlocked.Increment(ref InFrames); Interlocked.Add(ref InBytes, plen); }
            // 2026-11-26：TCP 序号（报文级容器解析要按序号排序、丢重传）
            uint seq = ((uint)buf[tcp + 4] << 24) | ((uint)buf[tcp + 5] << 16)
                     | ((uint)buf[tcp + 6] << 8) | buf[tcp + 7];

            if (FilterPort > 0 && sport != FilterPort && dport != FilterPort) return;

            Interlocked.Increment(ref TcpFrames);

            var payload = new byte[plen];
            Buffer.BlockCopy(buf, tcp + off, payload, 0, plen);
            var dec = new byte[plen];
            for (int k = 0; k < plen; k++) dec[k] = (byte)(payload[k] ^ XorKey);

            // v4.03：5222 是 XMPP（附近/队伍/私聊），明文 XML，单独喂
            if (sport == 5222 || dport == 5222)
            {
                try { FeedXmpp(src + ":" + sport + "->" + dst + ":" + dport, payload); } catch { Diag.Swallowed++; }
            }

            var hits = FindItemIds(dec);
            bool isCandidate = hits.Count > 0;
            if (isCandidate) Interlocked.Increment(ref Matched);

            // 把帧喂给流重组（箱子 + 聊天都从这里进去）
            bool targetedNow = FilterIp.Length > 0 || FilterPort > 0;
            // v3.86：全量抓包时必须喂「所有」帧。
            // 之前判断写在里层，外层还要求 isCandidate（帧里得有物品 id），
            // 结果聊天帧永远进不来 → 聊天一条都抓不到。
            bool feedAll = FilterIp.Length == 0 && FilterPort == 0;
            if (isCandidate || targetedNow || feedAll)
            {
                string skey = src + ":" + sport + "->" + dst + ":" + dport;
                // v0.24.0：容器消息有固定消息号（帧头第 3、4 字节 = 91 A7），
                // 只有这种帧才进箱子解析，避免普通帧被误判成箱子（一直刷新/假箱子）
                bool chestMsg = dec.Length >= 4 && dec[2] == 0x91 && dec[3] == 0xA7;
                if (feedAll || src == FilterIp || dport == FilterPort || sport == FilterPort)
                    Feed(skey, dec, chestMsg, seq);
            }

            // 2026-12-10：方向标记按「是不是本机地址」判，以前拿 FilterIp 比，
            // 全量抓包（FilterIp 为空）时永远打成 C>S，日志里根本看不出方向。
            string dirTag = fromLocal ? "C>S" : "S>C";
            Dump(string.Format("{0} {1} {2}:{3}->{4}:{5} len={6} hits={7}",
                DateTime.Now.ToString("HH:mm:ss.fff"), dirTag, src, sport, dst, dport, plen, hits.Count));
            // v0.23.00：十六进制明细只写给「可能有用」的帧（命中物品 / 定向 / 游戏端口 / XMPP），
            // 浏览器、下载这些背景流量只留一行头部，日志体积和接收线程的字符串拼接都降下来。
            bool interesting = isCandidate || FilterIp.Length > 0 || FilterPort > 0 ||
                               sport == 4001 || dport == 4001 || sport == 5222 || dport == 5222;
            if (interesting)
            {
                Dump("  HEX " + Hex(payload, 160));
                Dump("  XOR " + Hex(dec, 160));
                if (isCandidate)
                    Dump("  ITEM " + string.Join(" | ", hits.Take(12).ToArray()));
                // 定向模式（指定了 IP 或端口）时全帧写完整解密数据，保证流重组不断档
                if (isCandidate || FilterIp.Length > 0 || FilterPort > 0)
                    Dump("  FULL " + Hex(dec, dec.Length));
            }

            // v3.54：累计每条连接的帧数/字节/命中数
            try
            {
                string flowKey = src + ":" + sport + ">" + dst + ":" + dport;
                string remote;
                if (dport == 4001 || dport < sport) remote = dst + ":" + dport;
                else remote = src + ":" + sport;
                lock (Flows)
                {
                    FlowStat fs;
                    if (!Flows.TryGetValue(flowKey, out fs))
                    {
                        fs = new FlowStat { key = flowKey, remote = remote, first = DateTime.Now };
                        Flows[flowKey] = fs;
                    }
                    fs.frames++;
                    fs.bytes += plen;
                    if (hits.Count > 0) fs.hits++;
                    fs.last = DateTime.Now;
                }
            }
            catch { Diag.Swallowed++; }

            if (isCandidate && Cand.Count < 3000)
            {
                lock (Lock)
                {
                    Cand.Add(new Candidate
                    {
                        id = ++_candId,
                        time = DateTime.Now.ToString("HH:mm:ss"),
                        dir = dirTag,
                        length = plen,
                        itemHits = hits.Count,
                        sample = string.Join(",", hits.Take(6).ToArray()),
                        hexHead = Hex(dec, 96)
                    });
                }
            }
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref FrameErrors);
                LastFrameError = ex.GetType().Name + "：" + ex.Message;
                if (FrameErrors <= 20) DiagLog("单帧解析异常（第 " + FrameErrors + " 次）：" + LastFrameError);
            }
        }

        /// <summary>在解密后的字节里找 命名空间:名称 形式的物品 id</summary>
        static List<string> FindItemIds(byte[] data)
        {
            var res = new List<string>();
            int i = 0, n = data.Length;
            while (i < n)
            {
                byte c = data[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '_' || c == ':';
                if (!ok) { i++; continue; }
                int s = i;
                while (i < n)
                {
                    byte d = data[i];
                    if ((d >= 'a' && d <= 'z') || (d >= 'A' && d <= 'Z') ||
                        (d >= '0' && d <= '9') || d == '_' || d == ':') i++;
                    else break;
                }
                if (i - s >= 8 && i - s <= 48)
                {
                    string cand = Encoding.ASCII.GetString(data, s, i - s);
                    if (ItemRx.IsMatch(cand) && !res.Contains(cand)) res.Add(cand);
                }
            }
            return res;
        }

        static string Hex(byte[] b, int max)
        {
            int n = Math.Min(b.Length, max);
            var sb = new StringBuilder(n * 2);
            for (int i = 0; i < n; i++) sb.Append(b[i].ToString("x2"));
            if (b.Length > max) sb.Append("…");
            return sb.ToString();
        }

        /// <summary>TCP 序号比较（处理 32 位回绕）</summary>
        static bool SeqLess(uint a, uint b)
        {
            return (int)(a - b) < 0;
        }

        /// <summary>
        /// 把解密后的下行数据追加到流缓冲，按长度块解析容器内容。
        /// 2026-12-09：按 TCP 序号重排——乱序段先暂存，等缺口补齐；缺口 600ms 补不上才作废半包继续扫。
        /// 以前 seq 对不上就把正在拼的箱子报文整条作废（一条 150 格箱报文十几段，开好几次才碰上一次完整的），
        /// 而且把迟到的重传段当旧段丢掉，缺口永远补不回来。
        /// </summary>
        static void Feed(string key, byte[] dec, bool chestMsg, uint seq)
        {
            if (dec == null || dec.Length == 0) return;
            StreamBuf sb;
            lock (Lock)
            {
                if (!Streams.TryGetValue(key, out sb))
                {
                    sb = new StreamBuf();
                    Streams[key] = sb;
                }
            }

            lock (sb)
            {
                if (!sb.SeqInit) { sb.SeqInit = true; sb.NextSeq = seq; }
                else if (SeqLess(seq, sb.NextSeq))
                {
                    // 重传 / 乱序旧段：整段都旧就丢；只有尾巴是新字节（跨过当前末尾的重传）才保留
                    uint delta = sb.NextSeq - seq;
                    if (delta >= (uint)dec.Length) return;
                    var tail = new byte[dec.Length - (int)delta];
                    Buffer.BlockCopy(dec, (int)delta, tail, 0, tail.Length);
                    dec = tail;
                    seq = sb.NextSeq;
                }

                if (seq == sb.NextSeq)
                {
                    AppendAndProcess(sb, dec);
                    sb.NextSeq += (uint)dec.Length;
                    DrainPending(sb);
                }
                else
                {
                    // 未来段：先暂存，等缺的那一段（网络乱序 / 迟到重传）
                    byte[] old;
                    if (sb.Pending.TryGetValue(seq, out old))
                    {
                        if (old.Length < dec.Length)
                        {
                            sb.PendingBytes += dec.Length - old.Length;
                            sb.Pending[seq] = dec;
                        }
                    }
                    else
                    {
                        sb.Pending[seq] = dec;
                        sb.PendingBytes += dec.Length;
                        MsgReordered++;
                    }
                    if (sb.GapSince == DateTime.MinValue) sb.GapSince = DateTime.UtcNow;
                    if (sb.PendingBytes > 1024 * 1024 || sb.Pending.Count > 1024)
                        ForceSkipGap(sb);
                }
            }
        }

        /// <summary>把一段「已经确认前面没有缺口」的数据写进流缓冲并跑全部扫描（调用方持有 lock(sb)）</summary>
        static void AppendAndProcess(StreamBuf sb, byte[] dec)
        {
            int oldLen = (int)sb.Buf.Length;
            if (oldLen > MaxStreamBytes)
            {
                byte[] all = sb.Buf.ToArray();
                int keep = MaxStreamBytes / 2;
                sb.Buf = new MemoryStream();
                sb.Buf.Write(all, all.Length - keep, keep);
                sb.Scanned = 0;
                sb.StreamScan = Math.Max(0, sb.StreamScan - (all.Length - keep));
                if (sb.StreamScan < 0) sb.StreamScan = 0;
                // v3.85: trim must also rewind ChatScanned, otherwise it stays
                // larger than total and ScanChat never scans anything again.
                sb.ChatScanned = Math.Max(0, sb.ChatScanned - (all.Length - keep));
                sb.MsgScan = Math.Max(0, sb.MsgScan - (all.Length - keep));   // 2026-11-26：报文扫描位也跟着回退
                if (sb.GapAt >= 0) sb.GapAt = Math.Max(0, sb.GapAt - (all.Length - keep));
                sb.WorldScan = Math.Max(0, sb.WorldScan - (all.Length - keep));   // v0.20
            }
            sb.Buf.Write(dec, 0, dec.Length);
            // v4.29：杂货架（摊位方块）的 id 若出现在这段字节里，就记下来，
            // 随后 EmitContainer 会把同段的容器标成货架 —— 不依赖容量/格子数
            if (HasStallBlockId(dec)) _stallSeenAt = DateTime.UtcNow;

            byte[] buf = sb.Buf.GetBuffer();
            int total = (int)sb.Buf.Length;

            // v0.20：识别当前所在世界号（货架报文本身不带世界号，靠 0x0202 / 0x0215 两个下行报文明文）
            try
            {
                int wfrom = Math.Max(0, sb.WorldScan - 64);
                if (wfrom < total) ScanWorld(sb, buf, wfrom, total);
                sb.WorldScan = total;
            }
            catch { Diag.Swallowed++; }

            // 2) 聊天抓包（v3.86：v3.70 重写箱子扫描时误删了这行，
            //    导致聊天一条都进不来——箱子能抓、聊天全丢）
            if (CaptureChat) ScanChat(sb, buf, total);

            // ===== 2026-11-26：报文级容器解析（照「仓库管理中枢 v2.5」的底层逻辑）=====
            // msgid 0x0234（解密后第 3、4 字节 = 91 A7，^0xA5 就是 34 02）：
            //   body f1 = 坐标 { f1=cx f2=cy f3=cz }
            //   body f2 = 容器 payload 整块（f1=容量类型，f2×N=槽位；空槽位 f2 长度为 0）
            // 一条报文就是一个完整快照，先把整条收齐再解析，不再边扫边拼。
            if (CaptureChest)
            {
                Server.FramesScanned++;
                ScanContainerMessages(sb, buf, total);
            }
            // 货架仍然走旧的字节流扫描（货架是另一个 msgid，带价格字段）
            if (CaptureChest)
            {
                int from = Math.Max(0, sb.StreamScan - 64);
                if (from < total)
                    ScanStreamItems(sb, buf, from, total);
                sb.StreamScan = total;
                if (sb.Items.Count > 0) FlushStreamIfIdle(sb, true);
                else FlushStreamIfIdle(sb, false);
            }
            sb.Scanned = total;
        }

        /// <summary>把暂存里「接得上 NextSeq」的段按序追加（调用方持有 lock(sb)）</summary>
        static void DrainPending(StreamBuf sb)
        {
            bool any = false;
            while (sb.Pending.Count > 0)
            {
                var first = sb.Pending.First();
                uint s = first.Key;
                byte[] d = first.Value;
                if (SeqLess(s, sb.NextSeq))
                {
                    uint delta = sb.NextSeq - s;
                    sb.Pending.Remove(s);
                    sb.PendingBytes -= d.Length;
                    if (delta >= (uint)d.Length) continue;
                    var tail = new byte[d.Length - (int)delta];
                    Buffer.BlockCopy(d, (int)delta, tail, 0, tail.Length);
                    AppendAndProcess(sb, tail);
                    sb.NextSeq += (uint)tail.Length;
                    any = true;
                    continue;
                }
                if (s != sb.NextSeq) break;   // 还有别的缺口
                sb.Pending.Remove(s);
                sb.PendingBytes -= d.Length;
                AppendAndProcess(sb, d);
                sb.NextSeq += (uint)d.Length;
                any = true;
            }
            if (sb.Pending.Count == 0) sb.GapSince = DateTime.MinValue;
            if (any) MsgRescued++;
        }

        /// <summary>空闲冲刷线程每 120ms 检查一次：缺口等太久 / 暂存太大就强制跳过</summary>
        static void CheckPendingGap(StreamBuf sb)
        {
            if (sb.Pending.Count == 0) { sb.GapSince = DateTime.MinValue; return; }
            if (sb.GapSince == DateTime.MinValue) { sb.GapSince = DateTime.UtcNow; return; }
            bool timeout = (DateTime.UtcNow - sb.GapSince).TotalMilliseconds >= 600;
            if (timeout || sb.PendingBytes > 1024 * 1024 || sb.Pending.Count > 1024)
                ForceSkipGap(sb);
        }

        /// <summary>
        /// 缺口补不上：先把正在拼的半包已完整槽位落库，再从最早暂存段重新扫。
        /// 注意：这里只是「放弃缺的那一段字节」，不会把不连续的字节拼成假报文——
        /// MsgScan 推到当前缓冲区末尾，后续扫描只从暂存段开头开始。
        /// </summary>
        static void ForceSkipGap(StreamBuf sb)
        {
            try
            {
                byte[] buf = sb.Buf.GetBuffer();
                int total = (int)sb.Buf.Length;
                bool emitted = TryEmitPartialTail(sb, buf, total);
                if (emitted) MsgGapPartial++;
            }
            catch { Diag.Swallowed++; }

            sb.GapAt = (int)sb.Buf.Length;
            sb.MsgScan = (int)sb.Buf.Length;
            sb.PartialSig = int.MinValue;
            MsgGapResets++;

            if (sb.Pending.Count == 0) { sb.GapSince = DateTime.MinValue; return; }

            sb.NextSeq = sb.Pending.Keys.First();
            var list = sb.Pending.ToList();
            sb.Pending.Clear();
            sb.PendingBytes = 0;
            foreach (var kv in list)
            {
                if (SeqLess(kv.Key, sb.NextSeq))
                {
                    uint delta = sb.NextSeq - kv.Key;
                    if (delta >= (uint)kv.Value.Length) continue;
                    var tail = new byte[kv.Value.Length - (int)delta];
                    Buffer.BlockCopy(kv.Value, (int)delta, tail, 0, tail.Length);
                    AppendAndProcess(sb, tail);
                    sb.NextSeq += (uint)tail.Length;
                }
                else if (kv.Key == sb.NextSeq)
                {
                    AppendAndProcess(sb, kv.Value);
                    sb.NextSeq += (uint)kv.Value.Length;
                }
                else
                {
                    // 暂存段之间还有空洞：再放弃一段，从这一段重新扫
                    sb.GapAt = (int)sb.Buf.Length;
                    sb.MsgScan = (int)sb.Buf.Length;
                    sb.NextSeq = kv.Key;
                    AppendAndProcess(sb, kv.Value);
                    sb.NextSeq += (uint)kv.Value.Length;
                }
            }
            sb.GapSince = DateTime.MinValue;
        }

        /// <summary>
        /// v0.20：从解密流里识别「玩家当前所在世界号」。
        /// 用两个下行明文报文（都符合 [2B 大端长度][2B 小端 msgid][body] 的帧格式）：
        ///   1) msgid 0x0202 s2c_server_ready —— 进/切世界必发，body field4 = world_id
        ///      解密后签名：A5 BA A7 A7 08（线上是 00 1F 02 02 08，整帧 31 字节）
        ///   2) msgid 0x0215 s2c_block_data_batch —— 区块更新时发，body field2 = world_id
        ///      解密后签名：?? ?? B0 A7 0A（前两字节是长度 ^ 0xA5，body 以 0a 开头）
        /// 货架报文（0x0252）本身不带世界号，所以世界号只能这样旁路取。
        /// </summary>
        static void ScanWorld(StreamBuf sb, byte[] b, int from, int n)
        {
            int i = Math.Max(0, from);
            while (i + 8 < n)
            {
                // 1) s2c_server_ready
                if (b[i] == 0xA5 && b[i + 1] == 0xBA && b[i + 2] == 0xA7 && b[i + 3] == 0xA7 && b[i + 4] == 0x08)
                {
                    int w = ReadWorldFromReady(b, i + 4, Math.Min(n, i + 31));
                    if (w > 0) { SetWorld(w, "server_ready"); i += 31; continue; }
                }
                // 2) s2c_block_data_batch
                if (b[i + 2] == 0xB0 && b[i + 3] == 0xA7 && b[i + 4] == 0x0A)
                {
                    int len = ((b[i] ^ 0xA5) << 8) | (b[i + 1] ^ 0xA5);
                    if (len >= 10 && i + len <= n)
                    {
                        int w = ReadWorldFromBatch(b, i + 4, i + len);
                        if (w > 0) { SetWorld(w, "block_batch"); i += len; continue; }
                    }
                }
                i++;
            }
        }

        /// <summary>s2c_server_ready：body 里按 protobuf 逐字段读 field4（world_id）</summary>
        static int ReadWorldFromReady(byte[] b, int p, int end)
        {
            int i = p, world = 0;
            while (i < end)
            {
                long tag;
                if (!ReadVarint(b, ref i, end, out tag)) return 0;
                int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                if (wt == 0)
                {
                    long v;
                    if (!ReadVarint(b, ref i, end, out v)) return 0;
                    if (fld == 4) world = (int)v;
                }
                else if (wt == 5) i += 4;
                else if (wt == 1) i += 8;
                else if (wt == 2)
                {
                    long L;
                    if (!ReadVarint(b, ref i, end, out L)) return 0;
                    i += (int)L;
                }
                else return 0;
            }
            return (world >= 1 && world < 1000) ? world : 0;
        }

        /// <summary>s2c_block_data_batch：跳过 repeated field1（blocks），取 field2（world_id）；大包也能读</summary>
        static int ReadWorldFromBatch(byte[] b, int p, int end)
        {
            int i = p, world = 0, guard = 0;
            while (i < end && guard++ < 8192)
            {
                long tag;
                if (!ReadVarint(b, ref i, end, out tag)) return 0;
                int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                if (wt == 0)
                {
                    long v;
                    if (!ReadVarint(b, ref i, end, out v)) return 0;
                    if (fld == 2) world = (int)v;
                }
                else if (wt == 5) i += 4;
                else if (wt == 1) i += 8;
                else if (wt == 2)
                {
                    long L;
                    if (!ReadVarint(b, ref i, end, out L)) return 0;
                    i += (int)L;
                    if (i > end) return 0;
                }
                else return 0;
            }
            return (world >= 1 && world < 1000) ? world : 0;
        }

        /// <summary>v0.20：世界号变化时记录（诊断用）</summary>
        static void SetWorld(int w, string src)
        {
            if (w <= 0 || w >= 1000 || CurrentWorldId == w) return;
            CurrentWorldId = w;
            WorldHits++;
            LastWorldAt = DateTime.Now.ToString("HH:mm:ss.fff");
            LastWorldSrc = src;
        }

        // v4.29：摊位方块 id（杂货架及其变种）；命中则把同段容器标成货架
        static DateTime _stallSeenAt = DateTime.MinValue;        public static long StallSkipped = 0;    // v4.31：被丢弃的货架次数（v0.18.0 起不再使用）
        public static long ShelfEmitted = 0;    // v0.18.0：货架落库次数
        // v0.20：抓包时玩家当前所在世界号（0 = 未知）。货架报文本身不带世界号，
        // 这里由世界识别逻辑实时更新，EmitShelf 落库时带上。
        public static int CurrentWorldId = 0;
        public static long WorldHits = 0;              // v0.20：世界号识别次数
        public static string LastWorldAt = "";         // v0.20：最近一次识别时间（诊断）
        public static string LastWorldSrc = "";        // v0.20：来自哪个报文（server_ready / block_batch）
        public static long CoordsSeen = 0;      // v4.34：扫到坐标的次数
        public static long ContainerFlags = 0;  // v4.34：坐标后紧跟 0x12 长度域（判定为容器报文）
        public static long EmptyEmitted = 0;    // v4.34：0 件容器也落库的次数
        public static System.Collections.Concurrent.ConcurrentQueue<string> CoordSamples =
            new System.Collections.Concurrent.ConcurrentQueue<string>();   // v4.35：坐标前后字节样本
        static readonly string[] StallIds = { "default:stall", "stall_active", "stall_buy" };
}
}
