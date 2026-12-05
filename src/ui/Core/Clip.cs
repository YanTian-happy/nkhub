using System.Threading;
using System.Windows;

namespace NkHubNative;

/// <summary>
/// 剪贴板兜底：Windows 剪贴板经常被别的进程占着（CLIPBRD_E_CANT_OPEN），
/// 直接 SetText 会失败，这里退避重试几次再放弃。
/// </summary>
public static class Clip
{
    public static bool TrySetText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        for (int i = 0; i < 8; i++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch
            {
                Thread.Sleep(40 + i * 20);
            }
        }
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch { return false; }
    }

    public static bool TryGetText(out string text)
    {
        text = "";
        for (int i = 0; i < 6; i++)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    text = Clipboard.GetText();
                    return true;
                }
                return false;
            }
            catch { Thread.Sleep(40); }
        }
        return false;
    }
}
