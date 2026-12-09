using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NkHubNative;

/// <summary>
/// 让 Windows 自带的标题栏跟着变深色（Win10 1809+ / Win11）。
/// 纯 Win32 dwmapi 调用，不引第三方库；调用失败（老系统）就保持系统默认，不影响功能。
/// </summary>
public static class DarkTitleBar
{
    const int DwmwaUseImmersiveDarkMode = 20;      // Win11 / Win10 20H1+
    const int DwmwaUseImmersiveDarkModeOld = 19;   // Win10 1809~1909 的老编号

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Apply(Window window) => Apply(window, true);

    /// <summary>dark=false 时把标题栏还原成浅色（浅色主题用）。</summary>
    public static void Apply(Window window, bool dark)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int on = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeOld, ref on, sizeof(int));
        }
        catch (Exception ex)
        {
            Diag.Warn("深色标题栏设置失败: " + ex.Message);
        }
    }
}
