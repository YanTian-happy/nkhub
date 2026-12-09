// NkHub · 59-capture-shell.cs（2026-11-29 从 50-capture.cs 拆出，逻辑未改）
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
                // 2026-12-10：分方向统计 + 单向抓包判定（界面顶部状态灯 / 诊断包都用这两个）
                backend = Backend,
                backendNote = BackendNote,
                localIp = LocalIp,
                inFrames = InFrames,
                outFrames = OutFrames,
                inBytes = InBytes,
                outBytes = OutBytes,
                oneWay = OneWay,
                oneWayHint = OneWayHint,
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
                // 2026-12-09：TCP 重组诊断
                msgReordered = MsgReordered,
                msgRescued = MsgRescued,
                msgGapPartial = MsgGapPartial,
                msgTooLarge = MsgTooLarge,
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
