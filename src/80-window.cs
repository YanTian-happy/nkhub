// NkHub · 窗口与交互（悬浮窗 / 托盘窗口 / 热键）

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
    public class NkWindow : Form
    {
        public string Url;
        /// <summary>v0.21：全局热键回调（参数是 WM_HOTKEY 里的 id）</summary>
        public Action<int> HotkeyPressed;
        /// <summary>网页首帧就绪（NavigationCompleted）后回调：主程序用它关掉原生启动画面</summary>
        public Action PageReady;
        Microsoft.Web.WebView2.WinForms.WebView2 _wv;

        public NkWindow(string url)
        {
            Url = url;
            Text = "奶块中枢";
            Size = new Size(1360, 880);
            MinimumSize = new Size(960, 620);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(32, 36, 44);
            try { Icon = Program.AppIcon(0); } catch { Diag.Swallowed++; }

            _wv = new Microsoft.Web.WebView2.WinForms.WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(32, 36, 44)
            };
            Controls.Add(_wv);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            await InitWebView();
        }

        async System.Threading.Tasks.Task InitWebView()
        {
            try
            {
                string userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NkHub", "WebView2");
                Directory.CreateDirectory(userData);

                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, userData);
                await _wv.EnsureCoreWebView2Async(env);

                // 隐藏浏览器痕迹，看起来像原生应用
                var s = _wv.CoreWebView2.Settings;
                s.AreDefaultContextMenusEnabled = false;
                s.IsStatusBarEnabled = false;
                s.IsZoomControlEnabled = false;
                s.AreDevToolsEnabled = false;

                // 网页首帧到了 → 通知主程序收掉原生启动画面，交给页面里的 #splash 继续
                _wv.CoreWebView2.NavigationCompleted += (s2, e2) =>
                {
                    try { if (PageReady != null) PageReady(); } catch { Diag.Swallowed++; }
                };
                _wv.CoreWebView2.Navigate(Url);
            }
            catch (Exception ex)
            {
                ShowFallback(ex.Message);
            }
        }

        void ShowFallback(string msg)
        {
            try { SplashForm.CloseSplash(); } catch { Diag.Swallowed++; }
            Controls.Clear();
            var lbl = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.FromArgb(230, 200, 140),
                Font = new Font("微软雅黑", 11f),
                Text = "界面组件加载失败：" + msg + "\n\n已回退到系统浏览器打开。"
            };
            Controls.Add(lbl);
            try { Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true }); } catch { Diag.Swallowed++; }
        }

        public void EnsureVisible()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
            BringToFront();
        }

        /// <summary>v0.21：在主界面里执行一段 JS（浮窗点条目跳转用）</summary>
        public void Eval(string js)
        {
            try
            {
                var core = _wv == null ? null : _wv.CoreWebView2;
                if (core != null) { var _ = core.ExecuteScriptAsync(js); }
            }
            catch { Diag.Swallowed++; }
        }

        protected override void WndProc(ref Message m)
        {
            // v0.21：全局热键 WM_HOTKEY（Ctrl+Shift+S / Ctrl+Shift+C）
            if (m.Msg == 0x0312 && HotkeyPressed != null)
            {
                try { HotkeyPressed(m.WParam.ToInt32()); } catch { Diag.Swallowed++; }
            }
            base.WndProc(ref m);
        }
    }

    /// <summary>
    /// 启动画面（原生）。2026-11-29：进程起来到网页首帧之间原本是一段黑屏
    /// （Store.Init / 字典收割 / 建窗 / WebView2 初始化都在窗口出现之前），
    /// 这里在 RealMain 一开始就画一块深色画面，按真实阶段推进红色百分比；
    /// 网页加载完（NkWindow.PageReady）后关闭，交给页面里的 #splash 继续。
    /// 配色和前端 #splash 的起始帧一致（黑底 / 白字 / 红色数字），切换时不闪白。
    /// </summary>
    public class SplashForm : Form
    {
        static SplashForm _cur;
        static Font _fBig, _fPct, _fSmall, _fTitle;
        static readonly Color Bg = Color.FromArgb(17, 17, 17);
        static readonly Color Line = Color.FromArgb(46, 46, 46);
        static readonly Color Fg = Color.FromArgb(242, 242, 242);
        static readonly Color Dim = Color.FromArgb(138, 138, 138);
        static readonly Color Accent = Color.FromArgb(227, 6, 19);
        static readonly Color Track = Color.FromArgb(58, 58, 58);

        int _pct;
        string _msg = "正在启动…";
        System.Threading.Timer _watchdog;

        SplashForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 300);
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Bg;
            DoubleBuffered = true;
            try { Icon = Program.AppIcon(0); } catch { Diag.Swallowed++; }
            if (_fBig == null)
            {
                _fBig = new Font("Arial", 64f, FontStyle.Bold);
                _fPct = new Font("Arial", 14f, FontStyle.Bold);
                _fSmall = new Font("微软雅黑", 10f);
                _fTitle = new Font("微软雅黑", 11f, FontStyle.Bold);
            }
        }

        /// <summary>显示启动画面；重复调用无副作用。浏览器/无界面场景（--mini）由调用方决定不显示。</summary>
        public static void ShowSplash()
        {
            if (_cur != null) return;
            try
            {
                _cur = new SplashForm();
                _cur.Show();
                _cur.Refresh();
                Application.DoEvents();
                // 兜底：网页 20 秒还没就绪（WebView2 异常）就自己收掉，别一直挡着界面
                _cur._watchdog = new System.Threading.Timer(
                    delegate { CloseSplash(); }, null, 20000, System.Threading.Timeout.Infinite);
            }
            catch (Exception) { Diag.Swallowed++; }
        }

        /// <summary>更新启动进度（0-100）与阶段文案；只能单调递增，任何线程调用都安全。</summary>
        public static void Status(int pct, string msg)
        {
            var f = _cur;
            if (f == null || f.IsDisposed) return;
            try
            {
                if (pct > f._pct) f._pct = Math.Max(0, Math.Min(100, pct));
                if (!string.IsNullOrEmpty(msg)) f._msg = msg;
                if (f.IsHandleCreated) { f.Invalidate(); Application.DoEvents(); }
            }
            catch (Exception) { Diag.Swallowed++; }
        }

        /// <summary>关闭启动画面（网页首帧到达 / 启动失败 / 看门狗超时都会调，重复调用安全）。</summary>
        public static void CloseSplash()
        {
            var f = _cur;
            _cur = null;
            if (f == null) return;
            try
            {
                if (f._watchdog != null) { f._watchdog.Dispose(); f._watchdog = null; }
                if (f.IsDisposed) return;
                if (f.InvokeRequired) { f.BeginInvoke((Action)(delegate { try { f.Close(); } catch { } })); return; }
                f.Close();
            }
            catch (Exception) { Diag.Swallowed++; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int w = ClientSize.Width, h = ClientSize.Height;
            using (var bg = new SolidBrush(Bg)) g.FillRectangle(bg, ClientRectangle);
            using (var pen = new Pen(Line, 1)) g.DrawRectangle(pen, 0, 0, w - 1, h - 1);
            // 顶部红条：和前端 #splash 的强调色同一个红
            using (var b = new SolidBrush(Accent)) g.FillRectangle(b, 0, 0, w, 4);

            using (var fg = new SolidBrush(Fg)) g.DrawString("NKHUB  奶块中枢", _fTitle, fg, 26, 28);
            using (var dim = new SolidBrush(Dim))
                using (var sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Far;
                    g.DrawString("v" + Online.Version, _fSmall, dim, new RectangleF(26, 30, w - 52, 22), sf);
                }

            // 大号百分比：数字右对齐在固定框里，位数变化时「%」不会跑位
            string num = _pct.ToString();
            using (var ap = new SolidBrush(Accent))
            using (var sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Far;
                sf.LineAlignment = StringAlignment.Near;
                g.DrawString(num, _fBig, ap, new RectangleF(26, 78, 150, 110), sf);
                g.DrawString("%", _fPct, ap, 186, 86);
            }

            // 进度线：深灰轨道 1px + 红色进度 3px
            int x0 = 26, x1 = w - 26, y = 256;
            using (var tp = new Pen(Track, 1)) g.DrawLine(tp, x0, y, x1, y);
            int pw = (int)Math.Round((x1 - x0) * (_pct / 100.0));
            if (pw > 0) using (var ap = new Pen(Accent, 3)) g.DrawLine(ap, x0, y, x0 + pw, y);

            using (var dim = new SolidBrush(Dim)) g.DrawString(_msg, _fSmall, dim, 26, 218);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (_watchdog != null) { _watchdog.Dispose(); _watchdog = null; }
        }
    }

    /// <summary>
    /// v0.21：全局热键（D 项）。用 RegisterHotKey 挂在主窗口句柄上，
    /// 主窗口通过 WndProc 收 WM_HOTKEY；注册失败不致命（可能被别的软件占用）。
    /// </summary>
    public static class Hotkeys
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;

        public const int ID_MINI = 0xB501;     // 浮窗开/关
        public const int ID_SEARCH = 0xB502;   // 浮窗 + 聚焦搜索
        public const int ID_PALETTE = 0xB503;  // 快速搜索面板

        public static IntPtr Hwnd = IntPtr.Zero;
        public static bool MiniOk, SearchOk, PaletteOk;

        /// <summary>注册 / 重注册全部快捷键（设置里改完立刻生效）。</summary>
        public static string Apply()
        {
            if (Hwnd == IntPtr.Zero) return "主窗口还没创建，快捷键暂未注册";
            try { UnregisterHotKey(Hwnd, ID_MINI); } catch { Diag.Swallowed++; }
            try { UnregisterHotKey(Hwnd, ID_SEARCH); } catch { Diag.Swallowed++; }
            try { UnregisterHotKey(Hwnd, ID_PALETTE); } catch { Diag.Swallowed++; }

            MiniOk = RegOne(ID_MINI, Capture.HkMini);
            SearchOk = RegOne(ID_SEARCH, Capture.HkSearch);
            if (WidgetHost.GameBarEnabled) PaletteOk = RegOne(ID_PALETTE, Capture.HkPalette);
            else PaletteOk = false;

            var bad = new List<string>();
            if (!MiniOk && !string.IsNullOrEmpty(Capture.HkMini)) bad.Add("浮窗 " + Capture.HkMini);
            if (!SearchOk && !string.IsNullOrEmpty(Capture.HkSearch)) bad.Add("搜索 " + Capture.HkSearch);
            if (!PaletteOk && WidgetHost.GameBarEnabled && !string.IsNullOrEmpty(Capture.HkPalette)) bad.Add("快速面板 " + Capture.HkPalette);
            if (bad.Count == 0)
            {
                if (!WidgetHost.GameBarEnabled) return "快捷键已生效";
                return "快捷键已生效（快速面板：" + Display(Capture.HkPalette) + "）";
            }
            return "这些快捷键没注册成功（被占用或写法不认识）：" + string.Join("、", bad.ToArray());
        }

        static string Display(string spec)
        {
            return string.IsNullOrEmpty(spec) ? "未设置" : spec;
        }

        static bool RegOne(int id, string spec)
        {
            spec = (spec ?? "").Trim();
            if (spec.Length == 0) return true;   // 空 = 用户主动停用这一项
            uint mods, vk;
            if (!Parse(spec, out mods, out vk)) return false;
            try { return RegisterHotKey(Hwnd, id, mods, vk); } catch { return false; }
        }

        /// <summary>把 Ctrl+Shift+S / Shift+Tab 这类写法解析成 (修饰键, 虚拟键)。</summary>
        public static bool Parse(string spec, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrEmpty(spec)) return false;
            string[] raw = spec.Split('+');
            string key = "";
            for (int i = 0; i < raw.Length; i++)
            {
                string p = (raw[i] ?? "").Trim();
                if (p.Length == 0) continue;
                string up = p.ToUpperInvariant();
                if (up == "CTRL" || up == "CONTROL") { mods |= MOD_CONTROL; continue; }
                if (up == "ALT") { mods |= MOD_ALT; continue; }
                if (up == "SHIFT") { mods |= MOD_SHIFT; continue; }
                if (up == "WIN" || up == "META" || up == "SUPER") { mods |= MOD_WIN; continue; }
                key = p;
            }
            if (key.Length == 0) return false;
            if (!MapKey(key, out vk)) return false;
            // 允许 F1~F24 单独用，其余必须带修饰键（否则会把普通按键全吃掉）
            string u = key.ToUpperInvariant();
            bool isFn = u.Length >= 2 && u[0] == 'F';
            if (mods == 0 && !isFn) return false;
            return true;
        }

        static bool MapKey(string k, out uint vk)
        {
            vk = 0;
            if (string.IsNullOrEmpty(k)) return false;
            if (k.Length == 1)
            {
                char c = char.ToUpperInvariant(k[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) { vk = (uint)c; return true; }
            }
            switch (k.ToUpperInvariant())
            {
                case "SPACE": vk = 0x20; return true;
                case "TAB": vk = 0x09; return true;
                case "ESC": case "ESCAPE": vk = 0x1B; return true;
                case "ENTER": case "RETURN": vk = 0x0D; return true;
                case "BACKSPACE": vk = 0x08; return true;
                case "DELETE": case "DEL": vk = 0x2E; return true;
                case "INSERT": case "INS": vk = 0x2D; return true;
                case "HOME": vk = 0x24; return true;
                case "END": vk = 0x23; return true;
                case "PAGEUP": case "PGUP": vk = 0x21; return true;
                case "PAGEDOWN": case "PGDN": vk = 0x22; return true;
                case "UP": vk = 0x26; return true;
                case "DOWN": vk = 0x28; return true;
                case "LEFT": vk = 0x25; return true;
                case "RIGHT": vk = 0x27; return true;
            }
            string u = k.ToUpperInvariant();
            if (u.Length >= 2 && u[0] == 'F')
            {
                int n;
                if (int.TryParse(u.Substring(1), out n) && n >= 1 && n <= 24)
                {
                    vk = (uint)(0x70 + n - 1);
                    return true;
                }
            }
            return false;
        }

        public static string Register(IntPtr hwnd)
        {
            Hwnd = hwnd;
            return Apply();
        }
    }

    /// <summary>
    /// v0.21：置顶迷你浮窗（D 项）。无边框 + 置顶 + 可拖动，里面是 index.html?mini=1
    /// 的精简页（只有搜索框和结果列表）。位置/大小记在 miniwin.json。
    /// </summary>
    public class MiniWindow : Form
    {
        Microsoft.Web.WebView2.WinForms.WebView2 _wv;
        Panel _bar;
        Label _title;
        readonly string _url;
        bool _dragging;
        Point _dragStart;
        Point _winStart;

        public MiniWindow(string url)
        {
            _url = url;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(24, 26, 32);
            // v0.21.7：半透明，能透出后面的游戏画面（整窗 alpha，WebView2 也跟着一起透）
            Opacity = 0.9;
            try { Icon = Program.AppIcon(0); } catch { Diag.Swallowed++; }

            _bar = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Color.FromArgb(32, 36, 44) };
            _title = new Label
            {
                Text = "奶块中枢 · 浮窗",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 0, 0),
                ForeColor = Color.FromArgb(214, 220, 232),
                Font = new Font("微软雅黑", 8.5f),
                BackColor = Color.Transparent
            };
            var close = new Button
            {
                Text = "×",
                Dock = DockStyle.Right,
                Width = 26,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.FromArgb(180, 186, 198),
                BackColor = Color.Transparent,
                TabStop = false
            };
            close.FlatAppearance.BorderSize = 0;
            close.Click += (s, e) => Hide();
            _bar.Controls.Add(_title);
            _bar.Controls.Add(close);

            // 标题条拖动（WebView2 自己吃鼠标事件，所以拖动只能放在条上）
            _bar.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { _dragging = true; _dragStart = e.Location; _winStart = Location; } };
            _bar.MouseMove += (s, e) => { if (_dragging) Location = new Point(_winStart.X + e.X - _dragStart.X, _winStart.Y + e.Y - _dragStart.Y); };
            _bar.MouseUp += (s, e) => { _dragging = false; SaveBounds(); };
            _title.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { _dragging = true; _dragStart = e.Location; _winStart = Location; } };
            _title.MouseMove += (s, e) => { if (_dragging) Location = new Point(_winStart.X + e.X - _dragStart.X, _winStart.Y + e.Y - _dragStart.Y); };
            _title.MouseUp += (s, e) => { _dragging = false; SaveBounds(); };

            _wv = new Microsoft.Web.WebView2.WinForms.WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(24, 26, 32)
            };
            Controls.Add(_wv);
            Controls.Add(_bar);

            LoadBounds();
        }

        public void FocusSearch()
        {
            try { Eval("var q=document.getElementById('miniQ'); if(q){q.focus();q.select();}"); } catch { Diag.Swallowed++; }
        }

        public void Toggle()
        {
            if (Visible) { SaveBounds(); Hide(); }
            else { Show(); BringToFront(); Activate(); }
        }

        public void Eval(string js)
        {
            try
            {
                var core = _wv == null ? null : _wv.CoreWebView2;
                if (core != null) { var _ = core.ExecuteScriptAsync(js); }
            }
            catch { Diag.Swallowed++; }
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_wv.CoreWebView2 != null) return;   // 只初始化一次
            try
            {
                string userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NkHub", "WebView2-mini");
                Directory.CreateDirectory(userData);
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, userData);
                await _wv.EnsureCoreWebView2Async(env);
                var s = _wv.CoreWebView2.Settings;
                s.AreDefaultContextMenusEnabled = false;
                s.IsStatusBarEnabled = false;
                s.IsZoomControlEnabled = false;
                s.AreDevToolsEnabled = false;
                _wv.CoreWebView2.Navigate(_url + (_url.Contains("?") ? "&" : "?") + "mini=1");

                // v0.21：浮窗里点条目 → 主窗口跳到那个箱子
                _wv.CoreWebView2.WebMessageReceived += (s2, e2) =>
                {
                    try
                    {
                        string raw = e2.TryGetWebMessageAsString();
                        if (string.IsNullOrEmpty(raw)) return;
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(raw);
                        if (d == null) return;
                        string type = d.ContainsKey("type") ? Convert.ToString(d["type"]) : "";
                        if (type == "hide") { Hide(); return; }
                        if (type == "expand")
                        {
                            var main = NkHub.Capture.MainWindow;
                            if (main != null)
                            {
                                if (main.WindowState == FormWindowState.Minimized) main.WindowState = FormWindowState.Normal;
                                main.Show(); main.Activate(); main.BringToFront();
                            }
                            return;
                        }
                        if (type == "item")
                        {
                            Program.JumpToItemFromMini(d.ContainsKey("itemId") ? Convert.ToString(d["itemId"]) : "");
                            return;
                        }
                        if (type != "jump") return;
                        string coord = d.ContainsKey("coord") ? Convert.ToString(d["coord"]) : "";
                        int slot = 0;
                        try { slot = Convert.ToInt32(d.ContainsKey("slot") ? d["slot"] : 0); } catch { Diag.Swallowed++; }
                        Program.JumpToChestFromMini(coord, slot);
                    }
                    catch { Diag.Swallowed++; }
                };
            }
            catch (Exception ex)
            {
                Controls.Clear();
                Controls.Add(new Label
                {
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = Color.FromArgb(230, 200, 140),
                    Text = "浮窗加载失败：" + ex.Message
                });
            }
        }

        void LoadBounds()
        {
            Size = new Size(300, 430);   // v0.21.7：对齐同类工具的浮窗尺寸
            MinimumSize = new Size(260, 320);
            try
            {
                string p = Path.Combine(Store.DataDir, "miniwin.json");
                if (!File.Exists(p)) { PlaceDefault(); return; }
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
                if (d == null) { PlaceDefault(); return; }
                // 旧版本存的是 430×560 的老尺寸，直接作废，只沿用位置
                int ver = 0;
                try { ver = Convert.ToInt32(d.ContainsKey("v") ? d["v"] : 0); } catch { Diag.Swallowed++; }
                int x = Convert.ToInt32(d.ContainsKey("x") ? d["x"] : 0);
                int y = Convert.ToInt32(d.ContainsKey("y") ? d["y"] : 0);
                if (ver < 2)
                {
                    Size = new Size(300, 430);
                    PlaceDefault();
                    return;
                }
                int w = Convert.ToInt32(d.ContainsKey("w") ? d["w"] : 300);
                int h = Convert.ToInt32(d.ContainsKey("h") ? d["h"] : 430);
                w = Math.Max(260, Math.Min(900, w));
                h = Math.Max(320, Math.Min(1100, h));
                var r = new Rectangle(x, y, w, h);
                bool onScreen = Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r));
                Size = new Size(w, h);
                Location = onScreen ? new Point(x, y) : new Point(
                    Screen.PrimaryScreen.WorkingArea.Right - w - 24,
                    Screen.PrimaryScreen.WorkingArea.Top + 80);
            }
            catch { PlaceDefault(); }
        }

        void PlaceDefault()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 24, wa.Top + 80);
        }

        public void SaveBounds()
        {
            try
            {
                if (WindowState != FormWindowState.Normal) return;
                string p = Path.Combine(Store.DataDir, "miniwin.json");
                string json = Store.Ser.Serialize(new { v = 2, x = Left, y = Top, w = Width, h = Height });
                Store.AtomicWrite(p, json);
            }
            catch { Diag.Swallowed++; }
        }
    }

    /// <summary>
    /// v0.27：快速搜索面板（Ctrl+Shift+Space）。无边框、置顶、居中，加载 /palette 极简页，
    /// 不初始化主界面，所以打开快，也不会和主窗口抢接口轮询。
    /// </summary>
    public class PaletteWindow : Form
    {
        Microsoft.Web.WebView2.WinForms.WebView2 _wv;
        readonly string _url;
        bool _ready;

        public PaletteWindow(string url)
        {
            _url = url.TrimEnd('/') + "/palette";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(21, 23, 29);
            try { Icon = Program.AppIcon(0); } catch { Diag.Swallowed++; }

            // 居中在鼠标所在屏幕，宽 860 左右（半屏感），不铺满
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Math.Min(900, Math.Max(560, wa.Width - 160));
            int h = Math.Min(520, Math.Max(360, wa.Height - 160));
            Size = new Size(w, h);
            Location = new Point(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2);

            _wv = new Microsoft.Web.WebView2.WinForms.WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(21, 23, 29)
            };
            Controls.Add(_wv);
        }

        public void Toggle()
        {
            if (Visible) { Hide(); return; }
            Show();
            BringToFront();
            Activate();
            FocusInput();
        }

        public void FocusInput()
        {
            try
            {
                var core = _wv == null ? null : _wv.CoreWebView2;
                if (core != null)
                    core.ExecuteScriptAsync("try{var q=document.getElementById('q');if(q){q.focus();q.select();}}catch(e){}");
            }
            catch { Diag.Swallowed++; }
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_ready) { FocusInput(); return; }
            try
            {
                string userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NkHub", "WebView2-palette");
                Directory.CreateDirectory(userData);
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, userData);
                await _wv.EnsureCoreWebView2Async(env);
                var s = _wv.CoreWebView2.Settings;
                s.AreDefaultContextMenusEnabled = false;
                s.IsStatusBarEnabled = false;
                s.IsZoomControlEnabled = false;
                s.AreDevToolsEnabled = false;
                _wv.CoreWebView2.WebMessageReceived += (s2, e2) =>
                {
                    try
                    {
                        string raw = e2.TryGetWebMessageAsString();
                        if (!string.IsNullOrEmpty(raw) && raw.IndexOf("hide", StringComparison.Ordinal) >= 0) Hide();
                    }
                    catch { Diag.Swallowed++; }
                };
                _wv.CoreWebView2.Navigate(_url);
                _ready = true;
            }
            catch (Exception ex)
            {
                Controls.Clear();
                Controls.Add(new Label
                {
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = Color.FromArgb(230, 200, 140),
                    Text = "快速面板加载失败：" + ex.Message
                });
            }
        }
    }

    // ==================== v0.28：游戏栏（启动条 + 独立小窗） ====================
    /// <summary>小窗位置/钉住状态，落盘到 data\widgets.json</summary>
    public class WidgetPos
    {
        public int x;
        public int y;
        public bool pin;
    }

    public class WidgetStore
    {
        public int bx = -1;
        public int by = -1;
        public Dictionary<string, WidgetPos> wins = new Dictionary<string, WidgetPos>();
    }

    /// <summary>游戏栏启动条：无边框、可拖动，点模块开关对应小窗。</summary>
    public class WidgetBar : Form
    {
        static readonly string[] Kinds = { "radar", "status", "chests", "shelves", "chat", "accounts", "search" };
        static readonly string[] Names = { "提醒", "态势", "开箱", "货架", "聊天", "账号", "搜索" };
        readonly Rectangle[] _rects = new Rectangle[Names.Length];
        int _hot = -1;
        int _downHit = -1;

        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        public WidgetBar()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(13, 16, 21);
            DoubleBuffered = true;
            Height = 44;
            LayoutRects();
            Width = _rects[Names.Length - 1].Right + 16;
            try
            {
                var gp = new System.Drawing.Drawing2D.GraphicsPath();
                int r = 12;
                var rc = new Rectangle(0, 0, Width, Height);
                gp.AddArc(rc.Left, rc.Top, r, r, 180, 90);
                gp.AddArc(rc.Right - r, rc.Top, r, r, 270, 90);
                gp.AddArc(rc.Right - r, rc.Bottom - r, r, r, 0, 90);
                gp.AddArc(rc.Left, rc.Bottom - r, r, r, 90, 90);
                gp.CloseFigure();
                Region = new Region(gp);
                gp.Dispose();
            }
            catch { }
            MouseDown += OnDown;
            MouseUp += OnUp;
            MouseMove += OnMove;
            MouseLeave += (s, e) => { if (_hot != -1) { _hot = -1; Invalidate(); } };
        }

        void LayoutRects()
        {
            int x = 14 + 74 + 8;
            for (int i = 0; i < Names.Length; i++)
            {
                int w = 48;
                _rects[i] = new Rectangle(x, 8, w, 28);
                x += w + 2;
            }
        }

        int Hit(Point p)
        {
            for (int i = 0; i < _rects.Length; i++) if (_rects[i].Contains(p)) return i;
            return -1;
        }

        void OnDown(object s, MouseEventArgs e)
        {
            _downHit = Hit(e.Location);
            if (_downHit < 0 && e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, 0x2, 0);
                WidgetHost.SaveBarPos();
            }
        }

        void OnUp(object s, MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h >= 0 && h == _downHit) WidgetHost.Toggle(Kinds[h], Names[h]);
            _downHit = -1;
        }

        void OnMove(object s, MouseEventArgs e)
        {
            int h = Hit(e.Location);
            Cursor = h >= 0 ? Cursors.Hand : Cursors.SizeAll;
            if (h != _hot) { _hot = h; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Color.FromArgb(13, 16, 21))) g.FillRectangle(bg, ClientRectangle);
            using (var pen = new Pen(Color.FromArgb(34, 255, 255, 255))) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            using (var mono = new Font("Consolas", 8.5f, FontStyle.Bold))
            using (var ui = new Font("微软雅黑", 9f))
            {
                g.DrawString("NKHUB", mono, Brushes.Gray, 14, 15);
                for (int i = 0; i < Names.Length; i++)
                {
                    bool open = WidgetHost.IsOpen(Kinds[i]);
                    var r = _rects[i];
                    if (open)
                        using (var b = new SolidBrush(Color.FromArgb(30, 230, 180, 92))) g.FillRectangle(b, r);
                    else if (_hot == i)
                        using (var b = new SolidBrush(Color.FromArgb(22, 255, 255, 255))) g.FillRectangle(b, r);
                    var color = open ? Color.FromArgb(240, 217, 168) : Color.FromArgb(169, 165, 155);
                    using (var br = new SolidBrush(color))
                        g.DrawString(Names[i], ui, br, r.X + 10, r.Y + 6);
                }
            }
        }
    }

    /// <summary>一个模块小窗：原生标题条（拖动/钉住/关闭）+ 独立 WebView2 页面。</summary>
    public class WidgetWindow : Form
    {
        readonly string _kind;
        readonly string _title;
        readonly string _url;
        Microsoft.Web.WebView2.WinForms.WebView2 _wv;
        Panel _strip;
        bool _pinned;
        bool _dragging;
        Point _p;

        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        public bool Pinned { get { return _pinned; } }
        public string Kind { get { return _kind; } }

        public WidgetWindow(string baseUrl, string kind, string title)
        {
            _kind = kind;
            _title = title;
            _url = baseUrl.TrimEnd('/') + "/widget?kind=" + kind;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(13, 16, 21);
            Size = defaultSize(kind);

            _strip = new Panel();
            _strip.Dock = DockStyle.Top;
            _strip.Height = 30;
            _strip.BackColor = Color.FromArgb(17, 21, 27);
            _strip.Paint += StripPaint;
            _strip.MouseDown += StripDown;
            _strip.MouseMove += StripMove;
            _strip.MouseUp += StripUp;
            _strip.MouseLeave += (s, e) => { _strip.Invalidate(); };

            _wv = new Microsoft.Web.WebView2.WinForms.WebView2();
            _wv.Dock = DockStyle.Fill;
            _wv.DefaultBackgroundColor = Color.FromArgb(13, 16, 21);

            Controls.Add(_wv);
            Controls.Add(_strip);
        }

        static Size defaultSize(string kind)
        {
            if (kind == "radar") return new Size(392, 330);
            if (kind == "status") return new Size(340, 300);
            if (kind == "chests") return new Size(400, 340);
            if (kind == "shelves") return new Size(400, 330);
            if (kind == "chat") return new Size(470, 400);
            if (kind == "accounts") return new Size(380, 420);
            return new Size(500, 400);
        }

        void StripPaint(object s, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Color.FromArgb(17, 21, 27))) g.FillRectangle(bg, _strip.ClientRectangle);
            using (var line = new Pen(Color.FromArgb(20, 255, 255, 255))) g.DrawLine(line, 0, _strip.Height - 1, _strip.Width, _strip.Height - 1);
            using (var b = new SolidBrush(Color.FromArgb(255, 255, 255, 40)))
            {
                for (int i = 0; i < 2; i++)
                    for (int j = 0; j < 3; j++)
                        g.FillRectangle(b, 10 + j * 4, 11 + i * 4, 2, 2);
            }
            using (var mono = new Font("Consolas", 8.5f, FontStyle.Bold))
            {
                var c = _pinned ? Color.FromArgb(230, 180, 92) : Color.FromArgb(120, 115, 107);
                using (var br = new SolidBrush(c))
                {
                    g.DrawString(_title, mono, br, 32, 10);
                    string pin = _pinned ? "已钉" : "钉住";
                    g.DrawString(pin, mono, br, _strip.Width - 78, 10);
                }
            }
            using (var xb = new SolidBrush(Color.FromArgb(150, 145, 138)))
                g.DrawString("×", new Font("Consolas", 12f), xb, _strip.Width - 26, 6);
        }

        void StripDown(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (e.X >= _strip.Width - 30) { WidgetHost.CloseWidget(_kind); return; }
            if (e.X >= _strip.Width - 84) { WidgetHost.SetPinned(_kind); return; }
            ReleaseCapture();
            SendMessage(Handle, 0xA1, 0x2, 0);
        }

        void StripMove(object s, MouseEventArgs e)
        {
            _strip.Cursor = e.X >= _strip.Width - 30 || e.X >= _strip.Width - 84 ? Cursors.Hand : Cursors.SizeAll;
        }

        void StripUp(object s, MouseEventArgs e) { }

        public void SetPinned(bool on)
        {
            _pinned = on;
            TopMost = on;
            _strip.Invalidate();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_wv.CoreWebView2 != null) return;
            try
            {
                string userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NkHub", "WebView2-widget");
                Directory.CreateDirectory(userData);
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, userData);
                await _wv.EnsureCoreWebView2Async(env);
                var st = _wv.CoreWebView2.Settings;
                st.AreDefaultContextMenusEnabled = false;
                st.IsStatusBarEnabled = false;
                st.IsZoomControlEnabled = false;
                st.AreDevToolsEnabled = false;
                _wv.CoreWebView2.WebMessageReceived += (s2, e2) =>
                {
                    try
                    {
                        string raw = e2.TryGetWebMessageAsString();
                        if (!string.IsNullOrEmpty(raw) && raw.IndexOf("close", StringComparison.Ordinal) >= 0)
                            WidgetHost.CloseWidget(_kind);
                    }
                    catch { Diag.Swallowed++; }
                };
                _wv.CoreWebView2.Navigate(_url);
            }
            catch { Diag.Swallowed++; }
        }
    }

    /// <summary>游戏栏宿主：创建/复用/关闭小窗，位置与钉住状态落盘。</summary>
    public static class WidgetHost
    {
        /// <summary>游戏栏总开关。2026-11-28 用户要求先隐藏，改 true 即可重新启用（条 + 托盘 + 热键都会接上）。</summary>
        public static readonly bool GameBarEnabled = false;
        static string _base;
        static WidgetBar _bar;
        static readonly Dictionary<string, WidgetWindow> Wins = new Dictionary<string, WidgetWindow>();
        static WidgetStore _store;

        static string StorePath()
        {
            try
            {
                if (string.IsNullOrEmpty(Store.DataDir)) return "";
                return Path.Combine(Store.DataDir, "widgets.json");
            }
            catch { return ""; }
        }

        static void EnsureStore()
        {
            if (_store != null) return;
            _store = new WidgetStore();
            try
            {
                string p = StorePath();
                if (p.Length > 0 && File.Exists(p))
                {
                    var s = Store.ReadJsonSafe<WidgetStore>(p);
                    if (s != null) _store = s;
                }
            }
            catch { Diag.Swallowed++; }
            if (_store.wins == null) _store.wins = new Dictionary<string, WidgetPos>();
        }

        public static void Init(string baseUrl)
        {
            _base = baseUrl;
            EnsureStore();
        }

        public static void ToggleBar()
        {
            if (_bar == null || _bar.IsDisposed)
            {
                _bar = new WidgetBar();
                PositionBar();
            }
            if (_bar.Visible) { _bar.Hide(); }
            else { _bar.Show(); _bar.BringToFront(); }
        }

        static void PositionBar()
        {
            EnsureStore();
            var wa = Screen.PrimaryScreen.WorkingArea;
            if (_store.bx >= 0 && _store.by >= 0) _bar.Location = new Point(_store.bx, _store.by);
            else _bar.Location = new Point(wa.Left + (wa.Width - _bar.Width) / 2, wa.Top + 16);
        }

        public static void SaveBarPos()
        {
            if (_bar == null) return;
            EnsureStore();
            _store.bx = _bar.Left;
            _store.by = _bar.Top;
            Save();
        }

        public static bool IsOpen(string kind)
        {
            WidgetWindow w;
            return Wins.TryGetValue(kind, out w) && w != null && !w.IsDisposed && w.Visible;
        }

        public static void Toggle(string kind, string title)
        {
            WidgetWindow w;
            if (Wins.TryGetValue(kind, out w) && w != null && !w.IsDisposed)
            {
                if (w.Visible) { w.Hide(); }
                else { w.Show(); w.BringToFront(); }
                return;
            }
            w = new WidgetWindow(_base, kind, title);
            EnsureStore();
            WidgetPos pos;
            if (_store.wins.TryGetValue(kind, out pos) && pos != null)
            {
                w.Location = new Point(pos.x, pos.y);
                w.SetPinned(pos.pin);
            }
            else
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                int idx = Wins.Count;
                w.Location = new Point(wa.Right - w.Width - 48, wa.Top + 110 + idx * 24);
            }
            Wins[kind] = w;
            w.Show();
            w.BringToFront();
        }

        public static void CloseWidget(string kind)
        {
            WidgetWindow w;
            if (Wins.TryGetValue(kind, out w) && w != null)
            {
                SaveWidget(kind, w);
                w.Hide();
            }
        }

        public static void SetPinned(string kind)
        {
            WidgetWindow w;
            if (!Wins.TryGetValue(kind, out w) || w == null) return;
            w.SetPinned(!w.Pinned);
            SaveWidget(kind, w);
        }

        static void SaveWidget(string kind, WidgetWindow w)
        {
            EnsureStore();
            var p = new WidgetPos();
            p.x = w.Left; p.y = w.Top; p.pin = w.Pinned;
            _store.wins[kind] = p;
            Save();
        }

        static void Save()
        {
            try
            {
                string p = StorePath();
                if (p.Length > 0) Store.AtomicWrite(p, Store.Ser.Serialize(_store));
            }
            catch { Diag.Swallowed++; }
        }
    }

}
