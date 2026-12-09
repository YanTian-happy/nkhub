// NkHub · 出站网络与在线功能（更新 / 物品库 / 反馈回传）（由 src\NkHub.cs 拆出，纯移动不改逻辑）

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
using System.Runtime.InteropServices;
#if !NET8_0_OR_GREATER
// .NET 8 没有 System.Web.Script.Serialization；用 src\JsonCompat.cs 里的替身
using System.Web.Script.Serialization;
#endif
using System.Windows.Forms;
using System.Security.Cryptography;

namespace NkHub
{
    // ==================== 出站网络（白名单，只读为主）====================
    /// <summary>
    /// 程序唯一的出站网络入口。规则（v3.35）：
    ///   1. 只允许 https://，另外放行 http://127.0.0.1 与 localhost（本地联调/自建）
    ///   2. 每次请求都有超时和响应体大小上限，避免把界面卡死
    ///   3. 明文 TLS1.2：csc 编出来的 .NET 4.8 默认协议可能握手失败
    ///   4. 除反馈上传外不向任何地址 POST 数据；账号/箱子/聊天永不出站
    /// </summary>
    public static class Net
    {
        static bool _tls;
        public const int MaxJson = 512 * 1024;
        public const int MaxExe = 40 * 1024 * 1024;

        static void InitTls()
        {
            if (_tls) return;
            _tls = true;
            try
            {
                ServicePointManager.SecurityProtocol |=
                    SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11;
            }
            catch { Diag.Swallowed++; }
        }

        public static bool Allowed(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme == "https") return true;
            if (u.Scheme == "http" && (u.Host == "127.0.0.1" || u.Host == "localhost")) return true;
            return false;
        }

        static HttpWebRequest Make(string url, string method, int timeoutMs)
        {
            InitTls();
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.UserAgent = "NkHub/" + Online.Version + " (Windows)";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return req;
        }

        /// <summary>读响应体，超过上限直接失败（防止被超大文件拖死）</summary>
        public static byte[] ReadCapped(WebResponse resp, int maxBytes)
        {
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[64 * 1024];
                long total = 0;
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (total > maxBytes) throw new Exception("响应过大（超过 " + (maxBytes / 1024) + " KB）");
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }

        public static byte[] GetBytes(string url, int maxBytes, int timeoutMs)
        {
            if (!Allowed(url)) throw new Exception("只允许 https 地址：" + url);
            var req = Make(url, "GET", timeoutMs);
            using (var resp = req.GetResponse())
                return ReadCapped(resp, maxBytes);
        }

        public static string GetText(string url, int maxBytes, int timeoutMs)
        {
            return Encoding.UTF8.GetString(GetBytes(url, maxBytes, timeoutMs));
        }

        /// <summary>
        /// v0.30：带浏览器 UA 的 GET（仍然过 Allowed 白名单）。
        /// 搜索引擎会按 UA 拦「NkHub/x.x (Windows)」，所以搜索这一路单独传 UA；其余调用仍走 GetText。
        /// </summary>
        public static string GetTextAs(string url, int maxBytes, int timeoutMs, string userAgent)
        {
            if (!Allowed(url)) throw new Exception("只允许 https 地址：" + url);
            var req = Make(url, "GET", timeoutMs);
            if (!string.IsNullOrEmpty(userAgent)) req.UserAgent = userAgent;
            req.Accept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";
            try { req.Headers["Accept-Language"] = "zh-CN,zh;q=0.9"; } catch { Diag.Swallowed++; }
            using (var resp = req.GetResponse())
                return Encoding.UTF8.GetString(ReadCapped(resp, maxBytes));
        }

        /// <summary>
        /// 同一个文件的多个下载地址（v3.41）：
        ///   raw.githubusercontent.com 在国内经常连不上/超时，所以自动加镜像：
        ///   ghfast.top（代理，实测 6.7MB / 6 秒）、jsDelivr（只适合小文件，有缓存）
        /// </summary>
        public static List<string> Mirrors(string url)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(url)) return list;
            list.Add(url);
            if (url.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                list.Add("https://ghfast.top/" + url);
            var m = Regex.Match(url, @"^https://raw\.githubusercontent\.com/([^/]+)/([^/]+)/([^/]+)/(.*)$",
                                RegexOptions.IgnoreCase);
            if (m.Success)
                list.Add("https://cdn.jsdelivr.net/gh/" + m.Groups[1].Value + "/" + m.Groups[2].Value +
                         "@" + m.Groups[3].Value + "/" + m.Groups[4].Value);
            return list;
        }

        /// <summary>按镜像顺序取文本，全部失败才抛异常（异常里带每个地址的失败原因）</summary>
        public static string GetTextAny(string url, int maxBytes, int timeoutMs)
        {
            var urls = Mirrors(url);
            var errs = new List<string>();
            for (int i = 0; i < urls.Count; i++)
            {
                try { return GetText(urls[i], maxBytes, timeoutMs); }
                catch (Exception ex) { errs.Add(HostOf(urls[i]) + " " + ShortErr(ex)); }
            }
            throw new Exception("连接失败（已尝试 " + urls.Count + " 个地址）：" + string.Join("；", errs.ToArray()));
        }

        /// <summary>按镜像顺序取二进制（exe），全部失败才抛异常</summary>
        public static byte[] GetBytesAny(string url, int maxBytes, int timeoutMs)
        {
            var urls = Mirrors(url);
            var errs = new List<string>();
            for (int i = 0; i < urls.Count; i++)
            {
                try { return GetBytes(urls[i], maxBytes, timeoutMs); }
                catch (Exception ex) { errs.Add(HostOf(urls[i]) + " " + ShortErr(ex)); }
            }
            throw new Exception("下载失败（已尝试 " + urls.Count + " 个地址）：" + string.Join("；", errs.ToArray()));
        }

        /// <summary>按给定顺序尝试多个完整地址（每个地址再展开镜像链）</summary>
        public static byte[] GetBytesAnyList(List<string> urls, int maxBytes, int timeoutMs)
        {
            var errs = new List<string>();
            if (urls == null || urls.Count == 0) throw new Exception("没有可用的下载地址");
            for (int i = 0; i < urls.Count; i++)
            {
                try { return GetBytesAny(urls[i], maxBytes, timeoutMs); }
                catch (Exception ex) { errs.Add(HostOf(urls[i]) + " " + ShortErr(ex)); }
            }
            throw new Exception("下载失败（已尝试 " + urls.Count + " 个地址）：" + string.Join("；", errs.ToArray()));
        }

        static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return url; }
        }

        static string ShortErr(Exception ex)
        {
            string m = ex.Message ?? "";
            if (m.IndexOf("超时") >= 0 || m.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0) return "超时";
            if (m.IndexOf("403") >= 0) return "403";
            if (m.IndexOf("404") >= 0) return "404";
            if (m.IndexOf("SSL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.IndexOf("TLS", StringComparison.OrdinalIgnoreCase) >= 0) return "TLS 失败";
            return m.Length > 24 ? m.Substring(0, 24) : m;
        }

        /// <summary>POST JSON，返回响应文本（上限 64 KB）</summary>
        public static string PostJson(string url, string json, int timeoutMs)
        {
            if (!Allowed(url)) throw new Exception("只允许 https 地址：" + url);
            var req = Make(url, "POST", timeoutMs);
            req.ContentType = "application/json; charset=utf-8";
            var body = Encoding.UTF8.GetBytes(json ?? "{}");
            req.ContentLength = body.Length;
            using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            using (var resp = req.GetResponse())
                return Encoding.UTF8.GetString(ReadCapped(resp, 64 * 1024));
        }
    }

    // ==================== 在线功能：更新 / 物品库 / 反馈回传 ====================
    /// <summary>
    /// 三个能力共用一套「静态目录 + 一个 POST 接收端」的极简协议，任何能放文件的地方都能当服务端：
    ///   {updateBase}/latest.json  版本清单
    ///   {updateBase}/items.json   物品库增量
    ///   {updateBase}/icons/x.png  新物品图标
    ///   {feedbackUrl}             接收反馈的 POST 端点（可选，自带 Cloudflare Worker 模板）
    /// </summary>
    public static class Online
    {
        public const string Version = "0.30.8";

        public static string ExePath()
        {
            try { return Application.ExecutablePath; }
            catch { return ""; }
        }

        /// <summary>
        /// 把用户随手填的地址规范成 raw 目录（v3.39）：
        ///   https://github.com/你/仓库                     -> raw/你/仓库/main/docs
        ///   https://github.com/你/仓库/tree/main/docs      -> raw/你/仓库/main/docs
        ///   https://raw.githubusercontent.com/.../latest.json -> 去掉文件名
        /// </summary>
        public static string NormalizeBase(string raw)
        {
            raw = (raw ?? "").Trim().TrimEnd('/');
            if (raw.Length == 0) return "";
            var m = Regex.Match(raw, @"^https?://github\.com/([^/]+)/([^/]+?)(?:\.git)?(?:/tree/([^/]+)(/.*)?)?$",
                                RegexOptions.IgnoreCase);
            if (m.Success)
            {
                string owner = m.Groups[1].Value;
                string repo = m.Groups[2].Value;
                string branch = m.Groups[3].Success && m.Groups[3].Value.Length > 0 ? m.Groups[3].Value : "main";
                string path = m.Groups[4].Success ? m.Groups[4].Value.TrimEnd('/') : "";
                if (path.Length == 0) path = "/docs";
                return "https://raw.githubusercontent.com/" + owner + "/" + repo + "/" + branch + path;
            }
            if (raw.IndexOf("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) >= 0 &&
                raw.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return raw.Substring(0, raw.LastIndexOf('/'));

            // Gitee：网页地址 / 仓库根 -> raw 目录（v3.42）
            var g = Regex.Match(raw, @"^https?://gitee\.com/([^/]+)/([^/]+?)(?:\.git)?(?:/tree/([^/]+)(/.*)?)?$",
                                RegexOptions.IgnoreCase);
            if (g.Success)
            {
                string owner = g.Groups[1].Value, repo = g.Groups[2].Value;
                string branch = g.Groups[3].Success && g.Groups[3].Value.Length > 0 ? g.Groups[3].Value : "main";
                string path = g.Groups[4].Success ? g.Groups[4].Value.TrimEnd('/') : "";
                if (path.Length == 0) path = "/docs";
                return "https://gitee.com/" + owner + "/" + repo + "/raw/" + branch + path;
            }
            if (raw.IndexOf("gitee.com", StringComparison.OrdinalIgnoreCase) >= 0 &&
                raw.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return raw.Substring(0, raw.LastIndexOf('/'));
            return raw;
        }

        /// <summary>取文本并检查是不是被重定向到了网页（常见于填了 github.com 网页地址）</summary>
        static string FetchText(string url, int maxBytes, int timeoutMs)
        {
            string txt;
            try { txt = Net.GetTextAny(url, maxBytes, timeoutMs); }
            catch (Exception ex)
            {
                string msg = ex.Message ?? "";
                if (msg.IndexOf("404") >= 0)
                    throw new Exception("文件不存在（404）：" + url + " —— 检查仓库名/分支/目录是否正确");
                throw;
            }
            if (txt.TrimStart().StartsWith("<"))
                throw new Exception("这个地址返回的是网页而不是 JSON。填 raw 地址，或直接填仓库地址（程序会自动转换）");
            return txt;
        }

        static string _lastGoodBase = "";

        /// <summary>主更新源 + 备用更新源（都已规范化；去重）</summary>
        public static List<string> Bases()
        {
            var list = new List<string>();
            string a = NormalizeBase(Capture.UpdateBase).TrimEnd('/');
            if (a.Length > 0) list.Add(a);
            string b = NormalizeBase(Capture.UpdateBaseAlt).TrimEnd('/');
            if (b.Length > 0 && !list.Contains(b)) list.Add(b);
            return list;
        }

        static Dictionary<string, object> FetchLatest()
        {
            var bases = Bases();
            if (bases.Count == 0) throw new Exception("还没有配置更新源地址（设置 → 在线功能）");
            var errs = new List<string>();
            for (int i = 0; i < bases.Count; i++)
            {
                string baseUrl = bases[i];
                string url = baseUrl + "/latest.json";
                try
                {
                    string txt = FetchText(url, Net.MaxJson, 12000);
                    var d = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                    if (d == null) throw new Exception("latest.json 格式不对");
                    _lastGoodBase = baseUrl;
                    return d;
                }
                catch (Exception ex)
                {
                    errs.Add(new Uri(baseUrl).Host + "：" + ex.Message);
                }
            }
            throw new Exception("所有更新源都失败 —— " + string.Join("；", errs.ToArray()));
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        /// <summary>版本比较：按段逐位比数值（0.10.01 > 0.09.99）；缺的段按 0 处理</summary>
        public static int CompareVersion(string a, string b)
        {
            string[] x = (a ?? "").TrimStart('v', 'V').Split('.');
            string[] y = (b ?? "").TrimStart('v', 'V').Split('.');
            int n = Math.Max(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                int xi = 0, yi = 0;
                bool xok = i < x.Length && int.TryParse(x[i], out xi);
                bool yok = i < y.Length && int.TryParse(y[i], out yi);
                if (!xok && !yok) continue;
                if (xi != yi) return xi > yi ? 1 : -1;
            }
            return 0;
        }

        /// <summary>当前是 0.x 主线时，把 3.x/4.x 这类遗留号视为「不是新版」</summary>
        static bool IsLegacyVersion(string latest, string current)
        {
            try
            {
                string a = (latest ?? "").TrimStart('v', 'V');
                string b = (current ?? "").TrimStart('v', 'V');
                int da = a.IndexOf('.'), db = b.IndexOf('.');
                int ma = da > 0 ? int.Parse(a.Substring(0, da)) : 0;
                int mb = db > 0 ? int.Parse(b.Substring(0, db)) : 0;
                return mb == 0 && ma >= 3;      // 我们是 0.x，对方是 3.x/4.x… → 遗留
            }
            catch { return false; }
        }

        /// <summary>检查更新：只读 latest.json，不下载</summary>
        public static object Check()
        {
            try
            {
                var d = FetchLatest();
                string latest = Str(d, "version");
                if (latest.Length == 0) return new { ok = false, message = "latest.json 里没有 version 字段" };
                int cmp = CompareVersion(latest, Version);
                // v0.10.07：版本号从 4.x 切到 0.x 后，旧镜像还挂着 3.45，
                // 数值比较会把 3.45 判成「更新」。当前是 0.x 时忽略 3.x/4.x 等遗留号。
                bool legacy = IsLegacyVersion(latest, Version);
                if (legacy) cmp = 0;
                return new
                {
                    ok = true,
                    current = Version,
                    latest = latest,
                    hasUpdate = cmp > 0,
                    legacyIgnored = legacy,
                    notes = Str(d, "notes"),
                    size = Str(d, "size"),
                    publishedAt = Str(d, "publishedAt"),
                    message = cmp > 0 ? ("发现新版本 v" + latest) : "已是最新版本 v" + Version
                };
            }
            catch (Exception ex) { return new { ok = false, message = "检查失败：" + ex.Message }; }
        }

        /// <summary>下载新 exe 到 update\ 并生成替换脚本（不自动替换正在运行的 exe）</summary>
        public static object Download()
        {
            try
            {
                var d = FetchLatest();
                string latest = Str(d, "version");
                string url = Str(d, "url");
                if (url.Length == 0) return new { ok = false, message = "latest.json 里没有 url 字段" };
                if (CompareVersion(latest, Version) <= 0)
                    return new { ok = false, message = "当前已是最新版本，无需下载" };

                // 清单里的 url 可能指向 raw（Gitee 镜像上的清单也是），所以优先从「当前更新源」取同名文件
                var candidates = new List<string>();
                try
                {
                    string fname = url.Substring(url.LastIndexOf('/') + 1);
                    var bases = Bases();
                    var names = new List<string>();
                    if (fname.Length > 0) names.Add(fname);
                    if (fname != "nkhub.exe") names.Add("nkhub.exe");   // 清单里换了文件名时也能兜住
                    if (_lastGoodBase.Length > 0)
                        for (int n = 0; n < names.Count; n++) candidates.Add(_lastGoodBase + "/" + names[n]);
                    for (int i = 0; i < bases.Count; i++)
                        for (int n = 0; n < names.Count; n++)
                        {
                            string c = bases[i] + "/" + names[n];
                            if (!candidates.Contains(c)) candidates.Add(c);
                        }
                }
                catch { Diag.Swallowed++; }
                if (!candidates.Contains(url)) candidates.Add(url);

                byte[] bytes = Net.GetBytesAnyList(candidates, Net.MaxExe, 120000);
                if (bytes.Length < 100 * 1024)
                    return new { ok = false, message = "下载到的文件太小，可能不是 exe" };
                if (bytes[0] != 0x4D || bytes[1] != 0x5A)
                    return new { ok = false, message = "下载内容不是 PE 可执行文件" };

                string want = Str(d, "sha256").Trim().ToLowerInvariant();
                string got = Sha256Hex(bytes);
                if (want.Length > 0 && want != got)
                    return new { ok = false, message = "校验失败：sha256 不一致，已丢弃" };

                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                          "NkHub", "update");
                Directory.CreateDirectory(dir);
                string exe = Path.Combine(dir, "nkhub_" + latest + ".exe");
                File.WriteAllBytes(exe, bytes);
                string bat = Path.Combine(dir, "apply-update.bat");
                File.WriteAllText(bat, ApplyBat(exe, ExePath()), new UTF8Encoding(false));

                return new
                {
                    ok = true,
                    file = exe,
                    script = bat,
                    size = bytes.Length,
                    sha256 = got,
                    message = "已下载 v" + latest + "。关掉程序后运行 " + bat + " 完成替换"
                };
            }
            catch (Exception ex) { return new { ok = false, message = "下载失败：" + ex.Message }; }
        }

        static string Sha256Hex(byte[] b)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var h = sha.ComputeHash(b);
                var sb = new StringBuilder();
                foreach (var x in h) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// 替换脚本：等一会儿 → 杀掉旧进程 → 重试覆盖 → 启动新版本 → 自删。
        /// 用 ping 等待而不是 timeout：timeout 在 stdin 被重定向时会直接失败，
        /// 等待就变成 0 秒，紧接着 copy 撞上仍被占用的 exe，替换必然失败（v3.36 实测踩到）。
        /// 内容是纯 ASCII，避免 CMD 编码问题。
        /// </summary>
        static string ApplyBat(string newExe, string oldExe)
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("set LOG=%TEMP%\\nkhub_update.log");
            sb.AppendLine("echo [%date% %time%] start >> \"%LOG%\"");
            sb.AppendLine("ping -n 3 127.0.0.1 >nul");
            sb.AppendLine("taskkill /f /im \"" + Path.GetFileName(oldExe) + "\" >> \"%LOG%\" 2>&1");
            sb.AppendLine("ping -n 3 127.0.0.1 >nul");
            sb.AppendLine("set /a tries=0");
            sb.AppendLine(":retry");
            sb.AppendLine("copy /y \"" + newExe + "\" \"" + oldExe + "\" >> \"%LOG%\" 2>&1");
            sb.AppendLine("if not errorlevel 1 goto ok");
            sb.AppendLine("set /a tries+=1");
            sb.AppendLine("echo retry %tries% >> \"%LOG%\"");
            sb.AppendLine("if %tries% geq 12 goto fail");
            sb.AppendLine("ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("goto retry");
            sb.AppendLine(":ok");
            sb.AppendLine("echo ok >> \"%LOG%\"");
            sb.AppendLine("start \"\" \"" + oldExe + "\"");
            sb.AppendLine("del \"%~f0\"");
            sb.AppendLine("exit /b 0");
            sb.AppendLine(":fail");
            sb.AppendLine("echo FAILED target busy >> \"%LOG%\"");
            sb.AppendLine("echo update failed, log: %LOG%");
            sb.AppendLine("echo new build: " + newExe);
            sb.AppendLine("pause");
            sb.AppendLine("exit /b 1");
            return sb.ToString();
        }

        /// <summary>
        /// v3.39：真正的「一键更新」——启动替换脚本，然后自己退出。
        /// 脚本会等 2 秒杀进程、重试覆盖、启动新版本。
        /// </summary>
        public static object ApplyDownloaded()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                          "NkHub", "update");
                string bat = Path.Combine(dir, "apply-update.bat");
                if (!File.Exists(bat))
                    return new { ok = false, message = "还没有下载好的更新包，先点「检查更新」" };

                var psi = new ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = dir;
                Process.Start(psi);

                // 留 1.5 秒把 HTTP 响应发回去，然后自己退出（脚本接管）
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Thread.Sleep(1500);
                    try { Capture.ExitApp(); } catch { try { Environment.Exit(0); } catch { Diag.Swallowed++; } }
                });
                return new { ok = true, message = "正在重启并替换为新版本…" };
            }
            catch (Exception ex) { return new { ok = false, message = "启动替换失败：" + ex.Message }; }
        }

        /// <summary>在线图标：data\icons_online\<name></summary>
        public static string OnlineIconPath(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return null;
                string p = Path.Combine(Store.DataDir, "icons_online", name);
                return File.Exists(p) ? p : null;
            }
            catch { return null; }
        }

        // ---------- 反馈回传 ----------
        public static int PendingFeedback()
        {
            try
            {
                var list = LoadOutbox();
                return list.Count;
            }
            catch { return 0; }
        }

        static string OutboxPath()
        {
            return Path.Combine(Store.DataDir, "feedback_outbox.json");
        }

        static List<Dictionary<string, object>> LoadOutbox()
        {
            try
            {
                string p = OutboxPath();
                if (!File.Exists(p)) return new List<Dictionary<string, object>>();
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
                object arr;
                if (d != null && d.TryGetValue("items", out arr))
                    return Store.Ser.ConvertToType<List<Dictionary<string, object>>>(arr)
                           ?? new List<Dictionary<string, object>>();
            }
            catch { Diag.Swallowed++; }
            return new List<Dictionary<string, object>>();
        }

        static void SaveOutbox(List<Dictionary<string, object>> list)
        {
            var d = new Dictionary<string, object> { { "items", list } };
            File.WriteAllText(OutboxPath(), Store.Ser.Serialize(d), new UTF8Encoding(false));
        }

        static readonly object FbLock = new object();

        /// <summary>把待发反馈推送出去；成功清空队列</summary>
        public static object PushFeedback()
        {
            try
            {
                string url = (Capture.FeedbackUrl ?? "").Trim();
                if (url.Length == 0) return new { ok = false, message = "还没有配置反馈接收地址" };
                List<Dictionary<string, object>> list;
                lock (FbLock) list = LoadOutbox();
                if (list.Count == 0) return new { ok = true, sent = 0, message = "没有待上传的反馈" };

                // 特例：https://ntfy.sh/<主题> —— 不用注册、不用服务器，管理员关注主题即可收推送。
                // ntfy 的发布接口是 POST 根路径 + JSON 里的 topic 字段，不能直接 POST 到 /<topic>。
                string ntfyTopic;
                if (IsNtfy(url, out ntfyTopic))
                {
                    string msg = BuildNtfyMessage(list);
                    var payload = new Dictionary<string, object>
                    {
                        { "topic", ntfyTopic },
                        { "title", "NkHub 反馈 · " + list.Count + " 条" },
                        { "message", msg },
                        { "tags", new[] { "inbox_tray" } },
                        { "priority", 3 }
                    };
                    Net.PostJson("https://ntfy.sh", Store.Ser.Serialize(payload), 15000);
                    lock (FbLock) SaveOutbox(new List<Dictionary<string, object>>());
                    return new { ok = true, sent = list.Count, message = "已推送 " + list.Count + " 条到 ntfy 主题 " + ntfyTopic };
                }

                var body = new Dictionary<string, object>
                {
                    { "version", Version },
                    { "client", ClientId() },
                    { "items", list }
                };
                string resp = Net.PostJson(url, Store.Ser.Serialize(body), 12000);
                bool ok = resp.IndexOf("\"ok\":true", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          resp.Trim().Length == 0;
                if (!ok && resp.IndexOf("\"id\":", StringComparison.Ordinal) >= 0) ok = true;   // ntfy 风格响应
                if (!ok) return new { ok = false, message = "服务器返回异常：" + Shrink(resp, 120) };

                lock (FbLock) SaveOutbox(new List<Dictionary<string, object>>());
                return new { ok = true, sent = list.Count, message = "已上传 " + list.Count + " 条反馈" };
            }
            catch (Exception ex) { return new { ok = false, message = "上传失败：" + ex.Message }; }
        }

        /// <summary>识别 https://ntfy.sh/&lt;topic&gt; 形式</summary>
        static bool IsNtfy(string url, out string topic)
        {
            topic = "";
            try
            {
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
                string host = (u.Host ?? "").ToLowerInvariant();
                if (host != "ntfy.sh" && !host.EndsWith(".ntfy.sh")) return false;
                string p = (u.AbsolutePath ?? "").Trim('/');
                if (p.Length == 0) return false;
                topic = p;
                return true;
            }
            catch { return false; }
        }

        static string BuildNtfyMessage(List<Dictionary<string, object>> list)
        {
            var sb = new StringBuilder();
            foreach (var it in list)
            {
                object v;
                string kind = it.TryGetValue("kind", out v) ? Convert.ToString(v) : "";
                string text = it.TryGetValue("text", out v) ? Convert.ToString(v) : "";
                string contact = it.TryGetValue("contact", out v) ? Convert.ToString(v) : "";
                string time = it.TryGetValue("time", out v) ? Convert.ToString(v) : "";
                string ver = it.TryGetValue("version", out v) ? Convert.ToString(v) : "";
                sb.Append("【").Append(kind).Append("】").Append(text);
                if (!string.IsNullOrEmpty(contact)) sb.Append("\n联系：").Append(contact);
                sb.Append("\n").Append(time).Append(" · ").Append(ver).Append("\n\n");
                if (sb.Length > 3300) break;      // ntfy 单条上限约 4 KB
            }
            return Shrink(sb.ToString(), 3500);
        }

        /// <summary>匿名客户端标识：随机生成一次，存 data\client_id.txt（不含任何用户信息）</summary>
        public static string ClientId()
        {
            try
            {
                string p = Path.Combine(Store.DataDir, "client_id.txt");
                if (File.Exists(p))
                {
                    string s = File.ReadAllText(p, Encoding.UTF8).Trim();
                    if (s.Length >= 8) return s;
                }
                string id = Guid.NewGuid().ToString("N").Substring(0, 16);
                File.WriteAllText(p, id, new UTF8Encoding(false));
                return id;
            }
            catch { return "unknown"; }
        }

        static string Shrink(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        public static object Status()
        {
            return new
            {
                ok = true,
                version = Version,
                updateBase = Capture.UpdateBase ?? "",
                feedbackUrl = Capture.FeedbackUrl ?? "",
                autoCheck = Capture.AutoCheckUpdate,
                pendingFeedback = PendingFeedback(),
                itemsOnline = CountOnlineItems(),
                exe = ExePath()
            };
        }

        static int CountOnlineItems()
        {
            try
            {
                string p = Path.Combine(Store.DataDir, "items_online.json");
                if (!File.Exists(p)) return 0;
                var d = Store.Ser.Deserialize<Dictionary<string, ItemMeta>>(File.ReadAllText(p, Encoding.UTF8));
                return d == null ? 0 : d.Count;
            }
            catch { return 0; }
        }
    }

}
