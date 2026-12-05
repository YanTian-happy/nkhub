using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>全服实时状态的一行。</summary>
public sealed class ServerRow
{
    public string Index { get; init; } = "";
    public string Name { get; init; } = "";
    public bool Online { get; init; }
    public string StateText => Online ? "● online" : "○ offline";
    public Brush StateBrush { get; init; } = Brushes.Gray;
    public Brush BarBrush { get; init; } = Brushes.Gray;
    public double BarWidth { get; init; }
    public string ShareText { get; init; } = "";
    public string OnlineText { get; init; } = "";
}

/// <summary>
/// 总览（对齐 0.30.2 的 page-home）：欢迎条 + 四个统计 + 全服实时状态。
/// </summary>
public partial class OverviewView : UserControl, IRefreshable
{
    public OverviewView()
    {
        InitializeComponent();
    }

    public void OnShown()
    {
        LoadOverview();
        LoadServers();
    }

    // ==================== 本机数据 ====================

    void LoadOverview()
    {
        Api.Probe();
        if (!Api.Online)
        {
            HhMeta.Text = "后端未连接（127.0.0.1:18800-18839）";
            return;
        }

        var json = Api.Get(Routes.Overview);
        if (string.IsNullOrEmpty(json)) { HhMeta.Text = "后端无响应"; return; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;

            HhUser.Text = "本机数据";
            HhMeta.Text = "本地保存 · 版本 " + Str(r, "version") + " · 最近同步 " + Str(r, "lastSync");

            HAcc.Text = Fmt(Long(r, "accounts"));
            HAccSub.Text = Long(r, "groups") + " 个分组";
            HChest.Text = Fmt(Long(r, "chests"));
            HChestSub.Text = "最近同步 " + Str(r, "lastSync");
            HItem.Text = Fmt(Long(r, "items"));
            HItemSub.Text = Fmt(Long(r, "itemTypes")) + " 种 · 共 " + Fmt(Long(r, "totalCount")) + " 件";
            HChat.Text = Fmt(Long(r, "chats"));
            HChatSub.Text = "抓包采集";
        }
        catch (Exception ex)
        {
            HhMeta.Text = "总览解析失败：" + ex.Message;
            Diag.Warn("总览解析失败: " + ex.Message);
        }
    }

    // ==================== 全服状态 ====================

    void LoadServers()
    {
        var json = Api.Get("/api/servers/status");
        var rows = new List<ServerRow>();
        string updated = "-";

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            var r = doc.RootElement;
            updated = Str(r, "updated");

            var raw = new List<(string name, long online, bool flag)>();
            if (r.TryGetProperty("rows", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var it in arr.EnumerateArray())
                {
                    string name = Str(it, "name");
                    if (name.Length == 0 || name == "区服0") continue;
                    raw.Add((name, Long(it, "online"),
                        it.TryGetProperty("onlineFlag", out var f) && f.ValueKind == JsonValueKind.True));
                }

            long max = Math.Max(1, raw.Count > 0 ? raw.Max(x => x.online) : 1);
            int i = 1;
            foreach (var (name, online, flag) in raw)
            {
                double pct = Math.Max(1.5, Math.Round(online * 100.0 / max));
                double share = max > 0 ? online * 100.0 / max : 0;
                rows.Add(new ServerRow
                {
                    Index = (i++).ToString("00"),
                    Name = name,
                    Online = flag,
                    StateBrush = flag
                        ? new SolidColorBrush(Color.FromRgb(0x1B, 0x4F, 0xD8))
                        : new SolidColorBrush(Color.FromRgb(0x76, 0x76, 0x76)),
                    BarBrush = flag
                        ? new SolidColorBrush(Color.FromRgb(0xE3, 0x06, 0x13))
                        : new SolidColorBrush(Color.FromRgb(0xBB, 0xBB, 0xBB)),
                    BarWidth = Math.Max(2, 380.0 * pct / 100.0),
                    ShareText = share.ToString("0.0") + "%",
                    OnlineText = online.ToString("N0"),
                });
            }
        }
        catch (Exception ex) { Diag.Warn("区服状态解析失败: " + ex.Message); }

        SrvList.ItemsSource = rows;
        SrvEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count == 0) SrvEmpty.Text = "本次没有取到区服数据，稍后重试";
        SrvUpd.Text = rows.Count > 0
            ? $"更新于 {updated}，共 {rows.Count} 个区服"
            : "加载中…";
    }

    // ==================== 按钮 ====================

    void Refresh_Click(object sender, RoutedEventArgs e)
    {
        LoadOverview();
        LoadServers();
        Msg("已刷新");
    }

    void RefreshServers_Click(object sender, RoutedEventArgs e) => LoadServers();

    void GoAccounts_Click(object sender, RoutedEventArgs e) => Nav("accounts");
    void GoChests_Click(object sender, RoutedEventArgs e) => Nav("chests");

    void Nav(string id)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.GoPage(id);
    }

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static string Fmt(long n) => n.ToString("N0");

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static long Long(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;
}
