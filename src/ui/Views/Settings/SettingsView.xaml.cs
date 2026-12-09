using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NkHubNative.Views;

/// <summary>一条本地版本备份。</summary>
public sealed class VersionRow
{
    public string Name { get; init; } = "";      // 文件名（回滚接口要的就是它）
    public string Version { get; init; } = "";   // 版本号，没有就退回文件名
    public string Time { get; init; } = "";
    public bool IsCurrent { get; init; }
    public long Size { get; init; }
    public string SizeText => Size > 0 ? (Size / 1024.0 / 1024.0).ToString("0.0") + " MB" : "";
    public string BadgeText => IsCurrent ? "当前运行" : "可回滚";
}

/// <summary>
/// 设置（对应 0.30.2 的 #setModal）：
/// 能真正写回 settings.json 的项（托盘、区服、快捷键）+ 版本管理 + 诊断包；
/// 主题/图标大小/动效在原生版固定，只做说明。
/// </summary>
public partial class SettingsView : UserControl, IRefreshable
{
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(900) };
    bool _loading;

    public SettingsView()
    {
        InitializeComponent();

        // 主题单选：先把当前档位打上勾（会触发 Checked，用 _themeSync 挡住，
        // 否则每次进设置页都会触发一次「重建窗口」）
        _themeSync = true;
        if (Theme.IsLight) ThemeLight.IsChecked = true;
        else ThemeDark.IsChecked = true;
        _themeSync = false;

        // 版本号以程序集为准。/api/settings 并不返回 version，
        // 之前只有 XAML 里写死的 v0.30.2，换版本后设置页一直显示旧号。
        var av = typeof(App).Assembly.GetName().Version;
        SetVersion.Text = "v" + (av != null ? av.ToString(3) : "0.0.0");

        _debounce.Tick += (_, _) => { _debounce.Stop(); Save(); };
        Loaded += (_, _) => LoadSettings();
    }

    // ==================== 01 外观：主题 ====================

    bool _themeSync;

    void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_themeSync) return;
        Theme.Apply(ReferenceEquals(sender, ThemeLight) ? Theme.Light : Theme.Dark);
    }

    public void OnShown()
    {
        LoadSettings();
        if (AutoOpenVersions)
        {
            AutoOpenVersions = false;
            OpenVersions();
        }
    }

    // ==================== 读写 settings.json ====================

    // 切页时取数异步化：同步 HTTP 占 UI 线程会把入场动画卡住
    void LoadSettings() => _ = LoadSettingsAsync();

    async Task LoadSettingsAsync()
    {
        if (!await Api.ProbeAsync()) { SaveHint.Text = "后端未连接"; return; }

        DataDir.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NkHub", "data");

        string json;
        try { json = await Task.Run(() => Api.Get(Routes.Settings)); }
        catch (Exception ex) { SaveHint.Text = "读取失败：" + ex.Message; return; }
        if (string.IsNullOrEmpty(json)) { SaveHint.Text = "读取失败"; return; }

        _loading = true;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            ChkTray.IsChecked = r.TryGetProperty("minimizeToTray", out var t) && t.ValueKind == JsonValueKind.True;
            SetServerName.Text = Str(r, "serverName");
            HkMini.Text = Str(r, "hkMini");
            HkSearch.Text = Str(r, "hkSearch");

            if (r.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                SetVersion.Text = "v" + v.GetString();
        }
        catch (Exception ex)
        {
            SaveHint.Text = "解析失败：" + ex.Message;
        }
        finally { _loading = false; }
    }

    void Save() => _ = SaveAsync();

    async Task SaveAsync()
    {
        if (!Api.Online) return;
        var body = new
        {
            minimizeToTray = ChkTray.IsChecked == true,
            serverName = SetServerName.Text.Trim(),
            hkMini = HkMini.Text.Trim(),
            hkSearch = HkSearch.Text.Trim(),
        };
        var resp = await Task.Run(() => Api.PostJson("/api/settings/save", body));
        SaveHint.Text = Api.OkOf(resp) ? "已保存 " + DateTime.Now.ToString("HH:mm:ss") : "保存失败";
    }

    void BtnSave_Click(object sender, RoutedEventArgs e) => Save();

    void ChkTray_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Save();
    }

    void SetServerName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _debounce.Stop();
        _debounce.Start();
    }

    // ==================== 诊断包 ====================

    async void BtnDiag_Click(object sender, RoutedEventArgs e)
    {
        var resp = await Task.Run(() => Api.PostJson("/api/diagnose", new { }));
        string msg = Api.MessageOf(resp);
        DiagHint.Text = msg.Length > 0 ? msg : (Api.OkOf(resp) ? "诊断包已生成" : "导出失败");
        Msg(DiagHint.Text);
    }

    // ==================== 版本管理 ====================

    void BtnVersions_Click(object sender, RoutedEventArgs e) => OpenVersions();

    /// <summary>打开版本管理弹层（顶部「版本管理」按钮和无头截图 --view=versions 都走这里）</summary>
    public void OpenVersions()
    {
        VerOverlay.Visibility = Visibility.Visible;
        LoadVersions();
    }

    /// <summary>无头验收用：进设置页时自动弹出版本管理</summary>
    public static bool AutoOpenVersions;

    void VerClose_Click(object sender, RoutedEventArgs e) => VerOverlay.Visibility = Visibility.Collapsed;

    void LoadVersions() => _ = LoadVersionsAsync();

    async Task LoadVersionsAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get("/api/versions")); }
        catch (Exception ex) { VerHint.Text = "读取失败：" + ex.Message; return; }
        var rows = new List<VersionRow>();
        string cur = "", dir = "";
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            var r = doc.RootElement;
            cur = Str(r, "current");
            dir = Str(r, "dir");

            // 后端形状是 { ok, current, dir, exe, rows:[{file,version,size,time,current}] }。
            // 以前这里只认 items / files，rows 永远命中不了 → 明明有备份也显示「还没有备份」。
            var arr = r.ValueKind == JsonValueKind.Array ? r
                : r.TryGetProperty("rows", out var rr) ? rr
                : r.TryGetProperty("items", out var it) ? it
                : r.TryGetProperty("files", out var f) ? f
                : default;

            if (arr.ValueKind == JsonValueKind.Array)
                foreach (var x in arr.EnumerateArray())
                {
                    if (x.ValueKind == JsonValueKind.String)
                    {
                        rows.Add(new VersionRow { Name = x.GetString() ?? "", Version = x.GetString() ?? "" });
                        continue;
                    }
                    string file = Str(x, "file");
                    if (file.Length == 0) file = Str(x, "name");
                    if (file.Length == 0) file = Str(x, "id");
                    string ver = Str(x, "version");
                    if (ver.Length == 0)
                        ver = file.StartsWith("nkhub-", StringComparison.OrdinalIgnoreCase)
                            ? Path.GetFileNameWithoutExtension(file).Substring(6) : file;
                    rows.Add(new VersionRow
                    {
                        Name = file,
                        Version = ver,
                        Time = Str(x, "time"),
                        IsCurrent = x.TryGetProperty("current", out var c) && c.ValueKind == JsonValueKind.True
                                    || (cur.Length > 0 && ver == cur && !x.TryGetProperty("current", out _)),
                        Size = Long(x, "size"),
                    });
                }
        }
        catch (Exception ex) { VerHint.Text = "读取失败：" + ex.Message; }

        // 当前运行的版本即使还没进版本库也要列出来，否则列表看起来还是「什么都没有」
        if (cur.Length > 0 && rows.All(v => v.Version != cur))
            rows.Insert(0, new VersionRow { Version = cur, IsCurrent = true, Name = "" });

        rows = rows.OrderByDescending(v => v.IsCurrent)
                   .ThenByDescending(v => v.Time, StringComparer.Ordinal)
                   .ToList();

        VerList.ItemsSource = rows;
        VerPath.Text = cur.Length > 0 ? $"当前 v{cur} · {dir}" : "";
        VerHint.Text = rows.Count > 0 ? $"共 {rows.Count} 个版本" : "还没有备份";
    }

    async void VerBackup_Click(object sender, RoutedEventArgs e)
    {
        var resp = await Task.Run(() => Api.PostJson("/api/versions/backup", new { }));
        VerHint.Text = Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "已备份" : "备份失败");
        LoadVersions();
    }

    async void VerRestore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not VersionRow row) return;
        if (row.IsCurrent || row.Name.Length == 0) { VerHint.Text = "这就是当前运行的版本"; return; }
        if (MessageBox.Show(Window.GetWindow(this)!,
                $"回滚到「{row.Name}」？\n\n当前数据会被覆盖，建议先点一次「立即备份」。", "确认",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        var resp = await Task.Run(() => Api.PostJson("/api/versions/restore", new { name = row.Name }));
        VerHint.Text = Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "已回滚" : "回滚失败");
        LoadVersions();
    }

    // ==================== 小工具 ====================

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static long Long(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;
}
