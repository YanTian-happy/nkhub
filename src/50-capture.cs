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

    // ==================== 抓包引擎 ====================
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
        // v3.99：相对游戏窗口左上角的坐标，换窗口位置不用重新标定
        public static string ServerName = "";        // 当前区服名（聊天归属用，v3.40）
        // v4.37：GitHub 为主源（发版会同步推上去），Gitee 镜像作备用；用户清空则完全不联网
        // 之前 Gitee 为主，但镜像长期停在 3.45，导致更新检查永远看不到新版本
        public static string UpdateBase = "https://raw.githubusercontent.com/YanTian-happy/NKhub/main/docs";
        public static string UpdateBaseAlt = "https://gitee.com/YanT114514/nkhub/raw/main/docs";
        public static string FeedbackUrl = "";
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
        public static DateTime StartedAt;
        public static string FilterIp = "";
        public static int FilterPort = 0;
        public static bool AllTraffic;

        static Socket _sock;
        static Thread _th;
        static Thread _flushTh;
        static readonly object Lock = new object();
        static StreamWriter _dump;
        // v0.23.00：日志写盘搬离接收线程。原来是 AutoFlush 同步写，磁盘一慢就顶住收包；
        // 现在接收线程只入有界队列，独立线程批量 flush，满了丢弃并计数，抓包不受影响。
        static BlockingCollection<string> _dumpQ;
        static Thread _dumpTh;
        static long _dumpDropped;
        static string _dumpError = "";
        static readonly object _dumpLock = new object();
        public static long FrameErrors;
        public static string LastFrameError = "";
        public static long DumpDropped { get { return Interlocked.Read(ref _dumpDropped); } }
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
                string localIp = LocalIpFor(FilterIp.Length > 0 ? FilterIp : "223.5.5.5");
                _sock = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
                _sock.Bind(new IPEndPoint(IPAddress.Parse(localIp), 0));
                _sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.HeaderIncluded, true);
                // SIO_RCVALL
                _sock.IOControl(unchecked((int)0x98000001), new byte[] { 1, 0, 0, 0 }, null);
                _sock.ReceiveBufferSize = 8 * 1024 * 1024;
            }
            catch (Exception ex)
            {
                Status = "启动失败: " + ex.Message;
                return "启动失败（需要管理员权限）: " + ex.Message;
            }

            LearnDir = Path.Combine(Store.DataDir, "dump");
            Directory.CreateDirectory(LearnDir);
            // v0.23.00：启动前先按「≤200MB / 旧日志 ≤9 份」清理，加上本次新日志刚好不超过 10 份
            PruneDumps(200L * 1024 * 1024, 9);
            string fp = Path.Combine(LearnDir,
                "capture_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
            try
            {
                var w = new StreamWriter(fp, false, new UTF8Encoding(false)) { AutoFlush = false };
                w.WriteLine("# NkHub capture  " + DateTime.Now);
                w.WriteLine("# filterIp=" + FilterIp + " port=" + FilterPort + " all=" + AllTraffic);
                w.Flush();
                var q = new BlockingCollection<string>(new ConcurrentQueue<string>(), 20000);
                lock (_dumpLock) { _dump = w; _dumpQ = q; _dumpError = ""; _dumpDropped = 0; }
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
                            lock (sb) { FlushStreamIfIdle(sb, false); }
                        }
                    }
                    catch { Diag.Swallowed++; }
                }
            }) { IsBackground = true, Name = "nk-flush" };
            _flushTh.Start();

            _th = new Thread(Loop) { IsBackground = true, Name = "nk-capture" };
            _th.Start();

            return "已开始 · 输出 " + fp;
        }

        public static string Stop()
        {
            if (!Running) return "未在运行";
            Running = false;
            try { if (_sock != null) _sock.Close(); } catch { Diag.Swallowed++; }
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
            try
            {
                while (true)
                {
                    string line;
                    if (!q.TryTake(out line, 500))
                    {
                        if (q.IsCompleted) break;
                        w.Flush();
                        continue;
                    }
                    w.WriteLine(line);
                    if (++n % 200 == 0) w.Flush();
                }
                w.Flush();
            }
            catch (Exception ex)
            {
                _dumpError = "日志写入失败，已自动关闭：" + ex.Message;
                DiagLog(_dumpError);
            }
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

        static void Loop()
        {
            var buf = new byte[65535];
            while (Running)
            {
                int n;
                try { n = _sock.Receive(buf); }
                catch { if (!Running) break; continue; }

                Packets++;
                Bytes += n;
                if (n < 20) continue;

                // v0.23.00：单帧解析异常不再打死接收线程（以前一个 IOException 就让它静默退出，
                // Running 还是 true，界面一直显示「抓包中」却收不到东西）
                try
                {
                int ihl = (buf[0] & 0x0F) * 4;
                if (buf[9] != 6) continue;                    // 只处理 TCP
                string src = new IPAddress(buf.Skip(12).Take(4).ToArray()).ToString();
                string dst = new IPAddress(buf.Skip(16).Take(4).ToArray()).ToString();

                if (!AllTraffic)
                {
                    if (FilterIp.Length > 0 && src != FilterIp && dst != FilterIp) continue;
                }

                int tcp = ihl;
                if (n < tcp + 20) continue;
                int sport = (buf[tcp] << 8) | buf[tcp + 1];
                int dport = (buf[tcp + 2] << 8) | buf[tcp + 3];
                int off = ((buf[tcp + 12] >> 4) & 0x0F) * 4;
                int plen = n - tcp - off;
                if (plen <= 0) continue;
                // 2026-11-26：TCP 序号（报文级容器解析要按序号排序、丢重传）
                uint seq = ((uint)buf[tcp + 4] << 24) | ((uint)buf[tcp + 5] << 16)
                         | ((uint)buf[tcp + 6] << 8) | buf[tcp + 7];

                if (FilterPort > 0 && sport != FilterPort && dport != FilterPort) continue;

                TcpFrames++;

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
                if (isCandidate) Matched++;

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

                string dirTag = (src == FilterIp) ? "S>C" : "C>S";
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
                    FrameErrors++;
                    LastFrameError = ex.GetType().Name + "：" + ex.Message;
                    if (FrameErrors <= 20) DiagLog("单帧解析异常（第 " + FrameErrors + " 次）：" + LastFrameError);
                }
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

        /// <summary>把解密后的下行数据追加到流缓冲，按长度块解析容器内容</summary>
        static void Feed(string key, byte[] dec, bool chestMsg, uint seq)
        {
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
                // 2026-11-26：按 TCP 序号排序 + 丢弃重传。
                // 报文级容器解析要求字节流严格有序；重复段会让 f2 长度域错位、把整箱读残。
                if (!sb.SeqInit) { sb.SeqInit = true; sb.NextSeq = seq; }
                else if (seq != sb.NextSeq)
                {
                    bool wrapped = seq < sb.NextSeq && (sb.NextSeq - seq) > 0x80000000u;
                    if (!wrapped && seq < sb.NextSeq) return;   // 重传 / 乱序旧段：丢弃
                    // 中间漏了一段：这条流上没走完的报文永远补不齐，作废并从这个位置重新扫，
                    // 否则扫描位置会永久卡在那条残缺报文上（实测：150 格箱差 183 字节就整条流不再解析）
                    sb.GapAt = (int)sb.Buf.Length;
                    sb.MsgScan = (int)sb.Buf.Length;
                    MsgGapResets++;
                    sb.NextSeq = seq;
                }
                sb.NextSeq += (uint)dec.Length;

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

        /// <summary>登记一个容器观测：按内容签名去重</summary>
        // ==================== 2026-11-27：落库入口按来源拆分（模块独立性） ====================
        // 每个来源只走自己的入口，身份启发式不再互相串：
        //   报文级箱子（msgid 0x0234）→ EmitChestSnapshot  ：零启发式，坐标 + 槽位 + 容量
        //   旧字节流（ScanStreamItems）→ EmitLegacyContainer：玩家装备栏 / 礼包 / 背包 / 货架
        //   货架                       → EmitShelf（单独文件）
        // 约束由 tools\module-guard.py 检查：报文级模块不得出现 LegacyIdentityOk / EmitLegacyContainer。

        static DateTime _lastAutoImport = DateTime.MinValue;
        static readonly object _autoLock = new object();

        /// <summary>坐标合理性校验：只排除明显不是坐标的值，不再按地图写死范围</summary>
        static bool PlausibleCoord(long x, long y, long z)
        {
            return x > -1000000 && x < 1000000
                && y > -4096 && y < 4096
                && z > -1000000 && z < 1000000;
        }

        /// <summary>field19 里的 durable / gems 暂存（每次 ParseOneItem 重置）</summary>
        static int LastDurable = 0;
        static string LastGems = "";
        static string LastPriceItem = "";     // v0.18.0：货架售价物品
        static long LastPriceCnt = 0;         // v0.18.0：货架售价数量
        static int LastState = 0;             // v0.19：货架状态位（field13）
        static readonly List<string> GemPayloads = new List<string>();   // v0.10.18：field19 每出现一次 = 一颗宝石
        static readonly List<int> EnchIds = new List<int>();   // v0.10.13：field6 重复 = 词条 id

        // ==================== 2026-11-26：报文级容器解析（对齐「仓库管理中枢 v2.5」） ====================
        // 依据（本机 dump 实测）：
        //   报文 = [2B 长度 ^0xA5][2B msgid ^0xA5][body]，容器 msgid = 0x0234（解密后第 3、4 字节 91 A7）
        //   body.f1 = 坐标 { f1=cx f2=cy f3=cz }
        //   body.f2 = 容器整块：f1 = 容量类型 { f1=type }（28=150 格，7/8=30 格）
        //                        f2 × N = 槽位 { f1=slot，f2=物品，f3=数量，f5=耐久 }
        //                         物品 { f2=itemId，f3=数量，f5=耐久，f6=词条id…，f19=宝石 }
        //                         空槽位（12 00）= 该格没东西
        //   一条报文就是一份完整快照，先收齐整条再解析，天然不丢半截、也不串箱。

        static bool ReadVarint(byte[] b, ref int i, int n, out long val)
        {
            val = 0;
            int shift = 0;
            while (i < n)
            {
                byte c = b[i++];
                val |= (long)(c & 0x7F) << shift;
                if ((c & 0x80) == 0) return true;
                shift += 7;
                if (shift > 63) return false;
            }
            return false;
        }

        /// <summary>v3.91：把 code|suit|lvl|raw 写进物品</summary>
        /// <summary>v0.10.13：词条 id 列表 → 名字（名字取自 enchant_map.json）</summary>
        static void ApplyEnchants(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            try
            {
                var list = new List<EnchantInfo>();
                foreach (var seg in val.Split(','))
                {
                    int eid;
                    if (!int.TryParse(seg, out eid)) continue;
                    string nm;
                    if (!Store.EnchantMap.TryGetValue(eid.ToString(), out nm) || string.IsNullOrEmpty(nm))
                        nm = "#" + eid;
                    list.Add(new EnchantInfo { id = eid, name = nm });
                }
                if (list.Count > 0) it.enchants = list;
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>v0.10.12：把 "uid|id:lvl,id:lvl" 解析成宝石列表（名字待映射）</summary>
        static void ApplyGems(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            try
            {
                // v0.10.18：多颗宝石用 ";" 分隔
                var all = new List<GemInfo>();
                foreach (var one in val.Split(';'))
                {
                    var gi = ApplyOneGem(one);
                    if (gi != null) all.Add(gi);
                }
                if (all.Count > 0)
                {
                    it.gems = all;
                    it.gemCount = all.Count;
                }
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>v0.10.18：单颗宝石 "uid|id:lvl,id:lvl" → GemInfo</summary>
        static GemInfo ApplyOneGem(string val)
        {
            if (string.IsNullOrEmpty(val)) return null;
            try
            {
                var parts = val.Split('|');
                if (parts.Length < 2) return null;
                long uid;
                long.TryParse(parts[0], out uid);
                var list = new List<GemInfo>();
                foreach (var seg in parts[1].Split(','))
                {
                    if (string.IsNullOrEmpty(seg)) continue;
                    var kv2 = seg.Split(':');
                    if (kv2.Length != 2) continue;
                    int eid, elvl;
                    if (!int.TryParse(kv2[0], out eid)) continue;
                    int.TryParse(kv2[1], out elvl);
                    string gname, ename;
                    Store.GemNames.TryGetValue(uid.ToString(), out gname);
                    Store.GemEffectNames.TryGetValue(eid.ToString(), out ename);
                    if (list.Count == 0)
                    {
                        list.Add(new GemInfo
                        {
                            gem_id = (int)uid,
                            name = gname ?? "",
                            effects = new List<GemEffect> { new GemEffect { id = eid, level = elvl, name = ename ?? "" } }
                        });
                    }
                    else
                    {
                        list[0].effects.Add(new GemEffect { id = eid, level = elvl, name = ename ?? "" });
                    }
                }
                return list.Count > 0 ? list[0] : null;
            }
            catch { return null; }
        }

        static void ApplyElf(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            var p = val.Split('|');
            if (p.Length < 3) return;
            it.elfCode = p[0];
            int suit, lvl;
            int.TryParse(p[1], out suit);
            int.TryParse(p[2], out lvl);
            it.elfSuit = suit;
            it.elfLevel = lvl;
            it.elfRaw = p.Length > 3 ? p[3] : "";
        }

        public static object ImportToStore()
        {
            List<CapturedChest> snapshot;
            lock (Lock) snapshot = Chests.Values.ToList();
            if (snapshot.Count == 0)
                return new { ok = false, message = "还没抓到箱子，先开一次箱子", importable = 0, skipped = 0 };

            int added = 0, updated = 0, items = 0, skipped = 0;
            double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            // v0.12.5：把「这次真的变了哪些箱子」算出来一起推给界面。
            // 之前事件只有 3 个数字，前端只能整表重拉 /api/chests + 明细，150 件的箱子要等两轮 400ms。
            var changedChests = new List<object>();
            var seenChests = new List<object>();

            lock (Store.ChestLock)
            {
                foreach (var c in snapshot)
                {
                    if (!c.HasCoord) { skipped++; continue; }
                    string label = c.Name;
                    if (string.IsNullOrEmpty(label)) label = MatchChest(c).Item2;

                    var chest = Store.Chests.FirstOrDefault(x => x.cx == c.cx && x.cy == c.cy && x.cz == c.cz);
                    bool isNewChest = false;
                    string oldLabel = null;
                    int oldCapacity = 0;
                    if (chest == null)
                    {
                        chest = new Chest { cx = c.cx, cy = c.cy, cz = c.cz, firstSeen = now };
                        Store.Chests.Add(chest);
                        added++;
                        isNewChest = true;
                    }
                    else
                    {
                        updated++;
                        oldLabel = chest.label;
                        oldCapacity = chest.capacity;
                    }

                    if (!string.IsNullOrEmpty(label)) chest.label = label;
                    // v3.71：先比对新旧内容，只有真的变了才刷新时间，
                    // 否则每次导入把所有箱子时间刷成同一个 → 排序永远是乱的。
                    bool changed = chest.itemEntries != c.Slots.Count;
                    if (!changed && chest.itemEntries > 0)
                    {
                        int same = 0;
                        foreach (var kv in c.Slots)
                        {
                            long cc2; long.TryParse(kv.Value[1], out cc2);
                            var old = Store.Items.FirstOrDefault(x =>
                                x.cx == c.cx && x.cy == c.cy && x.cz == c.cz && x.slot == kv.Key);
                            if (old != null && old.itemId == kv.Value[0] && old.count == (int)cc2) same++;
                            else { changed = true; break; }
                        }
                    }
                    // v4.35：0 件的空观测默认不清空（防部分帧 / 假空箱）
                    // v0.23.06：但已经确认容器类型（7/8/28）时，空就是真空箱——清掉旧物品并广播
                    if (c.Slots.Count == 0 && chest.itemEntries > 0)
                    {
                        if (c.Capacity > 0 || c.LastFull)
                        {
                            Store.Items.RemoveAll(i => i.cx == c.cx && i.cy == c.cy && i.cz == c.cz);
                            chest.itemEntries = 0;
                            chest.slotCount = 0;
                            changed = true;
                        }
                        else { skipped++; continue; }
                    }
                    // v4.36：槽位数与物品数在导入末尾按实际库记录回填，避免部分帧把统计改小
                    // v4.29：认出摊位方块 → 直接记成 8 格货架（capacity=8 时列表默认隐藏）
                    if (c.Stall && chest.capacity != 150 && chest.capacity != 30) chest.capacity = 8;
                    // v0.23.02：抓包解析到真实容器类型时覆盖容量（7/8=30，28=150），
                    // 以前只有库导入才有容量，实时抓的箱子 capacity=0 会被前端按格数瞎猜
                    if (c.Capacity > 0) chest.capacity = c.Capacity;
                    // v3.72：只要本次观测到它，就用「抓到它的时刻」刷新，
                    // 不要求内容变化——否则同一个箱子反复开也不会排到前面。
                    // 每个箱子用各自的 c.Last，所以时间不会全变成一样。
                    chest.lastSeen = c.Last > new DateTime(2000, 1, 1)
                        ? new DateTimeOffset(c.Last).ToUnixTimeSeconds() : now;
                    if (changed) chest.syncCount++;
                    if (chest.firstSeen <= 0)
                        chest.firstSeen = c.First > new DateTime(2000, 1, 1)
                            ? new DateTimeOffset(c.First).ToUnixTimeSeconds() : now;

                    // v0.12.5：变了 / 新出现的箱子才带上完整摘要（通常就 1 个），
                    // 只是「又开了一次」的箱子只带坐标+时间，够界面重排就够了。
                    // 注意：上面只比了 itemId/count，宝石、附魔、耐久变了它是看不出来的，
                    // 所以「刚抓到的箱子」（c.Last 就是这一刻）也一律算变——重新开同一个箱子时
                    // 明细必须重拉，否则界面会留着上一次的宝石/耐久。
                    bool fresh = c.Last > DateTime.Now.AddSeconds(-3);
                    bool needSummary = isNewChest || changed || fresh ||
                                       !string.Equals(oldLabel, chest.label) || oldCapacity != chest.capacity;

                    // v3.55 增量合并（借鉴仓库管理中枢）：
                    //   按 (坐标,槽位) 就地更新，而不是整箱删除重建；
                    //   本次观测里消失的槽位才移除，避免来回开箱丢数据。
                    var existing = Store.Items
                        .Where(i => i.cx == c.cx && i.cy == c.cy && i.cz == c.cz)
                        .GroupBy(i => i.slot)
                        .ToDictionary(g => g.Key, g => g.First());

                    // v3.90: snapshot before merge, used to compute "last change"
                    var oldSnap = existing.ToDictionary(
                        kv => kv.Key, kv => kv.Value.itemId + "|" + kv.Value.count);

                    foreach (var kv in c.Slots)
                    {
                        long cnt;
                        long.TryParse(kv.Value[1], out cnt);
                        var meta = Store.Lookup(kv.Value[0]);
                        ChestItem it;
                        string elfVal;
                        c.Elf.TryGetValue(kv.Key, out elfVal);
                        int durVal = 0;
                        c.Dur.TryGetValue(kv.Key, out durVal);
                        string gemVal;
                        c.Gems.TryGetValue(kv.Key, out gemVal);
                        string enchVal;
                        c.Ench.TryGetValue(kv.Key, out enchVal);
                        // v0.15.6：宝石明细按槽位缓存，槽位里的物品换掉后旧明细必须作废，
                        // 否则会把上一件装备的宝石套到现在的材料上（历史脏数据就是这么来的）。
                        // 另外不能镶宝石的物品（材料/矿石/破損装备）一律不套宝石明细。
                        bool gemOk = Store.ItemCanCarryGems(kv.Value[0]);
                        if (existing.TryGetValue(kv.Key, out it))
                        {
                            if (!string.Equals(it.itemId, kv.Value[0], StringComparison.Ordinal))
                            {
                                c.Gems.Remove(kv.Key);   // 丢弃上一件物品残留的宝石明细
                                it.gems = null;
                                it.gemCount = 0;
                                gemVal = null;
                            }
                            it.itemId = kv.Value[0];
                            it.count = (int)cnt;
                            it.name = meta != null ? (meta.name ?? "") : "";
                            // v0.10.08：新数据没有附魔/宝石时，保留已有的（否则每次重启都会被清空）
                            if (!string.IsNullOrEmpty(elfVal)) ApplyElf(it, elfVal);
                            if (durVal > 0) it.durable = durVal;                       // v0.10.12
                            if (gemOk) ApplyGems(it, gemVal);
                            else { it.gems = null; it.gemCount = 0; }                  // v0.15.6
                            ApplyEnchants(it, enchVal);                                // v0.10.13
                            existing.Remove(kv.Key);
                        }
                        else
                        {
                            var ni = new ChestItem
                            {
                                cx = c.cx, cy = c.cy, cz = c.cz,
                                slot = kv.Key,
                                itemId = kv.Value[0],
                                count = (int)cnt,
                                name = meta != null ? (meta.name ?? "") : ""
                            };
                            ApplyElf(ni, elfVal);
                            if (durVal > 0) ni.durable = durVal;
                            if (gemOk) ApplyGems(ni, gemVal);                          // v0.15.6
                            ApplyEnchants(ni, enchVal);
                            Store.Items.Add(ni);
                        }
                        items++;
                    }

                    // v3.90: compute latest change (largest delta) before removing stale slots
                    // v3.91：观测可能是「部分帧」（只发了一部分槽位），
                    // 这种情况下消失的槽位不算被拿走，否则会刷出一堆假 removed。
                    bool fullObs = c.LastFull || c.Slots.Count >= oldSnap.Count;
                    try
                    {
                        string bestKind = null, bestItem = null;
                        int bestSlot = 0, bestCount = 0, bestMag = 0;
                        foreach (var kv in c.Slots)
                        {
                            long cnt; long.TryParse(kv.Value[1], out cnt);
                            string nv = kv.Value[0] + "|" + cnt;
                            string ov;
                            if (!oldSnap.TryGetValue(kv.Key, out ov))
                            {
                                if (Math.Abs((int)cnt) > bestMag)
                                {
                                    bestMag = Math.Abs((int)cnt);
                                    bestKind = "added"; bestSlot = kv.Key;
                                    bestItem = kv.Value[0]; bestCount = (int)cnt;
                                }
                            }
                            else if (ov != nv)
                            {
                                int oldCnt = 0;
                                int.TryParse(ov.Substring(ov.LastIndexOf('|') + 1), out oldCnt);
                                int delta = (int)cnt - oldCnt;
                                if (Math.Abs(delta) > bestMag)
                                {
                                    bestMag = Math.Abs(delta);
                                    bestKind = "changed"; bestSlot = kv.Key;
                                    bestItem = kv.Value[0]; bestCount = delta;
                                }
                            }
                        }
                        // v3.90：观测可能是「部分帧」（只发了一部分槽位），
                        // 这种情况下消失的槽位不算被拿走，否则会刷出一堆假 removed。
                        foreach (var kv in oldSnap)
                        {
                            if (!fullObs) break;
                            if (c.Slots.ContainsKey(kv.Key)) continue;
                            int oldCnt = 0;
                            int.TryParse(kv.Value.Substring(kv.Value.LastIndexOf('|') + 1), out oldCnt);
                            if (Math.Abs(oldCnt) > bestMag)
                            {
                                bestMag = Math.Abs(oldCnt);
                                bestKind = "removed"; bestSlot = kv.Key;
                                bestItem = kv.Value.Substring(0, kv.Value.LastIndexOf('|'));
                                bestCount = oldCnt;
                            }
                        }
                        if (bestKind != null)
                        {
                            var bm = Store.Lookup(bestItem);
                            chest.lastKind = bestKind;
                            chest.lastSlot = bestSlot;
                            chest.lastItemId = bestItem;
                            chest.lastName = bm != null ? (bm.name ?? "") : bestItem;
                            chest.lastCount = bestCount;
                            chest.lastAt = c.Last > new DateTime(2000, 1, 1)
                                ? new DateTimeOffset(c.Last).ToUnixTimeSeconds() : now;
                        }
                    }
                    catch { Diag.Swallowed++; }
                    // 剩下的就是本次没见到的槽位（箱子被清空/移动）
                    // v4.36：部分帧（只收到一部分槽位）不删除已有物品，否则多帧抓同一个箱子会互相覆盖、物品越来越少
                    if (fullObs)
                    {
                        foreach (var gone in existing.Values) Store.Items.Remove(gone);
                    }
                    // v4.36：统计值按库里实际记录数回填（部分帧不会把「29 件」改成「1 件」）
                    int realCount = 0;
                    foreach (var it in Store.Items)
                        if (it.cx == c.cx && it.cy == c.cy && it.cz == c.cz) realCount++;
                    chest.slotCount = realCount;
                    chest.itemEntries = realCount;
                    // v4.36：摘要/seen 放到统计回填之后再生成，事件里带的是准确数量
                    if (needSummary) changedChests.Add(Store.ChestSummary(chest));
                    seenChests.Add(new { coord = chest.cx + "," + chest.cy + "," + chest.cz, t = (long)(chest.lastSeen * 1000) });
                }
            }

            if (added + updated == 0)
                return new { ok = false, message = "所有箱子都没有坐标，无法放进箱子内容", importable = 0, skipped };

            // v3.75：先让界面拿到数据，磁盘写盘放到后台（1MB JSON 同步写要 300-400ms）
            string save = "后台保存";
            ThreadPool.QueueUserWorkItem(_ => { try { Store.SaveChests(); } catch { Diag.Swallowed++; } });
            try
            {
                Server.ImportCount++;
                Server.LastImport = DateTime.Now.ToString("HH:mm:ss.fff") + " (+" + added + "/~" + updated + " " + items + "件)";
                Server.Broadcast("chest_import", new { added = added, updated = updated, items = items, changed = changedChests, seen = seenChests });
            }
            catch { Diag.Swallowed++; }
            return new
            {
                ok = true,
                added,
                updated,
                items,
                skipped,
                chests = Store.Chests.Count,
                save,
                message = "已导入箱子内容：新增 " + added + " 个、更新 " + updated + " 个，物品 " + items + " 条" +
                          (skipped > 0 ? "（" + skipped + " 个没坐标已跳过）" : "")
            };
        }

        /// <summary>用内容指纹在 warehouse.db 快照里反查这是哪个箱子</summary>
        static Tuple<string, string, int> MatchChest(CapturedChest cap)
        {
            if (cap.Slots.Count == 0 || Store.Items.Count == 0) return Tuple.Create("", "", 0);

            // 按坐标聚合快照
            var byChest = Store.Items
                .GroupBy(i => i.cx + "," + i.cy + "," + i.cz)
                .ToDictionary(g => g.Key, g => g.ToDictionary(i => i.slot, i => i.itemId));

            string bestCoord = "";
            string bestLabel = "";
            double bestScore = 0;

            foreach (var kv in byChest)
            {
                var dbSlots = kv.Value;
                if (dbSlots.Count == 0) continue;
                int hit = 0;
                foreach (var s in cap.Slots)
                {
                    string id;
                    if (dbSlots.TryGetValue(s.Key, out id) && id == s.Value[0]) hit++;
                }
                double score = (double)hit / cap.Slots.Count;
                if (score > bestScore) { bestScore = score; bestCoord = kv.Key; }
            }

            if (bestScore < 0.5) return Tuple.Create("", "", (int)(bestScore * 100));

            var chest = Store.Chests.FirstOrDefault(c => c.cx + "," + c.cy + "," + c.cz == bestCoord);
            if (chest != null) bestLabel = chest.label;
            return Tuple.Create(bestCoord, bestLabel ?? "", (int)(bestScore * 100));
        }

        /// <summary>v0.10.09：按坐标忘掉抓包容器 —— 删除箱子时必须调用，
        /// 否则 captured.json 里还留着，下次 ImportToStore 会把箱子「复活」</summary>
        public static int ForgetCoord(int cx, int cy, int cz)
        {
            int n = 0;
            lock (Lock)
            {
                var keys = Chests.Where(kv => kv.Value.cx == cx && kv.Value.cy == cy && kv.Value.cz == cz)
                                 .Select(kv => kv.Key).ToList();
                foreach (var k in keys) { Chests.Remove(k); n++; }
                if (n > 0) _dirty = true;
            }
            if (n > 0) Save(true);
            return n;
        }

        /// <summary>v0.10.09：解析诊断 —— 打开后把每次解析出的槽位写 parse.log</summary>
        public static bool ParseLog = false;
        /// <summary>v0.10.11：单独开关——记录每条物品记录的原始字节</summary>
        public static bool ParseItemRawLog = false;
        static readonly object _plLock = new object();

        static void LogParse(int px, int py, int pz, Dictionary<int, string[]> slots, bool shelf)
        {
            if (!ParseLog) return;
            try
            {
                var sb2 = new StringBuilder();
                sb2.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ')
                   .Append(px).Append(',').Append(py).Append(',').Append(pz)
                   .Append(shelf ? " SHELF" : "")
                   .Append(" slots=").Append(slots.Count);
                foreach (var kv in slots.OrderBy(k => k.Key))
                    sb2.Append(" [").Append(kv.Key).Append('=').Append(kv.Value[0]).Append('x').Append(kv.Value[1]).Append(']');
                sb2.AppendLine();
                lock (_plLock)
                {
                    File.AppendAllText(Path.Combine(Store.DataDir, "parse.log"), sb2.ToString(), new UTF8Encoding(false));
                }
            }
            catch { Diag.Swallowed++; }
        }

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

        // ---- 桌面交互（供设置面板调用）----

        public static void ExitApp()
        {
            ExitRequested = true;
            try { Save(true); Stop(); } catch { Diag.Swallowed++; }
            try
            {
                var w = MainWindow;
                if (w != null && !w.IsDisposed)
                {
                    w.BeginInvoke((Action)(() => { try { w.Close(); } catch { Diag.Swallowed++; } Application.Exit(); }));
                    return;
                }
            }
            catch { Diag.Swallowed++; }
            try { Environment.Exit(0); } catch { Application.Exit(); }
        }

        /// <summary>统计时间戳晚于 after 的聊天条数（v3.48 供「N 条后刷新」用）</summary>
        public static int ChatCountAfter(long afterMs)
        {
            int n = 0;
            try
            {
                foreach (var c in Store.Chats)
                    if (new DateTimeOffset(c.time).ToUnixTimeMilliseconds() > afterMs) n++;
            }
            catch { Diag.Swallowed++; }
            try
            {
                lock (ChatLock)
                {
                    foreach (var c in LiveChats)
                        if (new DateTimeOffset(c.time).ToUnixTimeMilliseconds() > afterMs) n++;
                }
            }
            catch { Diag.Swallowed++; }
            return n;
        }

        /// <summary>最近一条聊天的时间戳（毫秒），供长轮询判断是否有新消息</summary>
        public static long ChatLatestMs()
        {
            long max = 0;
            try
            {
                foreach (var c in Store.Chats)
                {
                    long t = new DateTimeOffset(c.time).ToUnixTimeMilliseconds();
                    if (t > max) max = t;
                }
            }
            catch { Diag.Swallowed++; }
            try
            {
                lock (ChatLock)
                {
                    foreach (var c in LiveChats)
                    {
                        long t = new DateTimeOffset(c.time).ToUnixTimeMilliseconds();
                        if (t > max) max = t;
                    }
                }
            }
            catch { Diag.Swallowed++; }
            return max;
        }

        public static object StatusJson()
        {
            List<Candidate> snapshot;
            lock (Lock) snapshot = Cand.Skip(Math.Max(0, Cand.Count - 200)).ToList();
            return new
            {
                running = Running,
                chatOn = CaptureChat,
                chestOn = CaptureChest,
                liveChats = LiveChats.Count,
                status = Status,
                packets = Packets,
                tcpFrames = TcpFrames,
                matched = Matched,
                bytes = Bytes,
                elapsed = Running ? (int)(DateTime.Now - StartedAt).TotalSeconds : 0,
                filterIp = FilterIp,
                filterPort = FilterPort,
                allTraffic = AllTraffic,
                dumpDir = LearnDir,
                dumpDropped = DumpDropped,
                dumpError = _dumpError,
                frameErrors = FrameErrors,
                lastFrameError = LastFrameError,
                // v0.26：全进程「静默吞掉的异常」累计数（catch { Diag.Swallowed++; }）
                swallowed = Diag.Swallowed,
                // v4.34：箱子解析诊断
                coordsSeen = CoordsSeen,
                containerFlags = ContainerFlags,
                emptyEmitted = EmptyEmitted,
                stallSkipped = StallSkipped,
                shelfEmitted = ShelfEmitted,   // v0.18.0：货架落库次数
                // v0.20：货架页用的「当前世界号」诊断
                worldId = CurrentWorldId,
                worldHits = WorldHits,
                lastWorldAt = LastWorldAt,
                lastWorldSrc = LastWorldSrc,
                            playerPanelSkipped = PlayerPanelSkipped,                            giftSkipped = GiftSkipped,
                // 2026-11-27：报文级解析诊断（看是没收齐还是解析失败）
                msgContainers = MsgContainers,
                msgSlots = MsgSlotTotal,
                msgWaiting = MsgWaiting,
                msgParseFail = MsgParseFail,
                msgGapResets = MsgGapResets,
                msgStallSkips = MsgStallSkips,
                coordSamples = CoordSamples.ToArray(),   // v4.35
                candidates = snapshot.Select(c => new
                {
                    id = c.id, time = c.time, dir = c.dir,
                    length = c.length, itemHits = c.itemHits,
                    sample = c.sample, hexHead = c.hexHead
                }).ToList()
            };
        }
    }
}
