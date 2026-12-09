using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>一条补丁项的当前状态。</summary>
public sealed class SiteRow
{
    public string Name { get; init; } = "";
    public string Value { get; init; } = "";
    public bool Fast { get; init; }
    public string StateText => Fast ? "已打补丁" : "原版";
    public Brush StateBrush => Fast
        ? new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71))
        : new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
}

/// <summary>
/// 风险层（对齐 0.30.2 的 page-digboost）：风险确认闸门 + 全秒开关 + 补丁状态。
/// </summary>
public partial class RiskView : UserControl, IRefreshable
{
    public RiskView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // 无头验收：--view=main 直接跳过闸门看主面板
            if (string.Equals(AppArgs.Current.View, "main", StringComparison.OrdinalIgnoreCase))
            {
                Gate.Visibility = Visibility.Collapsed;
                Main.Visibility = Visibility.Visible;
            }
            Refresh();
        };
    }

    public void OnShown() => Refresh();

    // ==================== 闸门 ====================

    void Agree_Changed(object sender, RoutedEventArgs e) =>
        ContinueBtn.IsEnabled = Agree.IsChecked == true;

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        // 「暂不使用」= 回到前面的页面（等价于取消本次进入）
        Agree.IsChecked = false;
        if (Window.GetWindow(this) is MainWindow mw) mw.GoPage("overview");
    }

    void Continue_Click(object sender, RoutedEventArgs e)
    {
        Gate.Visibility = Visibility.Collapsed;
        Main.Visibility = Visibility.Visible;
        Refresh();
    }

    // ==================== 状态 ====================

    void Refresh() => _ = RefreshAsync();

    async Task RefreshAsync()
    {
        if (Main.Visibility != Visibility.Visible) return;
        if (!await Api.ProbeAsync()) { DbTip.Text = "后端未连接"; return; }

        // 同步 HTTP 挪到线程池：原来在 UI 线程上取数，切到这一页时会卡住入场动画
        string json;
        try { json = await Task.Run(() => Api.Get("/api/digboost/status")); }
        catch (Exception ex) { Diag.Warn("全秒状态取数失败: " + ex.Message); return; }
        if (string.IsNullOrEmpty(json)) { DbTip.Text = "后端无响应"; return; }

        var sites = new List<SiteRow>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;

            bool enabled = r.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;
            int pid = r.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pi) ? pi : 0;
            string title = Str(r, "windowTitle");
            string message = Str(r, "message");

            DbState.Text = enabled ? "全秒中" : "未开启";
            DbState.Foreground = (Brush)FindResource(enabled ? "AccentBrush" : "InkBrush");
            DbStateSub.Text = enabled ? "补丁已写入游戏进程" : "按「开启全秒」启动";
            DbPid.Text = pid > 0 ? pid.ToString() : "—";
            DbPidSub.Text = title.Length > 0 ? title : "未找到奶块窗口";

            if (r.TryGetProperty("sites", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in arr.EnumerateArray())
                    sites.Add(new SiteRow
                    {
                        Name = Str(s, "name"),
                        Value = Str(s, "value"),
                        Fast = s.TryGetProperty("fast", out var f) && f.ValueKind == JsonValueKind.True,
                    });
            }

            DbSites.Text = $"{sites.Count(x => x.Fast)}/{sites.Count}";
            DbSitesSub.Text = sites.Count == 0 ? "等待连接" : (sites.All(x => x.Fast) ? "全部生效" : "部分或未生效");
            DbTip.Text = message.Length > 0 ? message : (sites.Count == 0 ? "需要先开游戏并进入画面" : "");
        }
        catch (Exception ex)
        {
            Diag.Warn("全秒状态解析失败: " + ex.Message);
            DbTip.Text = "解析失败：" + ex.Message;
        }

        SiteList.ItemsSource = sites;
    }

    // ==================== 开关 ====================

    async void BtnOn_Click(object sender, RoutedEventArgs e) => await SetAsync(true);
    async void BtnOff_Click(object sender, RoutedEventArgs e) => await SetAsync(false);

    async System.Threading.Tasks.Task SetAsync(bool on)
    {
        BtnOn.IsEnabled = BtnOff.IsEnabled = false;
        DbTip.Text = on ? "正在写入补丁…" : "正在还原…";
        try
        {
            var resp = await System.Threading.Tasks.Task.Run(() =>
                Api.PostJson(on ? "/api/digboost/enable" : "/api/digboost/disable", new { }));
            Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : (on ? "已开启" : "已还原"));
        }
        catch (Exception ex) { Msg("操作失败：" + ex.Message); }
        finally
        {
            BtnOn.IsEnabled = BtnOff.IsEnabled = true;
            Refresh();
        }
    }

    void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
