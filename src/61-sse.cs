using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace NkHub
{
    public partial class Server
    {
        // ===== v3.58：SSE 实时推送（借鉴仓库管理中枢的 /api/events）=====
        // v3.62：诊断计数（开箱 → 导入 → 推送 各环节是否走到）
        public static long BoxSyncCount, ImportCount;
        public static long FramesScanned;      // v3.77：只保留一个有用计数
        public static string LastFlatPos = "";
        public static string LastBoxSync = "", LastImport = "", LastBroadcast = "";
        public static int SseClients { get { lock (SseSubs) return SseSubs.Count; } }

        static readonly List<System.Collections.Concurrent.BlockingCollection<string>> SseSubs =
            new List<System.Collections.Concurrent.BlockingCollection<string>>();

        /// <summary>向所有已连接的界面推送事件</summary>
        public static void Broadcast(string evt, object data)
        {
            string msg;
            try { msg = "event: " + evt + "\ndata: " + Store.Ser.Serialize(data) + "\n\n"; }
            catch { return; }
            List<System.Collections.Concurrent.BlockingCollection<string>> list;
            lock (SseSubs)
            {
                list = SseSubs.ToList();
                LastBroadcast = DateTime.Now.ToString("HH:mm:ss.fff");
            }
            foreach (var q in list)
            {
                try { if (!q.IsAddingCompleted) q.Add(msg); } catch { Diag.Swallowed++; }
            }
            // v0.23.00：同时转发给声明了 events 权限的进程插件（后台队列，不阻塞抓包）
            try { Modules.PublishEvent(evt, data); } catch { Diag.Swallowed++; }
        }

        static void HandleSse(HttpListenerContext ctx)
        {
            var res = ctx.Response;
            var q = new System.Collections.Concurrent.BlockingCollection<string>(512);
            try
            {
                res.StatusCode = 200;
                res.ContentType = "text/event-stream; charset=utf-8";
                res.Headers["Cache-Control"] = "no-cache, no-transform";
                res.Headers["X-Accel-Buffering"] = "no";
                res.SendChunked = true;
                res.KeepAlive = true;
                lock (SseSubs) SseSubs.Add(q);

                var os = res.OutputStream;
                var head = Encoding.UTF8.GetBytes(": connected\n\n");
                os.Write(head, 0, head.Length);
                os.Flush();

                while (true)
                {
                    string msg;
                    bool got = false;
                    try { got = q.TryTake(out msg, 15000); } catch { break; }
                    if (got && msg != null)
                    {
                        var b = Encoding.UTF8.GetBytes(msg);
                        os.Write(b, 0, b.Length);
                    }
                    else
                    {
                        var b = Encoding.UTF8.GetBytes(": ping\n\n");
                        os.Write(b, 0, b.Length);
                    }
                    os.Flush();
                }
            }
            catch { Diag.Swallowed++; }
            finally
            {
                try { q.CompleteAdding(); } catch { Diag.Swallowed++; }
                lock (SseSubs) SseSubs.Remove(q);
                try { res.OutputStream.Close(); } catch { Diag.Swallowed++; }
            }
        }
    }
}
