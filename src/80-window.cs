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
    /// <summary>
    /// 启动画面门面（与原 SplashForm 的静态 API 完全一致，底层加载流程不用改）。
    /// 真正窗口是 WPF 的 NkHubNative.SplashWindow，跑在独立 STA 线程上：
    /// 主线程继续同步加载数据，启动画面自己的线程做淡入和进度缓动。
    /// </summary>
    public static class SplashForm
    {
        static readonly object Sync = new();
        static Thread _thread;
        static NkHubNative.SplashWindow _win;
        static int _pct;
        static string _msg = "正在启动…";
        static System.Threading.Timer _watchdog;
        static bool _canceled;

        public static void ShowSplash()
        {
            lock (Sync)
            {
                if (_thread != null) return;
                _canceled = false;
            }

            var th = new Thread(delegate ()
            {
                try
                {
                    var w = new NkHubNative.SplashWindow();
                    lock (Sync) { _win = w; }

                    bool canceled;
                    int pct; string msg;
                    lock (Sync) { canceled = _canceled; pct = _pct; msg = _msg; }
                    if (canceled) return;

                    w.SetProgress(pct, msg);
                    w.Closed += delegate
                    {
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvokeShutdown(
                            System.Windows.Threading.DispatcherPriority.Background);
                    };
                    w.Show();
                    System.Windows.Threading.Dispatcher.Run();
                }
                catch { Diag.Swallowed++; }
            })
            { IsBackground = true, Name = "NkHubSplash" };
            th.SetApartmentState(ApartmentState.STA);

            lock (Sync) { _thread = th; }
            th.Start();

            _watchdog = new System.Threading.Timer(delegate { CloseSplash(); }, null, 20000,
                System.Threading.Timeout.Infinite);
        }

        /// <summary>更新启动进度（0-100）与阶段文案；任意线程可调用，重复/回退安全。</summary>
        public static void Status(int pct, string msg)
        {
            NkHubNative.SplashWindow w;
            int p; string m;
            lock (Sync)
            {
                if (pct > _pct) _pct = Math.Max(0, Math.Min(100, pct));
                if (!string.IsNullOrEmpty(msg)) _msg = msg;
                w = _win; p = _pct; m = _msg;
            }
            if (w == null) return;
            try
            {
                w.Dispatcher.BeginInvoke(new Action(delegate { w.SetProgress(p, m); }));
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>淡出并关闭启动画面；重复调用安全（首帧到达 / 启动失败 / 看门狗都会调）。</summary>
        public static void CloseSplash()
        {
            NkHubNative.SplashWindow w;
            lock (Sync) { _canceled = true; w = _win; _win = null; }
            if (_watchdog != null) { _watchdog.Dispose(); _watchdog = null; }
            if (w == null) return;
            try
            {
                w.Dispatcher.BeginInvoke(new Action(w.FadeOutAndClose));
            }
            catch { Diag.Swallowed++; }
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
