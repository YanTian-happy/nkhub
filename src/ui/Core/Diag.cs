using System.IO;

namespace NkHubNative;

/// <summary>崩溃/告警日志：一律写文件，界面不弹窗（弹窗会卡死无头截图）。</summary>
public static class Diag
{
    public static string LogPath => Path.Combine(AppContext.BaseDirectory, "nkhub-native.log");

    public static void Write(string level, string message)
    {
        try
        {
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {level} {message}\n");
        }
        catch { }
    }

    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);
}
