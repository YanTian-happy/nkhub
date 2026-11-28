// 奶块中枢 NkHub v0.2
// 本地 HTTP 服务 + Web 前端 + 自研抓包引擎
// 编译: build.bat (csc .NET Framework 4.8, 前端以嵌入资源打包)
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

    static class Program
    {
        /// <summary>v0.21：启动参数（--mini 等），RunServer 里要用</summary>
        internal static string[] StartupArgs = new string[0];

        /// <summary>v3.45：可选「模块目录」。放在 exe 旁边（或指定位置），可覆盖内嵌资源，改界面/物品库不用重新打包。</summary>
        internal static string ModulesDir()
        {
            try
            {
                // 1) exe 同级的 modules\  2) %APPDATA%\NkHub\modules\
                string a = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "modules");
                if (Directory.Exists(a)) return a;
                string b = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                        "NkHub", "modules");
                if (Directory.Exists(b)) return b;
            }
            catch { Diag.Swallowed++; }
            return "";
        }

        internal static string ModulesFile(string rel)
        {
            string dir = ModulesDir();
            if (dir.Length == 0) return null;
            try
            {
                string p = Path.Combine(dir, rel.Replace('/', '\\'));
                return File.Exists(p) ? p : null;
            }
            catch { return null; }
        }

        // ===== 单文件支持：内嵌程序集按需加载 =====
        static Assembly ResolveEmbeddedAsm(object sender, ResolveEventArgs e)
        {
            try
            {
                string want = new AssemblyName(e.Name).Name;
                var asm = Assembly.GetExecutingAssembly();
                foreach (var rn in asm.GetManifestResourceNames())
                {
                    if (!rn.EndsWith("." + want + ".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var st = asm.GetManifestResourceStream(rn))
                    {
                        if (st == null) continue;
                        var buf = new byte[st.Length];
                        st.Read(buf, 0, buf.Length);
                        return Assembly.Load(buf);
                    }
                }
            }
            catch { Diag.Swallowed++; }
            return null;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string path);

        /// <summary>
        /// 把内嵌的 WebView2Loader.dll 释放到 %LOCALAPPDATA%\NkHub\runtime 并预加载。
        /// 预加载后进程内已有该模块，WebView2 的 P/Invoke 会直接复用它，
        /// 所以 exe 目录旁边不需要任何 DLL。
        /// </summary>
        static void ExtractNativeLoader()
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "NkHub", "runtime");
                Directory.CreateDirectory(dir);
                string target = Path.Combine(dir, "WebView2Loader.dll");
                var asm = Assembly.GetExecutingAssembly();
                string resName = null;
                foreach (var rn in asm.GetManifestResourceNames())
                    if (rn.EndsWith(".WebView2Loader.dll", StringComparison.OrdinalIgnoreCase)) { resName = rn; break; }
                if (resName == null) return;

                if (!File.Exists(target))
                {
                    using (var st = asm.GetManifestResourceStream(resName))
                    {
                        if (st == null) return;
                        var buf = new byte[st.Length];
                        st.Read(buf, 0, buf.Length);
                        File.WriteAllBytes(target, buf);
                    }
                }

                // 关键：先按完整路径加载，之后 WebView2 的 P/Invoke("WebView2Loader.dll") 会命中已加载模块
                try { LoadLibraryW(target); } catch { Diag.Swallowed++; }
            }
            catch { Diag.Swallowed++; }
        }
        // ===== 静态资源内存包（图标 + 元数据 json）=====
        /// <summary>静态元数据（小 JSON）常驻内存；图标 v0.23.00 起按需解压。</summary>
        internal static readonly Dictionary<string, byte[]> PackFiles =
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        // ---- 图标按需解压（v0.23.00）----
        // 以前启动就把 1 万多张图标全解成 byte[]（约 67MB / ~0.7s）。现在只建索引，
        // 真正请求 /icon/xxx.png 时才从内存 zip 里取，FIFO 缓存最近 800 张。
        // 内嵌包里内容相同的图标已由 tools\pack-data.ps1 去重，靠 _icon_dedup.json 映射。
        static Stream _packStream;
        static System.IO.Compression.ZipArchive _packZip;
        static readonly object _packLock = new object();
        static readonly Dictionary<string, byte[]> _iconCache =
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        static readonly LinkedList<string> _iconOrder = new LinkedList<string>();
        static readonly Dictionary<string, string> _iconAlias =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, System.IO.Compression.ZipArchiveEntry> _iconIndex =
            new Dictionary<string, System.IO.Compression.ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        const int IconCacheMax = 800;

        /// <summary>
        /// 把内嵌资源包读进内存，不落盘：
        ///   icons/*.png        -> 只建索引（+ 别名表），按需解压
        ///   items_meta.json 等 -> PackFiles，供 Store 解析
        /// 用户数据（chests/captured/users）只缓存到 PendingUserFiles，
        /// 等 Store.Init 设好 %APPDATA% 路径后再落盘。
        /// </summary>
        static void LoadStaticPack()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string resName = null;
                foreach (var rn in asm.GetManifestResourceNames())
                    if (rn.EndsWith(".data.zip", StringComparison.OrdinalIgnoreCase)) { resName = rn; break; }
                if (resName == null) return;

                // 内嵌资源加密：NkHub.data.zip 为 AES 密文，先解密成内存流再交给 ZipArchive
                byte[] zipBytes = PackCrypto.ReadResource(resName);
                if (zipBytes == null || zipBytes.Length == 0) return;

                var ms0 = new MemoryStream(zipBytes, false);
                var zf = new System.IO.Compression.ZipArchive(ms0, System.IO.Compression.ZipArchiveMode.Read);
                foreach (var ze in zf.Entries)
                {
                    if (string.IsNullOrEmpty(ze.Name)) continue;
                    string rel = ze.FullName.Replace('\\', '/');
                    if (rel.StartsWith("data/")) rel = rel.Substring(5);
                    string key = Path.GetFileName(rel);

                    // 图标：只记 entry，不读内容
                    if (rel.StartsWith("icons/"))
                    {
                        try { _iconIndex[key] = ze; } catch { Diag.Swallowed++; }
                        continue;
                    }
                    // 去重别名表（正本 → 别名）
                    if (rel.IndexOf('/') < 0 && key == "_icon_dedup.json")
                    {
                        try
                        {
                            using (var es = ze.Open())
                            using (var sr = new StreamReader(es, Encoding.UTF8))
                            {
                                var map = Store.Ser.Deserialize<Dictionary<string, string>>(sr.ReadToEnd());
                                if (map != null)
                                    foreach (var kv in map)
                                        if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                                            _iconAlias[kv.Key] = kv.Value;
                            }
                        }
                        catch { Diag.Swallowed++; }
                        continue;
                    }

                    bool isStaticMeta = (rel.IndexOf('/') < 0) &&
                        (key == "items_meta.json" || key == "items_manual.json" || key == "gem_effects.json" ||
                         key == "enchant_map.json" || key == "gem_names.json" || key == "gem_effect_names.json" || key == "equip_meta.json" ||
                         key == "items_extra.json" || key == "items_seen.json" || key == "elf_suits.json" || key == "enchant_desc.json" || key == "gem_inlay.json" ||
                         key == "enchant_num.json" || key == "legendary.json" || key == "summon.json" || key == "jobbase.json" ||
                         key == "catalog_rules.json" || key == "items_zh.json" || key == "world_names.json");
                    bool isUserData = (rel.IndexOf('/') < 0) && !isStaticMeta &&
                                      key.EndsWith(".json") && key != "accounts.json";
                    bool isUsersDir = rel.StartsWith("users/");

                    if (isStaticMeta)
                    {
                        try
                        {
                            using (var es = ze.Open())
                            using (var ms = new MemoryStream())
                            {
                                es.CopyTo(ms);
                                PackFiles[key] = ms.ToArray();
                            }
                        }
                        catch { Diag.Swallowed++; }
                    }
                    else if (isUserData || isUsersDir)
                    {
                        try
                        {
                            using (var es = ze.Open())
                            using (var ms = new MemoryStream())
                            {
                                es.CopyTo(ms);
                                PendingUserFiles[rel] = ms.ToArray();
                            }
                        }
                        catch { Diag.Swallowed++; }
                    }
                }
                _packStream = ms0;
                _packZip = zf;
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>
        /// v3.34 一次性迁移：把「本地登录」时期的 users\&lt;id&gt;\accounts.json 搬到 data\accounts.json。
        /// 只在根文件不存在时执行，挑账号最多的那个用户目录；旧目录原样保留（可回退）。
        /// </summary>
        internal static string MigrateLegacyAccounts()
        {
            try
            {
                string root = Path.Combine(Store.DataDir, "accounts.json");
                if (File.Exists(root)) return "";
                string usersDir = Path.Combine(Store.DataDir, "users");
                if (!Directory.Exists(usersDir)) return "";

                string best = null;
                int bestCount = -1;
                foreach (string dir in Directory.GetDirectories(usersDir))
                {
                    if (Path.GetFileName(dir).StartsWith("_")) continue;   // users\_trash 是注销备份
                    string f = Path.Combine(dir, "accounts.json");
                    if (!File.Exists(f)) continue;
                    int n = 0;
                    try
                    {
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(
                            File.ReadAllText(f, Encoding.UTF8));
                        object arr;
                        if (d != null && d.TryGetValue("accounts", out arr))
                        {
                            var list = Store.Ser.ConvertToType<List<Account>>(arr);
                            if (list != null) n = list.Count;
                        }
                    }
                    catch { Diag.Swallowed++; }
                    if (n > bestCount) { bestCount = n; best = f; }
                }
                if (best == null) return "";

                File.Copy(best, root, false);
                try
                {
                    File.AppendAllText(Path.Combine(Store.DataDir, "startup.log"),
                        "[" + DateTime.Now.ToString("HH:mm:ss") + "] 账号迁移: " +
                        best + " -> accounts.json（" + bestCount + " 个）\n");
                }
                catch { Diag.Swallowed++; }
                return best;
            }
            catch { return ""; }
        }

        /// <summary>待落盘的用户数据（rel -> 字节），Store.Init 之后统一写出</summary>
        internal static readonly Dictionary<string, byte[]> PendingUserFiles =
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 把缓存的用户数据写到 Store.DataDir（%APPDATA%\NkHub\data）。
        /// 已存在的文件绝不覆盖，保证用户数据安全。
        /// </summary>
        internal static void FlushUserFiles()
        {
            try
            {
                if (PendingUserFiles.Count == 0) return;
                foreach (var kv in PendingUserFiles)
                {
                    try
                    {
                        string dst = Path.Combine(Store.DataDir, kv.Key.Replace('/', '\\'));
                        if (File.Exists(dst)) continue;
                        string dir = Path.GetDirectoryName(dst);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllBytes(dst, kv.Value);
                    }
                    catch { Diag.Swallowed++; }
                }
                PendingUserFiles.Clear();
            }
            catch { Diag.Swallowed++; }
        }

        internal static byte[] PackGet(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (key.StartsWith("icons/", StringComparison.OrdinalIgnoreCase))
                return IconGet(key.Substring(6));
            byte[] v;
            return PackFiles.TryGetValue(key, out v) ? v : null;
        }

        /// <summary>只判断存在性，不触发解压（导出/自检用）</summary>
        internal static bool PackHas(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (key.StartsWith("icons/", StringComparison.OrdinalIgnoreCase))
            {
                string n = key.Substring(6);
                lock (_packLock)
                {
                    if (_iconIndex.ContainsKey(n) || _iconAlias.ContainsKey(n)) return true;
                    string canon;
                    return _iconAlias.TryGetValue(n, out canon) && !string.IsNullOrEmpty(canon);
                }
            }
            return PackFiles.ContainsKey(key);
        }

        /// <summary>按需解压一张图标：别名 → 正本 → FIFO 缓存</summary>
        internal static byte[] IconGet(string fileName)
        {
            string name = Path.GetFileName(fileName);
            if (string.IsNullOrEmpty(name) || _packZip == null) return null;
            lock (_packLock)
            {
                byte[] hit;
                if (_iconCache.TryGetValue(name, out hit)) return hit;

                string canon = name;
                for (int i = 0; i < 3; i++)
                {
                    string next;
                    if (!_iconAlias.TryGetValue(canon, out next) || string.IsNullOrEmpty(next)) break;
                    canon = next;
                }
                System.IO.Compression.ZipArchiveEntry e;
                if (!_iconIndex.TryGetValue(canon, out e) && !_iconIndex.TryGetValue(name, out e))
                    return null;
                try
                {
                    using (var es = e.Open())
                    using (var ms = new MemoryStream())
                    {
                        es.CopyTo(ms);
                        hit = ms.ToArray();
                    }
                }
                catch { return null; }

                _iconCache[name] = hit;
                _iconOrder.AddLast(name);
                while (_iconCache.Count > IconCacheMax && _iconOrder.First != null)
                {
                    string old = _iconOrder.First.Value;
                    _iconOrder.RemoveFirst();
                    _iconCache.Remove(old);
                }
                return hit;
            }
        }

        [STAThread]
        static void Main(string[] args)
        {
            // 先注册程序集解析器，再释放原生 DLL，最后交给真正的入口
            AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAsm;
            ExtractNativeLoader();
            // 原生启动画面：放在读静态资源（30MB zip）之前，双击后立刻有反馈。
            // 命令行模式（自检 / 刷新字典 / 浮窗）不弹画面。
            // 注意顺序：线程异常模式必须在建第一个窗口（启动画面）之前设好，否则会抛
            // 「一旦在一个线程上创建了任何控件，则线程异常模式将不能再有任何更改」。
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool quiet = args != null && args.Any(a =>
                a.Equals("--selftest", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--refresh-names", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--refresh-items", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--mini", StringComparison.OrdinalIgnoreCase));
            if (!quiet) SplashForm.ShowSplash();
            LoadStaticPack();   // 静态资源读进内存，不落盘
            RealMain(args);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void RealMain(string[] args)
        {
            Program.StartupArgs = args ?? new string[0];
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string crashLog = Path.Combine(Store.DataDir, "startup.log");
            try
            {
                File.WriteAllText(crashLog, "[" + DateTime.Now.ToString("HH:mm:ss") + "] 启动\n");

                // 捕获所有未处理异常（含后台线程），崩溃前写日志
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    try
                    {
                        File.AppendAllText(crashLog,
                            "[" + DateTime.Now.ToString("HH:mm:ss") + "] 未处理异常: " +
                            (e.ExceptionObject as Exception) + "\n");
                    }
                    catch { Diag.Swallowed++; }
                };
                Application.ThreadException += (s, e) =>
                {
                    try
                    {
                        File.AppendAllText(crashLog,
                            "[" + DateTime.Now.ToString("HH:mm:ss") + "] UI异常: " + e.Exception + "\n");
                    }
                    catch { Diag.Swallowed++; }
                };
                // （Application.SetUnhandledExceptionMode 已在 Main 里、建启动画面前设好）

                if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
                {
                    SelfTest.Run();
                    return;
                }
                // 排查启动画面用：只画启动画面并推进一遍进度，不碰数据、不起服务、不建主窗口
                if (args.Any(a => a.Equals("--splash-test", StringComparison.OrdinalIgnoreCase)))
                {
                    SplashForm.ShowSplash();
                    string[] demo = { "载入本地数据…", "读取游戏字典…", "启动本地服务…", "准备界面…" };
                    for (int i = 0; i <= 100; i += 5)
                    {
                        SplashForm.Status(i, demo[Math.Min(demo.Length - 1, i / 26)]);
                        Thread.Sleep(30);
                    }
                    SplashForm.Status(100, "完成");
                    Thread.Sleep(400);
                    SplashForm.CloseSplash();
                    return;
                }
                // v0.10.05：两种刷新
                //   --refresh-names  只按现有 id 重读 .mo 刷新名字（快，不扫内存）
                //   --refresh-items  完整重建（扫游戏内存枚举全部 id，需游戏运行）
                bool doNames = args.Any(a => a.Equals("--refresh-names", StringComparison.OrdinalIgnoreCase));
                bool doFull = args.Any(a => a.Equals("--refresh-items", StringComparison.OrdinalIgnoreCase));
                if (doNames || doFull)
                {
                    string gdir = null;
                    for (int i = 0; i < args.Length - 1; i++)
                        if (args[i].Equals("--game-dir", StringComparison.OrdinalIgnoreCase)) gdir = args[i + 1];
                    if (!string.IsNullOrEmpty(gdir)) ItemRefresh.GameDir = gdir;
                    string summary;
                    try { summary = ItemRefresh.Run(doFull, delegate (string m) { }); }
                    catch (Exception ex) { summary = "失败：" + ex.Message; }
                    try { File.WriteAllText(Path.Combine(Store.DataDir, "refresh-items.log"), summary, new UTF8Encoding(false)); } catch { Diag.Swallowed++; }
                    try { Console.WriteLine(summary); } catch { Diag.Swallowed++; }
                    return;
                }

                // --mini 只开浮窗（主窗口最小化），不建主界面，不需要启动画面
                bool miniOnly = args.Any(a => a.Equals("--mini", StringComparison.OrdinalIgnoreCase));
                if (!miniOnly) { SplashForm.ShowSplash(); SplashForm.Status(8, "载入本地数据…"); }

                Store.Init(baseDir);
                if (!miniOnly) SplashForm.Status(22, "读取版本库…");
                try { Versions.AutoBackup(); } catch { Diag.Swallowed++; }   // v0.21.2：本地版本库自动备份当前 exe
            try { Modules.Init(); } catch { Diag.Swallowed++; }
                if (!miniOnly) SplashForm.Status(34, "载入模块…");

                // v0.10.20：启动时静默收割一次字典（找到 warehouse.db 才做）
                try
                {
                    string wdb = Learn.FindWarehouse();
                    if (!string.IsNullOrEmpty(wdb))
                    {
                        if (!miniOnly) SplashForm.Status(46, "读取游戏字典…");
                        var r = Learn.Harvest(wdb);
                        AppLog(crashLog, "字典收割: " + (r != null ? r.ToString() : ""));
                    }
                }
                catch { Diag.Swallowed++; }
                if (!miniOnly) SplashForm.Status(58, "载入抓包存储…");
                Capture.InitStorage(baseDir);
                Store.LoadChat(Store.ChatDir);
                AppLog(crashLog, "数据载入完成");
                if (!miniOnly) SplashForm.Status(68, "启动本地服务…");

                RunServer(baseDir, crashLog);
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(crashLog, "[" + DateTime.Now.ToString("HH:mm:ss") + "] 崩溃: " + ex + "\n"); } catch { Diag.Swallowed++; }
                try
                {
                    SplashForm.CloseSplash();
                    MessageBox.Show("启动失败：\n\n" + ex.Message + "\n\n详情见\n" + crashLog,
                        "奶块中枢", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { Diag.Swallowed++; }
            }
        }

        static void AppLog(string path, string msg)
        {
            try { File.AppendAllText(path, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + "\n"); } catch { Diag.Swallowed++; }
        }

        /// <summary>取 exe 自身内嵌的图标（用于窗口标题栏与托盘）</summary>
        internal static Icon AppIcon(int size)
        {
            try
            {
                var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null)
                {
                    if (size > 0)
                    {
                        try { return new Icon(ico, new Size(size, size)); } catch { Diag.Swallowed++; }
                    }
                    return ico;
                }
            }
            catch { Diag.Swallowed++; }
            return SystemIcons.Application;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        /// <summary>v0.21：浮窗点条目 → 主窗口打开箱子页并定位到这个箱子</summary>
        internal static void JumpToChestFromMini(string coord, int slot)
        {
            try
            {
                var w = Capture.MainWindow;
                if (w == null) return;
                if (w.WindowState == FormWindowState.Minimized) w.WindowState = FormWindowState.Normal;
                w.Show();
                w.Activate();
                w.BringToFront();
                var nk = w as NkWindow;
                if (nk == null) return;
                string safe = new string((coord ?? "").Where(ch => char.IsDigit(ch) || ch == ',' || ch == '-').ToArray());
                if (safe.Length == 0) return;
                nk.Eval("try{switchTab('chest');setTimeout(function(){" +
                        "var c=chestList.find(function(x){return x.coord==='" + safe + "';});" +
                        "if(c){curChest=c;switchChestView('one');renderChestSide();loadChestItems();}},400);}catch(e){console.error(e);}");
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>v0.21.5：浮窗点「全部物品」里的条目 → 主窗口按物品检索</summary>
        internal static void JumpToItemFromMini(string itemId)
        {
            try
            {
                var w = Capture.MainWindow;
                if (w == null) return;
                if (w.WindowState == FormWindowState.Minimized) w.WindowState = FormWindowState.Normal;
                w.Show(); w.Activate(); w.BringToFront();
                var nk = w as NkWindow;
                if (nk == null) return;
                string safe = new string((itemId ?? "").Where(ch => char.IsLetterOrDigit(ch) || ch == ':' || ch == '_' || ch == '.' || ch == '-').ToArray());
                if (safe.Length == 0) return;
                nk.Eval("try{switchTab('chest');setTimeout(function(){" +
                        "var q=document.getElementById('isQ');if(q){q.value='" + safe + "';itemSearch('" + safe + "');}},450);}catch(e){console.error(e);}");
            }
            catch { Diag.Swallowed++; }
        }

        static void RunServer(string baseDir, string crashLog)
        {
            for (int i = 0; i < 40; i++)
            {
                int p = 18800 + i;
                try
                {
                    var srv = new Server(baseDir, p);
                    srv.Start();
                    // v3.47：开软件即抓包（管理员权限下才成功，失败静默）
                    try { Capture.AutoStart(); } catch { Diag.Swallowed++; }
                    string url = "http://127.0.0.1:" + p + "/";

                    SplashForm.Status(76, "准备界面…");
                    var win = new NkWindow(url);
                    // 网页首帧到达 → 收掉原生启动画面（页面自己的 #splash 接力）
                    win.PageReady = delegate { SplashForm.Status(100, "完成"); SplashForm.CloseSplash(); };
                    SplashForm.Status(88, "加载界面…");
                    // v0.21：置顶浮窗 + 全局热键（D 项）
                    var mini = new MiniWindow(url);
                    // v0.28：游戏栏（启动条 + 独立小窗）；2026-11-28 按用户要求先隐藏，
                    // WidgetHost.GameBarEnabled 改 true 即可恢复（条 / 热键 / 托盘一起回来）
                    if (WidgetHost.GameBarEnabled) WidgetHost.Init(url);
                    win.HotkeyPressed = id =>
                    {
                        if (id == Hotkeys.ID_MINI) mini.Toggle();
                        else if (id == Hotkeys.ID_SEARCH) { if (!mini.Visible) mini.Show(); mini.BringToFront(); mini.FocusSearch(); }
                        else if (id == Hotkeys.ID_PALETTE && WidgetHost.GameBarEnabled) WidgetHost.ToggleBar();
                    };
                    string hkMsg = Hotkeys.Register(win.Handle);
                    var tray = new NotifyIcon
                    {
                        Icon = AppIcon(16),
                        Text = "奶块中枢  ·  " + url,
                        Visible = true
                    };
                    var menu = new ContextMenuStrip();
                    string hkMiniTip = string.IsNullOrEmpty(Capture.HkMini) ? "浮窗" : "浮窗（" + Capture.HkMini + "）";
                    string hkPalTip = string.IsNullOrEmpty(Capture.HkPalette) ? "快速搜索" : "快速搜索（" + Capture.HkPalette + "）";
                    menu.Items.Add("打开界面", null, (s, e) => win.EnsureVisible());
                    menu.Items.Add(hkMiniTip, null, (s, e) => mini.Toggle());
                    if (WidgetHost.GameBarEnabled)
                        menu.Items.Add(hkPalTip.Replace("快速搜索", "游戏栏"), null, (s, e) => WidgetHost.ToggleBar());
                    menu.Items.Add("停止采集", null, (s, e) => Capture.Stop());
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add("退出", null, (s, e) => Capture.ExitApp());
                    tray.ContextMenuStrip = menu;
                    tray.DoubleClick += (s, e) => win.EnsureVisible();

                    // v0.27：聊天雷达的托盘气泡。回调来自抓包线程，NotifyIcon 没有 UI 线程亲和，
                    // 失败（比如系统关了通知）就静默，声音仍然会响。
                    ChatRadar.Tray = (title, text) =>
                    {
                        try { tray.ShowBalloonTip(3000, title, text, ToolTipIcon.Info); }
                        catch { Diag.Swallowed++; }
                    };

                    // 关窗口行为：由设置里的「最小化到托盘」决定
                    bool showedHint = false;
                    win.FormClosing += (s, e) =>
                    {
                        if (Capture.ExitRequested) return;

                        // 设置成「直接退出」时，真的退出程序
                        if (!Capture.MinimizeToTray)
                        {
                            e.Cancel = true;              // 先拦下，走统一的退出流程
                            Capture.ExitApp();
                            return;
                        }

                        e.Cancel = true;
                        win.Hide();
                        if (!showedHint)
                        {
                            showedHint = true;
                            try { tray.ShowBalloonTip(2000, "奶块中枢", "已最小化到托盘，双击图标可重新打开", ToolTipIcon.Info); }
                            catch { Diag.Swallowed++; }
                        }
                    };

                    // 供设置面板调用
                    Capture.MainWindow = win;
                    mini.FormClosing += (s, e) => mini.SaveBounds();
                    AppLog(crashLog, "参数: " + string.Join(" ", Program.StartupArgs) + " | 浮窗: " + hkMsg);
                    // --mini：只开浮窗（主窗口最小化），方便挂在游戏旁边。
                    // 必须等消息循环起来再 Show，否则在 Application.Run 之前 Show 的窗口会拿不到自己的循环。
                    if (Program.StartupArgs.Any(a => a.Equals("--mini", StringComparison.OrdinalIgnoreCase)))
                    {
                        win.WindowState = FormWindowState.Minimized;
                        win.Shown += (s, e) =>
                        {
                            try { mini.Show(); mini.BringToFront(); AppLog(crashLog, "浮窗已显示"); }
                            catch (Exception ex) { AppLog(crashLog, "浮窗显示失败: " + ex.Message); }
                        };
                        win.BeginInvoke((Action)(() =>
                        {
                            try
                            {
                                if (!mini.Visible) mini.Show();
                                mini.BringToFront();
                                AppLog(crashLog, "浮窗已显示（BeginInvoke）");
                            }
                            catch (Exception ex) { AppLog(crashLog, "浮窗显示失败: " + ex.Message); }
                        }));
                    }

                    var saver = new System.Windows.Forms.Timer { Interval = 5000 };
                    saver.Tick += (s2, e2) => Capture.Save();
                    saver.Start();

                    Application.Run(win);
                    Capture.Save(true);
                    Capture.Stop();
                    tray.Visible = false;
                    tray.Dispose();
                    return;

                }
                catch (HttpListenerException)
                {
                    // 端口占用，试下一个
                }
                catch (Exception)
                {
                    // 其他异常也尝试下一端口
                }
            }
            SplashForm.CloseSplash();
            System.Windows.Forms.MessageBox.Show("无法启动本地服务（端口 18800-18840 都被占用）");
        }
    }
}
