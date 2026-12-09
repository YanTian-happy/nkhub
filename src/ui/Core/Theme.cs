using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace NkHubNative;

/// <summary>
/// 界面主题（深色 / 浅色）。
///
/// 做法：整套颜色来自 App.xaml 合并的调色板字典，换主题 = 用另一份调色板重建
/// 应用资源字典，然后重建主窗口（因为 Style/Template 里 StaticResource 在加载时
/// 就把颜色钉成了具体 Brush 实例，而且这些画刷被模板冻结，改不动）。
///
/// 为什么不做「就地改 Brush.Color」：
///   实测 76 个画刷全部 IsFrozen=true（被 Style/Template 使用后 WPF 会冻结 Freezable），
///   改一个抛一个，只能重建。
///
/// 为什么不做「DynamicResource 全覆盖」：
///   20 个 XAML 文件几百处引用，漏一处就是浅色下的一块黑，且窗口照样要重建。
///
/// 资源 URI 的坑（踩过两次）：
///   1) 运行时 new ResourceDictionary 没有基地址，写相对路径会被当成 site-of-origin，
///      报「找不到资源 theme/xxx.xaml」；
///   2) 写绝对 pack URI 时资源名是**工程相对路径**（src\ui\Theme\*.xaml 编译成
///      src/ui/theme/xxx.baml），不是 Theme/xxx.xaml。所以候选前缀要挨个试。
/// </summary>
public static class Theme
{
    public const string Dark = "dark";
    public const string Light = "light";

    /// <summary>当前主题（"dark" / "light"）</summary>
    public static string Current { get; private set; } = Dark;

    public static bool IsLight => Current == Light;

    /// <summary>换主题后要跳回哪个页面（重建窗口时用）</summary>
    public static string PendingPage { get; set; } = "";

    // App.xaml 里合并的三份字典按工程路径的相对名；实际资源前缀在 LoadDict 里逐个试
    static readonly string[] Tokens = { "Tokens.xaml" };
    static readonly string[] Rest = { "Theme.xaml", "Dark.xaml" };

    /// <summary>主题偏好的落盘位置候选。首选和 gemhi.json 同目录；
    /// 万一那个目录不可写（受限账号、被杀软锁），退到 exe 目录、再退到 TEMP，
    /// 至少这次运行的选择不会白丢。</summary>
    static IEnumerable<string> StoreCandidates()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (appData.Length > 0)
            yield return Path.Combine(appData, "NkHub", "native", "theme.json");
        yield return Path.Combine(AppContext.BaseDirectory, "native", "theme.json");
        yield return Path.Combine(Path.GetTempPath(), "NkHub-native-theme.json");
    }

    /// <summary>启动时读一次上次选的主题；读不到就用深色（老用户视觉不变）。
    /// 必须在建主窗口之前调用：浅色档的字典要先换，窗口才会按浅色渲染。</summary>
    public static void Load()
    {
        foreach (var path in StoreCandidates())
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                string t = doc.RootElement.TryGetProperty("theme", out var v) && v.ValueKind == JsonValueKind.String
                    ? (v.GetString() ?? "") : "";
                Current = t == Light ? Light : Dark;
                break;
            }
            catch (Exception ex) { Diag.Warn("读取主题设置失败(" + path + "): " + ex.Message); }
        }

        if (Current == Light) SwapDictionaries();
    }

    /// <summary>切换主题：换字典 → 重建窗口（状态里只保留当前页）。</summary>
    public static void Apply(string theme)
    {
        theme = theme == Light ? Light : Dark;
        if (theme == Current) return;

        Current = theme;
        Save();
        SwapDictionaries();
        RebuildShell();
    }

    public static void Toggle() => Apply(IsLight ? Dark : Light);

    /// <summary>本次启动强制用某套配色（--theme=light），不落盘，建窗口前调用。</summary>
    public static void ForceForStartup(string theme)
    {
        Current = theme == Light ? Light : Dark;
        SwapDictionaries();
    }

    static void Save()
    {
        string json = "{\"theme\":\"" + Current + "\"}";
        foreach (var path in StoreCandidates())
        {
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, json);
                return;
            }
            catch (Exception ex) { Diag.Warn("保存主题设置失败(" + path + "): " + ex.Message); }
        }
    }

    /// <summary>用目标主题的调色板重建整套应用资源。</summary>
    static void SwapDictionaries()
    {
        try
        {
            var app = Application.Current;
            if (app == null) return;

            // 先把资源整体换成一个空字典，再按顺序往里挂：
            //   Tokens → 调色板 → Theme.xaml → Dark.xaml
            // 关键点是「先挂进资源树、再设 Source」——如果先 new 出来加载好再挂上去，
            // 加载那一刻它的 StaticResource 只能看到**旧**调色板，颜色就被烤死了
            // （现象：浅色下页面底色变白，但搜索框/分段按钮仍是深色 #202020）。
            var target = new ResourceDictionary();
            app.Resources = target;

            // 顺序不能变：调色板必须在两个样式字典之前，它们的 StaticResource 要用颜色键
            AddDict(target, "Tokens.xaml");
            AddDict(target, IsLight ? "Palette.Light.xaml" : "Palette.Dark.xaml");
            AddDict(target, "Theme.xaml");
            AddDict(target, "Dark.xaml");
        }
        catch (Exception ex) { Diag.Error("切换调色板失败: " + ex); }
    }

    /// <summary>
    /// 把一份 XAML 资源字典挂到 target 上。
    /// 资源名是工程相对路径，前缀要逐个试（src/ui/ 是当前工程的真实前缀）；
    /// 挂上去失败就从列表里摘掉再试下一个候选。
    /// </summary>
    static void AddDict(ResourceDictionary target, string name)
    {
        var prefixes = new[] { "src/ui/Theme/", "ui/Theme/", "Theme/" };
        Exception? last = null;
        foreach (var p in prefixes)
        {
            var d = new ResourceDictionary();
            target.MergedDictionaries.Add(d);
            try
            {
                d.Source = new Uri("pack://application:,,,/nkhub;component/" + p + name, UriKind.Absolute);
                Diag.Write("INFO", "主题字典挂载: " + p + name);
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                target.MergedDictionaries.Remove(d);
            }
        }
        throw last ?? new InvalidOperationException("加载资源字典失败: " + name);
    }

    static void RebuildShell()
    {
        if (Application.Current is not { MainWindow: MainWindow old } app) return;

        try
        {
            // 顺序很关键：先关旧窗（会 Sse.Stop()），再建新窗（OnLoaded 里 Sse.Start()）。
            // 反过来做的话旧窗的 Closed 会把新窗刚起的长连接又停掉，「实时」灯就永远灰着。
            // 关窗期间把 ShutdownMode 临时改成手动，否则关掉唯一窗口会直接退出程序。
            PendingPage = old.CurrentPageId;
            var mode = app.ShutdownMode;
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            app.MainWindow = null;
            old.Close();

            var win = new MainWindow();
            win.Show();
            app.MainWindow = win;

            app.ShutdownMode = mode;
        }
        catch (Exception ex) { Diag.Error("重建窗口失败: " + ex); }
    }

    /// <summary>供代码里建控件时取画刷用。</summary>
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    public static string NameOf(string theme) => theme == Light ? "浅色" : "深色";
}
