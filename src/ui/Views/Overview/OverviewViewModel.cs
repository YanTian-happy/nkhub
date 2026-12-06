using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;

namespace NkHubNative.Views;

/// <summary>
/// 总览页 ViewModel：拉 /api/overview 与 /api/servers/status，转成 KPI 卡 + 区服表。
/// 只依赖 Api（同进程 18800 的 HTTP 接口），不碰任何控件；需要跳页时发 NavigationRequested。
/// </summary>
public sealed class OverviewViewModel : ObservableObject
{
    const double BarTrackWidth = 170;   // 负荷条满格像素宽，和 XAML 里负荷列对齐

    bool _loading;
    bool _isLoading = true;

    /// <summary>骨架屏开关：首屏为 true，LoadAsync 结束（成功或失败）变 false。</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    public OverviewViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(LoadAsync, ex => Diag.Warn("总览刷新失败: " + ex.Message));
        RefreshServersCommand = new AsyncRelayCommand(LoadServersAsync, ex => Diag.Warn("区服刷新失败: " + ex.Message));
        OpenAccountsCommand = new RelayCommand(() => NavigationRequested?.Invoke("accounts"));
        OpenChestsCommand = new RelayCommand(() => NavigationRequested?.Invoke("chests"));
    }

    /// <summary>请求主窗口切页（页面代码隐藏里接上 MainWindow.GoPage）</summary>
    public event Action<string>? NavigationRequested;

    // ==================== 标题区 ====================

    string _headerTitle = "本机数据";
    public string HeaderTitle { get => _headerTitle; set => Set(ref _headerTitle, value); }

    string _headerMeta = "正在读取本地数据…";
    public string HeaderMeta { get => _headerMeta; set => Set(ref _headerMeta, value); }

    // ==================== KPI ====================

    public OverviewKpi AccountsKpi { get; } = new("账号总数");
    public OverviewKpi ChestsKpi { get; } = new("记录箱子");
    public OverviewKpi ItemsKpi { get; } = new("物品记录");
    public OverviewKpi ChatsKpi { get; } = new("聊天消息");

    // ==================== 区服表 ====================

    public ObservableCollection<ServerStatusRow> Servers { get; } = new();

    string _serversUpdated = "加载中…";
    public string ServersUpdated { get => _serversUpdated; set => Set(ref _serversUpdated, value); }

    string _emptyText = "正在获取各服在线人数…";
    public string EmptyText { get => _emptyText; set => Set(ref _emptyText, value); }

    public bool HasServers => Servers.Count > 0;

    // ==================== 命令 ====================

    public ICommand RefreshCommand { get; }
    public ICommand RefreshServersCommand { get; }
    public ICommand OpenAccountsCommand { get; }
    public ICommand OpenChestsCommand { get; }

    // ==================== 加载 ====================

    /// <summary>整页刷新：本机数据 + 区服状态一起拉。</summary>
    public async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        IsLoading = true;
        try
        {
            // 探测 + 两个 GET 都是同步阻塞的，扔到线程池，别冻界面
            var (overview, servers, updated, online) = await Task.Run(() =>
            {
                bool ok = Api.Probe();
                if (!ok) return (OverviewData.Empty, new List<ServerStatusRow>(), "", false);

                var data = ReadOverview(Api.Get(Routes.Overview));
                var (rows, upd) = ReadServers(Api.Get("/api/servers/status"));
                return (data, rows, upd, true);
            });

            if (!online)
            {
                HeaderMeta = "本地服务未连接（端口 18800-18839 都在探测中失败）";
                EmptyText = "后端未连接，取不到区服数据";
                ServersUpdated = "离线";
                return;
            }

            ApplyOverview(overview);
            ApplyServers(servers, updated);
        }
        finally
        {
            _loading = false;
            IsLoading = false;
        }
    }

    /// <summary>只刷区服表（表格右上「刷新」按钮）。</summary>
    public async Task LoadServersAsync()
    {
        var (rows, updated, online) = await Task.Run(() =>
        {
            if (!Api.Online && !Api.Probe()) return (new List<ServerStatusRow>(), "", false);
            var (list, upd) = ReadServers(Api.Get("/api/servers/status"));
            return (list, upd, true);
        });

        if (!online) { ServersUpdated = "离线"; EmptyText = "后端未连接，取不到区服数据"; return; }
        ApplyServers(rows, updated);
    }

    void ApplyOverview(OverviewData d)
    {
        HeaderTitle = "本机数据";
        HeaderMeta = $"本地保存 · 版本 {Fallback(d.Version)} · 最近同步 {Fallback(d.LastSync)}";

        AccountsKpi.Value = d.Accounts.ToString("N0");
        AccountsKpi.Sub = $"{d.Groups:N0} 个分组";

        ChestsKpi.Value = d.Chests.ToString("N0");
        ChestsKpi.Sub = "最近同步 " + Fallback(d.LastSync);

        ItemsKpi.Value = d.Items.ToString("N0");
        ItemsKpi.Sub = $"{d.ItemTypes:N0} 种 · 共 {d.TotalCount:N0} 件";

        ChatsKpi.Value = d.Chats.ToString("N0");
        ChatsKpi.Sub = "抓包采集";
    }

    void ApplyServers(List<ServerStatusRow> rows, string updated)
    {
        Servers.Clear();
        foreach (var r in rows) Servers.Add(r);
        Raise(nameof(HasServers));

        ServersUpdated = rows.Count > 0
            ? $"更新于 {Fallback(updated)} · 共 {rows.Count} 个区服"
            : "本次没有取到区服数据，稍后重试";
        EmptyText = rows.Count > 0 ? "" : "本次没有取到区服数据，稍后重试";
    }

    // ==================== JSON 解析 ====================

    static OverviewData ReadOverview(string json)
    {
        if (string.IsNullOrEmpty(json)) return OverviewData.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            return new OverviewData
            {
                Version = Str(r, "version"),
                LastSync = Str(r, "lastSync"),
                Accounts = Long(r, "accounts"),
                Groups = Long(r, "groups"),
                Chests = Long(r, "chests"),
                Items = Long(r, "items"),
                ItemTypes = Long(r, "itemTypes"),
                TotalCount = Long(r, "totalCount"),
                Chats = Long(r, "chats"),
            };
        }
        catch (Exception ex)
        {
            Diag.Warn("总览解析失败: " + ex.Message);
            return OverviewData.Empty;
        }
    }

    static (List<ServerStatusRow>, string) ReadServers(string json)
    {
        var rows = new List<ServerStatusRow>();
        string updated = "";
        if (string.IsNullOrEmpty(json)) return (rows, updated);

        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            updated = Str(r, "updated");

            var raw = new List<(string name, long online, bool flag)>();
            if (r.TryGetProperty("rows", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var it in arr.EnumerateArray())
                {
                    string name = Str(it, "name");
                    if (name.Length == 0 || name == "区服0") continue;
                    bool flag = it.TryGetProperty("onlineFlag", out var f) && f.ValueKind == JsonValueKind.True;
                    raw.Add((name, Long(it, "online"), flag));
                }

            long max = raw.Count > 0 ? raw.Max(x => x.online) : 0;
            if (max <= 0) max = 1;

            int i = 1;
            foreach (var (name, online, flag) in raw)
            {
                double pct = Math.Clamp(online * 100.0 / max, 0, 100);
                rows.Add(new ServerStatusRow
                {
                    Index = (i++).ToString("00"),
                    Name = name,
                    IsOnline = flag,
                    ShareText = pct.ToString("0.0") + "%",
                    OnlineText = online.ToString("N0"),
                    IsOverload = pct >= 90,
                    LoadBarWidth = Math.Max(2, Math.Round(BarTrackWidth * pct / 100.0)),
                });
            }
        }
        catch (Exception ex) { Diag.Warn("区服状态解析失败: " + ex.Message); }

        return (rows, updated);
    }

    static string Fallback(string s) => string.IsNullOrWhiteSpace(s) ? "—" : s;

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static long Long(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;
}
