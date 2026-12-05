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
            PaletteOk = false;


            var bad = new List<string>();
            if (!MiniOk && !string.IsNullOrEmpty(Capture.HkMini)) bad.Add("浮窗 " + Capture.HkMini);
            if (!SearchOk && !string.IsNullOrEmpty(Capture.HkSearch)) bad.Add("搜索 " + Capture.HkSearch);

            if (bad.Count == 0)
            {
                return "快捷键已生效";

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
}
