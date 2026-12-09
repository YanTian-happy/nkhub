using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;

namespace NkHubNative;

/// <summary>
/// 剪贴板：**直接走 Win32（user32/kernel32）**，不用 WPF 的 Clipboard。
///
/// 为什么换：
///   1) WPF 的 Clipboard.SetDataObject 走 OLE：先 OleSetClipboard 再 OleFlushClipboard，
///      每次要 70~80ms，而且只要别的进程刚好开着剪贴板就抛 CLIPBRD_E_CANT_OPEN
///      （用户看到的「复制失败：剪贴板被占用」就是这么来的，重试 8 次 880ms 也没抢到）。
///   2) 直接 OpenClipboard + EmptyClipboard + SetClipboardData(CF_UNICODETEXT) 是一次
///      系统调用，实测 ~7ms，并且不依赖 OLE 消息泵；抢不到就短退避重试，代价极低。
///
/// 兼容旧调用：TrySetText / TryGetText 同步版保留（后台路由用），
/// 界面层用 TrySetTextAsync / TryGetTextAsync / GetImageAsync（不阻塞 UI 线程）。
/// 图片仍走 WPF（CF_DIB 解码不值得手写），但同样放在独立 STA 线程上。
/// </summary>
public static class Clip
{
    // ---- Win32 ----
    const uint CF_UNICODETEXT = 13;
    const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll")]
    static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GlobalFree(IntPtr hMem);

    /// <summary>剪贴板是全局资源：并发复制要排队，别互相把对方挤掉。</summary>
    static readonly object Gate = new();

    // ==================== 写文本 ====================

    /// <summary>把文本写进剪贴板。返回 false 表示真的抢不到（别的进程一直占着）。</summary>
    public static bool TrySetText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        lock (Gate)
        {
            // 两轮：单轮约 0.7 秒（40 次尝试），两轮之间歇 150ms。
            // 剪贴板被剪贴板管理器/远程桌面短暂占住时，这样基本都能抢到；全程在后台线程，不冻界面。
            for (int round = 0; round < 2; round++)
            {
                if (TrySetTextWin32(text)) return true;
                if (round == 0) Thread.Sleep(150);
            }

            // 兜底：Win32 抢不到时再试一次 WPF（OLE 有时能插队成功）。
            // 只在后台线程调用，不阻塞界面。
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch { return false; }
        }
    }

    static bool TrySetTextWin32(string text)
    {
        // 一次分配、一次拷贝：HGLOBAL 交给系统后由系统释放，失败时自己释放。
        int bytes = (text.Length + 1) * 2;
        IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)bytes);
        if (hMem == IntPtr.Zero) return false;

        IntPtr dst = GlobalLock(hMem);
        if (dst == IntPtr.Zero) { GlobalFree(hMem); return false; }
        try
        {
            char[] chars = text.ToCharArray();
            Marshal.Copy(chars, 0, dst, chars.Length);
            Marshal.WriteInt16(dst, chars.Length * 2, 0);   // UTF-16 NUL 结尾
        }
        finally { GlobalUnlock(hMem); }

        // 抢剪贴板：前 10 次 5ms 间隔，之后 20ms，总预算约 0.7 秒。
        // 每次失败只是一次系统调用，不像 OLE 那样要整轮重来。
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(attempt < 10 ? 5 : 20);
                continue;
            }

            bool ok = false;
            try
            {
                if (EmptyClipboard())
                {
                    // 成功后 HGLOBAL 所有权归系统，不能再 GlobalFree。
                    ok = SetClipboardData(CF_UNICODETEXT, hMem) != IntPtr.Zero;
                }
            }
            finally { CloseClipboard(); }

            if (ok) return true;
            Thread.Sleep(5);
        }

        GlobalFree(hMem);
        return false;
    }

    // ==================== 读文本 ====================

    /// <summary>读剪贴板文本。没有文本、或一直被占用时返回 false。</summary>
    public static bool TryGetText(out string text)
    {
        text = "";
        lock (Gate)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (!OpenClipboard(IntPtr.Zero))
                {
                    Thread.Sleep(attempt < 8 ? 5 : 20);
                    continue;
                }

                try
                {
                    if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return false;
                    IntPtr h = GetClipboardData(CF_UNICODETEXT);
                    if (h == IntPtr.Zero) return false;

                    IntPtr p = GlobalLock(h);
                    if (p == IntPtr.Zero) return false;
                    try
                    {
                        text = Marshal.PtrToStringUni(p) ?? "";
                        return text.Length > 0;
                    }
                    finally { GlobalUnlock(h); }
                }
                finally { CloseClipboard(); }
            }
        }
        return false;
    }

    // ==================== 异步包装（界面层用） ====================

    /// <summary>
    /// 在独立 STA 线程上执行。TaskCompletionSource 让调用方 await 时不阻塞界面线程。
    /// Win32 路径其实不要求 STA，但兜底的 WPF 图片读取要求，所以统一 STA。
    /// </summary>
    static Task<T> RunSta<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        return tcs.Task;
    }

    /// <summary>异步写文本：语义同 TrySetText，但不阻塞调用线程。</summary>
    public static Task<bool> TrySetTextAsync(string text) =>
        string.IsNullOrEmpty(text) ? Task.FromResult(false) : RunSta(() => TrySetText(text));

    /// <summary>异步读文本：语义同 TryGetText，但不阻塞调用线程。</summary>
    public static Task<(bool ok, string text)> TryGetTextAsync() =>
        RunSta(() =>
        {
            bool ok = TryGetText(out var s);
            return (ok, s);
        });

    /// <summary>
    /// 异步读剪贴板图片（贴图识别用）。DIB 解码仍交给 WPF，在独立 STA 线程完成，
    /// Freeze 后的 BitmapSource 可以安全带回 UI 线程继续编码。
    /// 没有图片或失败时返回 null。
    /// </summary>
    public static Task<BitmapSource?> GetImageAsync() =>
        RunSta<BitmapSource?>(() =>
        {
            try
            {
                if (!Clipboard.ContainsImage()) return null;
                var img = Clipboard.GetImage();
                img?.Freeze();
                return img;
            }
            catch { return null; }
        });
}
