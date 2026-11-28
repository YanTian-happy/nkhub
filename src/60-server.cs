// NkHub · HTTP 服务 Server（本地 API / SSE / 静态资源）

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

    // ==================== HTTP 服务 ====================
    public class Server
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

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

        /// <summary>截取窗口画面（游戏是 DirectX/CEF，PrintWindow 需要 PW_RENDERFULLCONTENT）</summary>
        internal static System.Drawing.Bitmap GrabWindow(IntPtr hWnd, out RECT rect)
        {
            rect = new RECT();
            if (!GetWindowRect(hWnd, out rect)) return null;
            int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
            if (w <= 0 || h <= 0) return null;
            var bmp = new System.Drawing.Bitmap(w, h);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                // D3D 窗口的 PrintWindow 常常返回 false 但画面有效，所以不看返回值
                try { PrintWindow(hWnd, hdc, 2); } catch { Diag.Swallowed++; }
                g.ReleaseHdc(hdc);
            }
            // 抓出空白帧（全黑/全白）时，回退成直接从屏幕拷贝（窗口被遮挡或最小化时会失效）
            if (IsNearlyUniform(bmp))
            {
                try
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                        g.CopyFromScreen(rect.Left, rect.Top, 0, 0, new System.Drawing.Size(w, h));
                }
                catch { Diag.Swallowed++; }
            }
            return bmp;
        }

        /// <summary>画面是否几乎纯色（说明 PrintWindow 抓空了）</summary>
        static bool IsNearlyUniform(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return true;
            int minL = 255, maxL = 0;
            int stepX = Math.Max(1, bmp.Width / 40), stepY = Math.Max(1, bmp.Height / 24);
            for (int y = 0; y < bmp.Height; y += stepY)
            {
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    var c = bmp.GetPixel(x, y);
                    int l = (c.R * 30 + c.G * 59 + c.B * 11) / 100;
                    if (l < minL) minL = l;
                    if (l > maxL) maxL = l;
                }
            }
            return (maxL - minL) < 12;
        }

        class Blob { public int X1, Y1, X2, Y2; public long Area; public int Cx { get { return (X1 + X2) / 2; } } public int Cy { get { return (Y1 + Y2) / 2; } } }

        /// <summary>找指定颜色的连通块（粗筛：按行扫描合并）</summary>
        static List<Blob> FindBlobs(System.Drawing.Bitmap bmp, Func<int, int, int, bool> match)
        {
            var res = new List<Blob>();
            int w = bmp.Width, h = bmp.Height;
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
                System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var buf = new byte[data.Stride * h];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                var rows = new List<Blob>[h];
                for (int y = 0; y < h; y++)
                {
                    rows[y] = new List<Blob>();
                    int runX1 = -1;
                    for (int x = 0; x <= w; x++)
                    {
                        bool hit = false;
                        if (x < w)
                        {
                            int off = y * data.Stride + x * 4;
                            hit = match(buf[off + 2], buf[off + 1], buf[off]);   // RGB
                        }
                        if (hit && runX1 < 0) runX1 = x;
                        else if (!hit && runX1 >= 0)
                        {
                            rows[y].Add(new Blob { X1 = runX1, X2 = x - 1, Y1 = y, Y2 = y, Area = x - runX1 });
                            runX1 = -1;
                        }
                    }
                }
                // 简单纵向合并
                for (int y = 1; y < h; y++)
                {
                    foreach (var cur in rows[y])
                    {
                        foreach (var prev in rows[y - 1])
                        {
                            if (prev.X1 <= cur.X2 + 2 && prev.X2 >= cur.X1 - 2)
                            {
                                cur.X1 = Math.Min(cur.X1, prev.X1);
                                cur.X2 = Math.Max(cur.X2, prev.X2);
                                cur.Y1 = Math.Min(cur.Y1, prev.Y1);
                                cur.Area += prev.Area;
                                prev.Area = 0;
                            }
                        }
                    }
                }
                foreach (var r in rows) foreach (var b in r) if (b.Area > 200) res.Add(b);
                return res;
            }
            finally { bmp.UnlockBits(data); }
        }

        // ===== v4.55：4399 上号三步（实测 2026-11-13）=====
        // ① 打开奶块后第一页是「游戏公告」，画在游戏窗口 CIrrDeviceWin32 里（不是独立窗口），右上角红色 ×；
        // ② 关掉公告后是引导页（底部「点击开始游戏」），点一下页面才弹出登录框；
        // ③ 登录框是 netcraft 拥有的独立 #32770（650×494），内部 wkeWebWindow 是 MiniBlink 渲染的网页表单。
        // 三者都用 PostMessage 投递消息：不动真实光标、不抢键盘焦点、不需要前台。
        // 坐标全部按窗口比例，换分辨率/窗口位置都不影响。
        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassNameW(IntPtr hWnd, StringBuilder sb, int nMax);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern bool IsWindowVisible(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern bool ScreenToClient(IntPtr hWnd, ref POINT pt);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
        const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102;
        const int VK_BACK_SPACE = 0x08;

        // 公告页「×」中心（1872×1080 下实测 1581,229）
        const double ANNOUNCE_CX = 0.8446, ANNOUNCE_CY = 0.2120;
        // 引导页「点击开始游戏」区域中心（1872×1080 下实测 936,901）
        const double START_CX = 0.5000, START_CY = 0.8350;
        // 650×494 登录框实测比例（与 nb_login.py 的 DEFAULT_POINTS 一致）
        const double LOGIN_ACC_RX = 307.0 / 650.0, LOGIN_ACC_RY = 126.0 / 494.0;
        const double LOGIN_PWD_RX = 307.0 / 650.0, LOGIN_PWD_RY = 173.0 / 494.0;
        const double LOGIN_BTN_RX = 274.0 / 650.0, LOGIN_BTN_RY = 226.0 / 494.0;

        static string ClassNameOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            try { GetClassNameW(h, sb, 256); } catch { Diag.Swallowed++; }
            return sb.ToString();
        }

        internal static HashSet<int> NetcraftPids()
        {
            var set = new HashSet<int>();
            try { foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft")) set.Add(pr.Id); }
            catch { Diag.Swallowed++; }
            return set;
        }

        /// <summary>自己启动的奶块进程 id（多开时用它精确定位，0 = 没有）</summary>
        static int LastLaunchedPid = 0;

        static bool NetcraftPidAlive(int pid)
        {
            if (pid <= 0) return false;
            try { return NetcraftPids().Contains(pid); } catch { return false; }
        }

        /// <summary>找奶块游戏窗口（可见的 CIrrDeviceWin32）；preferPid&gt;0 时优先该进程</summary>
        internal static IntPtr FindGameWindow(int preferPid)
        {
            var pids = NetcraftPids();
            if (pids.Count == 0) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero, preferred = IntPtr.Zero;
            long bestArea = 0;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    if (ClassNameOf(h) != "CIrrDeviceWin32") return true;
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (!pids.Contains((int)pid)) return true;
                    RECT wr;
                    if (!GetWindowRect(h, out wr)) return true;
                    long area = (long)(wr.Right - wr.Left) * (wr.Bottom - wr.Top);
                    if (preferPid > 0 && (int)pid == preferPid) preferred = h;
                    if (area > bestArea) { bestArea = area; best = h; }
                    return true;
                }, IntPtr.Zero);
            }
            catch { Diag.Swallowed++; }
            return preferred != IntPtr.Zero ? preferred : best;
        }

        /// <summary>找 4399 登录框：netcraft 拥有的可见 #32770，500-900 × 350-700 内取最大</summary>
        static int LoginDialogCount = 0;
        static IntPtr FindLoginDialog(int preferPid, out RECT found)
        {
            found = new RECT();
            LoginDialogCount = 0;
            var pids = NetcraftPids();
            if (pids.Count == 0) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero, preferred = IntPtr.Zero;
            RECT bestRect = new RECT(), prefRect = new RECT();
            long bestArea = 0;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    if (ClassNameOf(h) != "#32770") return true;
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (!pids.Contains((int)pid)) return true;
                    RECT wr;
                    if (!GetWindowRect(h, out wr)) return true;
                    int w = wr.Right - wr.Left, hh = wr.Bottom - wr.Top;
                    if (w < 500 || w > 900 || hh < 350 || hh > 700) return true;
                    LoginDialogCount++;
                    long area = (long)w * hh;
                    if (preferPid > 0 && (int)pid == preferPid) { preferred = h; prefRect = wr; }
                    if (area > bestArea) { bestArea = area; best = h; bestRect = wr; }
                    return true;
                }, IntPtr.Zero);
            }
            catch { Diag.Swallowed++; }
            if (preferred != IntPtr.Zero) { found = prefRect; return preferred; }
            if (best != IntPtr.Zero) found = bestRect;
            return best;
        }

        /// <summary>
        /// 找登录框：优先目标实例；找不到且全局只有一个登录框时也接受
        /// （4399 启动器会把登录框交给别的 netcraft 子进程，PID 未必等于游戏窗口的 PID）
        /// </summary>
        static IntPtr FindLoginDialogSmart(int targetPid, out RECT found)
        {
            IntPtr dlg = FindLoginDialog(targetPid, out found);
            if (dlg == IntPtr.Zero && targetPid > 0)
            {
                RECT r2;
                IntPtr any = FindLoginDialog(0, out r2);
                if (any != IntPtr.Zero && LoginDialogCount == 1) { found = r2; return any; }
            }
            return dlg;
        }

        /// <summary>登录框内部的 MiniBlink 渲染窗口</summary>
        static IntPtr FindWkeChild(IntPtr dlg)
        {
            IntPtr found = IntPtr.Zero;
            try
            {
                EnumChildWindows(dlg, (c, l) =>
                {
                    if (found == IntPtr.Zero && ClassNameOf(c) == "wkeWebWindow") found = c;
                    return true;
                }, IntPtr.Zero);
            }
            catch { Diag.Swallowed++; }
            return found;
        }

        internal static IntPtr PtLParam(int x, int y) { return (IntPtr)((y << 16) | (x & 0xFFFF)); }

        /// <summary>取窗口内某比例位置的颜色（5×5 平均），用于判断当前是哪一页</summary>
        static bool SampleColor(System.Drawing.Bitmap bmp, double fx, double fy, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (bmp == null) return false;
            int cx = (int)(bmp.Width * fx), cy = (int)(bmp.Height * fy);
            int rs = 0, gs = 0, bs = 0, n = 0;
            for (int y = cy - 2; y <= cy + 2; y++)
            {
                if (y < 0 || y >= bmp.Height) continue;
                for (int x = cx - 2; x <= cx + 2; x++)
                {
                    if (x < 0 || x >= bmp.Width) continue;
                    var c = bmp.GetPixel(x, y);
                    rs += c.R; gs += c.G; bs += c.B; n++;
                }
            }
            if (n == 0) return false;
            r = rs / n; g = gs / n; b = bs / n;
            return true;
        }

        /// <summary>公告页：右上角那颗红色 ×（红块 30-120px、近似正方形）。找不到返回 false。</summary>
        static bool FindAnnouncementClose(System.Drawing.Bitmap bmp, out int cx, out int cy)
        {
            cx = cy = 0;
            if (bmp == null) return false;
            var reds = FindBlobs(bmp, (rr, gg, bb) => rr > 150 && gg < 95 && bb < 95);
            Blob best = null;
            foreach (var b in reds)
            {
                int w = b.X2 - b.X1, h = b.Y2 - b.Y1;
                if (w < 30 || w > 120 || h < 30 || h > 120) continue;
                if (Math.Abs(w - h) > 22) continue;                 // 近似正方形
                if (b.Cx < bmp.Width * 0.60 || b.Cx > bmp.Width * 0.98) continue;   // 靠右
                if (b.Cy < bmp.Height * 0.05 || b.Cy > bmp.Height * 0.40) continue;  // 靠上
                if (best == null || b.Area > best.Area) best = b;
            }
            if (best == null) return false;
            cx = best.Cx; cy = best.Cy;
            return true;
        }

        /// <summary>米黄像素占比：公告面板约 0.37，资源更新框约 0.14，小提示条约 0.02，引导页约 0.04</summary>
        static double CreamRatio(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return 0;
            int step = Math.Max(4, Math.Min(bmp.Width, bmp.Height) / 90);
            int cream = 0, total = 0;
            for (int y = 0; y < bmp.Height; y += step)
            {
                for (int x = 0; x < bmp.Width; x += step)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.R >= 235 && c.G >= 205 && c.B >= 155 && c.B <= 230 && (c.R - c.B) >= 20 && (c.R - c.B) <= 110) cream++;
                    total++;
                }
            }
            return total == 0 ? 0 : (double)cream / total;
        }

        /// <summary>居中是米黄提示框（“正在连接服务器”“游戏资源更新”“正在获取更新公告”“正在登录游戏”都算加载中）</summary>
        static bool IsLoadingOverlay(System.Drawing.Bitmap bmp)
        {
            // 提示框高度不固定，纵向取三个点，命中一个就判定为加载中
            double[] ys = new double[] { 0.47, 0.50, 0.54 };
            foreach (double fy in ys)
            {
                int r, g, b;
                if (!SampleColor(bmp, 0.5, fy, out r, out g, out b)) continue;
                if (r >= 235 && g >= 205 && b >= 155 && b <= 230 && (r - b) >= 20 && (r - b) <= 110)
                    return true;
            }
            return false;
        }

        /// <summary>启动页（公告页或引导页）才有右下角 CADPA 蓝标（实测 22,151,217）；游戏内没有</summary>
        static bool IsStartupPage(System.Drawing.Bitmap bmp)
        {
            int r, g, b;
            if (!SampleColor(bmp, 0.951, 0.786, out r, out g, out b)) return false;
            return b >= 130 && (b - r) >= 55 && g >= 90 && g <= 210;
        }

        /// <summary>取窗口某块区域的像素指纹（用来判断内容有没有被改）</summary>
        static byte[] BitmapSignature(System.Drawing.Bitmap bmp, double x0f, double x1f, double y0f, double y1f)
        {
            if (bmp == null) return null;
            int x0 = (int)(bmp.Width * x0f), x1 = (int)(bmp.Width * x1f);
            int y0 = (int)(bmp.Height * y0f), y1 = (int)(bmp.Height * y1f);
            var list = new List<byte>();
            for (int y = y0; y < y1 && y < bmp.Height; y += 2)
            {
                for (int x = x0; x < x1 && x < bmp.Width; x += 2)
                {
                    var c = bmp.GetPixel(x, y);
                    list.Add(c.R); list.Add(c.G); list.Add(c.B);
                }
            }
            return list.ToArray();
        }

        static byte[] FieldSignature(IntPtr hwnd, double x0f, double x1f, double y0f, double y1f)
        {
            RECT r;
            using (var bmp = GrabWindow(hwnd, out r))
            {
                return BitmapSignature(bmp, x0f, x1f, y0f, y1f);
            }
        }

        static bool SameSignature(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > 24) diff++;
            return (diff * 100) <= (a.Length * 2);      // 变化像素 ≤2% 视为没变
        }

        /// <summary>登录成功后 4399 启动器会切到“开始游戏”面板：找它那颗绿色按钮</summary>
        static bool FindStartButton(System.Drawing.Bitmap bmp, out int cx, out int cy)
        {
            cx = cy = 0;
            if (bmp == null) return false;
            var greens = FindBlobs(bmp, (rr, gg, bb) => gg > 130 && rr < 110 && bb < 110);
            Blob best = null;
            foreach (var bl in greens)
            {
                int w = bl.X2 - bl.X1, h = bl.Y2 - bl.Y1;
                if (w < 110 || w > 300 || h < 26 || h > 70) continue;
                if (w < h * 2) continue;
                if (bl.Cy < bmp.Height * 0.70 || bl.Cy > bmp.Height * 0.96) continue;   // 在下半部分
                if (bl.Cx < bmp.Width * 0.25 || bl.Cx > bmp.Width * 0.75) continue;     // 居中
                if (best == null || bl.Area > best.Area) best = bl;
            }
            if (best == null) return false;
            cx = best.Cx; cy = best.Cy;
            return true;
        }

        /// <summary>手机号页（蓝色“获取验证码”按钮）</summary>
        static bool IsPhonePage(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return false;
            int x0 = (int)(bmp.Width * 0.42), x1 = (int)(bmp.Width * 0.63);
            int y0 = (int)(bmp.Height * 0.36), y1 = (int)(bmp.Height * 0.45);
            int blue = 0;
            for (int y = y0; y < y1 && y < bmp.Height; y++)
            {
                for (int x = x0; x < x1 && x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.B > 170 && c.R < 130 && c.G > 60 && c.G < 200) blue++;
                }
            }
            return blue > 400;
        }

        /// <summary>登录页那颗绿色「登录」按钮（在页面中上部，约 0.45~0.50；启动器面板的绿按钮在 0.84）</summary>
        static bool HasLoginButton(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return false;
            var greens = FindBlobs(bmp, (rr, gg, bb) => gg > 130 && rr < 110 && bb < 110);
            foreach (var bl in greens)
            {
                int w = bl.X2 - bl.X1, h = bl.Y2 - bl.Y1;
                if (w < 100 || w > 320 || h < 26 || h > 70) continue;
                if (w < h * 2) continue;
                if (bl.Cy < bmp.Height * 0.35 || bl.Cy > bmp.Height * 0.62) continue;
                return true;
            }
            return false;
        }

        /// <summary>当前是不是「登录/注册」手机号页：右侧有蓝色“获取验证码”按钮（实测 bbox 293..398 × 182..218）</summary>
        static bool OnPhoneTab(IntPtr dlg)
        {
            RECT r;
            using (var bmp = GrabWindow(dlg, out r))
            {
                return IsPhonePage(bmp);
            }
        }

        /// <summary>给排错用：描述游戏窗口当前是哪一页</summary>
        static string DescribeGamePage(IntPtr game)
        {
            RECT r;
            using (var bmp = GrabWindow(game, out r))
            {
                if (bmp == null) return "截不到画面";
                double cream = CreamRatio(bmp);
                int cx, cy;
                if (FindAnnouncementClose(bmp, out cx, out cy)) return "公告页（认出红×）";
                if (cream >= 0.25) return "公告页（米黄面板 " + cream.ToString("0.00") + "）";
                if (cream >= 0.10) return "加载/提示框（米黄 " + cream.ToString("0.00") + "）";
                if (IsStartupPage(bmp) && !IsLoadingOverlay(bmp)) return "引导页（点击开始游戏）";
                return "其他页面（米黄 " + cream.ToString("0.00") + "，可能已进游戏）";
            }
        }

        /// <summary>按对话框类窗口的比例位置，向 web 子窗口投递一次点击</summary>
        static void PostClickDialogRatio(IntPtr web, RECT dlgRect, double fx, double fy)
        {
            int sx = dlgRect.Left + (int)((dlgRect.Right - dlgRect.Left) * fx);
            int sy = dlgRect.Top + (int)((dlgRect.Bottom - dlgRect.Top) * fy);
            var p = new POINT { X = sx, Y = sy };
            ScreenToClient(web, ref p);
            PostClick(web, p.X, p.Y);
        }

        /// <summary>等登录页真正加载完：表单已渲染（账号密码页或手机号页）+ 连续两帧画面稳定</summary>
        static bool WaitLoginPageReady(IntPtr dlg, int timeoutSec)
        {
            DateTime end = DateTime.Now.AddSeconds(timeoutSec);
            byte[] prev = null;
            while (DateTime.Now < end)
            {
                Thread.Sleep(400);
                RECT r;
                byte[] sig = null;
                bool formReady = false;
                using (var bmp = GrabWindow(dlg, out r))
                {
                    if (bmp == null) continue;
                    formReady = HasLoginButton(bmp) || IsPhonePage(bmp);
                    sig = BitmapSignature(bmp, 0.05, 0.95, 0.05, 0.95);
                }
                if (formReady && prev != null && SameSignature(prev, sig)) return true;
                prev = sig;
            }
            return false;
        }

        /// <summary>看密码框里有没有内容（页面记住的密码显示为 ●●●）</summary>
        static bool PasswordBoxHasText(IntPtr dlg)
        {
            RECT r;
            using (var bmp = GrabWindow(dlg, out r))
            {
                if (bmp == null) return false;
                int x0 = (int)(bmp.Width * 0.29), x1 = (int)(bmp.Width * 0.66);
                int y0 = (int)(bmp.Height * 0.328), y1 = (int)(bmp.Height * 0.372);
                int dark = 0;
                for (int y = y0; y < y1 && y < bmp.Height; y++)
                {
                    for (int x = x0; x < x1 && x < bmp.Width; x++)
                    {
                        var c = bmp.GetPixel(x, y);
                        if (c.R < 110 && c.G < 110 && c.B < 110) dark++;
                    }
                }
                return dark > 8;
            }
        }

        /// <summary>向游戏窗口投递一次左键点击（比例为窗口内的相对位置）</summary>
        static bool PostClickWindow(IntPtr hwnd, double fx, double fy)
        {
            RECT wr;
            if (!GetWindowRect(hwnd, out wr)) return false;
            int sx = wr.Left + (int)((wr.Right - wr.Left) * fx);
            int sy = wr.Top + (int)((wr.Bottom - wr.Top) * fy);
            var p = new POINT { X = sx, Y = sy };
            if (!ScreenToClient(hwnd, ref p)) return false;
            PostMessageW(hwnd, WM_MOUSEMOVE, IntPtr.Zero, PtLParam(p.X, p.Y));
            Thread.Sleep(70);
            PostMessageW(hwnd, WM_LBUTTONDOWN, (IntPtr)1, PtLParam(p.X, p.Y));
            Thread.Sleep(55);
            PostMessageW(hwnd, WM_LBUTTONUP, IntPtr.Zero, PtLParam(p.X, p.Y));
            Thread.Sleep(160);
            return true;
        }

        /// <summary>按窗口内像素坐标投递一次左键点击（用在红块中心）</summary>
        static bool PostClickWindowPx(IntPtr hwnd, int px, int py)
        {
            RECT wr;
            if (!GetWindowRect(hwnd, out wr)) return false;
            var p = new POINT { X = wr.Left + px, Y = wr.Top + py };
            if (!ScreenToClient(hwnd, ref p)) return false;
            PostMessageW(hwnd, WM_MOUSEMOVE, IntPtr.Zero, PtLParam(p.X, p.Y));
            Thread.Sleep(70);
            PostMessageW(hwnd, WM_LBUTTONDOWN, (IntPtr)1, PtLParam(p.X, p.Y));
            Thread.Sleep(55);
            PostMessageW(hwnd, WM_LBUTTONUP, IntPtr.Zero, PtLParam(p.X, p.Y));
            Thread.Sleep(160);
            return true;
        }

        /// <summary>MiniBlink 必须先收到 WM_MOUSEMOVE 建立点击坐标，否则点击被忽略</summary>
        static void PostClick(IntPtr web, int cx, int cy)
        {
            PostMessageW(web, WM_MOUSEMOVE, IntPtr.Zero, PtLParam(cx, cy));
            Thread.Sleep(60);
            PostMessageW(web, WM_LBUTTONDOWN, (IntPtr)1, PtLParam(cx, cy));
            Thread.Sleep(55);
            PostMessageW(web, WM_LBUTTONUP, IntPtr.Zero, PtLParam(cx, cy));
            Thread.Sleep(150);
        }

        static void PostClear(IntPtr web, int cx, int cy, int count)
        {
            PostClick(web, cx, cy);
            for (int i = 0; i < count; i++)
            {
                PostMessageW(web, WM_KEYDOWN, (IntPtr)VK_BACK_SPACE, IntPtr.Zero);
                PostMessageW(web, WM_KEYUP, (IntPtr)VK_BACK_SPACE, IntPtr.Zero);
                Thread.Sleep(6);
            }
            Thread.Sleep(80);
        }

        static void PostText(IntPtr web, string text)
        {
            if (text == null) return;
            foreach (char ch in text)
            {
                if (ch == '\r' || ch == '\n') continue;
                PostMessageW(web, WM_CHAR, (IntPtr)ch, IntPtr.Zero);
                Thread.Sleep(12);
            }
            Thread.Sleep(80);
        }

        static bool LoginDialogAlive(IntPtr dlg)
        {
            try { return IsWindow(dlg) && IsWindowVisible(dlg); } catch { return false; }
        }

        /// <summary>上号调试日志（%TEMP%\nkhub-login.log），排错用</summary>
        static readonly object LoginLogLock = new object();
        static void LoginLog(string msg)
        {
            try
            {
                lock (LoginLogLock)
                    File.AppendAllText(Path.Combine(Path.GetTempPath(), "nkhub-login.log"),
                        DateTime.Now.ToString("MM-dd HH:mm:ss.fff") + "  " + msg + "\r\n");
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>找 netcraft.exe：优先用正在运行的进程路径，其次设置里的游戏目录</summary>
        static string GameExePath()
        {
            try
            {
                foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft"))
                {
                    try
                    {
                        string fn = pr.MainModule.FileName;
                        if (!string.IsNullOrEmpty(fn) && File.Exists(fn) && fn.EndsWith("netcraft.exe", StringComparison.OrdinalIgnoreCase))
                            return fn;
                    }
                    catch { Diag.Swallowed++; }
                }
            }
            catch { Diag.Swallowed++; }
            var cands = new List<string>();
            try { cands.Add(Path.Combine(ItemRefresh.GameDir, Path.Combine("bin", "netcraft.exe"))); } catch { Diag.Swallowed++; }
            cands.Add(@"D:\4399奶块\bin\netcraft.exe");
            cands.Add(@"C:\4399奶块\bin\netcraft.exe");
            cands.Add(@"D:\4399奶块\bin\updater.exe");
            foreach (var c in cands) { try { if (File.Exists(c)) return c; } catch { Diag.Swallowed++; } }
            return "";
        }

        /// <summary>自动启动奶块，返回新实例的进程 id（启动后第一页是公告）</summary>
        static bool LaunchGame(out int pid, out string how)
        {
            pid = 0;
            how = "";
            string exe = GameExePath();
            if (string.IsNullOrEmpty(exe)) { how = "奶块没开，也找不到 netcraft.exe（去设置里填「游戏目录」）"; return false; }
            var before = NetcraftPids();
            try
            {
                var psi = new ProcessStartInfo(exe, "updater=1");
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                Process.Start(psi);
            }
            catch (Exception ex) { how = "启动奶块失败：" + ex.Message; return false; }

            DateTime end = DateTime.Now.AddSeconds(90);
            while (DateTime.Now < end)
            {
                Thread.Sleep(250);
                try
                {
                    foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft"))
                    {
                        if (before.Contains(pr.Id)) continue;
                        RECT tmp;
                        bool hasDlg = FindLoginDialog(pr.Id, out tmp) != IntPtr.Zero;
                        bool hasWin = FindGameWindow(pr.Id) != IntPtr.Zero;
                        if (hasDlg || hasWin)
                        {
                            pid = pr.Id;
                            LastLaunchedPid = pid;
                            how = "已自动启动奶块;";
                            return true;
                        }
                    }
                }
                catch { Diag.Swallowed++; }
            }
            how = "已启动奶块，但 90 秒内没出现游戏窗口（可能卡在更新）";
            return false;
        }

        /// <summary>
        /// v4.55 自动上号：公告页 → 关公告 → 点开始游戏 → 等登录框 → 填账号密码 → 登录。
        /// 全部用 PostMessage 投递，不动真实光标、不抢焦点；截不到游戏画面或判断不出页面时宁可不点。
        /// v4.56：支持多账号并行——每个账号绑定一个实例；需要时自动启动新实例。
        /// dryRun=true 时只走到“填好账号密码”，不点登录。
        /// </summary>
        static readonly Dictionary<string, int> AccountInstance = new Dictionary<string, int>();
        static readonly object AccountInstanceLock = new object();
        static readonly object LaunchLock = new object();

        static void BindAccountInstance(string acc, int pid)
        {
            if (string.IsNullOrEmpty(acc) || pid <= 0) return;
            lock (AccountInstanceLock) { AccountInstance[acc] = pid; }
        }

        static bool AutoLoginSequence(string acc, string pwd, bool dryRun, bool forceNew, out string how)
        {
            how = "";
            LoginLog("=== start acc=" + acc + " forceNew=" + forceNew + " pids=" + NetcraftPids().Count);

            // 1) 这个账号之前绑定过实例且进程还活着 → 复用它
            int targetPid = 0;
            if (!forceNew)
            {
                lock (AccountInstanceLock)
                {
                    int bound;
                    if (AccountInstance.TryGetValue(acc == null ? "" : acc, out bound)) targetPid = bound;
                }
                if (!NetcraftPidAlive(targetPid)) targetPid = 0;
            }
            // 2) 没绑定、且只有一个实例、且这个实例还没被别的账号占用 → 就用它（可能是公告页/登录框）
            if (targetPid == 0)
            {
                var pids = NetcraftPids();
                if (pids.Count == 1)
                {
                    int only = 0;
                    foreach (var id in pids) only = id;
                    bool taken = false;
                    lock (AccountInstanceLock)
                    {
                        foreach (var kv in AccountInstance)
                            if (kv.Value == only && kv.Key != (acc == null ? "" : acc)) taken = true;
                    }
                    if (!taken) targetPid = only;
                }
            }
            // 3) 没有可用实例，或唯一的实例已经在游戏里（不能拿它登录）→ 启动一个新实例
            if (targetPid != 0)
            {
                RECT tmpRect;
                bool hasDlg = FindLoginDialogSmart(targetPid, out tmpRect) != IntPtr.Zero;
                bool usable = hasDlg;
                if (!usable)
                {
                    IntPtr g = FindGameWindow(targetPid);
                    if (g != IntPtr.Zero)
                    {
                        RECT gr;
                        int cx, cy;
                        using (var bmp = GrabWindow(g, out gr))
                        {
                            if (bmp != null)
                                usable = FindAnnouncementClose(bmp, out cx, out cy)
                                      || (IsStartupPage(bmp) && !IsLoadingOverlay(bmp));
                        }
                    }
                }
                if (!usable) targetPid = 0;
            }
            if (targetPid == 0)
            {
                // 同时点上号时串行启动，避免两个请求抢同一个新实例
                lock (LaunchLock)
                {
                    if (!LaunchGame(out targetPid, out how)) return false;
                }
            }

            RECT dlgRect;
            IntPtr dlg = FindLoginDialogSmart(targetPid, out dlgRect);
            LoginLog("targetPid=" + targetPid + " dlg=" + dlg + " dialogs=" + LoginDialogCount);
            if (dlg == IntPtr.Zero)
            {
                IntPtr game = FindGameWindow(targetPid);
                if (game == IntPtr.Zero) { how += "找不到奶块游戏窗口"; return false; }

                RECT gr;
                bool announcementOpen = false, startupPage = false;
                int closeX = 0, closeY = 0;
                // 刚启动的奶块要过好几个加载页（空白 → 连接服务器 → 资源更新），最后才是公告页；
                // 这些加载页也有 CADPA 蓝标，所以必须排除“居中米黄提示框”才算真的到了公告/引导页
                DateTime loadEnd = DateTime.Now.AddSeconds(180);
                DateTime lastPoke = DateTime.MinValue;
                string lastTag = "";
                while (true)
                {
                    double creamNow = 0;
                    using (var bmp = GrabWindow(game, out gr))
                    {
                        if (bmp != null)
                        {
                            announcementOpen = FindAnnouncementClose(bmp, out closeX, out closeY);
                            creamNow = CreamRatio(bmp);
                            if (!announcementOpen && creamNow >= 0.25) announcementOpen = true;   // 公告面板（红块没认出时兜底）
                            startupPage = IsStartupPage(bmp) && !IsLoadingOverlay(bmp) && !announcementOpen;
                        }
                    }
                    string tag = announcementOpen ? "公告" : (startupPage ? "引导页" : "加载/未知");
                    if (tag != lastTag)
                    {
                        LoginLog("load page=" + tag + " cream=" + creamNow.ToString("0.000") + " game=" + game);
                        lastTag = tag;
                    }
                    if (announcementOpen || startupPage) break;
                    if (DateTime.Now >= loadEnd)
                    {
                        how = "奶块还在加载/更新（180 秒内没看到公告页/引导页），已停止（当前画面：" + DescribeGamePage(game) + "）";
                        return false;
                    }
                    // 页面长时间认不出来时，兜底点一下公告 × 的位置（加载页/引导页那里都是空天，点到也无害）
                    if ((DateTime.Now - lastPoke).TotalSeconds >= 8)
                    {
                        PostClickWindow(game, ANNOUNCE_CX, ANNOUNCE_CY);
                        lastPoke = DateTime.Now;
                    }
                    Thread.Sleep(200);
                }

                if (announcementOpen)
                {
                    // 红块认出来就点它的中心；没认出来（兜底判定）就点默认的 × 位置
                    if (closeX > 0 || closeY > 0) PostClickWindowPx(game, closeX, closeY);
                    else PostClickWindow(game, ANNOUNCE_CX, ANNOUNCE_CY);

                    // 必须确认公告面板真的消失，否则后面点“开始游戏”会点在面板上（等于白点）
                    bool closed = false;
                    DateTime closeEnd = DateTime.Now.AddSeconds(4);
                    while (DateTime.Now < closeEnd)
                    {
                        Thread.Sleep(120);
                        RECT gr2;
                        using (var bmp = GrabWindow(game, out gr2))
                        {
                            if (bmp == null) break;
                            if (CreamRatio(bmp) < 0.10) { closed = true; break; }
                        }
                    }
                    if (!closed)
                    {
                        PostClickWindow(game, ANNOUNCE_CX, ANNOUNCE_CY);
                        DateTime retryEnd = DateTime.Now.AddSeconds(3);
                        while (DateTime.Now < retryEnd)
                        {
                            Thread.Sleep(120);
                            RECT gr2;
                            using (var bmp = GrabWindow(game, out gr2))
                            {
                                if (bmp == null) break;
                                if (CreamRatio(bmp) < 0.10) { closed = true; break; }
                            }
                        }
                    }
                    if (!closed)
                    {
                        how += "公告没能关掉（米黄面板还在），已停止，未继续点击";
                        return false;
                    }
                    how += "关闭公告;";
                }

                // 点“开始游戏”后每 300ms 盯一次：一看到公告立刻关掉并再点一次（不再等整拍的 3 秒）；
                // 总体最多等 15 秒登录框。
                PostClickWindow(game, START_CX, START_CY);
                LoginLog("start click #1");
                DateTime dlgDeadline = DateTime.Now.AddSeconds(15);
                DateTime nextLog = DateTime.Now.AddSeconds(3);
                while (dlg == IntPtr.Zero && DateTime.Now < dlgDeadline)
                {
                    Thread.Sleep(120);
                    dlg = FindLoginDialogSmart(targetPid, out dlgRect);
                    if (dlg != IntPtr.Zero) break;

                    RECT gchk;
                    double creamNow = -1;
                    using (var bmp = GrabWindow(game, out gchk))
                    {
                        if (bmp != null) creamNow = CreamRatio(bmp);
                    }
                    if (creamNow >= 0.25)
                    {
                        // 公告弹出来了：立刻关掉，再点一次开始游戏
                        int px2, py2;
                        using (var bmp = GrabWindow(game, out gchk))
                        {
                            if (bmp != null && FindAnnouncementClose(bmp, out px2, out py2)) PostClickWindowPx(game, px2, py2);
                            else PostClickWindow(game, ANNOUNCE_CX, ANNOUNCE_CY);
                        }
                        DateTime closeEnd2 = DateTime.Now.AddSeconds(2.5);
                        while (DateTime.Now < closeEnd2)
                        {
                            Thread.Sleep(250);
                            RECT g2;
                            using (var bmp = GrabWindow(game, out g2))
                            {
                                if (bmp == null) break;
                                if (CreamRatio(bmp) < 0.10) break;
                            }
                        }
                        how += "重关公告;";
                        PostClickWindow(game, START_CX, START_CY);
                        LoginLog("公告弹出 → 已关，重新点开始游戏（cream=" + creamNow.ToString("0.000") + "）");
                    }
                    else if (DateTime.Now >= nextLog)
                    {
                        LoginLog("waiting dialog cream=" + creamNow.ToString("0.000"));
                        nextLog = DateTime.Now.AddSeconds(3);
                    }
                }
                if (dlg == IntPtr.Zero)
                {
                    how = "已关公告并点击开始游戏，但 15 秒内没出现 4399 登录框（当前画面：" + DescribeGamePage(game) + "）";
                    LoginLog("FAIL no dialog, page=" + DescribeGamePage(game));
                    return false;
                }
                LoginLog("dlg found hwnd=" + dlg + " rect=" + dlgRect.Left + "," + dlgRect.Top + "," + (dlgRect.Right - dlgRect.Left) + "x" + (dlgRect.Bottom - dlgRect.Top));
            }

            IntPtr web = FindWkeChild(dlg);
            if (web == IntPtr.Zero)
            {
                how = "登录框里没找到 wkeWebWindow（4399 可能改版），已停止，未输入任何内容";
                return false;
            }
            if (targetPid == 0 && LoginDialogCount > 1)
            {
                how = "检测到 " + LoginDialogCount + " 个奶块登录框（多开），无法确定该填哪一个，已停止"
                    + "（先点一下要登的那个奶块窗口，或让「上号」自己启动一个）";
                return false;
            }

            int w = dlgRect.Right - dlgRect.Left, h = dlgRect.Bottom - dlgRect.Top;
            int ax = dlgRect.Left + (int)(LOGIN_ACC_RX * w), ay = dlgRect.Top + (int)(LOGIN_ACC_RY * h);
            int px = dlgRect.Left + (int)(LOGIN_PWD_RX * w), py = dlgRect.Top + (int)(LOGIN_PWD_RY * h);
            int bx = dlgRect.Left + (int)(LOGIN_BTN_RX * w), by = dlgRect.Top + (int)(LOGIN_BTN_RY * h);
            var p = new POINT { X = ax, Y = ay }; ScreenToClient(web, ref p); ax = p.X; ay = p.Y;
            p = new POINT { X = px, Y = py }; ScreenToClient(web, ref p); px = p.X; py = p.Y;
            p = new POINT { X = bx, Y = by }; ScreenToClient(web, ref p); bx = p.X; by = p.Y;

            // 登录页还在加载时输入会被吞掉，先等它渲染完（绿色按钮出现 + 连续两帧稳定）
            if (!WaitLoginPageReady(dlg, 30))
            {
                // 这个实例可能早就登录过（现在停在启动器「开始游戏」面板），顺手点掉并说明
                RECT sr;
                int sx, sy;
                bool alreadyLoggedIn = false;
                using (var bmp = GrabWindow(dlg, out sr)) alreadyLoggedIn = FindStartButton(bmp, out sx, out sy);
                if (alreadyLoggedIn)
                {
                    var sp = new POINT { X = dlgRect.Left + sx, Y = dlgRect.Top + sy };
                    ScreenToClient(web, ref sp);
                    PostClick(web, sp.X, sp.Y);
                    how += "这个实例已经登录过（停在启动器面板），已点开始游戏";
                    return false;
                }
                how += "登录页一直没加载完（表单没渲染出来或画面还在变），已停止，未输入任何内容";
                return false;
            }
            how += "登录页已就绪;";

            // 4399 登录框默认停在「登录/注册」（手机号+验证码）页，必须先切到「账号密码登录」，
            // 否则按账号密码页的坐标去填会点到手机号/验证码框里。
            // v0.21.11：切标签改成「小步轮询」——检测到已经切过去就立刻往下走，不再死等 450ms×3
            for (int attempt = 0; attempt < 12; attempt++)
            {
                if (!OnPhoneTab(dlg)) break;
                PostClickDialogRatio(web, dlgRect, 0.348, 0.051);   // 「账号密码登录」标签
                Thread.Sleep(150);
            }
            if (OnPhoneTab(dlg))
            {
                how += "没能切到「账号密码登录」标签页（还停在手机号页），已停止，未输入任何内容";
                return false;
            }
            how += "切到账号密码登录;";

            // 登录框刚弹出时，页面会用“上次账号”回填一次；先等它写完，再把【账号放到最后写】，
            // 否则会被回填盖掉，只剩密码是我们的（现象：账号还是上一个，密码却填上了）。
            // 等待从 1.2s 缩到 0.2s：后面还有“写入后 0.5s 比对账号框、被回填就重写”的兜底，够用。
            Thread.Sleep(100);
            if (!string.IsNullOrEmpty(pwd))
            {
                PostClear(web, px, py, 48);
                PostText(web, pwd);
                Thread.Sleep(100);
            }
            PostClear(web, ax, ay, 48);
            PostText(web, acc);
            Thread.Sleep(250);

            // 写完再比对一次账号框：如果这 500ms 内被页面改回旧账号，就再写一遍
            byte[] accSig1 = FieldSignature(dlg, 0.29, 0.66, 0.225, 0.287);
            Thread.Sleep(200);
            byte[] accSig2 = FieldSignature(dlg, 0.29, 0.66, 0.225, 0.287);
            if (accSig1 != null && accSig2 != null && !SameSignature(accSig1, accSig2))
            {
                PostClear(web, ax, ay, 48);
                PostText(web, acc);
                Thread.Sleep(150);
                how += "账号被页面回填过，已重写;";
            }

            bool submit = true;
            if (string.IsNullOrEmpty(pwd))
            {
                Thread.Sleep(120);
                submit = PasswordBoxHasText(dlg);
                how += submit
                    ? "账号已填入（密码用页面记住的）;"
                    : "账号已填入，光标已放进密码框：直接输密码然后回车;";
                if (!submit)
                {
                    // 把焦点放到密码框，用户直接敲密码回车即可（NkHub 不存密码）
                    PostClick(web, px, py);
                    if (dryRun) return true;
                    return false;
                }
            }

            if (dryRun)
            {
                how += "已填入账号密码，未点击登录（诊断模式）";
                return true;
            }

            PostClick(web, bx, by);
            // 登录成功后同一个对话框会切成 4399 启动器的「开始游戏」面板（绿色按钮在下半部分），顺手点掉
            bool clickedStart = false;
            DateTime end = DateTime.Now.AddSeconds(60);
            while (DateTime.Now < end)
            {
                Thread.Sleep(250);
                if (!LoginDialogAlive(dlg)) { how += "已提交，登录框已关闭（登录成功）"; BindAccountInstance(acc, targetPid); return true; }

                if (!clickedStart)
                {
                    RECT dr2;
                    int scx, scy;
                    bool hasStart = false;
                    using (var bmp = GrabWindow(dlg, out dr2))
                    {
                        hasStart = FindStartButton(bmp, out scx, out scy);
                    }
                    if (hasStart)
                    {
                        var sp = new POINT { X = dlgRect.Left + scx, Y = dlgRect.Top + scy };
                        ScreenToClient(web, ref sp);
                        PostClick(web, sp.X, sp.Y);
                        clickedStart = true;
                        how += "已点开始游戏;";
                    }
                }
            }
            how += clickedStart
                ? "已点击登录和开始游戏，但 60 秒内启动器面板没关，请手动看一眼"
                : "已点击登录，60 秒内登录框没关闭：可能密码错、需要验证码或被限流";
            return false;
        }

        /// <summary>v3.91：环境检测（对应 v2.5 的「环境检测」）</summary>
        static object EnvStatus()
        {
            var nics = new List<string>();
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                            nics.Add(ua.Address.ToString());
                }
            }
            catch { Diag.Swallowed++; }

            bool admin = false;
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                admin = new System.Security.Principal.WindowsPrincipal(id)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { Diag.Swallowed++; }

            return new
            {
                ok = true,
                running = Capture.Running,
                admin = admin,
                nics = nics,
                sseClients = Server.SseClients,
                captured = Capture.Chests.Count,
                msgContainers = Capture.MsgContainers,      // 2026-11-26：报文级容器条数
                msgSlots = Capture.MsgSlotTotal,            // 2026-11-26：解析出的槽位总数
                msgWaiting = Capture.MsgWaiting,            // 2026-11-26：等后续 TCP 段的次数
                storeChests = Store.Chests.Count,
                storeItems = Store.Items.Count,
                packets = Capture.Packets,
                liveChats = Capture.LiveChats.Count,
                lastBoxSync = Server.LastBoxSync ?? "",
                lastImport = Server.LastImport ?? "",
                status = Capture.Status ?? "",
                tips = new List<string>()
            };
        }

        /// <summary>v3.91：尝试修复——重启抓包并重新初始化</summary>
        static object EnvRepair()
        {
            var log = new List<string>();
            try
            {
                log.Add("停止当前抓包");
                Capture.Stop();
                Thread.Sleep(400);
                log.Add("重新开始抓包");
                string r = Capture.AutoStart();
                log.Add(r);
                Thread.Sleep(200);
                return new
                {
                    ok = Capture.Running,
                    message = Capture.Running ? "已重新开始抓包：" + r : "重启失败：" + r,
                    log,
                    status = EnvStatus()
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = "修复失败：" + ex.Message, log };
            }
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

        readonly HttpListener _listener = new HttpListener();
        public int Port { get; private set; }
        readonly string _baseDir;

        public Server(string baseDir, int port)
        {
            _baseDir = baseDir;
            Port = port;
            // v0.13：只监听本机回环。手机为独立离线版，不再需要局域网访问，
            // 去掉 http://+:port/ 后外部设备无法连接，accounts.json 不再暴露到局域网。
            _listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        }

        public void Start()
        {
            _listener.Start();
            var th = new Thread(AcceptLoop) { IsBackground = true, Name = "nk-http" };
            th.Start();
        }

        void AcceptLoop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = _listener.GetContext(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Handle(ctx); }
                    catch
                    {
                        try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { Diag.Swallowed++; }
                    }
                });
            }
        }

        // ==================== 路由表（v0.18.0）====================
        // 为什么改：原来 90 个接口全挤在 Handle() 的 else-if 长链里（1246 行），
        // 每加一个接口都要动同一个方法，几个功能一起改就互相踩。
        // 现在新接口只要在 BuildRoutes() 里 Map 一行。
        // 迁移是渐进式的（strangler）：已登记的走表，未登记的仍旧由 Handle 里的旧链兜底，
        // 所以可以分批搬、每批都能独立构建验证，不会一次性推翻全部路由。
        public delegate object RouteFn(HttpListenerContext ctx);

        /// <summary>handler 已自行写完响应（含错误页），调度器不要再写</summary>
        internal static readonly object RouteHandled = new object();

        static readonly Dictionary<string, RouteFn> _routes =
            new Dictionary<string, RouteFn>(StringComparer.OrdinalIgnoreCase);

        static bool _routesBuilt;

        /// <summary>登记一个接口。method 用 "*" 表示不限制请求方法</summary>
        static void Map(string method, string path, RouteFn fn)
        {
            _routes[method + " " + path] = fn;
        }

        // ---- v0.27：快速搜索面板的极简页面（GET /palette）----
        // 单独一页，不加载主界面：打开快、不和主窗口抢轮询，也不需要主界面的初始化流程。

        // ---- v0.28：游戏栏小窗页面（GET /widget?kind=）----
        const string WidgetHtml = @"<!doctype html>
<html lang='zh-CN'>
<head>
<meta charset='utf-8'>
<title>NkHub 小组件</title>
<style>
:root{--bg:#0d1015;--ink:#eae7df;--ink2:#a7a49b;--ink3:#70737b;--line:rgba(255,255,255,.07);--green:#5ec98f;--blue:#7fa6d9;--amber:#e6b45c;--red:#e2797a}
*{box-sizing:border-box}
html,body{margin:0;height:100%}
body{background:var(--bg);color:var(--ink);font:13px/1.5 'Segoe UI','Microsoft YaHei UI','Microsoft YaHei',system-ui;overflow:hidden}
#root{height:100%;display:flex;flex-direction:column;padding:10px 12px 8px;overflow:auto}
.list{display:flex;flex-direction:column}
.row{display:flex;align-items:baseline;gap:8px;padding:6px 4px;border-radius:5px;cursor:pointer;transition:background .12s}
.row:hover{background:rgba(255,255,255,.05)}
.t{flex:none;font:11px/1.6 Consolas,monospace;color:var(--ink3)}
.ch{flex:none;font-size:11px}
.pub{color:#87c939}.near{color:#41abf6}.priv{color:#c9b6ea}.team{color:#7fd3e0}.guild{color:#d9b3e8}.sys{color:var(--ink3)}
.nick{flex:none;max-width:88px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--ink2)}
.txt{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:#f1eee6}
.mono{font-family:Consolas,monospace}
.empty{color:var(--ink3);font-size:12px;padding:10px 4px}
h2{margin:0 0 8px;font:600 10.5px/1 Consolas,monospace;letter-spacing:.16em;color:var(--ink3)}
.stats{display:grid;grid-template-columns:1fr 1fr 1fr;gap:8px;margin-bottom:10px}
.stats b{display:block;font:700 20px/2 Consolas,monospace;color:var(--blue)}
.stats span{display:block;color:var(--ink3);font-size:10.5px;margin-top:-2px}
.srv{display:flex;flex-direction:column;gap:5px}
.srv .l{display:flex;align-items:baseline;gap:8px;font-size:12px;color:var(--ink2)}
.srv .l b{margin-left:auto;font:600 12px/1 Consolas,monospace;color:var(--ink)}
#q{width:100%;background:rgba(255,255,255,.04);border:1px solid var(--line);border-radius:6px;color:var(--ink);font:600 15px/1.4 inherit;padding:8px 10px;outline:0;caret-color:var(--amber)}
#q:focus{border-color:rgba(230,180,92,.55)}
.ck{display:flex;align-items:baseline;gap:8px;padding:6px 4px;border-radius:5px;cursor:pointer}
.ck:hover{background:rgba(255,255,255,.05)}
.ck .k{font:10px/1 Consolas,monospace;color:var(--ink3);width:30px;flex:none}
.ck .nm{color:var(--ink);max-width:52%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ck .sub{margin-left:auto;color:var(--ink3);font:11px/1.5 Consolas,monospace;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.hint{color:var(--ink3);font-size:10.5px;padding:2px 4px 6px}
::-webkit-scrollbar{width:7px}
::-webkit-scrollbar-thumb{background:rgba(255,255,255,.12);border-radius:4px}
</style>
</head>
<body><div id='root'></div>
<script>
var kind = 'radar';
try { kind = new URLSearchParams(location.search).get('kind') || 'radar'; } catch (e) {}
function $(s){return document.querySelector(s);}
function mk(t,c,txt){var e=document.createElement(t);if(c)e.className=c;if(txt!=null)e.textContent=txt;return e;}
function clear(e){while(e.firstChild)e.removeChild(e.firstChild);}
function rel(ms){if(!ms)return '–';var d=Date.now()-ms;if(d<60000)return '刚刚';if(d<3600000)return Math.floor(d/60000)+' 分';if(d<86400000)return Math.floor(d/3600000)+' 小时';return Math.floor(d/86400000)+' 天';}
function chs(ch){return ch==='公屏'?'pub':ch==='附近'?'near':ch==='私聊'?'priv':ch==='队伍'?'team':ch==='公会'?'guild':'sys';}
function copy(t){if(!t)return;try{if(navigator.clipboard&&navigator.clipboard.writeText){navigator.clipboard.writeText(t);return;}}catch(e){}var a=document.createElement('textarea');a.value=t;document.body.appendChild(a);a.select();try{document.execCommand('copy');}catch(e){}document.body.removeChild(a);}
function get(u){return fetch(u).then(function(r){if(!r.ok)throw new Error(r.status);return r.json();});}
function empty(msg){var d=mk('div','empty',msg);return d;}
document.addEventListener('keydown',function(e){if(e.key==='Escape'){try{chrome.webview.postMessage(JSON.stringify({type:'close'}));}catch(err){}}}); 

/* ---------- 提醒 ---------- */
function radar(){
  var root=$('#root');clear(root);
  root.appendChild(mk('h2',null,'提醒'));
  get('/api/chat/radar?after=0').then(function(d){
    var hits=(d&&d.hits?d.hits:[]).slice(-30).reverse();
    if(!hits.length){root.appendChild(empty('还没有命中'));return;}
    var list=mk('div','list');
    hits.forEach(function(h){
      var r=mk('div','row');
      r.appendChild(mk('span','t',h.t));
      r.appendChild(mk('span','ch '+chs(h.channel),h.channel||''));
      r.appendChild(mk('span','nick',h.nick||''));
      r.appendChild(mk('span','txt',h.content||''));
      r.onclick=function(){copy(h.content||h.pattern);};
      list.appendChild(r);
    });
    root.appendChild(list);
  }).catch(function(){root.appendChild(empty('读取失败'));});
}

/* ---------- 态势 ---------- */
function status(){
  var root=$('#root');clear(root);
  root.appendChild(mk('h2',null,'态势'));
  var stats=mk('div','stats');
  var a=mk('div'),b=mk('div'),c=mk('div');
  var A=mk('b',null,'–'),B=mk('b',null,'–'),C=mk('b',null,'–');
  a.appendChild(A);a.appendChild(mk('span',null,'最高在线'));
  b.appendChild(B);b.appendChild(mk('span',null,'在售'));
  c.appendChild(C);c.appendChild(mk('span',null,'最近开箱'));
  stats.appendChild(a);stats.appendChild(b);stats.appendChild(c);
  root.appendChild(stats);
  var srv=mk('div','srv');root.appendChild(srv);
  function paint(){
    get('/api/servers/status').then(function(d){
      var rows=(d&&d.rows?d.rows:[]).slice().sort(function(x,y){return y.online-x.online;});
      if(rows.length){A.textContent=rows[0].online;}
      clear(srv);
      rows.slice(0,6).forEach(function(v){
        var l=mk('div','l');l.appendChild(mk('span',null,v.name));l.appendChild(mk('b',null,v.online));srv.appendChild(l);
      });
    }).catch(function(){});
    get('/api/shelves').then(function(d){B.textContent=(d&&d.sale)||0;}).catch(function(){});
    get('/api/chests').then(function(rows){
      var arr=Array.isArray(rows)?rows:[];var last=null;
      arr.forEach(function(c){if(!last||(c.lastSeenMs||0)>(last.lastSeenMs||0))last=c;});
      C.textContent=last?rel(last.lastSeenMs):'–';
    }).catch(function(){});
  }
  paint();setInterval(paint,15000);
}

/* ---------- 开箱 ---------- */
function chests(){
  var root=$('#root');clear(root);
  root.appendChild(mk('h2',null,'最近开箱'));
  function paint(){
    get('/api/chests').then(function(rows){
      var arr=Array.isArray(rows)?rows:[];clear(root);root.appendChild(mk('h2',null,'最近开箱'));
      if(!arr.length){root.appendChild(empty('还没有箱子'));return;}
      arr.sort(function(x,y){return (y.lastSeenMs||0)-(x.lastSeenMs||0);});
      var list=mk('div','list');
      arr.slice(0,30).forEach(function(c){
        var r=mk('div','row');
        var d=c.lastKind==='removed'?'−':(c.lastKind==='changed'?'±':'+');
        r.appendChild(mk('span','t',c.coord));
        r.appendChild(mk('span','txt',(c.lastName||'')+(c.lastCount!=null?' '+d+c.lastCount:'')));
        r.appendChild(mk('span','t',rel(c.lastSeenMs)));
        r.onclick=function(){copy(c.coord);};
        list.appendChild(r);
      });
      root.appendChild(list);
    }).catch(function(){});
  }
  paint();setInterval(paint,15000);
}

/* ---------- 货架 ---------- */
function shelves(){
  var root=$('#root');clear(root);
  root.appendChild(mk('h2',null,'货架'));
  get('/api/shelves').then(function(d){
    var rows=(d&&d.rows)?d.rows:[];
    if(!rows.length){root.appendChild(empty('还没有货架记录'));return;}
    var list=mk('div','list');
    rows.slice(0,40).forEach(function(s){
      var items=s.items||[];
      var sale=0,sold=0;
      items.forEach(function(it){if(it.state==2)sold++;else sale++;});
      var r=mk('div','row');
      r.appendChild(mk('span','t',(s.world?('W'+s.world+' '):'')+(s.coord||'')));
      r.appendChild(mk('span','txt','在售 '+sale+' · 已售 '+sold));
      if(items[0])r.appendChild(mk('span','t',items[0].name||''));
      r.onclick=function(){copy(s.coord||'');};
      list.appendChild(r);
    });
    root.appendChild(list);
  }).catch(function(){root.appendChild(empty('读取失败'));});
}

/* ---------- 聊天 ---------- */
function chat(){
  var root=$('#root');clear(root);
  root.appendChild(mk('h2',null,'聊天'));
  function paint(){
    get('/api/chat/live?limit=200').then(function(d){
      clear(root);root.appendChild(mk('h2',null,'聊天'));
      var rows=(d&&d.total&&d.total.rows)?d.total.rows:[];
      if(!rows.length){root.appendChild(empty('还没有消息'));return;}
      var list=mk('div','list');
      rows.slice(0,60).forEach(function(m){
        var r=mk('div','row');
        r.appendChild(mk('span','t',m.t));
        r.appendChild(mk('span','ch '+chs(m.ch),m.ch||''));
        r.appendChild(mk('span','nick',m.nick||''));
        r.appendChild(mk('span','txt',m.content||''));
        r.onclick=function(){copy(m.content||'');};
        list.appendChild(r);
      });
      root.appendChild(list);
    }).catch(function(){});
  }
  paint();setInterval(paint,5000);
}

/* ---------- 账号 ---------- */
function accounts(){
  var root=$('#root');clear(root);
  root.appendChild(mk('h2',null,'账号'));
  get('/api/accounts?group=all').then(function(rows){
    var arr=Array.isArray(rows)?rows:[];
    if(!arr.length){root.appendChild(empty('还没有账号'));return;}
    var list=mk('div','list');
    arr.forEach(function(a){
      var r=mk('div','row');
      r.appendChild(mk('span','t',a.group||''));
      r.appendChild(mk('span','nick',a.name||''));
      r.appendChild(mk('span','txt',a.account||''));
      r.onclick=function(){copy(a.account||'');};
      list.appendChild(r);
    });
    root.appendChild(list);
  }).catch(function(){root.appendChild(empty('读取失败'));});
}

/* ---------- 搜索 ---------- */
function search(){
  var root=$('#root');clear(root);
  var q=document.createElement('input');q.id='q';q.placeholder='搜物品 / 箱子 / 账号';q.autocomplete='off';
  root.appendChild(q);
  var box=mk('div','list');root.appendChild(box);
  var acc=[],chests=[],timer=0,seq=0;
  get('/api/accounts?group=all').then(function(d){acc=Array.isArray(d)?d:[];}).catch(function(){});
  get('/api/chests').then(function(d){chests=Array.isArray(d)?d:[];}).catch(function(){});
  function run(){
    var kw=(q.value||'').trim().toLowerCase();
    clear(box);
    if(!kw)return;
    var my=++seq;
    get('/api/item/search?q='+encodeURIComponent(kw)+'&limit=12').then(function(items){
      if(my!==seq)return;
      var rows=[];
      (items||[]).forEach(function(it){rows.push({k:'物品',n:it.name||it.itemId,s:(it.coord||'')+' · 槽'+(it.slot==null?'-':it.slot),c:it.coord});});
      chests.forEach(function(c){if((((c.label||'')+' '+c.coord).toLowerCase()).indexOf(kw)>=0)rows.push({k:'箱子',n:c.label||c.coord,s:c.coord,c:c.coord});});
      acc.forEach(function(a){if((((a.name||'')+' '+(a.account||'')).toLowerCase()).indexOf(kw)>=0)rows.push({k:'账号',n:a.name||a.account,s:a.group||'',c:a.account});});
      if(!rows.length){box.appendChild(empty('没有匹配'));return;}
      rows.forEach(function(r){
        var d=mk('div','ck');
        d.appendChild(mk('span','k',r.k));
        d.appendChild(mk('span','nm',r.n));
        d.appendChild(mk('span','sub',r.s||''));
        d.onclick=function(){copy(r.c);};
        box.appendChild(d);
      });
    }).catch(function(){});
  }
  q.addEventListener('input',function(){clearTimeout(timer);timer=setTimeout(run,120);});
  q.focus();
}

({radar:radar,status:status,chests:chests,shelves:shelves,chat:chat,accounts:accounts,search:search}[kind]||radar)();
</script>
</body></html>
";

        const string PaletteHtml = @"<!doctype html>
<html lang='zh-CN'>
<head>
<meta charset='utf-8'>
<title>NkHub 快速搜索</title>
<style>
*{box-sizing:border-box}
html,body{margin:0;height:100%}
body{background:#15171d;color:#e6e8ee;font:14px/1.6 'Microsoft YaHei','Segoe UI',system-ui;display:flex;flex-direction:column;overflow:hidden;box-shadow:inset 0 0 0 1px #2b3140}
#head{display:flex;align-items:center;gap:10px;padding:12px 18px 4px;color:#8a90a0;font-size:12px}
#head b{color:#e9c97c;font-size:13px;letter-spacing:.04em}
#head .sp{margin-left:auto}
#q{width:100%;border:0;outline:0;background:transparent;color:#e6e8ee;font:600 21px/1.4 'Microsoft YaHei',system-ui;padding:6px 18px 12px}
#q::placeholder{color:#5b6172;font-weight:400}
#list{flex:1;overflow:auto;padding:0 8px 8px}
.r{display:flex;align-items:center;gap:10px;padding:9px 10px;border-radius:8px;cursor:pointer}
.r.on{background:#262b36}
.k{flex:none;width:40px;font-size:11px;letter-spacing:.1em;color:#7d8496;font-family:Consolas,monospace}
.n{flex:none;max-width:54%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.s{margin-left:auto;color:#7d8496;font-size:11px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
#empty{padding:26px 18px;color:#6b7183;font-size:13px}
#foot{display:flex;gap:14px;padding:8px 18px;border-top:1px solid #262b36;color:#6b7183;font-size:11px}
#toast{position:fixed;left:50%;bottom:44px;transform:translateX(-50%);background:#e9c97c;color:#1a1c22;padding:7px 14px;border-radius:8px;font-size:12px;opacity:0;transition:opacity .18s;pointer-events:none}
#toast.on{opacity:1}
</style>
</head>
<body>
<div id='head'><b>奶块中枢</b><span>快速搜索</span><span class='sp' id='stat'></span></div>
<input id='q' placeholder='物品 / 箱子标签 / 坐标 / 账号' autofocus>
<div id='list'></div>
<div id='foot'><span>↑↓ 选择</span><span>Enter 复制</span><span>Esc 关闭</span></div>
<div id='toast'></div>
<script>
var src={chests:[],items:[],acc:[]},rows=[],sel=0,seq=0,timer=0,ft=0;
var q=document.getElementById('q'),list=document.getElementById('list'),toast=document.getElementById('toast'),stat=document.getElementById('stat');
function flash(msg){toast.textContent=msg;toast.className='on';clearTimeout(ft);ft=setTimeout(function(){toast.className='';},1400);}
function fallbackCopy(text){var ta=document.createElement('textarea');ta.value=text;document.body.appendChild(ta);ta.select();try{document.execCommand('copy');flash('已复制：'+text);}catch(e){}document.body.removeChild(ta);}
function copy(text){if(!text)return;try{if(navigator.clipboard&&navigator.clipboard.writeText){navigator.clipboard.writeText(text).then(function(){flash('已复制：'+text);},function(){fallbackCopy(text);});}else{fallbackCopy(text);}}catch(e){fallbackCopy(text);}}
function pick(i){var r=rows[i];if(r)copy(r.c);}
function paint(){var els=list.children;for(var i=0;i<els.length;i++){els[i].className=(i===sel)?'r on':'r';}var cur=list.children[sel];if(cur&&cur.scrollIntoView)cur.scrollIntoView({block:'nearest'});}
function render(){list.innerHTML='';if(!rows.length){var e=document.createElement('div');e.id='empty';e.textContent=q.value.trim()?'没有匹配':'输入关键词开始搜索';list.appendChild(e);return;}
for(var i=0;i<rows.length;i++){(function(i){var r=rows[i];var d=document.createElement('div');d.className=(i===sel)?'r on':'r';
var k=document.createElement('span');k.className='k';k.textContent=r.k;
var n=document.createElement('span');n.className='n';n.textContent=r.n;
var s=document.createElement('span');s.className='s';s.textContent=r.s;
d.appendChild(k);d.appendChild(n);d.appendChild(s);
d.onmouseenter=function(){sel=i;paint();};d.onclick=function(){pick(i);};
list.appendChild(d);})(i);}
paint();}
function build(kw){rows=[];var low=(kw||'').toLowerCase();
src.items.forEach(function(it){rows.push({k:'物品',n:it.name||it.itemId||'未知',s:(it.coord||'')+' · 槽'+(it.slot==null?'-':it.slot),c:it.coord});});
src.chests.forEach(function(c){var t=((c.label||'')+' '+(c.coord||'')).toLowerCase();if(low&&t.indexOf(low)<0)return;rows.push({k:'箱子',n:c.label||c.coord,s:(c.coord||'')+' · '+(c.slotCount||0)+' 格',c:c.coord});});
src.acc.forEach(function(a){var t=((a.name||'')+' '+(a.account||'')+' '+(a.roleName||'')).toLowerCase();if(low&&t.indexOf(low)<0)return;rows.push({k:'账号',n:a.name||a.account||'未命名',s:(a.group||'未分组')+' · '+(a.account||''),c:a.account});});
if(rows.length>40)rows=rows.slice(0,40);
sel=0;render();stat.textContent='箱子 '+src.chests.length+' · 账号 '+src.acc.length;}
function search(){var kw=q.value.trim();var my=++seq;if(!kw){src.items=[];build('');return;}
fetch('/api/item/search?q='+encodeURIComponent(kw)+'&limit=8').then(function(r){return r.json();}).then(function(d){if(my!==seq)return;src.items=Array.isArray(d)?d:[];build(kw);}).catch(function(){if(my===seq){src.items=[];build(kw);}});}
var deb=function(){clearTimeout(timer);timer=setTimeout(search,120);};
q.addEventListener('input',deb);
q.addEventListener('keydown',function(e){
 if(e.key==='ArrowDown'){e.preventDefault();if(sel<rows.length-1){sel++;paint();}}
 else if(e.key==='ArrowUp'){e.preventDefault();if(sel>0){sel--;paint();}}
 else if(e.key==='Enter'){e.preventDefault();pick(sel);}
 else if(e.key==='Escape'){e.preventDefault();hide();}
});
document.addEventListener('keydown',function(e){if(e.key==='Escape')hide();});
function hide(){try{if(window.chrome&&chrome.webview){chrome.webview.postMessage(JSON.stringify({type:'hide'}));return;}}catch(e){}window.close();}
fetch('/api/chests').then(function(r){return r.json();}).then(function(d){src.chests=(Array.isArray(d)?d:[]).slice(0,80);build('');}).catch(function(){});
fetch('/api/accounts?group=all').then(function(r){return r.json();}).then(function(d){src.acc=Array.isArray(d)?d:[];}).catch(function(){});
build('');
q.focus();
</script>
</body>
</html>";

        static void BuildRoutes()
        {
            if (_routesBuilt) return;
            _routesBuilt = true;

            // ---- 设置 ----
            Map("GET", "/api/settings", ctx => Capture.SettingsJson());
            Map("POST", "/api/settings/save", ctx => Capture.SaveSettings(ReadJson(ctx)));

            // ---- 反馈 ----

            // ---- 在线：更新 / 反馈回传 ----
            Map("*", "/api/online/status", ctx => Online.Status());
            Map("POST", "/api/online/check", ctx => Online.Check());
            Map("POST", "/api/online/download", ctx => Online.Download());
            Map("POST", "/api/update/apply", ctx => Online.ApplyDownloaded());

            // ---- v0.21.3：背包快照（只读）----
            // v0.21.5：容器诊断（最近 30 个，用来判断哪一段才是背包）
            Map("*", "/api/versions", ctx => Versions.List());
            Map("POST", "/api/versions/backup", ctx => Versions.Backup());
            Map("*", "/api/versions/remote", ctx => Versions.Remote());
            Map("POST", "/api/versions/restore", ctx =>
            {
                var d = ReadJson(ctx);
                return Versions.Restore(d.ContainsKey("file") ? Convert.ToString(d["file"]) : "");
            });
            Map("POST", "/api/versions/download", ctx =>
            {
                var d = ReadJson(ctx);
                return Versions.Download(
                    d.ContainsKey("url") ? Convert.ToString(d["url"]) : "",
                    d.ContainsKey("version") ? Convert.ToString(d["version"]) : "");
            });
            Map("POST", "/api/online/feedback", ctx => Online.PushFeedback());

            // ---- 环境检查 ----
            Map("*", "/api/env/status", ctx => EnvStatus());
            Map("POST", "/api/env/repair", ctx => EnvRepair());

            // ---- 全服状态 ----
            Map("*", "/api/servers/status", ctx => Capture.ServerStatsView());

            // ---- 静态数据：职业数值 / 魔灵 / 传说装备 ----
            Map("*", "/api/jobbase", ctx => new
            {
                source = Store.JobBase.source,
                jobs = Store.JobBase.jobs
            });
            Map("*", "/api/summon", ctx => new
            {
                source = Store.Summon.source,
                infusion = Store.Summon.infusion,
                speed = Store.Summon.speed,
                families = Store.Summon.families,
                legends = Store.Summon.legends
            });
            Map("*", "/api/legendary", ctx => new
            {
                source = Store.Legend.source,
                fetchedAt = Store.Legend.fetchedAt,
                ringSkills = Store.Legend.ringSkills,
                stages = Store.Legend.stages,
                skills = Store.Legend.skills
            });

            // ---- 宝石：效果词条 / 模拟 / 镶嵌 ----
            Map("*", "/api/gem/effects", ctx =>
            {
                // 合并：wiki 全量定义（70 条）+ 箱子数据里出现的词条（兜底）
                var list = new List<object>();
                var seen = new HashSet<string>();
                foreach (var g in Store.GemDefs)
                {
                    seen.Add(g.name);
                    list.Add(new
                    {
                        name = g.name,
                        label = g.label,
                        tier = g.tier,
                        kind = g.kind,             // job / common
                        job = g.job,
                        category = g.category,
                        desc = g.desc
                    });
                }
                foreach (var it in Store.Items)
                {
                    if (it.gems == null) continue;
                    foreach (var gem in it.gems)
                    {
                        if (gem.effects == null) continue;
                        foreach (var e in gem.effects)
                        {
                            if (string.IsNullOrEmpty(e.name) || !seen.Add(e.name)) continue;
                            list.Add(new
                            {
                                name = e.name, label = e.name, tier = 0,
                                kind = "common", job = "", category = "未收录", desc = ""
                            });
                        }
                    }
                }
                return list;
            });
            Map("*", "/api/gem/inlay", ctx => GemInlay.Load());
            Map("POST", "/api/gem/inlay/save", ctx =>
                new { ok = true, message = GemInlay.Save(ReadJson(ctx)) });
            Map("*", "/api/gem/inlay/meta", ctx =>
            {
                string metaTxt2 = Store.ReadStaticText("gem_inlay.json");
                if (!string.IsNullOrEmpty(metaTxt2))
                {
                    try { return Store.Ser.Deserialize<Dictionary<string, object>>(metaTxt2); }
                    catch { return new { error = "读取失败" }; }
                }
                return new { error = "gem_inlay.json 不存在" };
            });
            Map("*", "/api/gem/calc", ctx => GemCalc.Load());
            Map("POST", "/api/gem/calc/save", ctx =>
                new { ok = true, message = GemCalc.Save(ReadJson(ctx)) });
            Map("*", "/api/gem/calc/csv", ctx =>
            {
                Write(ctx, GemCalc.ToCsv(), "text/csv; charset=utf-8");
                return RouteHandled;
            });

            // ---- 界面背景图 ----
            Map("POST", "/api/bg/save", ctx =>
            {
                var d = ReadJson(ctx);
                string dataUrl = d != null && d.ContainsKey("dataUrl") ? Convert.ToString(d["dataUrl"]) : "";
                try
                {
                    int comma = dataUrl.IndexOf(',');
                    if (comma < 0) throw new Exception("图片数据无效");
                    var imgBytes = Convert.FromBase64String(dataUrl.Substring(comma + 1));
                    string dst = Path.Combine(Store.DataDir, "bg.jpg");
                    using (var ms = new MemoryStream(imgBytes))
                    using (var img = System.Drawing.Image.FromStream(ms))
                    using (var bmp = new System.Drawing.Bitmap(img.Width, img.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp))
                            g.DrawImage(img, 0, 0, img.Width, img.Height);
                        bmp.Save(dst, System.Drawing.Imaging.ImageFormat.Jpeg);
                    }
                    return new { ok = true, message = "背景已保存" };
                }
                catch (Exception ex) { return new { ok = false, message = "保存失败：" + ex.Message }; }
            });

            // ---- 屏蔽词 / 快捷短语（都是 DataDir 下的小 JSON）----
            Map("GET", "/api/chat/blockwords", ctx =>
            {
                string bf = Path.Combine(Store.DataDir, "blockwords.json");
                var bw = Store.ReadJsonSafe<List<string>>(bf);
                return bw != null ? (object)bw : new List<string>();
            });
            Map("POST", "/api/chat/blockwords/save", ctx =>
            {
                var d = ReadJson(ctx);
                var list = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("list", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) list.Add(Convert.ToString(o));
                }
                Store.AtomicWrite(Path.Combine(Store.DataDir, "blockwords.json"),
                    Store.Ser.Serialize(list));
                return new { ok = true, count = list.Count };
            });
            Map("GET", "/api/phrases", ctx =>
            {
                string pf = Path.Combine(Store.DataDir, "phrases.json");
                var pw = Store.ReadJsonSafe<List<string>>(pf);
                return pw != null ? (object)pw : new List<string>();
            });
            Map("POST", "/api/phrases/save", ctx =>
            {
                var d = ReadJson(ctx);
                var list = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("list", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) list.Add(Convert.ToString(o));
                }
                Store.AtomicWrite(Path.Combine(Store.DataDir, "phrases.json"),
                    Store.Ser.Serialize(list));
                return new { ok = true, count = list.Count };
            });

            // ---- 账号 ----
            Map("POST", "/api/accounts/save", ctx =>
                new { ok = true, message = Store.UpsertAccount(ReadJson(ctx)) });
            Map("POST", "/api/accounts/delete", ctx =>
            {
                var d = ReadJson(ctx);
                return new
                {
                    ok = true,
                    message = Store.DeleteAccount(
                        d.ContainsKey("name") ? Convert.ToString(d["name"]) : "",
                        d.ContainsKey("group") ? Convert.ToString(d["group"]) : "")
                };
            });
            Map("*", "/api/accounts/groups", ctx => Store.Groups());
            Map("POST", "/api/accounts/group/rename", ctx =>
            {
                var d = ReadJson(ctx);
                return new
                {
                    ok = true,
                    message = Store.RenameGroup(
                        d.ContainsKey("from") ? Convert.ToString(d["from"]) : "",
                        d.ContainsKey("to") ? Convert.ToString(d["to"]) : "")
                };
            });
            Map("POST", "/api/accounts/group/delete", ctx =>
            {
                var d = ReadJson(ctx);
                bool withAcc = d.ContainsKey("withAccounts") && Convert.ToBoolean(d["withAccounts"]);
                return new
                {
                    ok = true,
                    message = Store.DeleteGroup(
                        d.ContainsKey("group") ? Convert.ToString(d["group"]) : "", withAcc)
                };
            });
            Map("*", "/api/accounts/export.xlsx", ctx =>
            {
                var bytes = XlsxWriter.Accounts(Store.Accounts);
                string fn = "奶块账号数据_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx";
                ctx.Response.Headers["Content-Disposition"] =
                    "attachment; filename=\"" + fn + "\"; filename*=UTF-8''" + Uri.EscapeDataString(fn);
                ctx.Response.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
                return RouteHandled;
            });
            Map("POST", "/api/accounts/import.preview", ctx =>
            {
                var d = ReadJson(ctx);
                string b64 = d.ContainsKey("data") ? Convert.ToString(d["data"]) : "";
                if (b64.Length < 100) return new { ok = false, message = "没有收到文件内容" };
                try
                {
                    int comma = b64.IndexOf(",");
                    if (comma > 0) b64 = b64.Substring(comma + 1);
                    byte[] xraw = Convert.FromBase64String(b64);
                    var rows = XlsxReader.Read(xraw, 3000);
                    string diag;
                    var parsed = XlsxReader.ParseAccounts(rows, out diag);
                    return new
                    {
                        ok = true,
                        message = diag,
                        rows = rows.Count,
                        count = parsed.Count,
                        groups = parsed.GroupBy(a => a.group).Select(g => new
                        {
                            name = g.Key,
                            count = g.Count()
                        }).OrderByDescending(x => x.count).ToList(),
                        samples = parsed.Take(8).Select(a => new
                        {
                            group = a.group,
                            name = a.name,
                            account = a.account
                        }).ToList(),
                        accounts = parsed
                    };
                }
                catch (Exception ex) { return new { ok = false, message = "解析失败：" + ex.Message }; }
            });
            Map("POST", "/api/accounts/import.commit", ctx =>
            {
                var d = ReadJson(ctx);
                string mode = d.ContainsKey("mode") ? Convert.ToString(d["mode"]) : "append";
                var incoming = new List<Account>();
                object arr;
                if (d.TryGetValue("accounts", out arr))
                    incoming = Store.Ser.ConvertToType<List<Account>>(arr) ?? new List<Account>();
                if (incoming.Count == 0) return new { ok = false, message = "没有可导入的账号" };
                return Store.ImportAccounts(incoming, mode);
            });
            Map("*", "/api/accounts", ctx =>
            {
                string g = Q(ctx, "group", "all");
                string kw = Q(ctx, "q");
                var q = Store.Accounts.AsEnumerable();
                if (g != "all") q = q.Where(a => a.group == g);
                if (kw.Length > 0)
                    q = q.Where(a => S(a.name).Contains(kw) || S(a.account).Contains(kw)
                                  || S(a.roleName).Contains(kw) || S(a.job).Contains(kw));
                // v0.10.02：不再把明文密码放进列表返回（任何能访问本机端口的人都能读到）
                // 需要真密码时用 /api/accounts/secret 按单条取，或直接走 /api/login/prep
                return q.Select(a => new
                {
                    group = a.group, name = a.name, account = a.account,
                    password = string.IsNullOrEmpty(a.password) ? "" : (a.password.Length <= 2 ? "••" : "••••••"),
                    hasPwd = !string.IsNullOrEmpty(a.password),
                    secondPwd = string.IsNullOrEmpty(a.secondPwd) ? "" : "••••",
                    hasSecondPwd = !string.IsNullOrEmpty(a.secondPwd),
                    roleName = a.roleName, job = a.job, level = a.level, mount = a.mount,
                    progress = a.progress, farmSpot = a.farmSpot, focus = a.focus,
                    daily = a.daily, t5 = a.t5, t6 = a.t6, t7 = a.t7, t8 = a.t8, note = a.note
                }).ToList();
            });
            Map("*", "/api/accounts/secret", ctx =>
            {
                // v0.10.02：按登录账号单条取密码（供「复制密码」用，不批量暴露）
                // v0.13：磁盘与内存中均为密文（dpapi:），这里就地解密后返回明文
                string acc = Q(ctx, "account");
                var sec = Store.Accounts.FirstOrDefault(a => a.account == acc)
                       ?? Store.Accounts.FirstOrDefault(a => a.name == acc);
                return sec == null
                    ? (object)new { ok = false, message = "找不到这个账号" }
                    : (object)new { ok = true, account = sec.account, password = Store.Dec(sec.password), secondPwd = Store.Dec(sec.secondPwd) };
            });

            // ---- 抓包控制 ----
            Map("*", "/api/capture/status", ctx => Capture.StatusJson());

            // ---- 聊天：诊断 / 历史 / 原始候选 ----
            Map("*", "/api/chat/diag", ctx =>
            {
                var servers = new List<object>();
                try
                {
                    var names = Capture.ServerNamesList();
                    var cur = (Capture.ServerName ?? "").Trim();
                    foreach (var n in names)
                        servers.Add(new { name = n, online = n == cur });
                }
                catch { Diag.Swallowed++; }
                return new
                {
                    ok = true,
                    running = Capture.Running,
                    remote = Capture.FilterIp ?? "",
                    packets = Capture.Packets,
                    frames = Capture.TcpFrames,
                    chats = Capture.LiveChats.Count,
                    servers,
                    currentServer = Capture.ServerName ?? "",
                    dataDir = Store.DataDir,
                    chCounts = Capture.RawChCounts.Select(kv => new { ch = kv.Key, count = kv.Value }).ToList(),
                    status = Capture.Status ?? ""
                };
            });
            Map("*", "/api/chat/history", ctx =>
            {
                string q = Q(ctx, "q");
                int limit = 500; int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0 || limit > 5000) limit = 500;
                var all = Capture.ChatsSince();
                var filtered = string.IsNullOrEmpty(q)
                    ? all
                    : all.Where(c => (c.nick ?? "").Contains(q) || (c.content ?? "").Contains(q) ||
                                     (c.uid ?? "").Contains(q)).ToList();
                return new { ok = true, total = all.Count, matched = filtered.Count, rows = filtered.Take(limit).ToList() };
            });

            // ---- 聊天：消息流 / 载入 / 轮询 / 日志跟踪 / 实时 ----
            Map("*", "/api/chat", ctx =>
            {
                string ch = Q(ctx, "channel", "all");
                string kw = Q(ctx, "q");
                int limit = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 2000;
                var q = Store.Chats.AsEnumerable();
                if (ch != "all") q = q.Where(c => c.channel == ch);
                if (kw.Length > 0)
                    q = q.Where(c => c.content.Contains(kw) || c.nick.Contains(kw) || c.uid.Contains(kw));
                var list = q.ToList();
                return new
                {
                    total = Store.Chats.Count,
                    filtered = list.Count,
                    uniq = list.Select(c => c.uid).Distinct().Count(),
                    servers = list.Select(c => c.server).Distinct().Count(),
                    rows = list.Take(limit).Select(c => new
                    {
                        t = c.time.ToString("MM-dd HH:mm:ss"),
                        ch = c.channel, nick = c.nick, uid = c.uid,
                        server = c.server, content = c.content
                    }).ToList()
                };
            });
            Map("*", "/api/chat/poll", ctx =>
            {
                // v3.48：按「新消息条数」等待。after = 上次刷新时间，need = 阈值（20/10/5/1）
                long after = 0; long.TryParse(Q(ctx, "after"), out after);
                int need = 1; int.TryParse(Q(ctx, "need"), out need);
                if (need < 1) need = 1; if (need > 200) need = 200;
                int wait = 20; int.TryParse(Q(ctx, "timeout"), out wait);
                if (wait < 1) wait = 1; if (wait > 55) wait = 55;
                DateTime deadline = DateTime.Now.AddSeconds(wait);
                long latest = Capture.ChatLatestMs();
                int cnt = Capture.ChatCountAfter(after);
                while (cnt < need && DateTime.Now < deadline)
                {
                    Thread.Sleep(300);
                    latest = Capture.ChatLatestMs();
                    cnt = Capture.ChatCountAfter(after);
                }
                return new { ok = true, changed = cnt > 0, latest = latest, newCount = cnt };
            });
            Map("*", "/api/chat/tail", ctx =>
            {
                int lim = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out lim);
                if (lim <= 0) lim = 2000;
                string dir = Q(ctx, "dir", "");
                if (string.IsNullOrWhiteSpace(dir)) dir = Store.ChatDir;
                int added;
                string msg = ChatTail.Poll(dir, out added);
                return new
                {
                    ok = true,
                    message = msg,
                    added = added,
                    total = ChatTail.Json(Q(ctx, "q", ""), Q(ctx, "channel", "all"), Q(ctx, "server", "all"), lim)
                };
            });
            Map("*", "/api/chat/live", ctx =>
            {
                int lim = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out lim);
                if (lim <= 0) lim = 2000;
                return Capture.LiveChatsJson(Q(ctx, "q"), lim, Q(ctx, "channel", "all"), Q(ctx, "server", "all"));
            });

            // ---- v0.27：聊天雷达（规则 + 命中）----
            Map("*", "/api/chat/radar", ctx =>
            {
                long after = 0;
                long.TryParse(Q(ctx, "after"), out after);
                return ChatRadar.Json(after);
            });
            Map("POST", "/api/chat/radar/save", ctx => new { ok = true, message = ChatRadar.Save(ReadJson(ctx)) });
            Map("POST", "/api/chat/radar/clear", ctx => { ChatRadar.Clear(); return new { ok = true }; });
            Map("POST", "/api/chat/radar/test", ctx =>
            {
                var d = ReadJson(ctx);
                string id = (d != null && d.ContainsKey("id")) ? Convert.ToString(d["id"]) : "";
                return new { ok = true, message = ChatRadar.Test(id) };
            });

            // ---- v0.28：游戏栏小窗（kind=radar/status/chests/shelves/chat/accounts/search）----
            Map("*", "/widget", ctx =>
            {
                Write(ctx, WidgetHtml, "text/html; charset=utf-8");
                return RouteHandled;
            });

            // ---- v0.27：快速搜索面板（无边框置顶窗加载这一页，Ctrl+Shift+Space 呼出）----
            Map("*", "/palette", ctx =>
            {
                Write(ctx, PaletteHtml, "text/html; charset=utf-8");
                return RouteHandled;
            });

            // ---- v0.20：货架（商品 + 售价 + 世界/坐标 + 在售状态 + 属性）----
            Map("*", "/api/shelves", ctx =>
            {
                string kw = (Q(ctx, "q") ?? "").Trim();
                List<ShelfRec> snap;
                lock (Store.ShelfLock) snap = Store.Shelves.OrderByDescending(s => s.last).ToList();
                var rows = new List<object>();
                int itemTotal = 0, saleTotal = 0, soldTotal = 0;
                foreach (var s in snap)
                {
                    var its = new List<object>();
                    bool kwHit = kw.Length == 0;
                    foreach (var it in (s.items ?? new List<ShelfItemRec>()))
                    {
                        string nm = string.IsNullOrEmpty(it.name) ? Store.NameOf(it.itemId) : it.name;
                        string pnm = string.IsNullOrEmpty(it.priceName) ? Store.NameOf(it.priceItem) : it.priceName;
                        if (string.IsNullOrEmpty(nm)) nm = it.itemId ?? "";
                        if (string.IsNullOrEmpty(pnm)) pnm = it.priceItem ?? "";
                        if (!kwHit &&
                            (S(nm).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                             S(it.itemId).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                             S(pnm).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)) kwHit = true;
                        bool canGem = Store.ItemCanCarryGems(it.itemId);
                        its.Add(new
                        {
                            slot = it.slot,
                            itemId = it.itemId,
                            name = nm,
                            icon = Store.IconOf(it.itemId),
                            count = it.count,
                            priceItem = it.priceItem,
                            priceName = pnm,
                            priceIcon = Store.IconOf(it.priceItem),
                            priceCount = it.priceCount,
                            sold = it.state == 2,                       // v0.19：field13 == 2 → 已售出
                            priceText = it.priceCount > 0 ? ("× " + it.priceCount + " " + pnm) : "",
                            // v0.20：具体属性（与箱子明细同一套字段）
                            durable = it.durable,
                            durableWorn = it.durable,
                            hasDurability = it.durable > 0 ||
                                Store.DurabilityMax.ContainsKey((it.itemId ?? "").ToLowerInvariant()),
                            durableMax = Store.MaxDurability(it.itemId),
                            gems = canGem ? (it.gems != null ? it.gems.Count : 0) : 0,
                            gemList = canGem ? Store.EnrichGems(it.gems ?? new List<GemInfo>()) : new List<GemInfo>(),
                            enchants = (it.enchants ?? new List<EnchantInfo>()).Select(e => new
                            {
                                id = e.id,
                                name = e.name,
                                text = Store.EnchantText(e.name, it.itemId)
                            }).ToList()
                        });
                    }
                    if (!kwHit) continue;
                    itemTotal += its.Count;
                    foreach (var it in (s.items ?? new List<ShelfItemRec>()))
                    {
                        if (it.state == 2) soldTotal++; else saleTotal++;
                    }
                    // v0.21：世界显示 = 登记值优先，没有登记就用候选表推测（只是显示，不落盘）
                    int wnoReg = Store.WorldNumberOf(s.world);
                    var wname = Store.WorldNameOf(s.world);
                    rows.Add(new
                    {
                        coord = s.x + "," + s.y + "," + s.z,
                        x = s.x, y = s.y, z = s.z,
                        world = s.world,          // v0.20：抓包时所在世界 ID（0 = 未知）
                        worldNo = wnoReg > 0 ? wnoReg : (wname != null ? wname.number : 0),
                        worldNoSrc = wnoReg > 0 ? "reg" : (wname != null && wname.number > 0 ? "guess" : ""),
                        worldName = wname != null ? (wname.show ?? "") : "",
                        worldZone = wname != null ? (wname.zone ?? "") : "",
                        first = (long)(s.first * 1000),
                        last = (long)(s.last * 1000),
                        lastText = s.last > 0
                            ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s.last * 1000)).ToLocalTime().ToString("MM-dd HH:mm")
                            : "",
                        hits = s.hits,
                        items = its
                    });
                }
                return new
                {
                    ok = true,
                    rows = rows,
                    stats = new
                    {
                        shelves = rows.Count,
                        items = itemTotal,
                        sale = saleTotal,
                        sold = soldTotal
                    }
                };
            });
            Map("POST", "/api/shelves/delete", ctx =>
            {
                var d = ReadJson(ctx);
                string coord = Convert.ToString(d.ContainsKey("coord") ? d["coord"] : "");
                var p = coord.Split(',');
                int sx, sy, sz;
                if (p.Length != 3 || !int.TryParse(p[0], out sx) || !int.TryParse(p[1], out sy) || !int.TryParse(p[2], out sz))
                    return new { ok = false, message = "坐标格式不对" };
                int removed;
                lock (Store.ShelfLock) removed = Store.Shelves.RemoveAll(x => x.x == sx && x.y == sy && x.z == sz);
                Store.SaveShelves();
                return new { ok = true, removed = removed, message = removed > 0 ? "已删除" : "没找到这个货架" };
            });

            // ---- v0.20.1：世界 ID → 显示世界号 对照 ----
            Map("*", "/api/worldmap", ctx =>
            {
                var rows = new List<object>();
                lock (Store.WorldNoLock)
                    foreach (var w in Store.WorldNos.OrderBy(x => x.number))
                        if (w != null)
                            rows.Add(new
                            {
                                worldId = w.worldId,
                                number = w.number,
                                // v0.21：候选表给的推测值，供界面提示「表里是 19」并核对
                                guessNumber = (Store.WorldNameOf(w.worldId) ?? new WorldNameRec()).number,
                                guessName = (Store.WorldNameOf(w.worldId) ?? new WorldNameRec()).show ?? "",
                                shelves = Store.Shelves.Count(s => s.world == w.worldId)
                            });
                // 把抓包看到、但还没登记的世界 ID 也列出来，方便补录（v0.21：带上候选表的推测）
                var known = new HashSet<int>();
                lock (Store.WorldNoLock) foreach (var w in Store.WorldNos) if (w != null) known.Add(w.worldId);
                var missing = Store.Shelves.Where(s => s.world > 0 && !known.Contains(s.world))
                    .GroupBy(s => s.world)
                    .Select(g =>
                    {
                        var gn = Store.WorldNameOf(g.Key);
                        return new
                        {
                            worldId = g.Key,
                            number = 0,
                            guessNumber = gn != null ? gn.number : 0,
                            guessName = gn != null ? (gn.show ?? "") : "",
                            shelves = g.Count()
                        };
                    })
                    .OrderByDescending(x => x.shelves).ToList();
                var all = rows.Cast<object>().Concat(missing).ToList();
                return new { ok = true, rows = all, guessCount = Store.WorldNames.Count };
            });
            Map("POST", "/api/worldmap/set", ctx =>
            {
                var d = ReadJson(ctx);
                int wid = 0, num = 0;
                try { wid = Convert.ToInt32(d.ContainsKey("worldId") ? d["worldId"] : 0); } catch { Diag.Swallowed++; }
                try { num = Convert.ToInt32(d.ContainsKey("number") ? d["number"] : 0); } catch { Diag.Swallowed++; }
                if (wid < 1 || wid > 999) return new { ok = false, message = "世界 ID 不对" };
                if (num < 1 || num > 999) return new { ok = false, message = "世界号要填 1~999" };
                lock (Store.WorldNoLock)
                {
                    var rec = Store.WorldNos.FirstOrDefault(x => x != null && x.worldId == wid);
                    if (rec == null) Store.WorldNos.Add(new WorldNoRec { worldId = wid, number = num });
                    else rec.number = num;
                }
                return new { ok = true, save = Store.SaveWorldNos(), message = "世界 " + num + " 已登记" };
            });

            // ---- 箱子：列表 / 批量删 / 仓库导入 ----
            Map("*", "/api/chests", ctx =>
            {
                string kw = Q(ctx, "q");
                var q = Store.Chests.AsEnumerable();
                if (kw.Length > 0) q = q.Where(c => S(c.label).Contains(kw));
                // v3.57：最近开过的箱子排最前面（原来按 cz/cx 固定排序）
                // v0.12.5：字段定义统一到 Store.ChestSummary，事件增量与这个接口必须同形
                return q.OrderByDescending(c => c.lastSeen)
                         .Select(c => Store.ChestSummary(c)).ToList();
            });
            Map("POST", "/api/chest/delete-batch", ctx =>
            {
                var d = ReadJson(ctx);
                var coords = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("coords", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) coords.Add(Convert.ToString(o));
                }
                int removed = 0;
                lock (Store.ChestLock)
                {
                    foreach (var c in coords)
                    {
                        var p = c.Split(',');
                        int cx, cy, cz;
                        if (p.Length != 3 || !int.TryParse(p[0], out cx) ||
                            !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz)) continue;
                        Store.Items.RemoveAll(i => i.cx == cx && i.cy == cy && i.cz == cz);
                        removed += Store.Chests.RemoveAll(x => x.cx == cx && x.cy == cy && x.cz == cz);
                        // v0.10.09：同步清掉抓包缓存，否则下次导入又「复活」
                        try { Capture.ForgetCoord(cx, cy, cz); } catch { Diag.Swallowed++; }
                    }
                }
                string sv = Store.SaveChests();
                try { Server.Broadcast("chest_import", new { added = 0, updated = 0, items = 0 }); } catch { Diag.Swallowed++; }
                return new { ok = true, removed, message = "已删除 " + removed + " 个箱子" };
            });

            // ---- 箱子：改名/颜色/容量、清抓包缓存、删除、明细 ----
            Map("POST", "/api/chest/update", ctx =>
            {
                var d = ReadJson(ctx);
                string coord = d.ContainsKey("coord") ? Convert.ToString(d["coord"]) : "";
                var p = coord.Split(',');
                int cx, cy, cz;
                if (p.Length != 3 || !int.TryParse(p[0], out cx) || !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz))
                    return new { ok = false, message = "坐标格式不对" };
                Chest chest;
                lock (Store.ChestLock)
                    chest = Store.Chests.FirstOrDefault(x => x.cx == cx && x.cy == cy && x.cz == cz);
                if (chest == null) return new { ok = false, message = "找不到这个箱子" };
                if (d.ContainsKey("label")) chest.label = (Convert.ToString(d["label"]) ?? "").Trim();
                if (d.ContainsKey("color")) chest.color = (Convert.ToString(d["color"]) ?? "").Trim();
                if (d.ContainsKey("capacity")) chest.capacity = Convert.ToInt32(d["capacity"]);   // v4.27
                string save;
                try { save = Store.SaveChests(); } catch { save = "保存失败"; }
                // v0.23.01：改名/颜色/容量也广播 chest_import，让前端侧栏和当前明细立刻刷新，
                // 而不是只存盘等下一次抓包导入/箱子页手动刷新。
                try
                {
                    Server.Broadcast("chest_import", new { changed = new object[] { Store.ChestSummary(chest) } });
                }
                catch { Diag.Swallowed++; }
                return new { ok = true, save = save, message = "已保存" };
            });
            Map("POST", "/api/chest/delete", ctx =>
            {
                var d = ReadJson(ctx);
                string coord = d.ContainsKey("coord") ? Convert.ToString(d["coord"]) : "";
                var p = coord.Split(',');
                int cx, cy, cz;
                if (p.Length != 3 || !int.TryParse(p[0], out cx) || !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz))
                    return new { ok = false, message = "坐标格式不对" };
                int removed = 0, items = 0;
                lock (Store.ChestLock)
                {
                    removed = Store.Chests.RemoveAll(x => x.cx == cx && x.cy == cy && x.cz == cz);
                    items = Store.Items.RemoveAll(i => i.cx == cx && i.cy == cy && i.cz == cz);
                }
                string save = removed > 0 ? Store.SaveChests() : "";
                return new
                {
                    ok = removed > 0,
                    message = removed > 0
                        ? ("已删除该箱子（含 " + items + " 条物品），" + save)
                        : "找不到这个箱子"
                };
            });
            Map("*", "/api/chest/items", ctx =>
            {
                string coord = Q(ctx, "coord");
                var p = coord.Split(',');
                int cx, cy, cz;
                if (!(p.Length == 3 && int.TryParse(p[0], out cx)
                      && int.TryParse(p[1], out cy) && int.TryParse(p[2], out cz)))
                    return new List<object>();
                return Store.Items.Where(i => i.cx == cx && i.cy == cy && i.cz == cz)
                    .OrderBy(i => i.slot).Select(i => new
                    {
                        slot = i.slot,
                        name = string.IsNullOrEmpty(i.name) ? Store.NameOf(i.itemId) : i.name,
                        count = i.count,
                        // v0.15.6：不可镶宝石的物品（材料/矿石/破損装备）不输出宝石，
                        // 防止历史残留明细在界面上显示成「材料带宝石」
                        gems = Store.ItemCanCarryGems(i.itemId) ? i.gemCount : 0,
                        // v0.10.16：存量数据的宝石名可能是空的，输出时按映射补上
                        gemList = Store.ItemCanCarryGems(i.itemId)
                            ? Store.EnrichGems(i.gems) : new List<GemInfo>(),
                        enchants = (i.enchants ?? new List<EnchantInfo>()).Select(e => new
                        {
                            id = e.id,
                            name = e.name,
                            text = Store.EnchantText(e.name, i.itemId)
                        }).ToList(),
                        // v0.10.13：field5 原值输出（与 仓库管理中枢 v2.2 一致：数字越大越破）
                        durable = i.durable,
                        durableWorn = i.durable,
                        // v3.44：只有「磨损过」或「这个 id 学过上限」才算有耐久，
                        // 否则材料也会显示 65,535/65,535 100%（旧行为）
                        hasDurability = i.durable > 0 || Store.DurabilityMax.ContainsKey((i.itemId ?? "").ToLowerInvariant()),
                        durableMax = Store.MaxDurability(i.itemId),
                        isChest = i.isChest,
                        elfCode = i.elfCode ?? "",
                        elfSuit = i.elfSuit,
                        elfLevel = i.elfLevel,
                        elfName = i.elfSuit > 0 ? Store.ElfSuitName(i.elfSuit) : "",
                        elfRaw = i.elfRaw ?? "",
                        itemId = i.itemId,
                        icon = Store.IconOf(i.itemId)
                    }).ToList();
            });

            // ---- 退出程序 ----

            // ---- 连点（v0.17.0）----
            // ---- v0.21.10：快捷存取（实验性，SendInput 真实输入）----
            // ---- 风险层：全秒补丁（v0.21.22，取代原连点）----
            Map("*", "/api/digboost/status", ctx => DigBoost.Status());
            Map("POST", "/api/digboost/enable", ctx => DigBoost.Set(true));
            Map("POST", "/api/digboost/disable", ctx => DigBoost.Set(false));

            // ---- v0.18.0 收尾：旧 else-if 链里最后 16 条接口搬进路由表 ----
            // 到这里旧链已经清空，Handle() 里只剩静态页 / 图标 / 模块代理 / 模块管理，
            // 其余一律走表；表里没有的就是真 404。
            Map("*", "/api/overview", ctx => new
            {
                version = Online.Version,
                accounts = Store.Accounts.Count,
                groups = Store.Groups().Count,
                chests = Store.Chests.Count,
                items = Store.Items.Count,
                itemTypes = Store.Items.Select(i => i.itemId).Distinct().Count(),
                totalCount = Store.Items.Sum(i => (long)i.count),
                chats = Store.Chats.Count,
                lastSync = Store.Chests.Count > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(
                        (long)(Store.Chests.Max(c => c.lastSeen) * 1000)).ToLocalTime()
                      .ToString("yyyy-MM-dd HH:mm")
                    : "-"
            });

            Map("POST", "/api/items/refresh", ctx =>
            {
                // v0.10.05：body.full=true 才扫内存；默认只刷新名字
                var body = ReadJson(ctx);
                bool full = false;
                object fv;
                if (body != null && body.TryGetValue("full", out fv) && fv != null)
                    bool.TryParse(Convert.ToString(fv), out full);
                string summary;
                try { summary = ItemRefresh.Run(full, null); }
                catch (Exception ex) { summary = "失败：" + ex.Message; }
                return new { ok = !summary.StartsWith("失败") && !summary.Contains("找不到"), message = summary, full = full };
            });

            Map("POST", "/api/diagnose", ctx => Store.ExportDiagnose());

            Map("POST", "/api/login/prep", ctx =>
            {
                var d = ReadJson(ctx);
                string acc = d.ContainsKey("account") ? Convert.ToString(d["account"]) : "";
                string pwd = d.ContainsKey("password") ? Convert.ToString(d["password"]) : "";
                bool auto = d.ContainsKey("auto") && Convert.ToBoolean(d["auto"]);
                bool dryRun = d.ContainsKey("dryRun") && Convert.ToBoolean(d["dryRun"]);
                // v4.56：instance=new 强制开新实例（多账号并行）；默认复用该账号已绑定的实例
                bool forceNew = d.ContainsKey("instance") && Convert.ToString(d["instance"]).ToLower() == "new";
                if (string.IsNullOrEmpty(acc))
                    return new { ok = false, message = "这个账号还没填登录账号" };
                if (auto)
                {
                    // v4.55：自动上号走窗口消息投递（公告 → 点开始游戏 → 登录框），不复制剪贴板、不抢焦点
                    bool typed = false;
                    string how = "";
                    try { typed = AutoLoginSequence(acc, pwd, dryRun, forceNew, out how); }
                    catch (Exception ex) { how = "自动上号异常：" + ex.Message; }
                    return new
                    {
                        ok = typed,
                        typed, dryRun,
                        message = string.IsNullOrEmpty(how) ? "自动上号没有结果" : how
                    };
                }

                string text = string.IsNullOrEmpty(pwd) ? acc : (acc + "\t" + pwd);
                bool copied = false, focused = false;
                try
                {
                    // 剪贴板必须在 STA 线程里操作，而且要在同一个线程里判断是否成功
                    var th = new Thread(() =>
                    {
                        try { System.Windows.Forms.Clipboard.SetText(text); copied = true; }
                        catch { copied = false; }
                    });
                    th.SetApartmentState(ApartmentState.STA);
                    th.Start(); th.Join(2000);
                }
                catch { Diag.Swallowed++; }
                try
                {
                    foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft"))
                    {
                        IntPtr h = pr.MainWindowHandle;
                        if (h != IntPtr.Zero) { SetForegroundWindow(h); focused = true; break; }
                    }
                }
                catch { Diag.Swallowed++; }
                return new
                {
                    ok = true,
                    copied, focused,
                    message = copied
                        ? ("已复制 " + (string.IsNullOrEmpty(pwd) ? "账号" : "账号+密码") +
                           (focused ? "，并切到游戏窗口，粘贴即可登录" : "（游戏没开，先启动奶块）"))
                        : "复制失败，请手动复制"
                };
            });

            Map("*", "/api/events", ctx =>
            {
                // SSE 要自己写响应头并保持连接，不能再让调度器补 JSON
                HandleSse(ctx);
                return RouteHandled;
            });

            // v0.11.01：从 仓库管理中枢 内存抽取奶块原始数据表
            Map("POST", "/api/tables/dump", ctx => TableDump.Run());

            Map("*", "/api/village", ctx =>
            {
                // v4.25：玩家村庄查询（搬自 naikuai_chat_monitor 的 QueryVillage）
                // POST https://nkg{zone}.huya.com/village_contribute  form: uid=<玩家UID>
                string uid = (Q(ctx, "uid") ?? "").Trim();
                int zone = 0;
                int.TryParse(Q(ctx, "zone", "0"), out zone);
                if (!System.Text.RegularExpressions.Regex.IsMatch(uid, @"^\d{1,15}$"))
                    return new { ok = false, message = "UID 只接受纯数字" };
                if (zone < 1 || zone > 40)
                    return new { ok = false, message = "区服编号必须在 1~40 之间" };
                try
                {
                    string url = "https://nkg" + zone + ".huya.com/village_contribute";
                    using (var wc = new System.Net.WebClient())
                    {
                        wc.Encoding = Encoding.UTF8;
                        wc.Headers[System.Net.HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
                        wc.Headers[System.Net.HttpRequestHeader.UserAgent] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
                        string resp = wc.UploadString(url, "uid=" + uid);
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(resp);
                        object arr;
                        if (d != null && d.TryGetValue("contributes", out arr))
                            return new { ok = true, uid = uid, zone = zone, rows = arr };
                        return new { ok = false, message = "接口没有返回村庄数据", raw = (resp ?? "").Length > 200 ? resp.Substring(0, 200) : resp };
                    }
                }
                catch (Exception ex)
                {
                    return new { ok = false, message = "查询失败：" + ex.Message };
                }
            });

            Map("*", "/api/catalog", ctx =>
            {
                // v0.14.0：百宝箱「奶块数据总览」——全物品图鉴（分类 + 搜索 + 分页）
                int page = 1, size = 120;
                int.TryParse(Q(ctx, "page", "1"), out page);
                int.TryParse(Q(ctx, "size", "120"), out size);
                return Catalog.Query(Q(ctx, "cat", "all"), Q(ctx, "q", ""), page, size);
            });

            Map("*", "/api/item/search", ctx =>
            {
                // v4.23：跨全部箱子搜索 —— 物品名 / 宝石名 / 宝石词条 / 附魔名
                string kw = (Q(ctx, "q") ?? "").Trim();
                int limit = 200;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 200;
                var rows = new List<object>();
                if (kw.Length > 0)
                {
                    var chestLabel = new Dictionary<string, string>();
                    foreach (var c in Store.Chests)
                    {
                        string cc = c.cx + "," + c.cy + "," + c.cz;
                        if (!chestLabel.ContainsKey(cc)) chestLabel[cc] = c.label ?? "";
                    }
                    foreach (var it in Store.Items)
                    {
                        string nm = string.IsNullOrEmpty(it.name) ? Store.NameOf(it.itemId) : it.name;
                        if (nm == null) nm = "";
                        bool nameHit = nm.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                                    || (it.itemId ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
                        var gemHits = new List<string>();
                        if (it.gems != null)
                        {
                            foreach (var g in it.gems)
                            {
                                if (g == null) continue;
                                bool gh = (g.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
                                var effs = new List<string>();
                                if (g.effects != null)
                                {
                                    foreach (var e in g.effects)
                                    {
                                        if (e == null) continue;
                                        string etext = (e.name ?? "") + e.level;
                                        if ((e.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                                            || etext.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) gh = true;
                                        effs.Add(etext);
                                    }
                                }
                                if (gh)
                                    gemHits.Add((g.name ?? "宝石") +
                                        (effs.Count > 0 ? "（" + string.Join("、", effs.ToArray()) + "）" : ""));
                            }
                        }
                        var enchHits = new List<string>();
                        if (it.enchants != null)
                            foreach (var e in it.enchants)
                                if (e != null && (e.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                                    enchHits.Add(e.name);
                        if (!nameHit && gemHits.Count == 0 && enchHits.Count == 0) continue;

                        string coord = it.cx + "," + it.cy + "," + it.cz;
                        string label;
                        chestLabel.TryGetValue(coord, out label);
                        rows.Add(new
                        {
                            itemId = it.itemId,
                            name = nm,
                            icon = Store.IconOf(it.itemId),
                            coord = coord,
                            chestLabel = label ?? "",
                            slot = it.slot,
                            count = it.count,
                            match = nameHit ? "name" : (gemHits.Count > 0 ? "gem" : "enchant"),
                            gemText = string.Join(" / ", gemHits.ToArray()),
                            enchText = string.Join("、", enchHits.ToArray())
                        });
                    }
                }
                return rows.Take(limit).ToList();
            });

            Map("*", "/api/rank", ctx =>
            {
                // v3.53：装备/武器/工具/戒指/宝石一律不可堆叠，前端据此不显示组数
                string kw = Q(ctx, "q");
                int limit = 300;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 300;
                var q = Store.Items.GroupBy(i => i.itemId).Select(g => new
                {
                    itemId = g.Key,
                    name = string.IsNullOrEmpty(g.First().name)
                        ? (Store.Lookup(g.Key) != null ? Store.Lookup(g.Key).name : "")
                        : g.First().name,
                    icon = Store.IconOf(g.Key),
                    total = g.Sum(x => (long)x.count),
                    slots = g.Count(),
                    chests = g.Select(x => x.cx + "," + x.cy + "," + x.cz).Distinct().Count(),
                    gems = g.Count(x => x.gemCount > 0),
                    // 供前端「箱子类物品」分类过滤用
                    isChest = g.Any(x => x.isChest > 0),
                    gemCount = g.Sum(x => (long)x.gemCount),
                    enchantCount = g.Sum(x => x.enchants != null ? x.enchants.Count : 0),
                    stackable = Store.IsStackable(g.Key, g.Max(x => x.count))
                });
                if (kw.Length > 0) q = q.Where(x => x.name.Contains(kw) || x.itemId.Contains(kw));
                return q.OrderByDescending(x => x.total).Take(limit).ToList();
            });

            // ---- v0.23.00：插件安装 / 界面插件 ----
            Map("POST", "/api/modules/install", ctx =>
            {
                var d = ReadJson(ctx);
                string b64 = d.ContainsKey("data") ? Convert.ToString(d["data"]) : "";
                int comma = b64.IndexOf(',');
                if (comma >= 0) b64 = b64.Substring(comma + 1);      // 去掉 dataURL 前缀
                byte[] bytes = null;
                try { bytes = Convert.FromBase64String(b64); } catch { Diag.Swallowed++; }
                return Modules.Install(bytes, d.ContainsKey("name") ? Convert.ToString(d["name"]) : "");
            });
            Map("GET", "/api/plugins/ui", ctx => new { ok = true, rows = UiPlugins.List(), dir = UiPlugins.Root() });
            Map("POST", "/api/plugins/ui/install", ctx =>
            {
                var d = ReadJson(ctx);
                string b64 = d.ContainsKey("data") ? Convert.ToString(d["data"]) : "";
                int comma = b64.IndexOf(',');
                if (comma >= 0) b64 = b64.Substring(comma + 1);
                byte[] bytes = null;
                try { bytes = Convert.FromBase64String(b64); } catch { Diag.Swallowed++; }
                return UiPlugins.Install(bytes);
            });
            Map("POST", "/api/plugins/ui/open", ctx =>
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + UiPlugins.Root() + "\""); } catch { Diag.Swallowed++; }
                return new { ok = true, message = "已打开插件目录", dir = UiPlugins.Root() };
            });
        }

        /// <summary>把 handler 的返回值序列化成 JSON 写回去</summary>
        static void WriteJsonResult(HttpListenerContext ctx, object result)
        {
            Write(ctx, Store.Ser.Serialize(result), "application/json; charset=utf-8");
        }

        void Handle(HttpListenerContext ctx)
        {
            try
            {
                // v0.13：本机回环以外一律拒绝。手机访问功能已移除（独立离线版），
                // 只监听 127.0.0.1；这里再兜一层，防止非回环请求读到账号数据。
                try
                {
                    var ep = ctx.Request.RemoteEndPoint;
                    bool loopback = ep != null && System.Net.IPAddress.IsLoopback(ep.Address);
                    if (!loopback)
                    {
                        string html = "<!doctype html><meta charset=utf-8>" +
                            "<title>403</title>" +
                            "<body style='font:15px/1.8 system-ui;background:#20242c;color:#e8e8ea;padding:40px'>" +
                            "<h2 style='color:#e9c97c'>仅限本机访问</h2>" +
                            "<p>奶块中枢只接受本机（127.0.0.1）访问。手机请使用独立的离线版。</p>" +
                            "</body>";
                        var buf = Encoding.UTF8.GetBytes(html);
                        ctx.Response.StatusCode = 403;
                        ctx.Response.ContentType = "text/html; charset=utf-8";
                        ctx.Response.ContentLength64 = buf.Length;
                        ctx.Response.OutputStream.Write(buf, 0, buf.Length);
                        ctx.Response.OutputStream.Close();
                        return;
                    }
                }
                catch { Diag.Swallowed++; }

                // HEAD 只回响应头，不写 body（否则响应会挂起）
                if (string.Equals(ctx.Request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "text/html; charset=utf-8";
                        ctx.Response.ContentLength64 = 0;
                        ctx.Response.Close();
                    }
                    catch { Diag.Swallowed++; }
                    return;
                }

                string path = ctx.Request.Url.AbsolutePath;

                // 应用背景图：GET /bg
                if (path.Equals("/bg", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string p = Path.Combine(Store.DataDir, "bg.jpg");
                        if (File.Exists(p))
                        {
                            var bytes = File.ReadAllBytes(p);
                            ctx.Response.ContentType = "image/jpeg";
                            ctx.Response.ContentLength64 = bytes.Length;
                            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                            ctx.Response.OutputStream.Close();
                            return;
                        }
                    }
                    catch { Diag.Swallowed++; }
                    ServeResource(ctx, "NkHub.bg.jpg", "image/jpeg");
                    return;
                }
                // 图标：GET /icon/<file>.png
                if (path.StartsWith("/icon/", StringComparison.OrdinalIgnoreCase))
                {
                    ServeIcon(ctx, path.Substring(6));
                    return;
                }
                object result = null;
                string raw = null;

                // v0.18.0：先查路由表。命中就直接处理完返回；没命中再走下面的旧链。
                BuildRoutes();
                RouteFn routeFn;
                if (_routes.TryGetValue(ctx.Request.HttpMethod + " " + path, out routeFn) ||
                    _routes.TryGetValue("* " + path, out routeFn))
                {
                    object hit = routeFn(ctx);
                    if (!ReferenceEquals(hit, RouteHandled)) WriteJsonResult(ctx, hit);
                    return;
                }

                if (path == "/" || path == "/index.html")
                {
                    raw = LoadUi();
                    Write(ctx, raw, "text/html; charset=utf-8");
                    return;
                }
                // 模块反向代理：/api/m/<id>/<path>
                if (path.StartsWith("/api/m/", StringComparison.OrdinalIgnoreCase))
                {
                    string rest = path.Substring("/api/m/".Length);
                    int slash = rest.IndexOf('/');
                    string mid = slash < 0 ? rest : rest.Substring(0, slash);
                    string sub = slash < 0 ? "" : rest.Substring(slash + 1);
                    Modules.Proxy(ctx, mid, sub);
                    return;
                }
                if (path == "/api/modules")
                {
                    result = Modules.List();
                }
                else if (path.StartsWith("/api/modules/", StringComparison.OrdinalIgnoreCase) &&
                         ctx.Request.HttpMethod == "POST")
                {
                    string tail = path.Substring("/api/modules/".Length);
                    int slash = tail.LastIndexOf('/');
                    string mid = slash < 0 ? tail : tail.Substring(0, slash);
                    string act = slash < 0 ? "" : tail.Substring(slash + 1);
                    Modules.Mod mod = Modules.Find(mid);
                    if (mod == null) result = new { ok = false, message = "找不到模块：" + mid };
                    else
                    {
                        string msg;
                        switch (act)
                        {
                            case "start": msg = Modules.Start(mod); break;
                            case "stop": msg = Modules.Stop(mod); break;
                            case "restart": Modules.Stop(mod); Thread.Sleep(300); msg = Modules.Start(mod); break;
                            case "enable": msg = Modules.SetEnabled(mid, true); break;
                            case "disable": msg = Modules.SetEnabled(mid, false); break;
                            case "uninstall": msg = Modules.Uninstall(mid); break;
                            default: msg = "未知操作：" + act; break;
                        }
                        result = new { ok = !(msg.StartsWith("找不到") || msg.StartsWith("未知") || msg.StartsWith("卸载失败")), message = msg };
                    }
                }
                // 模块管理接口自己写响应并 return，否则会落到下面的 404 兜底
                if (path == "/api/modules" ||
                    path.StartsWith("/api/modules/", StringComparison.OrdinalIgnoreCase))
                {
                    Write(ctx, Store.Ser.Serialize(result), "application/json; charset=utf-8");
                    return;
                }

                // v3.60：补个空图标，避免控制台一直报 404
                if (path == "/favicon.ico")
                {
                    ctx.Response.StatusCode = 204;
                    ctx.Response.Close();
                    return;
                }

                // v0.23.00：界面插件静态文件（沙箱 iframe 面板）
                if (path.StartsWith("/api/plugins/ui/", StringComparison.OrdinalIgnoreCase))
                {
                    string tail = path.Substring("/api/plugins/ui/".Length);
                    int slash = tail.IndexOf('/');
                    string pid = slash < 0 ? tail : tail.Substring(0, slash);
                    string pfile = slash < 0 ? "panel.html" : tail.Substring(slash + 1);
                    if (pfile.Length == 0) pfile = "panel.html";
                    string full = UiPlugins.ResolveFile(pid, pfile);
                    if (full == null)
                    {
                        ctx.Response.StatusCode = 404;
                        Write(ctx, "404", "text/plain; charset=utf-8");
                        return;
                    }
                    try
                    {
                        byte[] pb = File.ReadAllBytes(full);
                        ctx.Response.ContentType = UiPlugins.ContentType(full);
                        ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
                        ctx.Response.ContentLength64 = pb.Length;
                        ctx.Response.OutputStream.Write(pb, 0, pb.Length);
                        ctx.Response.OutputStream.Close();
                    }
                    catch
                    {
                        ctx.Response.StatusCode = 500;
                        try { ctx.Response.Close(); } catch { Diag.Swallowed++; }
                    }
                    return;
                }

                // v0.18.0：接口全部登记进 BuildRoutes()，走到这里就是真 404。
                // （以前只写了个 "404" 字符串、状态码仍是 200，客户端没法据此判断接口不存在）
                ctx.Response.StatusCode = 404;
                Write(ctx, "404", "text/plain; charset=utf-8");
                return;
            }
            catch (Exception ex)
            {
                try
                {
                    var msg = Store.Ser.Serialize(new { ok = false, error = ex.Message });
                    Write(ctx, msg, "application/json; charset=utf-8");
                }
                catch { Diag.Swallowed++; }
            }
        }

        /// <summary>从 data\icons\ 读取并返回 PNG（文件名已做安全校验）</summary>
        /// <summary>返回内嵌资源（图片等）</summary>
        void ServeResource(HttpListenerContext ctx, string resName, string contentType)
        {
            try
            {
                // 内嵌资源加密：app_bg.jpg 为 AES 密文，读出后先解密
                byte[] bytes = PackCrypto.ReadResource(resName);
                if (bytes == null || bytes.Length == 0)
                {
                    Write(ctx, "missing", "text/plain; charset=utf-8");
                    return;
                }
                try { ctx.Response.Headers["Cache-Control"] = "public, max-age=86400"; } catch { Diag.Swallowed++; }
                ctx.Response.ContentType = contentType;
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
            }
            catch
            {
                try { Write(ctx, "err", "text/plain; charset=utf-8"); } catch { Diag.Swallowed++; }
            }
        }

        void ServeIcon(HttpListenerContext ctx, string file)
        {
            try
            {
                // 仅允许文件名（禁止路径穿越）
                // Uri.AbsolutePath 会把 '^' 这类非法字符保留成 %5E，不还原的话
                // 复合图标名（items_a.png^items_b.png）永远查不到，只能回退占位图。
                string safe = Path.GetFileName(Uri.UnescapeDataString(file));
                if (string.IsNullOrEmpty(safe) || safe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    Write(ctx, "bad", "text/plain; charset=utf-8");
                    return;
                }
                // 优先从内嵌内存包取（exe 旁边没有 icons 目录）
                byte[] bytes = Program.PackGet("icons/" + safe);
                if (bytes == null || bytes.Length == 0)
                {
                    string full = Path.Combine(Store.DataDir, "icons", safe);
                    if (File.Exists(full)) bytes = File.ReadAllBytes(full);
                }
                // 模块目录里的图标（v3.45）
                if (bytes == null || bytes.Length == 0)
                {
                    try
                    {
                        string ext = Program.ModulesFile("data/icons/" + safe);
                        if (ext != null) bytes = File.ReadAllBytes(ext);
                    }
                    catch { Diag.Swallowed++; }
                }
                // 在线物品库补的图标（v3.35）
                if (bytes == null || bytes.Length == 0)
                {
                    string online = Online.OnlineIconPath(safe);
                    if (online != null) bytes = File.ReadAllBytes(online);
                }
                bool placeholder = false;
                if (bytes == null || bytes.Length == 0)
                {
                    bytes = Program.PackGet("icons/no_icon.png");
                    if (bytes == null || bytes.Length == 0)
                    {
                        Write(ctx, "missing", "text/plain; charset=utf-8");
                        return;
                    }
                    placeholder = true;
                }
                // 占位图不能缓存：否则图标补上后浏览器仍拿旧的空槽（max-age=86400）
                try
                {
                    ctx.Response.Headers["Cache-Control"] = placeholder
                        ? "no-store, no-cache, must-revalidate, max-age=0"
                        : "public, max-age=86400";
                }
                catch { Diag.Swallowed++; }
                ctx.Response.ContentType = "image/png";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
            }
            catch
            {
                try { Write(ctx, "err", "text/plain; charset=utf-8"); } catch { Diag.Swallowed++; }
            }
        }

        static string S(string v) { return v ?? ""; }

        /// <summary>宽松读取 JSON 请求体：空体、BOM、非法内容都不抛异常</summary>
        static Dictionary<string, object> ReadJson(HttpListenerContext ctx)
        {
            try
            {
                if (ctx.Request.ContentLength64 <= 0) return new Dictionary<string, object>();
                string body;
                using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                    body = sr.ReadToEnd();
                body = body.Trim('\uFEFF', ' ', '\r', '\n', '\t');
                if (body.Length == 0 || body[0] != '{') return new Dictionary<string, object>();
                return Store.Ser.Deserialize<Dictionary<string, object>>(body)
                       ?? new Dictionary<string, object>();
            }
            catch { return new Dictionary<string, object>(); }
        }

        /// <summary>从原始 Query 读参数并按 UTF-8 解码（HttpListener 默认解码会破坏中文）</summary>
        static string Q(HttpListenerContext ctx, string name, string def = "")
        {
            string raw = ctx.Request.Url.Query;
            if (string.IsNullOrEmpty(raw)) return def;
            foreach (var kv in raw.TrimStart('?').Split('&'))
            {
                if (kv.Length == 0) continue;
                int i = kv.IndexOf('=');
                string k = i < 0 ? kv : kv.Substring(0, i);
                if (!string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) continue;
                string v = i < 0 ? "" : kv.Substring(i + 1);
                try { return DecodeQuery(v); }
                catch { return v; }
            }
            return def;
        }

        /// <summary>
        /// 按 UTF-8 解一个 query 值。原来用 HttpUtility.UrlDecode(v, Encoding.UTF8)，
        /// .NET 8 没有 System.Web；WebUtility.UrlDecode 不把 '+' 当空格，这里补齐，行为保持一致。
        /// </summary>
        static string DecodeQuery(string v)
        {
            if (string.IsNullOrEmpty(v)) return v;
            return System.Net.WebUtility.UrlDecode(v.Replace("+", " "));
        }

        static void Write(HttpListenerContext ctx, string text, string contentType)
        {
            var buf = Encoding.UTF8.GetBytes(text);
            try
            {
                ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
                ctx.Response.Headers["Pragma"] = "no-cache";
                ctx.Response.Headers["Expires"] = "0";
            }
            catch { Diag.Swallowed++; }
            ctx.Response.ContentType = contentType;
            ctx.Response.ContentLength64 = buf.Length;
            ctx.Response.OutputStream.Write(buf, 0, buf.Length);
            ctx.Response.OutputStream.Close();
        }

        static string _uiCache;
        static string LoadUi()
        {
            if (_uiCache != null) return _uiCache;
            // 模块覆盖：modules\ui\index.html（改界面不用重编译）
            try
            {
                string ext = Program.ModulesFile("ui/index.html");
                if (ext != null)
                {
                    _uiCache = File.ReadAllText(ext, Encoding.UTF8);
                    return _uiCache;
                }
            }
            catch { Diag.Swallowed++; }
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            string name = asm.GetManifestResourceNames()
                             .FirstOrDefault(n => n.EndsWith("ui.index.html", StringComparison.OrdinalIgnoreCase))
                          ?? asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("index.html", StringComparison.OrdinalIgnoreCase));
            if (name == null)
                return "<h1>UI 资源缺失</h1><p>编译时需带 /resource:ui\\index.html</p>";
            // 内嵌资源加密：UI 为 AES 密文，先解密再当 UTF8 文本用（旧明文包原样返回）
            byte[] raw = PackCrypto.ReadResource(name);
            if (raw == null || raw.Length == 0)
                return "<h1>UI 资源解密失败</h1><p>密钥与密文不匹配，请重新构建</p>";
            _uiCache = Encoding.UTF8.GetString(raw);
            return _uiCache;
        }
    }
}
