using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NkHubNative.Views;

/// <summary>一条本地版本备份。</summary>
public sealed class VersionRow
{
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public string SizeText => Size > 0 ? (Size / 1024.0 / 1024.0).ToString("0.0") + " MB" : "";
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
        _debounce.Tick += (_, _) => { _debounce.Stop(); Save(); };
        Loaded += (_, _) => LoadSettings();
    }

    public void OnShown()
    {
        Api.Probe();
        LoadSettings();
    }

    // ==================== 读写 settings.json ====================

    void LoadSettings()
    {
        if (!Api.Probe()) { SaveHint.Text = "后端未连接"; return; }

        DataDir.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NkHub", "data");

        var json = Api.Get(Routes.Settings);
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

    void Save()
    {
        if (!Api.Online) return;
        var resp = Api.PostJson("/api/settings/save", new
        {
            minimizeToTray = ChkTray.IsChecked == true,
            serverName = SetServerName.Text.Trim(),
            hkMini = HkMini.Text.Trim(),
            hkSearch = HkSearch.Text.Trim(),
        });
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

    void BtnDiag_Click(object sender, RoutedEventArgs e)
    {
        var resp = Api.PostJson("/api/diagnose", new { });
        string msg = Api.MessageOf(resp);
        DiagHint.Text = msg.Length > 0 ? msg : (Api.OkOf(resp) ? "诊断包已生成" : "导出失败");
        Msg(DiagHint.Text);
    }

    // ==================== 版本管理 ====================

    void BtnVersions_Click(object sender, RoutedEventArgs e)
    {
        VerOverlay.Visibility = Visibility.Visible;
        LoadVersions();
    }

    void VerClose_Click(object sender, RoutedEventArgs e) => VerOverlay.Visibility = Visibility.Collapsed;

    void LoadVersions()
    {
        var json = Api.Get("/api/versions");
        var rows = new List<VersionRow>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            var r = doc.RootElement;
            var arr = r.ValueKind == JsonValueKind.Array ? r
                : r.TryGetProperty("items", out var it) ? it
                : r.TryGetProperty("files", out var f) ? f
                : default;

            if (arr.ValueKind == JsonValueKind.Array)
                foreach (var x in arr.EnumerateArray())
                {
                    if (x.ValueKind == JsonValueKind.String)
                    {
                        rows.Add(new VersionRow { Name = x.GetString() ?? "" });
                        continue;
                    }
                    string name = Str(x, "name");
                    if (name.Length == 0) name = Str(x, "file");
                    if (name.Length == 0) name = Str(x, "id");
                    long size = Long(x, "size");
                    rows.Add(new VersionRow { Name = name, Size = size });
                }
        }
        catch (Exception ex) { VerHint.Text = "读取失败：" + ex.Message; }

        VerList.ItemsSource = rows;
        VerHint.Text = rows.Count > 0 ? $"共 {rows.Count} 个备份" : "还没有备份";
    }

    void VerBackup_Click(object sender, RoutedEventArgs e)
    {
        var resp = Api.PostJson("/api/versions/backup", new { });
        VerHint.Text = Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "已备份" : "备份失败");
        LoadVersions();
    }

    void VerRestore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not VersionRow row) return;
        if (MessageBox.Show(Window.GetWindow(this)!,
                $"回滚到「{row.Name}」？\n\n当前数据会被覆盖，建议先点一次「立即备份」。", "确认",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;

        var resp = Api.PostJson("/api/versions/restore", new { name = row.Name });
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
