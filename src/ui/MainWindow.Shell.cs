using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace NkHubNative;

/// <summary>命令面板的一条结果。</summary>
public sealed class PaletteItem
{
    public string Kind { get; init; } = "";
    public string Title { get; init; } = "";
    public string Sub { get; init; } = "";
    public Action Run { get; init; } = () => { };
}

/// <summary>
/// 主窗口的壳层功能：命令面板（Ctrl+K）、更多菜单、信息弹层、重新加载页面。
/// </summary>
public partial class MainWindow
{
    readonly DispatcherTimer _paletteDebounce = new() { Interval = TimeSpan.FromMilliseconds(260) };
    List<PaletteItem> _palette = new();
    bool _paletteReady;

    // ==================== 命令面板 ====================

    void EnsurePalette()
    {
        if (_paletteReady) return;
        _paletteReady = true;
        PaletteInput.TextChanged += (_, _) =>
        {
            _paletteDebounce.Stop();
            _paletteDebounce.Start();
        };
        _paletteDebounce.Tick += (_, _) => { _paletteDebounce.Stop(); BuildPalette(PaletteInput.Text.Trim()); };
        PaletteInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { TogglePalette(false); e.Handled = true; }
            else if (e.Key == Key.Enter) { RunPalette(PaletteList.SelectedItem as PaletteItem ?? _palette.FirstOrDefault()); e.Handled = true; }
            else if (e.Key == Key.Down && _palette.Count > 0)
            {
                PaletteList.SelectedIndex = Math.Min(_palette.Count - 1, PaletteList.SelectedIndex + 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                PaletteList.SelectedIndex = Math.Max(0, PaletteList.SelectedIndex - 1);
                e.Handled = true;
            }
        };
        PaletteList.MouseLeftButtonUp += (_, _) =>
            RunPalette(PaletteList.SelectedItem as PaletteItem);
    }

    void TogglePalette(bool? show = null)
    {
        EnsurePalette();
        bool open = show ?? PaletteOverlay.Visibility != Visibility.Visible;
        MoreOverlay.Visibility = Visibility.Collapsed;
        if (!open) { PaletteOverlay.Visibility = Visibility.Collapsed; return; }

        PaletteOverlay.Visibility = Visibility.Visible;
        // 弹层出场淡入 160ms；关闭不加动画——桌面用户点 ✕ 时期望"立刻没了"，
        // 这点和 Web 的"关闭也要过渡"直觉相反。
        Motion.FadeIn(PaletteOverlay, Motion.Overlay);
        PaletteInput.Text = "";
        PaletteInput.Focus();
        BuildPalette("");
    }

    void BuildPalette(string q)
    {
        var list = new List<PaletteItem>();

        foreach (var page in PageRegistry.All)
        {
            if (q.Length > 0 && page.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                page.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
            list.Add(new PaletteItem
            {
                Kind = "页面",
                Title = page.Title,
                Sub = "id = " + page.Id,
                Run = () => GoPage(page.Id),
            });
        }

        if (q.Length > 0 && Api.Online)
        {
            var json = Api.Get($"/api/item/search?q={Uri.EscapeDataString(q)}&limit=12");
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
                foreach (var it in doc.RootElement.EnumerateArray())
                {
                    string name = it.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() ?? "" : "";
                    string coord = it.TryGetProperty("coord", out var co) && co.ValueKind == JsonValueKind.String
                        ? co.GetString() ?? "" : "";
                    string label = it.TryGetProperty("chestLabel", out var lb) && lb.ValueKind == JsonValueKind.String
                        ? lb.GetString() ?? "" : "";
                    if (name.Length == 0) continue;
                    list.Add(new PaletteItem
                    {
                        Kind = "物品",
                        Title = name,
                        Sub = (label.Length > 0 ? label + " · " : "") + coord,
                        Run = () =>
                        {
                            GoPage("chests");
                            (Host.Content as Views.ChestsView)?.SearchFor(name);
                        },
                    });
                }
            }
            catch (Exception ex) { Diag.Warn("命令面板物品搜索失败: " + ex.Message); }
        }

        _palette = list;
        PaletteList.ItemsSource = list;
        if (list.Count > 0) PaletteList.SelectedIndex = 0;
    }

    void RunPalette(PaletteItem? item)
    {
        if (item == null) return;
        TogglePalette(false);
        try { item.Run(); }
        catch (Exception ex) { Toast("执行失败：" + ex.Message); }
    }

    void PaletteList_Click(object sender, MouseButtonEventArgs e) =>
        RunPalette(PaletteList.SelectedItem as PaletteItem);

    // ==================== 更多菜单 ====================

    void ToggleMore()
    {
        bool open = MoreOverlay.Visibility != Visibility.Visible;
        PaletteOverlay.Visibility = Visibility.Collapsed;
        if (!open) { MoreOverlay.Visibility = Visibility.Collapsed; return; }

        BuildMoreMenu();
        MoreOverlay.Visibility = Visibility.Visible;
        Motion.FadeIn(MoreOverlay, Motion.Overlay);
    }

    void BuildMoreMenu()
    {
        MoreList.Children.Clear();

        AddMoreGroup("数据");
        AddMoreItem("刷新物品名", "快 · 不扫内存", () => PostRefreshItems(false));
        AddMoreItem("完整重建字典", "慢 · 扫内存", () => PostRefreshItems(true));
        AddMoreItem("从数据表重建名字库", "重读名字", MoreRebuildNames);
        AddMoreItem("导出物品排行 CSV", "存到文件", MoreExportRankCsv);

        AddMoreGroup("工具");
        AddMoreItem("环境检测", "状态 + 诊断", MoreEnvCheck);
        AddMoreItem("插件管理", "原生版没有插件体系", null);
        AddMoreItem("数据目录", DataDir, OpenDataDir);

        AddMoreGroup("界面");
        AddMoreItem("重新加载界面", "重建当前页", ReloadCurrentPage);
        AddMoreItem("宝石高亮", "词条配色", () => BtnGemHi_Click(this, new RoutedEventArgs()));

        AddMoreGroup("帮助");
        AddMoreItem("启动公告", "最近一条", ShowAnnounce);
        AddMoreItem("使用说明", "逐页说明", ShowHelp);
        AddMoreItem("开发者信息", "版本与环境", ShowDevInfo);
        AddMoreItem("关于奶块中枢", "版本与后端信息", ShowAbout);
    }

    static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NkHub", "data");

    void AddMoreGroup(string title)
    {
        MoreList.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 10,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("NkMonoFont"),
            Foreground = (System.Windows.Media.Brush)FindResource("NkNeonBrush"),
            Margin = new Thickness(10, 8, 0, 4),
        });
    }

    void AddMoreItem(string title, string tail, Action? action)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = title,
            FontSize = 12.5,
            Foreground = (System.Windows.Media.Brush)FindResource("NkTextBrush"),
        });
        if (tail.Length > 0)
            sp.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = tail,
                FontSize = 10,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 150,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (System.Windows.Media.Brush)FindResource("NkText3Brush"),
            });

        var btn = new Button
        {
            Content = sp,
            Style = (Style)FindResource("NkBtnGhost"),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 2),
            Padding = new Thickness(10, 6, 10, 6),
            Cursor = action == null ? Cursors.Arrow : Cursors.Hand,
            Opacity = action == null ? 0.55 : 1,
        };
        btn.Click += (_, _) =>
        {
            MoreOverlay.Visibility = Visibility.Collapsed;
            if (action == null) { Toast(title + "：还没移植"); return; }
            try { action(); } catch (Exception ex) { Toast("失败：" + ex.Message); }
        };
        MoreList.Children.Add(btn);
    }

    void PostRefreshItems(bool full)
    {
        var resp = Api.PostJson("/api/items/refresh", new { full });
        Toast(Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "已刷新" : "刷新失败"));
    }

    void OpenDataDir()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", DataDir) { UseShellExecute = true });
        }
        catch (Exception ex) { Toast("打不开目录：" + ex.Message); }
    }

    void ReloadCurrentPage()
    {
        if (string.IsNullOrEmpty(_current)) return;
        _views.Remove(_current);
        var id = _current;
        _current = "";
        SelectPage(id);
        Toast("已重新加载");
    }

    void ShowAbout()
    {
        InfoTitle.Text = "关于奶块中枢";
        InfoBody.Text =
            $"原生界面 v{typeof(App).Assembly.GetName().Version?.ToString(3)}\n" +
            $"后端：{(Api.Online ? "已连接 127.0.0.1:" + Api.Port : "未连接")}\n" +
            $"实时通道：{(Sse.Connected ? "已连接" : "未连接")}\n" +
            $"数据目录：{DataDir}\n\n" +
            "界面按旧版 ui/src 源码逐一移植（方案 D 风格）；原生壳不依赖 WebView2。";
        InfoOverlay.Visibility = Visibility.Visible;
        Motion.FadeIn(InfoOverlay, Motion.Overlay);
    }

    void InfoClose_Click(object sender, RoutedEventArgs e) => InfoOverlay.Visibility = Visibility.Collapsed;

    // ==================== 键盘 ====================

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            TogglePalette();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (PaletteOverlay.Visibility == Visibility.Visible) { TogglePalette(false); e.Handled = true; }
            else if (MoreOverlay.Visibility == Visibility.Visible) { MoreOverlay.Visibility = Visibility.Collapsed; e.Handled = true; }
            else if (InfoOverlay.Visibility == Visibility.Visible) { InfoOverlay.Visibility = Visibility.Collapsed; e.Handled = true; }
            else if (GemHiOverlay.Visibility == Visibility.Visible) { GemHiOverlay.Visibility = Visibility.Collapsed; e.Handled = true; }
        }
    }
}
