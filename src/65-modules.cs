// NkHub · 模块宿主 Modules（第三方模块进程管理）

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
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

    // ==================== 模块宿主（v3.46）====================
    /// <summary>
    /// 插件模块：每个模块是**独立进程**，主程序只负责启动/健康检查/反向代理/重启。
    /// 这样某个模块崩溃（甚至被杀）不会影响主程序和其它模块。
    ///
    /// 目录结构：
    ///   modules\<id>\module.json
    ///   modules\<id>\<entry>.exe        ← 模块自己监听 127.0.0.1:{port}
    ///   modules\<id>\panel.html         ← 可选，模块设置界面
    ///
    /// module.json:
    ///   { "id":"demo", "name":"示例模块", "version":"1.0.0",
    ///     "entry":"demo.exe", "panel":"panel.html", "health":"/health",
    ///     "autoStart":true, "permissions":["store.read"] }
    ///
    /// 主程序路由：
    ///   GET  /api/modules                      列表 + 状态
    ///   POST /api/modules/{id}/start|stop|restart
    ///   POST /api/modules/{id}/enable|disable
    ///   POST /api/modules/{id}/uninstall
    ///   ANY  /api/m/{id}/<path>                反向代理到模块
    /// </summary>
    public static class Modules
    {
        public class Mod
        {
            public string id, name, version, entry, panel, health, dir;
            public bool autoStart;
            public List<string> permissions = new List<string>();
            public int port;
            public string status = "stopped";   // stopped / running / error
            public string lastError = "";
            public Process proc;
            public DateTime startedAt;
            public int restarts;
            public int eventsFailed;   // v0.23.00：事件推送连续失败计数
        }

        static readonly object Lock = new object();
        public static readonly List<Mod> All = new List<Mod>();
        static bool _loaded;

        static string ModulesRoot()
        {
            string a = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "modules");
            if (Directory.Exists(a)) return a;
            string b = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                    "NkHub", "modules");
            return Directory.Exists(b) ? b : a;
        }

        static string StatePath()
        {
            return Path.Combine(Store.DataDir, "modules.json");
        }

        static Dictionary<string, bool> LoadEnabled()
        {
            var d = new Dictionary<string, bool>();
            try
            {
                string p = StatePath();
                if (!File.Exists(p)) return d;
                var o = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
                object arr;
                if (o != null && o.TryGetValue("enabled", out arr))
                {
                    var m = arr as Dictionary<string, object>;
                    if (m != null)
                        foreach (var kv in m) d[kv.Key] = Convert.ToBoolean(kv.Value);
                }
            }
            catch { Diag.Swallowed++; }
            return d;
        }

        static void SaveEnabled()
        {
            try
            {
                var m = new Dictionary<string, object>();
                lock (Lock) foreach (var x in All) m[x.id] = x.autoStart;
                var o = new Dictionary<string, object> { { "enabled", m } };
                File.WriteAllText(StatePath(), Store.Ser.Serialize(o), new UTF8Encoding(false));
            }
            catch { Diag.Swallowed++; }
        }

        public static void Init()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string root = ModulesRoot();
                if (!Directory.Exists(root)) return;
                var enabled = LoadEnabled();
                foreach (var dir in Directory.GetDirectories(root))
                {
                    string mf = Path.Combine(dir, "module.json");
                    if (!File.Exists(mf)) continue;
                    try
                    {
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(mf, Encoding.UTF8));
                        if (d == null) continue;
                        var mo = new Mod
                        {
                            id = S(d, "id"), name = S(d, "name"), version = S(d, "version"),
                            entry = S(d, "entry"), panel = S(d, "panel"), health = S(d, "health"),
                            dir = dir
                        };
                        if (mo.id.Length == 0) mo.id = Path.GetFileName(dir);
                        if (mo.name.Length == 0) mo.name = mo.id;
                        if (mo.health.Length == 0) mo.health = "/health";
                        object v;
                        if (d.TryGetValue("autoStart", out v)) mo.autoStart = Convert.ToBoolean(v);
                        object arr;
                        if (d.TryGetValue("permissions", out arr))
                        {
                            var list = arr as System.Collections.IEnumerable;
                            if (list != null)
                                foreach (var x in list) mo.permissions.Add(Convert.ToString(x));
                        }
                        bool en;
                        if (enabled.TryGetValue(mo.id, out en)) mo.autoStart = en;
                        lock (Lock) All.Add(mo);
                    }
                    catch { Diag.Swallowed++; }
                }
                foreach (var m in All.ToArray())
                    if (m.autoStart) ThreadPool.QueueUserWorkItem(_ => { try { Start(m); } catch { Diag.Swallowed++; } });
            }
            catch { Diag.Swallowed++; }
        }

        static string S(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        static int NextPort()
        {
            lock (Lock)
            {
                int p = 19100;
                while (true)
                {
                    if (!All.Any(x => x.port == p)) return p;
                    p++;
                }
            }
        }

        public static string Start(Mod m)
        {
            lock (Lock)
            {
                if (m.proc != null && !m.proc.HasExited) return "已在运行";
                string exe = Path.Combine(m.dir, m.entry);
                if (!File.Exists(exe)) { m.status = "error"; m.lastError = "找不到入口：" + exe; return m.lastError; }
                int port = NextPort();
                try
                {
                    var psi = new ProcessStartInfo(exe, "--port " + port);
                    psi.WorkingDirectory = m.dir;
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    m.proc = Process.Start(psi);
                    m.port = port;
                    m.status = "running";
                    m.lastError = "";
                    m.startedAt = DateTime.Now;
                    m.proc.EnableRaisingEvents = true;
                    var captured = m;
                    m.proc.Exited += (s, e) => OnExit(captured);
                    // 健康检查（最多 6 秒）
                    ThreadPool.QueueUserWorkItem(_ => HealthCheck(m));
                    return "已启动 :" + port;
                }
                catch (Exception ex)
                {
                    m.status = "error";
                    m.lastError = ex.Message;
                    return "启动失败：" + ex.Message;
                }
            }
        }

        static void HealthCheck(Mod m)
        {
            for (int i = 0; i < 20; i++)
            {
                Thread.Sleep(300);
                try
                {
                    string txt = Net.GetText("http://127.0.0.1:" + m.port + m.health, 64 * 1024, 1500);
                    if (txt != null) { m.status = "running"; m.lastError = ""; return; }
                }
                catch { Diag.Swallowed++; }
                lock (Lock) { if (m.proc == null || m.proc.HasExited) break; }
            }
        }

        static void OnExit(Mod m)
        {
            lock (Lock)
            {
                if (m.status == "stopped") return;      // 主动停止
                m.status = "error";
                m.lastError = "模块进程已退出（崩溃或被杀）";
            }
            // 自动重启（最多 3 次，避免死循环）
            if (m.autoStart && m.restarts < 3)
            {
                m.restarts++;
                Thread.Sleep(1500);
                Start(m);
            }
        }

        public static string Stop(Mod m)
        {
            lock (Lock)
            {
                m.status = "stopped";
                try { if (m.proc != null && !m.proc.HasExited) m.proc.Kill(); } catch { Diag.Swallowed++; }
                m.proc = null;
                return "已停止";
            }
        }

        public static List<object> List()
        {
            lock (Lock)
            {
                return All.Select(m => (object)new
                {
                    id = m.id, name = m.name, version = m.version,
                    status = m.status,
                    running = m.proc != null && !m.proc.HasExited,
                    port = m.port,
                    autoStart = m.autoStart,
                    restarts = m.restarts,
                    lastError = m.lastError,
                    hasPanel = !string.IsNullOrEmpty(m.panel),   // 面板由模块自己提供，不要求文件落在模块目录
                    permissions = m.permissions
                }).ToList();
            }
        }

        public static Mod Find(string id)
        {
            lock (Lock) return All.FirstOrDefault(x => x.id == id);
        }

        /// <summary>反向代理：主程序不影响模块内部逻辑，只转发</summary>
        public static void Proxy(HttpListenerContext ctx, string id, string rest)
        {
            Mod m = Find(id);
            if (m == null) { Write(ctx, "module not found", "text/plain"); return; }
            if (m.status != "running" || m.port == 0) { Write(ctx, "module not running", "text/plain"); return; }
            string url = "http://127.0.0.1:" + m.port + "/" + (rest ?? "").TrimStart('/');
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = ctx.Request.HttpMethod;
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                if (ctx.Request.ContentLength64 > 0)
                {
                    using (var src = ctx.Request.InputStream)
                    using (var ms = new MemoryStream())
                    {
                        src.CopyTo(ms);
                        var body = ms.ToArray();
                        req.ContentType = ctx.Request.ContentType ?? "application/json";
                        req.ContentLength = body.Length;
                        using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                    }
                }
                using (var resp = req.GetResponse())
                    CopyResponse(ctx, resp);
            }
            catch (WebException wex)
            {
                if (wex.Response != null) CopyResponse(ctx, wex.Response);
                else Write(ctx, "module proxy error: " + wex.Message, "text/plain");
            }
            catch (Exception ex) { Write(ctx, "module proxy error: " + ex.Message, "text/plain"); }
        }

        static void CopyResponse(HttpListenerContext ctx, WebResponse resp)
        {
            try
            {
                ctx.Response.StatusCode = (int)((HttpWebResponse)resp).StatusCode;
                string ct = resp.ContentType;
                ctx.Response.ContentType = string.IsNullOrEmpty(ct) ? "application/json" : ct;
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    var b = ms.ToArray();
                    ctx.Response.ContentLength64 = b.Length;
                    ctx.Response.OutputStream.Write(b, 0, b.Length);
                }
                ctx.Response.OutputStream.Close();
            }
            catch { Diag.Swallowed++; }
        }

        static void Write(HttpListenerContext ctx, string text, string ct)
        {
            var b = Encoding.UTF8.GetBytes(text);
            try { ctx.Response.ContentType = ct; ctx.Response.ContentLength64 = b.Length; ctx.Response.OutputStream.Write(b, 0, b.Length); ctx.Response.OutputStream.Close(); } catch { Diag.Swallowed++; }
        }

        public static string SetEnabled(string id, bool on)
        {
            Mod m = Find(id);
            if (m == null) return "找不到模块";
            m.autoStart = on;
            SaveEnabled();
            if (on) Start(m); else Stop(m);
            return on ? "已启用并启动" : "已停用";
        }

        public static string Uninstall(string id)
        {
            Mod m = Find(id);
            if (m == null) return "找不到模块";
            Stop(m);
            try
            {
                lock (Lock) All.Remove(m);
                SaveEnabled();
                Directory.Delete(m.dir, true);
                return "已卸载（目录已删除）";
            }
            catch (Exception ex) { return "卸载失败：" + ex.Message; }
        }

        // ==================== v0.23.00：安装 / 事件转发 ====================
        /// <summary>从 zip 安装一个进程模块（module.json 在根目录或唯一的子目录里）</summary>
        public static object Install(byte[] zipBytes, string fileName)
        {
            if (zipBytes == null || zipBytes.Length == 0) return new { ok = false, message = "没有收到插件包" };
            if (zipBytes.Length > 20 * 1024 * 1024) return new { ok = false, message = "插件包太大（上限 20MB）" };
            string tmp = Path.Combine(Path.GetTempPath(), "nkhub-mod-" + Guid.NewGuid().ToString("N"));
            try
            {
                ZipPack.Extract(zipBytes, tmp);
                string mf = Directory.GetFiles(tmp, "module.json", SearchOption.AllDirectories).FirstOrDefault();
                if (mf == null) return new { ok = false, message = "包内没有 module.json" };
                string root = Path.GetDirectoryName(mf);
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(mf, Encoding.UTF8));
                if (d == null) return new { ok = false, message = "module.json 格式不对" };
                string id = S(d, "id");
                if (id.Length == 0) id = Path.GetFileName(root);
                if (!Regex.IsMatch(id ?? "", "^[a-z0-9][a-z0-9._-]{0,40}$"))
                    return new { ok = false, message = "模块 id 不合法（小写字母/数字/._-，最长 41）" };
                string entry = S(d, "entry");
                if (entry.Length > 0 && !File.Exists(Path.Combine(root, entry)))
                    return new { ok = false, message = "找不到入口文件：" + entry };
                string dest = Path.Combine(ModulesRoot(), id);
                if (Directory.Exists(dest)) return new { ok = false, message = "模块 " + id + " 已存在，先卸载再装" };
                Directory.CreateDirectory(ModulesRoot());
                try { Directory.Move(root, dest); }
                catch { CopyDir(root, dest); }

                var mo = new Mod
                {
                    id = id, name = S(d, "name"), version = S(d, "version"),
                    entry = entry, panel = S(d, "panel"), health = S(d, "health"), dir = dest
                };
                if (mo.name.Length == 0) mo.name = id;
                if (mo.health.Length == 0) mo.health = "/health";
                object v;
                if (d.TryGetValue("autoStart", out v)) mo.autoStart = Convert.ToBoolean(v);
                object arr;
                if (d.TryGetValue("permissions", out arr) && arr is IEnumerable)
                    foreach (var x in (IEnumerable)arr) mo.permissions.Add(Convert.ToString(x));
                lock (Lock)
                {
                    All.RemoveAll(x => x.id == id);
                    All.Add(mo);
                }
                SaveEnabled();
                return new { ok = true, id = id, message = "已安装 " + mo.name + "（" + id + "），可在列表里启动" };
            }
            catch (Exception ex) { return new { ok = false, message = "安装失败：" + ex.Message }; }
            finally { try { Directory.Delete(tmp, true); } catch { Diag.Swallowed++; } }
        }

        static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        /// <summary>把宿主事件转发给声明了 events 权限的模块（后台线程，失败不拖慢抓包）</summary>
        static BlockingCollection<string> _eventQ;
        static Thread _eventTh;
        static bool _eventStarted;
        static readonly object _eventLock = new object();

        public static void PublishEvent(string evt, object data)
        {
            try
            {
                lock (_eventLock)
                {
                    if (!_eventStarted)
                    {
                        _eventStarted = true;
                        _eventQ = new BlockingCollection<string>(new ConcurrentQueue<string>(), 2000);
                        _eventTh = new Thread(EventLoop) { IsBackground = true, Name = "nk-mod-events" };
                        _eventTh.Start();
                    }
                }
                string payload = Store.Ser.Serialize(new
                {
                    @event = evt,
                    at = DateTime.Now.ToString("o"),
                    data = data
                });
                if (!_eventQ.TryAdd(payload)) { }   // 队列满直接丢，不阻塞抓包
            }
            catch { Diag.Swallowed++; }
        }

        static void EventLoop()
        {
            while (!_eventQ.IsCompleted)
            {
                string payload;
                if (!_eventQ.TryTake(out payload, 1000)) continue;
                List<Mod> targets;
                lock (Lock)
                {
                    targets = All.Where(m => m.status == "running" && m.port > 0 &&
                                             m.permissions.Any(p => string.Equals(p, "events", StringComparison.OrdinalIgnoreCase))).ToList();
                }
                foreach (var m in targets)
                {
                    try
                    {
                        var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + m.port + "/events");
                        req.Method = "POST";
                        req.ContentType = "application/json; charset=utf-8";
                        req.Timeout = 1500;
                        req.ReadWriteTimeout = 1500;
                        var body = Encoding.UTF8.GetBytes(payload);
                        req.ContentLength = body.Length;
                        using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                        using (var resp = req.GetResponse()) { resp.Close(); }
                        m.eventsFailed = 0;
                    }
                    catch (Exception ex)
                    {
                        m.eventsFailed++;
                        m.lastError = "事件推送失败：" + ex.Message;
                        if (m.eventsFailed >= 5)
                        {
                            m.permissions.Remove("events");
                            m.lastError = "事件推送连续失败，已停用该模块的事件订阅：" + ex.Message;
                        }
                    }
                }
            }
        }
    }

    /// <summary>zip 解包（防路径穿越），模块 / 界面插件共用</summary>
    internal static class ZipPack
    {
        public static void Extract(byte[] zipBytes, string destDir)
        {
            Directory.CreateDirectory(destDir);
            string full = Path.GetFullPath(destDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            using (var ms = new MemoryStream(zipBytes))
            using (var z = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                foreach (var e in z.Entries)
                {
                    string rel = e.FullName.Replace('\\', '/');
                    if (rel.EndsWith("/")) continue;
                    if (rel.StartsWith("/") || rel.IndexOf("..", StringComparison.Ordinal) >= 0)
                        throw new Exception("包内含非法路径：" + rel);
                    string dst = Path.GetFullPath(Path.Combine(destDir, rel));
                    if (!dst.StartsWith(full, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("包内含非法路径：" + rel);
                    string dir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    using (var es = e.Open())
                    using (var fs = File.Create(dst)) es.CopyTo(fs);
                }
            }
        }
    }

    /// <summary>
    /// v0.23.00：界面插件（JS 沙箱）。
    /// 目录：%APPDATA%\NkHub\plugins\&lt;id&gt;\plugin.json + panel.html。
    /// 面板跑在 sandbox iframe（不给 allow-same-origin），只能通过 postMessage 向宿主要白名单只读接口。
    /// </summary>
    public static class UiPlugins
    {
        public static string Root()
        {
            // 和进程模块目录对称：%APPDATA%\NkHub\plugins（不放进 data\，避免和用户数据混在一起）
            string p = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NkHub", "plugins");
            Directory.CreateDirectory(p);
            return p;
        }

        public static List<object> List()
        {
            var rows = new List<object>();
            try
            {
                foreach (var dir in Directory.GetDirectories(Root()))
                {
                    try
                    {
                        string mf = Path.Combine(dir, "plugin.json");
                        if (!File.Exists(mf)) continue;
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(mf, Encoding.UTF8));
                        if (d == null) continue;
                        string id = Str(d, "id");
                        if (id.Length == 0) id = Path.GetFileName(dir);
                        string name = Str(d, "name");
                        rows.Add(new
                        {
                            id = id,
                            name = name.Length > 0 ? name : id,
                            version = Str(d, "version"),
                            description = Str(d, "description"),
                            hasPanel = File.Exists(Path.Combine(dir, "panel.html"))
                        });
                    }
                    catch { Diag.Swallowed++; }
                }
            }
            catch { Diag.Swallowed++; }
            return rows;
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        public static object Install(byte[] zipBytes)
        {
            if (zipBytes == null || zipBytes.Length == 0) return new { ok = false, message = "没有收到插件包" };
            if (zipBytes.Length > 10 * 1024 * 1024) return new { ok = false, message = "插件包太大（上限 10MB）" };
            string tmp = Path.Combine(Path.GetTempPath(), "nkhub-uip-" + Guid.NewGuid().ToString("N"));
            try
            {
                ZipPack.Extract(zipBytes, tmp);
                string mf = Directory.GetFiles(tmp, "plugin.json", SearchOption.AllDirectories).FirstOrDefault();
                if (mf == null) return new { ok = false, message = "包内没有 plugin.json" };
                string root = Path.GetDirectoryName(mf);
                if (!File.Exists(Path.Combine(root, "panel.html")))
                    return new { ok = false, message = "包内没有 panel.html" };
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(mf, Encoding.UTF8));
                string id = Str(d, "id");
                if (id.Length == 0) id = Path.GetFileName(root);
                if (!Regex.IsMatch(id ?? "", "^[a-z0-9][a-z0-9._-]{0,40}$"))
                    return new { ok = false, message = "插件 id 不合法（小写字母/数字/._-，最长 41）" };
                string dest = Path.Combine(Root(), id);
                if (Directory.Exists(dest)) return new { ok = false, message = "插件 " + id + " 已存在，先删除目录再装" };
                try { Directory.Move(root, dest); }
                catch
                {
                    Directory.CreateDirectory(dest);
                    foreach (var f in Directory.GetFiles(root)) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);
                }
                return new { ok = true, id = id, message = "已安装界面插件 " + id };
            }
            catch (Exception ex) { return new { ok = false, message = "安装失败：" + ex.Message }; }
            finally { try { Directory.Delete(tmp, true); } catch { Diag.Swallowed++; } }
        }

        /// <summary>取插件目录里的一个文件（防路径穿越 + 扩展名白名单）</summary>
        public static string ResolveFile(string id, string file)
        {
            if (string.IsNullOrEmpty(id) || !Regex.IsMatch(id, "^[a-z0-9][a-z0-9._-]{0,40}$")) return null;
            string rel = (file ?? "").Replace('\\', '/').TrimStart('/');
            if (rel.Length == 0) rel = "panel.html";
            if (rel.IndexOf("..", StringComparison.Ordinal) >= 0) return null;
            string dir = Path.Combine(Root(), id);
            if (!Directory.Exists(dir)) return null;
            string full = Path.GetFullPath(Path.Combine(dir, rel));
            string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
            string ext = Path.GetExtension(full).ToLowerInvariant();
            string[] allowed = { ".html", ".js", ".css", ".png", ".svg", ".jpg", ".jpeg", ".gif", ".woff2", ".json", ".txt" };
            if (Array.IndexOf(allowed, ext) < 0) return null;
            return File.Exists(full) ? full : null;
        }

        public static string ContentType(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".html": return "text/html; charset=utf-8";
                case ".js": return "application/javascript; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".svg": return "image/svg+xml";
                case ".woff2": return "font/woff2";
                case ".json": return "application/json; charset=utf-8";
                default: return "text/plain; charset=utf-8";
            }
        }
    }
}
