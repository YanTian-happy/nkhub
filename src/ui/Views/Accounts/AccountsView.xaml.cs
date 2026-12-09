using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NkHubNative.Views;

/// <summary>
/// 账号管理（对齐 0.30.2 的 page-acc / 40-account.js）：
/// 统计 + 搜索/分组筛选 + 表格（点账号/密码复制、上号）+ 编辑模式 + 导入导出 Excel。
/// </summary>
public partial class AccountsView : UserControl, IRefreshable
{
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };

    List<AccountRow> _all = new();
    List<string> _groups = new();
    string _group = "all";
    bool _editMode;
    string _groupCur = "主号";
    string _origName = "", _origGroup = "";

    public AccountsView()
    {
        InitializeComponent();
        _debounce.Tick += (_, _) => { _debounce.Stop(); LoadAccounts(); };
        Loaded += (_, _) =>
        {
            LoadGroups();
            LoadAccounts();
        };
    }

    public void OnShown()
    {
        LoadGroups();
        LoadAccounts();
    }

    // ==================== 数据 ====================

    // 加载代际：搜索防抖 / 切分组 / 保存后刷新都会连着触发，
    // 后台旧请求晚回来时直接丢，避免覆盖新数据。
    int _groupsGen, _loadGen;

    void LoadGroups() => _ = LoadGroupsAsync();

    async Task LoadGroupsAsync()
    {
        int gen = ++_groupsGen;
        if (!await Api.ProbeAsync()) return;

        // 同步 HTTP 挪到线程池：原来切页时在 UI 线程取数，会把入场动画一起卡住
        string json;
        try { json = await Task.Run(() => Api.Get("/api/accounts/groups")); }
        catch (Exception ex) { Diag.Warn("账号分组取数失败: " + ex.Message); return; }
        if (gen != _groupsGen) return;

        _groups = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var g in doc.RootElement.EnumerateArray())
                    if (g.ValueKind == JsonValueKind.String) _groups.Add(g.GetString() ?? "");
        }
        catch (Exception ex) { Diag.Warn("账号分组解析失败: " + ex.Message); }

        GroupHost.Children.Clear();
        GroupHost.Children.Add(GroupChip("全部", "all"));
        foreach (var g in _groups) GroupHost.Children.Add(GroupChip(g, g));
    }

    RadioButton GroupChip(string label, string value)
    {
        var rb = new RadioButton
        {
            Content = label,
            Tag = value,
            GroupName = "accgroup",
            Style = (Style)FindResource("SegButton"),
            IsChecked = _group == value,
        };
        rb.Checked += (s, _) =>
        {
            if (s is RadioButton r && r.Tag is string v) { _group = v; LoadAccounts(); }
        };
        return rb;
    }

    void LoadAccounts() => _ = LoadAccountsAsync();

    async Task LoadAccountsAsync()
    {
        int gen = ++_loadGen;
        if (!await Api.ProbeAsync()) return;

        string url = $"/api/accounts?group={Uri.EscapeDataString(_group)}&q={Uri.EscapeDataString(AccQ.Text.Trim())}";

        // 同步 HTTP 挪到线程池，理由同 LoadGroupsAsync
        string json;
        try { json = await Task.Run(() => Api.Get(url)); }
        catch (Exception ex) { Diag.Warn("账号列表取数失败: " + ex.Message); return; }
        if (gen != _loadGen) return;

        var rows = new List<AccountRow>();

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            foreach (var it in doc.RootElement.EnumerateArray())
            {
                rows.Add(new AccountRow
                {
                    Group = Str(it, "group"),
                    Name = Str(it, "name"),
                    Account = Str(it, "account"),
                    HasPwd = it.TryGetProperty("hasPwd", out var hp) && hp.ValueKind == JsonValueKind.True,
                    HasSecondPwd = it.TryGetProperty("secondPwd", out var sp) && sp.ValueKind == JsonValueKind.String
                                   && (sp.GetString() ?? "").Length > 0,
                    Job = Str(it, "job"),
                    Mount = Str(it, "mount"),
                    FarmSpot = Str(it, "farmSpot"),
                    Note = Str(it, "note"),
                    CanEdit = _editMode,
                });
            }
        }
        catch (Exception ex) { Diag.Warn("账号列表解析失败: " + ex.Message); }

        if (gen != _loadGen) return;   // 解析期间又发起了新加载，别用旧结果覆盖

        _all = rows;
        int Count(string g) => _all.Count(x => x.Group == g);
        AAll.Text = _all.Count.ToString();
        AMain.Text = Count("主号").ToString();
        AFarm.Text = Count("挂机号").ToString();
        AJt.Text = Count("江团号").ToString();

        AccList.ItemsSource = null;
        AccList.ItemsSource = _all;
        AccEmpty.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // 一条账号都没有时，说「没有匹配」会误导——那时要告诉用户怎么加
        bool filtered = AccQ.Text.Trim().Length > 0 || _group != "all";
        AccEmpty.Text = filtered ? "没有匹配的账号" : "还没有账号 · 进「编辑模式」点「＋ 添加账号」";
        AccHint.Text = _editMode ? "编辑模式：可改可删" : "点击「登录账号」或「密码」一键复制";
    }

    // ==================== 搜索 / 编辑模式 ====================

    void AccQ_TextChanged(object sender, TextChangedEventArgs e)
    {
        AccQHint.Visibility = AccQ.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _debounce.Stop();
        _debounce.Start();
    }

    void BtnEditMode_Click(object sender, RoutedEventArgs e)
    {
        _editMode = !_editMode;
        BtnEditMode.Content = _editMode ? "退出编辑" : "编辑模式";
        BtnAdd.Visibility = _editMode ? Visibility.Visible : Visibility.Collapsed;
        LoadAccounts();
    }

    // ==================== 复制 ====================

    async void CopyAccount_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not AccountRow row) return;
        if (row.Account.Length == 0) { Msg("这个账号没有登录账号"); return; }
        await CopyAsync(row.Account, "登录账号");
    }

    async void CopyPwd_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not AccountRow row) return;

        // 取密码是同步 HTTP，以前叠在剪贴板的退避重试前面，点一下能卡 1 秒多
        string json;
        try { json = await Task.Run(() => Api.Get($"/api/accounts/secret?account={Uri.EscapeDataString(row.Account)}")); }
        catch (Exception ex) { Diag.Warn("取密码失败: " + ex.Message); return; }
        if (!Api.OkOf(json)) { Msg(Api.MessageOf(json) is { Length: > 0 } m ? m : "取密码失败"); return; }
        string pwd = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("password", out var v)) pwd = v.GetString() ?? "";
        }
        catch { }
        if (pwd.Length == 0) { Msg("这个账号没有密码"); return; }
        await CopyAsync(pwd, "密码");
    }

    // 剪贴板重试循环最坏阻塞 880ms（8 次退避 × Sleep），必须放到独立 STA 线程，
    // 否则点一下「复制」界面就"卡住一会"。
    async Task CopyAsync(string text, string label)
    {
        if (await NkHubNative.Clip.TrySetTextAsync(text)) Msg($"已复制{label}");
        else Msg("复制失败：剪贴板被其他程序占用，稍后再试");
    }

    // ==================== 上号 ====================

    async void BtnLogin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not AccountRow row) return;
        btn.IsEnabled = false;
        btn.Content = "…";
        try
        {
            // 密码不在列表里，按需取
            string pwd = "";
            var sec = await Task.Run(() => Api.Get($"/api/accounts/secret?account={Uri.EscapeDataString(row.Account)}"));
            if (Api.OkOf(sec))
            {
                using var doc = JsonDocument.Parse(sec);
                if (doc.RootElement.TryGetProperty("password", out var v)) pwd = v.GetString() ?? "";
            }

            var resp = await Task.Run(() => Api.PostLong("/api/login/prep", new
            {
                account = row.Account,
                password = pwd,
                name = row.Name,
                auto = true,
            }, 90));

            Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : "已就绪");
        }
        catch (Exception ex) { Msg("上号失败：" + ex.Message); }
        finally
        {
            btn.Content = "上号";
            btn.IsEnabled = true;
        }
    }

    // ==================== 编辑 / 新增 / 删除 ====================

    void BtnAdd_Click(object sender, RoutedEventArgs e) => OpenEditor(null);

    void BtnRowEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is AccountRow row) OpenEditor(row);
    }

    async void BtnRowDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not AccountRow row) return;
        if (MessageBox.Show(Window.GetWindow(this)!, $"删除账号「{row.Name}」？", "确认",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var resp = await Task.Run(() => Api.PostJson("/api/accounts/delete", new { name = row.Name, group = row.Group }));
        Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : "已删除");
        LoadGroups();
        LoadAccounts();
    }

    void OpenEditor(AccountRow? row)
    {
        bool isNew = row == null;
        EditorTitle.Text = isNew ? "添加账号" : "编辑账号";
        _origName = row?.Name ?? "";
        _origGroup = row?.Group ?? "";
        _groupCur = row?.Group ?? (_groups.FirstOrDefault() ?? "主号");

        // 分组单选
        EdGroupHost.Children.Clear();
        foreach (var g in _groups.Count > 0 ? _groups : new List<string> { "主号", "挂机号", "江团号" })
        {
            var rb = new RadioButton
            {
                Content = g, Tag = g, GroupName = "edgroup",
                Style = (Style)FindResource("SegButton"),
                IsChecked = g == _groupCur,
            };
            rb.Checked += (s, _) => { if (s is RadioButton r && r.Tag is string v) _groupCur = v; };
            EdGroupHost.Children.Add(rb);
        }

        EdName.Text = row?.Name ?? "";
        EdAccount.Text = row?.Account ?? "";
        EdPwd.Text = "";
        EdSecond.Text = "";
        EdJob.Text = row?.Job ?? "";
        EdMount.Text = row?.Mount ?? "";
        EdFarm.Text = row?.FarmSpot ?? "";
        EdNote.Text = row?.Note ?? "";

        EditorOverlay.Visibility = Visibility.Visible;
        EdName.Focus();
    }

    void BtnEditorCancel_Click(object sender, RoutedEventArgs e) =>
        EditorOverlay.Visibility = Visibility.Collapsed;

    async void BtnEditorSave_Click(object sender, RoutedEventArgs e)
    {
        string name = EdName.Text.Trim();
        if (name.Length == 0) { Msg("名称不能为空"); return; }

        // WPF 控件只能在 UI 线程读：所有输入先取成局部值，再丢线程池发请求。
        // 之前这些字段是在 Task.Run 的 lambda 里读的，线程池线程访问 TextBox.Text 会抛
        // InvalidOperationException（"调用线程无法访问此对象"），async void 里没人接，
        // 结果就是点「保存」完全没反应、弹层不关也不落库。
        string group = _groupCur;
        string account = EdAccount.Text.Trim();
        string password = EdPwd.Text;
        string secondPwd = EdSecond.Text;
        string job = EdJob.Text.Trim();
        string mount = EdMount.Text.Trim();
        string farmSpot = EdFarm.Text.Trim();
        string note = EdNote.Text.Trim();
        string origName = _origName;
        string origGroup = _origGroup;

        string resp;
        try
        {
            resp = await Task.Run(() => Api.PostJson("/api/accounts/save", new
            {
                group, name, account, password, secondPwd,
                job, mount, farmSpot, note, origName, origGroup,
            }));
        }
        catch (Exception ex) { Msg("保存失败：" + ex.Message); return; }

        // 没拿到后端响应就别假装成功，弹层留着让用户重试
        if (!Api.OkOf(resp)) { Msg("保存失败：后端无响应"); return; }

        Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : "已保存");
        EditorOverlay.Visibility = Visibility.Collapsed;
        LoadGroups();
        LoadAccounts();
    }

    // ==================== 导入 / 导出 ====================

    async void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出账号为 Excel",
            FileName = $"nkhub-accounts-{DateTime.Now:yyyyMMdd}.xlsx",
            Filter = "Excel 工作簿|*.xlsx",
        };
        if (dlg.ShowDialog() != true) return;

        var bytes = await Task.Run(() => Api.GetBytes("/api/accounts/export.xlsx"));
        if (bytes.Length == 0) { Msg("导出失败（后端无响应）"); return; }
        await Task.Run(() => File.WriteAllBytes(dlg.FileName, bytes));
        Msg("已导出：" + Path.GetFileName(dlg.FileName));
    }

    async void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择账号 Excel",
            Filter = "Excel 工作簿|*.xlsx;*.xlsm",
        };
        if (dlg.ShowDialog() != true) return;

        byte[] raw;
        try { raw = File.ReadAllBytes(dlg.FileName); }
        catch (Exception ex) { Msg("读取文件失败：" + ex.Message); return; }

        string preview = await Task.Run(() => Api.PostJson("/api/accounts/import.preview",
            new { data = "data:application/octet-stream;base64," + Convert.ToBase64String(raw) }));
        if (!Api.OkOf(preview))
        {
            Msg(Api.MessageOf(preview) is { Length: > 0 } pm ? pm : "解析失败");
            return;
        }

        int count = 0;
        string accountsJson = "[]";
        string groupsText = "";
        try
        {
            using var doc = JsonDocument.Parse(preview);
            var r = doc.RootElement;
            if (r.TryGetProperty("count", out var c) && c.TryGetInt32(out var n)) count = n;
            if (r.TryGetProperty("accounts", out var acc)) accountsJson = acc.GetRawText();
            if (r.TryGetProperty("groups", out var gs) && gs.ValueKind == JsonValueKind.Array)
                groupsText = string.Join("、", gs.EnumerateArray()
                    .Select(g => Str(g, "name") + " " + Long(g, "count")));
        }
        catch { }

        if (count == 0) { Msg("文件里没有可用账号"); return; }

        var confirm = MessageBox.Show(Window.GetWindow(this)!,
            $"解析到 {count} 个账号\n分组：{groupsText}\n\n点「确定」追加导入（不会删除已有账号）",
            "确认导入", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK) return;

        string body = "{\"mode\":\"append\",\"accounts\":" + accountsJson + "}";
        var resp = await Task.Run(() => Api.Post("/api/accounts/import.commit", body));
        Msg(Api.MessageOf(resp) is { Length: > 0 } cm ? cm : "已导入");
        LoadGroups();
        LoadAccounts();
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
