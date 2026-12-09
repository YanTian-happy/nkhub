// NkHub · 50-capture.cs（2026-11-29 从 50-capture.cs 拆出，逻辑未改）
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
        public const byte XorKey = 0xA5;

        public static volatile bool Running;
        public static Form MainWindow;
        public static volatile bool ExitRequested;
        public static bool CaptureChest = true;    // 箱子采集开关
        public static bool CaptureChat = false;    // 聊天抓包开关

        /// <summary>关窗行为：true = 最小化到托盘（默认），false = 直接退出</summary>
        public static bool MinimizeToTray = true;
        // v3.34：本地登录已移除，settings.json 里的 autoLogin / autoLoginUser 不再读写（老文件里的键会被忽略）
        // v3.35：在线功能配置（空 = 不联网）
        public static bool AutoImportChest = true;   // 抓包后自动写进箱子内容（v3.40）
        public static bool AutoCaptureChest = true;  // 开机自动抓箱子（v0.14.0：原 autoCapture 拆成两路）
        public static bool AutoCaptureChat = true;   // 开机自动抓聊天（v0.14.0：由「聊天分析」页开关控制）
        // 2026-11-26：箱子识别走报文级整块解析（msgid 0x0234 / field2），旧的字节流扫描只留货架
        public static bool ChestViaMessages = true;
        public static long MsgContainers = 0;   // 成功解析的容器报文数
        public static long MsgSlotTotal = 0;    // 报文里解析出的槽位总数
        public static long MsgWaiting = 0;      // 报文没收齐、等后续 TCP 段的次数
        public static long MsgParseFail = 0;    // 收齐了但解析失败的次数
        public static long MsgGapResets = 0;    // 因 TCP 丢段而放弃未收齐报文的次数
        public static long MsgStallSkips = 0;   // 卡在后面字节上、主动跳过坏报文头的次数
        // 2026-12-09：TCP 重组诊断（区分「漏段后靠重传补回」和「真丢段」）
        public static long MsgReordered = 0;    // 收到的乱序段（先暂存）
        public static long MsgRescued = 0;      // 缺口被后续段补齐、没有作废报文的次数
        public static long MsgGapPartial = 0;   // 缺口补不上、强制跳过前把半包落库的次数
        public static long MsgTooLarge = 0;     // 长度超过上限（65KB）被忽略的容器报文
        // v3.99：相对游戏窗口左上角的坐标，换窗口位置不用重新标定
        public static string ServerName = "";        // 当前区服名（聊天归属用，v3.40）
        // v4.37：GitHub 为主源（发版会同步推上去），Gitee 镜像作备用；用户清空则完全不联网
        // 之前 Gitee 为主，但镜像长期停在 3.45，导致更新检查永远看不到新版本
        public static string UpdateBase = "https://raw.githubusercontent.com/YanTian-happy/NKhub/main/docs";
        public static string UpdateBaseAlt = "https://gitee.com/YanT114514/nkhub/raw/main/docs";
        public static string FeedbackUrl = "";
        // v0.28.0：AI 助手（用户自带 Key，DPAPI 加密存盘；Base 只允许 https 或本机）
        public static string AiBase = "https://api.deepseek.com/v1";
        public static string AiModel = "deepseek-chat";
        public static string AiKey = "";
        public static bool AutoCheckUpdate = true;
        // v0.21.8：内存桥（实验性，默认关）。开启后只做只读探测：找进程 / 模块基址 / RTTI 类名。
        public static bool MemBridge = false;
        // v0.21.16：内存写入（远程调用游戏函数）单独一个开关，默认关——实测在 8.10 上会把客户端打崩。
        public static bool MemWrite = false;
        // v0.27：全局快捷键（可在设置里改）。Shift+Tab 是快速搜索面板的默认键。
        public static string HkMini = "Ctrl+Shift+S";
        public static string HkSearch = "Ctrl+Shift+C";
        public static string HkPalette = "Shift+Tab";
        static string _settingsPath = "";

        /// <summary>读取本地设置（%APPDATA%\NkHub\data\settings.json）</summary>
        public static void InitSettings(string dataDir)
        {
            try
            {
                _settingsPath = Path.Combine(dataDir, "settings.json");
                var d = Store.ReadJsonSafe<Dictionary<string, object>>(_settingsPath);
                if (d == null) return;
                object v;
                if (d != null && d.TryGetValue("minimizeToTray", out v))
                    MinimizeToTray = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("autoImportChest", out v))
                    AutoImportChest = Convert.ToBoolean(v);
                // v0.14.0：旧的单一 autoCapture 拆成箱子/聊天两路，老配置文件按原值迁移
                if (d != null && d.TryGetValue("autoCapture", out v))
                    AutoCaptureChest = AutoCaptureChat = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("autoCaptureChest", out v))
                    AutoCaptureChest = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("autoCaptureChat", out v))
                    AutoCaptureChat = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("serverName", out v))
                    ServerName = Convert.ToString(v) ?? "";
                if (d != null && d.TryGetValue("updateBase", out v))
                    UpdateBase = Convert.ToString(v) ?? "";
                if (d != null && d.TryGetValue("updateBaseAlt", out v))
                    UpdateBaseAlt = Convert.ToString(v) ?? "";
                if (d != null && d.TryGetValue("feedbackUrl", out v))
                    FeedbackUrl = Convert.ToString(v) ?? "";
                if (d != null && d.TryGetValue("aiBase", out v))
                {
                    string t2 = (Convert.ToString(v) ?? "").Trim();
                    if (t2.Length > 0) AiBase = t2;
                }
                if (d != null && d.TryGetValue("aiModel", out v))
                {
                    string t3 = (Convert.ToString(v) ?? "").Trim();
                    if (t3.Length > 0) AiModel = t3;
                }
                if (d != null && d.TryGetValue("aiKey", out v))
                {
                    try { AiKey = Store.Dec(Convert.ToString(v) ?? ""); } catch { AiKey = ""; }
                }
                if (d != null && d.TryGetValue("autoCheckUpdate", out v))
                    AutoCheckUpdate = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("memBridge", out v))
                    MemBridge = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("memWrite", out v))
                    MemWrite = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("hkMini", out v))
                {
                    string t = (Convert.ToString(v) ?? "").Trim();
                    if (t.Length > 0) HkMini = t;
                }
                if (d != null && d.TryGetValue("hkSearch", out v))
                {
                    string t = (Convert.ToString(v) ?? "").Trim();
                    if (t.Length > 0) HkSearch = t;
                }
                if (d != null && d.TryGetValue("hkPalette", out v))
                {
                    string t = (Convert.ToString(v) ?? "").Trim();
                    if (t.Length > 0) HkPalette = t;
                }
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>保存设置并回写到 settings.json</summary>
        public static object SaveSettings(Dictionary<string, object> d)
        {
            try
            {
                // 先算到局部变量：校验不过时不能把内存里的设置改脏（v3.35 踩过：
                // 填了个 http://evil.example.com 被拒绝保存，界面却显示成这个地址）
                bool minimize = MinimizeToTray;
                bool autoCheck = AutoCheckUpdate;
                string updateBase = UpdateBase ?? "";
                string updateBaseAlt = UpdateBaseAlt ?? "";
                string feedbackUrl = FeedbackUrl ?? "";

                if (d != null && d.ContainsKey("minimizeToTray"))
                    minimize = Convert.ToBoolean(d["minimizeToTray"]);
                bool autoImport = AutoImportChest;
                bool autoChest = AutoCaptureChest;
                bool autoChat = AutoCaptureChat;
                string serverName = ServerName ?? "";
                if (d != null && d.ContainsKey("autoImportChest"))
                    autoImport = Convert.ToBoolean(d["autoImportChest"]);
                // v0.14.0：兼容旧前端仍提交单一 autoCapture 的情况，两路一起改
                if (d != null && d.ContainsKey("autoCapture"))
                {
                    autoChest = autoChat = Convert.ToBoolean(d["autoCapture"]);
                }
                if (d != null && d.ContainsKey("autoCaptureChest"))
                    autoChest = Convert.ToBoolean(d["autoCaptureChest"]);
                if (d != null && d.ContainsKey("autoCaptureChat"))
                    autoChat = Convert.ToBoolean(d["autoCaptureChat"]);
                if (d != null && d.ContainsKey("serverName"))
                    serverName = (Convert.ToString(d["serverName"]) ?? "").Trim();
                if (d != null && d.ContainsKey("updateBase"))
                    updateBase = Online.NormalizeBase(Convert.ToString(d["updateBase"]));
                if (d != null && d.ContainsKey("updateBaseAlt"))
                    updateBaseAlt = Online.NormalizeBase(Convert.ToString(d["updateBaseAlt"]));
                if (d != null && d.ContainsKey("feedbackUrl"))
                    feedbackUrl = (Convert.ToString(d["feedbackUrl"]) ?? "").Trim();
                if (d != null && d.ContainsKey("autoCheckUpdate"))
                    autoCheck = Convert.ToBoolean(d["autoCheckUpdate"]);
                bool memBridge = MemBridge;
                if (d != null && d.ContainsKey("memBridge"))
                    memBridge = Convert.ToBoolean(d["memBridge"]);
                bool memWrite = MemWrite;
                if (d != null && d.ContainsKey("memWrite"))
                    memWrite = Convert.ToBoolean(d["memWrite"]);
                // v0.27：快捷键（空字符串 = 禁用这一项；格式如 Ctrl+Shift+S / Shift+Tab）
                string aiBase = AiBase, aiModel = AiModel, aiKey = AiKey;
                if (d != null && d.ContainsKey("aiBase")) aiBase = (Convert.ToString(d["aiBase"]) ?? "").Trim();
                if (d != null && d.ContainsKey("aiModel")) aiModel = (Convert.ToString(d["aiModel"]) ?? "").Trim();
                if (d != null && d.ContainsKey("aiKey")) aiKey = Convert.ToString(d["aiKey"]) ?? "";
                string hkMini = HkMini, hkSearch = HkSearch, hkPalette = HkPalette;
                if (d != null && d.ContainsKey("hkMini")) hkMini = (Convert.ToString(d["hkMini"]) ?? "").Trim();
                if (d != null && d.ContainsKey("hkSearch")) hkSearch = (Convert.ToString(d["hkSearch"]) ?? "").Trim();
                if (d != null && d.ContainsKey("hkPalette")) hkPalette = (Convert.ToString(d["hkPalette"]) ?? "").Trim();
                if (hkMini.Length > 40) hkMini = hkMini.Substring(0, 40);
                if (hkSearch.Length > 40) hkSearch = hkSearch.Substring(0, 40);
                if (hkPalette.Length > 40) hkPalette = hkPalette.Substring(0, 40);

                // 地址只接受 https（或本机 http），存之前就挡掉，别等到请求时才报错
                if (updateBase.Length > 0 && !Net.Allowed(updateBase))
                    return new { ok = false, message = "更新源必须是 https 地址（本机调试可用 http://127.0.0.1）" };
                if (updateBaseAlt.Length > 0 && !Net.Allowed(updateBaseAlt))
                    return new { ok = false, message = "备用更新源必须是 https 地址" };
                if (feedbackUrl.Length > 0 && !Net.Allowed(feedbackUrl))
                    return new { ok = false, message = "反馈地址必须是 https 地址（本机调试可用 http://127.0.0.1）" };
                if (aiBase.Length > 0 && !Net.Allowed(aiBase))
                    return new { ok = false, message = "AI 接口地址必须是 https（本机调试可用 http://127.0.0.1）" };

                MinimizeToTray = minimize;
                AutoImportChest = autoImport;
                AutoCaptureChest = autoChest;
                AutoCaptureChat = autoChat;
                ServerName = serverName;
                AutoCheckUpdate = autoCheck;
                MemBridge = memBridge;
                MemWrite = memWrite;
                UpdateBase = updateBase;
                UpdateBaseAlt = updateBaseAlt;
                FeedbackUrl = feedbackUrl;
                AiBase = aiBase; AiModel = aiModel; AiKey = aiKey;
                bool hkChanged = hkMini != HkMini || hkSearch != HkSearch || hkPalette != HkPalette;
                HkMini = hkMini;
                HkSearch = hkSearch;
                HkPalette = hkPalette;

                // v0.14.0：切开关立刻改变抓包范围（共用一个抓包，两个插件分开收数据），不用重启
                string captureMsg = "";
                try
                {
                    bool touched = d != null && (d.ContainsKey("autoCaptureChest") ||
                                                 d.ContainsKey("autoCaptureChat") ||
                                                 d.ContainsKey("autoCapture") ||
                                                 d.ContainsKey("autoImportChest"));
                    if (touched) captureMsg = Capture.ApplyModuleSwitches(AutoCaptureChest, AutoCaptureChat);
                }
                catch (Exception ex2) { captureMsg = "抓包切换失败：" + ex2.Message; }

                if (_settingsPath.Length == 0)
                    _settingsPath = Path.Combine(Store.DataDir, "settings.json");

                var o = new Dictionary<string, object>
                {
                    { "minimizeToTray", MinimizeToTray },
                    { "autoImportChest", AutoImportChest },
                    { "autoCaptureChest", AutoCaptureChest },
                    { "autoCaptureChat", AutoCaptureChat },
                    { "serverName", ServerName ?? "" },
                    { "updateBase", UpdateBase ?? "" },
                    { "updateBaseAlt", UpdateBaseAlt ?? "" },
                    { "feedbackUrl", FeedbackUrl ?? "" },
                    { "autoCheckUpdate", AutoCheckUpdate },
                    { "memBridge", MemBridge },
                    { "memWrite", MemWrite },
                    { "hkMini", HkMini ?? "" },
                    { "hkSearch", HkSearch ?? "" },
                    { "hkPalette", HkPalette ?? "" }
                };
                // v0.21.22：连点已下线，不再写入 clicker* 配置
                Store.AtomicWrite(_settingsPath, Store.Ser.Serialize(o));
                string hkMsg = "";
                if (hkChanged)
                {
                    try { hkMsg = Hotkeys.Apply(); }
                    catch (Exception ex3) { hkMsg = "快捷键注册失败：" + ex3.Message; }
                }
                string msg;
                if (!MinimizeToTray) msg = "关窗将直接退出程序";
                else msg = "关窗将最小化到托盘";
                if (!string.IsNullOrEmpty(hkMsg)) msg += " · " + hkMsg;
                return new
                {
                    ok = true,
                    message = msg,
                    minimizeToTray = MinimizeToTray,
                    autoImportChest = AutoImportChest,
                    autoCaptureChest = AutoCaptureChest,
                    autoCaptureChat = AutoCaptureChat,
                    capture = captureMsg,
                    serverName = ServerName ?? "",
                    updateBase = UpdateBase ?? "",
                updateBaseAlt = UpdateBaseAlt ?? "",
                    feedbackUrl = FeedbackUrl ?? "",
                    autoCheckUpdate = AutoCheckUpdate,
                    memBridge = MemBridge,
                    memWrite = MemWrite,
                    hkMini = HkMini ?? "",
                    hkSearch = HkSearch ?? "",
                    hkPalette = HkPalette ?? ""
                };
            }
            catch (Exception ex) { return new { ok = false, message = "保存失败：" + ex.Message }; }
        }

        public static object SettingsJson()
        {
            return new
            {
                minimizeToTray = MinimizeToTray,
                autoImportChest = AutoImportChest,
                autoCaptureChest = AutoCaptureChest,
                autoCaptureChat = AutoCaptureChat,
                serverName = ServerName ?? "",
                updateBase = UpdateBase ?? "",
                updateBaseAlt = UpdateBaseAlt ?? "",
                feedbackUrl = FeedbackUrl ?? "",
                autoCheckUpdate = AutoCheckUpdate,
                memBridge = MemBridge,
                memWrite = MemWrite,
                hkMini = HkMini ?? "",
                hkSearch = HkSearch ?? "",
                hkPalette = HkPalette ?? "",
                chatDir = Store.ChatDir ?? ""      // 供前端回填，别在 HTML 里硬编码路径
            };
        }

        /// <summary>v4.02：原始聊天候选（诊断频道编号用，最多 300 条）</summary>
        public static readonly List<object> RawChatCandidates = new List<object>();

        public static void AddRawCandidate(int ch, string content, string headHex)
        {
            lock (RawChatCandidates)
            {
                if (RawChatCandidates.Count > 300) RawChatCandidates.RemoveAt(0);
                RawChatCandidates.Add(new
                {
                    t = DateTime.Now.ToString("HH:mm:ss"),
                    ch,
                    content = content ?? "",
                    head = headHex ?? ""
                });
                // v0.14.0 诊断：本次运行解析到的频道理（4=公屏 3=附近 …）
                RawChCounts[ch] = (RawChCounts.ContainsKey(ch) ? RawChCounts[ch] : 0) + 1;
            }
        }

        /// <summary>v0.14.0：本次运行各频道解析次数，聊天页「运行诊断」里显示</summary>
        public static readonly Dictionary<int, int> RawChCounts = new Dictionary<int, int>();

        public static readonly List<ChatEntry> LiveChats = new List<ChatEntry>();
        // v0.14.0：去重键加上频道 + 时间窗。原来是 uid|正文 永久去重，
        // 同一个人在公会/队伍发过一句，再发到附近就被当成重复丢掉（附近=0 的根因）。
        static readonly Dictionary<string, DateTime> _chatSeen = new Dictionary<string, DateTime>();
        static bool ChatDup(string uid, string channel, string content)
        {
            string key = (channel ?? "") + "|" + (uid ?? "") + "|" + (content ?? "").Trim();
            DateTime last;
            DateTime now = DateTime.Now;
            bool dup = _chatSeen.TryGetValue(key, out last) && (now - last).TotalSeconds < 3;
            _chatSeen[key] = now;
            if (_chatSeen.Count > 4000)
            {
                var stale = new List<string>();
                foreach (var kv in _chatSeen)
                    if ((now - kv.Value).TotalSeconds > 60) stale.Add(kv.Key);
                foreach (var k in stale) _chatSeen.Remove(k);
                if (_chatSeen.Count > 6000) _chatSeen.Clear();
            }
            return dup;
        }
        public static readonly object ChatLock = new object();
        public static string Status = "未启动";
        public static string LearnDir = "";
        public static long Packets, TcpFrames, Matched, Bytes;
        // 2026-12-10：分方向统计。SIO_RCVALL 在部分环境（加速器 / 虚拟网卡 / WFP 代理）只回显
        // 「本机发出」的包，服务器下发的包一帧都收不到；界面却一直显示「抓包中」，用户只能看到
        // 「识别不到箱子」。有了这两个计数就能在界面和诊断包里直接把「单向抓包」暴露出来。
        public static long InFrames, OutFrames, InBytes, OutBytes;
        /// <summary>抓包套接字绑定的本机 IP（判断方向用）。空 = 未知，按「目的地址不是本机」猜。</summary>
        public static string LocalIp = "";
        public static DateTime StartedAt;

        /// <summary>抓包已运行秒数（未运行返回 0）</summary>
        public static int ElapsedSeconds
        {
            get { return Running ? (int)(DateTime.Now - StartedAt).TotalSeconds : 0; }
        }

        /// <summary>
        /// 只收到一个方向（要么只有本机发出的上行，要么只有服务器下发的下行）。
        /// 启动 20 秒 / 40 帧以内不判，避免刚开抓包就误报。
        /// </summary>
        public static bool OneWay
        {
            get
            {
                if (!Running) return false;
                if (ElapsedSeconds < 20) return false;
                if (InFrames + OutFrames < 40) return false;
                return InFrames == 0 || OutFrames == 0;
            }
        }

        /// <summary>单向抓包时给用户看的排查提示（双向正常时为空串）</summary>
        public static string OneWayHint
        {
            get
            {
                if (!OneWay) return "";
                string npcap = Backend == "raw"
                    ? "装上 Npcap（https://npcap.com，Wireshark 自带）后会自动改用链路层抓包，双向更可靠。"
                    : "当前已是链路层抓包，请把诊断包回报给开发者。";
                if (InFrames == 0)
                    return "只抓到了本机发出的包，服务器下发的包一帧都没收到 —— 箱子内容走的是下发方向，所以识别不到箱子。" +
                           "常见原因：游戏加速器 / VPN / 安全软件的流量接管，或抓包绑错了网卡。" +
                           "请关掉加速器、插网线直连后重启抓包再试；" + npcap;
                return "只抓到了服务器下发的包，本机发出的包一帧都没收到 —— 请重启抓包；仍然如此请回报诊断包。" + npcap;
            }
        }

        public static string FilterIp = "";
        public static int FilterPort = 0;
        public static bool AllTraffic;

        static Thread _th;
        static Thread _flushTh;
        static readonly object Lock = new object();
        static StreamWriter _dump;
        // v0.23.00：日志写盘搬离接收线程。原来是 AutoFlush 同步写，磁盘一慢就顶住收包；
        // 现在接收线程只入有界队列，独立线程批量 flush，满了丢弃并计数，抓包不受影响。
        static BlockingCollection<string> _dumpQ;
        static Thread _dumpTh;
        static long _dumpDropped;
        static long _dumpWritten;
        static string _dumpError = "";
        static readonly object _dumpLock = new object();
        public static long FrameErrors;
        public static string LastFrameError = "";
        public static long DumpDropped { get { return Interlocked.Read(ref _dumpDropped); } }
        /// <summary>v0.32.0：已写入日志的行数，和 DumpDropped 一起算真实丢包率。</summary>
        public static long DumpWritten { get { return Interlocked.Read(ref _dumpWritten); } }
        public static string DumpError { get { return _dumpError; } }
        static readonly List<Candidate> Cand = new List<Candidate>();
        static int _candId;

        // ---- 流重组与箱子重建 ----
        public static readonly Dictionary<string, StreamBuf> Streams = new Dictionary<string, StreamBuf>();
        public static readonly Dictionary<string, CapturedChest> Chests = new Dictionary<string, CapturedChest>();
        public const int MaxStreamBytes = 4 * 1024 * 1024;

        /// <summary>v4.03：XMPP(5222) 单独缓冲，附近/队伍等频道走这里，XML 明文</summary>
        public class XmppBuf
        {
            public byte[] Buf = new byte[0];
            public int Scanned;
        }

        public static readonly Dictionary<string, XmppBuf> XmppStreams = new Dictionary<string, XmppBuf>();

        public class StreamBuf
        {
            public MemoryStream Buf = new MemoryStream();
            public int Scanned;                 // 容器扫描位置
            public int ChatScanned;             // 聊天扫描位置
            // 跨帧续接状态
            public int pcx, pcy, pcz;
            public bool HasPos;                 // 是否解析到过玩家位置（否则坐标未知）
            // v3.70 重构：流式累积器（不依赖任何外层包裹格式）
            public Dictionary<int, string[]> Items = new Dictionary<int, string[]>();
            public Dictionary<int, string> Elf = new Dictionary<int, string>();
            // v0.18.0：货架商品（槽位 → 商品 + 售价）
            public Dictionary<int, ShelfRaw> ShelfItems = new Dictionary<int, ShelfRaw>();
            public int CurX, CurY, CurZ;
            public bool CurHasPos;
            public bool IsShelf;   // v4.30：这一段里出现了「价格物品」字段 → 杂货架
            public Dictionary<int, int> Dur = new Dictionary<int, int>();      // v0.10.12 槽位→已损耗耐久
            public Dictionary<int, string> Gems = new Dictionary<int, string>(); // v0.10.12 槽位→宝石载荷
            public Dictionary<int, string> Ench = new Dictionary<int, string>(); // v0.10.13 槽位→词条 id 列表（逗号分隔）
            public bool CurIsContainer;   // v4.32：坐标后面紧跟 0x12 长度域 = 容器报文（可能是空箱子）
            public bool FullFrame;        // v0.23.14：本帧带容器头 = 完整快照（可覆盖旧槽位）
            public bool AwaitMore;        // v0.24.3：容器块跨帧未收全，等下一帧补齐再解析
            public int MaxSlot = -1;      // v0.23.16：本帧出现过的最大槽位（含空槽），用来推断 30/150 格
            public int CurType;           // v0.23.02：容器类型（7/8=30格储物箱，28=150格海盗箱，0=未知）
            // v0.23.05：容器头坐标单独记一份——后续帧里出现的玩家/方块坐标不能覆盖它，
            // 否则物品会被挂到错误坐标（表现就是「坐标不对」/ 多出奇怪的箱子）
            public int ContainerX, ContainerY, ContainerZ;
            public bool HasContainerPos;
            public DateTime LastItemAt = DateTime.MinValue;
            public int StreamScan;              // 已扫到的字节位置
            public int MsgScan;                 // 2026-11-26：报文级容器扫描位置（0x0234 整块解析）
            public int WorldScan;               // v0.20：世界号扫描位置
            // 2026-11-26：TCP 序号去重/排序——报文级解析必须按序拼齐才不丢半截
            public uint NextSeq;
            public bool SeqInit;
            public int GapAt = -1;              // 2026-11-27：最近一次丢段的缓冲位置（之前的未收齐报文作废）
            public int PartialSig = int.MinValue;  // 2026-11-27：残缺报文已并到哪一步（避免重复落库）
            // 2026-12-09：TCP 乱序/漏段暂存。箱子报文一条几十 KB、拆成十几段，
            // 以前只要序号对不上就把正在拼的报文作废（开十次箱才碰上一次完整的）。
            public SortedDictionary<uint, byte[]> Pending = new SortedDictionary<uint, byte[]>();  // 序号 → 尚未到位的段
            public int PendingBytes;            // 暂存字节数（超过上限强制跳过，防内存涨）
            public DateTime GapSince = DateTime.MinValue;   // 缺口从什么时候开始等
        }

        /// <summary>v0.18.0：货架商品原始解析（槽位 → 商品 + 售价）</summary>
        public class ShelfRaw
        {
            public string id;
            public long cnt;
            public string priceItem;
            public long priceCnt;
            public int state;      // v0.19：field13 原值，2 = 已售出（待实机复核）
        }

        public class CapturedChest
        {
            public string Sig = "";
            public string Name = "";   // 用户命名
            public int cx, cy, cz;     // 容器包自带的方块坐标（v3.37 起精确到箱子）
            public bool HasCoord;      // false = 没解析到坐标，界面显示「未知」而不是 0,0,0
            public bool Stall;         // v4.29：同一段字节里出现了摊位方块 id（default:stall*）
            public int Capacity;       // v0.23.02：容器容量（150=海盗箱，30=储物箱，0=未知）
            public bool LastFull;      // v0.23.14：最近一次观测是不是容器头完整快照
            public DateTime LastPartialAt = DateTime.MinValue;   // 2026-11-29：最近一次「半包并集」时间（用于判断是否已稳定）
            public Dictionary<int, string[]> Slots = new Dictionary<int, string[]>(); // slot -> [itemId, count]
            public Dictionary<int, string> Elf = new Dictionary<int, string>();        // v3.91: slot -> code|suit|lvl|raw
            public Dictionary<int, int> Dur = new Dictionary<int, int>();              // v0.10.12: slot -> 已损耗耐久
            public Dictionary<int, string> Gems = new Dictionary<int, string>();       // v0.10.12: slot -> uid|id:lvl,...
            public Dictionary<int, string> Ench = new Dictionary<int, string>();       // v0.10.13: slot -> 词条id,词条id
            public DateTime First = DateTime.Now;
            public DateTime Last = DateTime.Now;
            public int CoordHits;
            public string Coord { get { return cx + "," + cy + "," + cz; } }
        }

        /// <summary>被丢弃的「玩家装备栏」次数</summary>
        public static long PlayerPanelSkipped = 0;
        /// <summary>2026-11-27：因含礼包类物品被整箱丢弃的次数（和玩家面板分开计数，便于定位）</summary>
        public static long GiftSkipped = 0;
        /// <summary>最近一个容器的类型值（7/8=30格储物箱，28=150格海盗箱；0=未知）</summary>
        public static int ContainerType = 0;

        // ---- v0.21.5：最近一次容器报文（背包页兜底 + 诊断） ----
        public static Dictionary<int, string[]> LastSlots;
        public static Dictionary<int, int> LastDur;
        public static string LastAt = "";
        public static int LastType = 0;
        public static bool LastHasCoord = false;
        public static string LastCoord = "";
        public static readonly object LastContainerLock = new object();
        public static List<ContainerSample> ContainerSamples = new List<ContainerSample>();

        public class ContainerSample
        {
            public string at;
            public int type;
            public bool hasCoord;
            public int slots;
            public string coord;
            public string sample;
        }

        /// <summary>记下最近一次容器报文（背包兜底 + 诊断）。hasCoord=false 的多半是玩家背包。</summary>
        public static void RememberContainer(Dictionary<int, string[]> slots, Dictionary<int, int> dur,
                                             int type, bool hasCoord, string coord, string tag = "")
        {
            lock (LastContainerLock)
            {
                LastSlots = slots;
                LastDur = dur;
                LastAt = DateTime.Now.ToString("HH:mm:ss");
                LastType = type;
                LastHasCoord = hasCoord;
                LastCoord = coord;
                ContainerSamples.Insert(0, new ContainerSample
                {
                    at = LastAt,
                    type = type,
                    hasCoord = hasCoord,
                    slots = slots == null ? 0 : slots.Count,
                    coord = coord,
                    sample = (slots == null ? "" : string.Join(",", slots.OrderBy(k => k.Key).Take(3)
                        .Select(k => (k.Value != null && k.Value.Length > 0 ? k.Value[0] : "")).ToArray()))
                        + (string.IsNullOrEmpty(tag) ? "" : " [" + tag + "]")
                });
                while (ContainerSamples.Count > 30) ContainerSamples.RemoveAt(ContainerSamples.Count - 1);
            }
        }

        static readonly Regex ItemRx = new Regex(
            @"^[a-z][a-z0-9_]{1,15}:[a-z0-9_]+$", RegexOptions.Compiled);
}
}
