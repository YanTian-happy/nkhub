using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NkHubNative.Views;

// ==================== 常用词组 ====================

/// <summary>常用词组（/api/phrases 读写，点一下复制）。</summary>
public sealed class PhrasesTool : UserControl, BoxTool
{
    readonly List<string> _items = new();
    readonly StackPanel _list = new();
    readonly TextBox _input;

    public PhrasesTool()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _input = new TextBox
        {
            Style = (Style)Application.Current.FindResource("SearchBox"),
            Height = 34,
        };
        _input.KeyDown += (_, e) => { if (e.Key == Key.Enter) Add(); };
        // 输入框原来是一片空白，没有任何提示；加一层占位文字，有内容就收起
        var inputWrap = new Grid();
        var inputHint = new TextBlock
        {
            Text = "输入要存的句子，回车添加",
            FontSize = 12,
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        _input.TextChanged += (_, _) => inputHint.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        inputWrap.Children.Add(_input);
        inputWrap.Children.Add(inputHint);
        Grid.SetColumn(inputWrap, 0);
        top.Children.Add(inputWrap);

        var add = new Button
        {
            Content = "添加",
            Style = (Style)Application.Current.FindResource("MiniButtonPrimary"),
            Margin = new Thickness(8, 0, 0, 0),
            Height = 34,
        };
        add.Click += (_, _) => Add();
        Grid.SetColumn(add, 1);
        top.Children.Add(add);

        var scroll = new ScrollViewer { Style = (Style)Application.Current.FindResource("NkScrollViewer"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Content = _list;

        Grid.SetRow(top, 0);
        Grid.SetRow(scroll, 1);
        root.Children.Add(top);
        root.Children.Add(scroll);
        Content = root;
    }

    public void OnOpen() => _ = LoadAsync();

    async Task LoadAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get("/api/phrases")); }
        catch (Exception ex) { Diag.Warn("词组取数失败: " + ex.Message); return; }
        _items.Clear();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var x in doc.RootElement.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String) _items.Add(x.GetString() ?? "");
        }
        catch (Exception ex) { Diag.Warn("词组解析失败: " + ex.Message); }
        Render();
    }

    void Render()
    {
        _list.Children.Clear();
        if (_items.Count == 0)
        {
            _list.Children.Add(Muted("还没有词组，上面输入一句常用的，回车存起来。"));
            return;
        }

        foreach (var text in _items)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 词组本身就是按钮：点文字直接复制（原来要点右侧的「复制」按钮，多一步）
            var hit = new Border
            {
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 3, 5, 3),
                ToolTip = "点击复制",
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            hit.MouseEnter += (_, _) => hit.Background = (Brush)Application.Current.FindResource("NkHoverBrush");
            hit.MouseLeave += (_, _) => hit.Background = Brushes.Transparent;
            hit.MouseLeftButtonDown += (_, _) => CopyAsync(text);
            Grid.SetColumn(hit, 0);
            row.Children.Add(hit);

            var del = new Button
            {
                Content = "✕",
                Style = (Style)Application.Current.FindResource("InlineClearButton"),
                Margin = new Thickness(6, 0, 0, 0),
            };
            del.Click += (_, _) => { _items.Remove(text); Save(); };
            Grid.SetColumn(del, 1);
            row.Children.Add(del);

            _list.Children.Add(row);
        }
    }

    void Add()
    {
        string text = _input.Text.Trim();
        if (text.Length == 0) return;
        if (!_items.Contains(text)) _items.Add(text);
        _input.Text = "";
        Save();
    }

    void Save()
    {
        Render();
        var list = _items.ToList();
        _ = Task.Run(() => Api.PostJson("/api/phrases/save", new { list }));
    }

    // 剪贴板重试循环会阻塞调用线程（最坏 880ms），必须走独立 STA 线程，
    // 否则点「复制」界面就"卡住一会"。
    async void CopyAsync(string text)
    {
        if (await NkHubNative.Clip.TrySetTextAsync(text)) Msg("已复制");
        else Msg("复制失败：剪贴板被占用，再点一次试试");
    }

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    internal static TextBlock Muted(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
        Margin = new Thickness(2, 8, 0, 0),
        TextWrapping = TextWrapping.Wrap,
    };
}

// ==================== 玩家村庄查询 ====================

/// <summary>一行村庄贡献。</summary>
public sealed class VillageRow
{
    public string Rank { get; init; } = "-";
    public string Name { get; init; } = "";
    public string World { get; init; } = "-";
    public string Position { get; init; } = "";
    public string Contribution { get; init; } = "0";
}

/// <summary>玩家村庄查询（/api/village）。</summary>
public sealed class VillageTool : UserControl, BoxTool
{
    readonly TextBox _uid;
    readonly StackPanel _zones = new();
    readonly TextBlock _state;
    readonly StackPanel _rows = new();
    int _zoneId;

    public VillageTool()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(new TextBlock
        {
            Text = "UID",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        _uid = new TextBox
        {
            Style = (Style)Application.Current.FindResource("SearchBox"),
            Width = 200,
            Height = 32,
        };
        _uid.KeyDown += (_, e) => { if (e.Key == Key.Enter) Query(); };
        top.Children.Add(_uid);

        var btn = new Button
        {
            Content = "查询",
            Style = (Style)Application.Current.FindResource("MiniButtonPrimary"),
            Margin = new Thickness(8, 0, 8, 0),
        };
        btn.Click += (_, _) => Query();
        top.Children.Add(btn);

        _state = new TextBlock
        {
            Text = "填 UID 回车或点查询",
            FontSize = 11,
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        top.Children.Add(_state);

        _zones.Orientation = Orientation.Horizontal;
        _zones.Margin = new Thickness(0, 0, 0, 8);
        // 一排 nkg1…nkg12 原来没有任何标签，看不出是区服
        var zoneRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        zoneRow.Children.Add(new TextBlock
        {
            Text = "区服",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        zoneRow.Children.Add(_zones);

        var header = BuildRow(new[] { "排名", "村庄", "世界", "坐标", "贡献值" }, null, true);

        var scroll = new ScrollViewer { Style = (Style)Application.Current.FindResource("NkScrollViewer"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Content = _rows;
        _rows.Children.Add(new TextBlock
        {
            Text = "输入 UID 和区服后查询",
            FontSize = 13,
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            Margin = new Thickness(0, 16, 0, 0),
        });

        Grid.SetRow(top, 0);
        Grid.SetRow(zoneRow, 1);
        Grid.SetRow(header, 2);
        Grid.SetRow(scroll, 3);
        root.Children.Add(top);
        root.Children.Add(zoneRow);
        root.Children.Add(header);
        root.Children.Add(scroll);
        Content = root;
    }

    static FrameworkElement BuildRow(string[] cells, VillageRow? row, bool header = false)
    {
        var grid = new Grid { Margin = new Thickness(0, header ? 0 : 4, 0, header ? 0 : 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });

        for (int i = 0; i < cells.Length; i++)
        {
            var tb = new TextBlock
            {
                Text = cells[i],
                FontSize = header ? 11 : 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (header || i is 0 or 2 or 4)
            {
                tb.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
                tb.Foreground = (Brush)Application.Current.FindResource("Text3Brush");
            }
            if (!header && i is 1) tb.FontSize = 13;
            if (i is 3 or 4) tb.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(tb, i);
            grid.Children.Add(tb);
        }

        if (header)
        {
            var border = new Border
            {
                BorderBrush = (Brush)Application.Current.FindResource("RuleBrush"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = grid,
            };
            border.Height = 28;
            return border;
        }
        return grid;
    }

    public void OnOpen() => _ = LoadZonesAsync();

    async Task LoadZonesAsync()
    {
        if (_zones.Children.Count > 0) return;
        string json;
        try { json = await Task.Run(() => Api.Get("/api/servers/status")); }
        catch (Exception ex) { Diag.Warn("区服列表取数失败: " + ex.Message); return; }
        var list = new List<(int id, string name)>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            if (doc.RootElement.TryGetProperty("rows", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var s in arr.EnumerateArray())
                {
                    int id = Int(s, "zoneId");
                    string name = Str(s, "name");
                    if (id > 0 && name.Length > 0) list.Add((id, name));
                }
        }
        catch (Exception ex) { Diag.Warn("区服列表解析失败: " + ex.Message); }

        if (list.Count == 0)
            for (int i = 1; i <= 12; i++) list.Add((i, "nkg" + i));

        foreach (var (id, name) in list)
        {
            var rb = new RadioButton
            {
                Content = name,
                Tag = id,
                GroupName = "vlzone",
                Style = (Style)Application.Current.FindResource("SegButton"),
                IsChecked = _zoneId == id,
                Margin = new Thickness(0, 0, 6, 6),
            };
            rb.Checked += (s, _) => { if (s is RadioButton r && r.Tag is int z) _zoneId = z; };
            _zones.Children.Add(rb);
        }
        if (_zoneId == 0) _zoneId = list[0].id;
    }

    async void Query()
    {
        string uid = _uid.Text.Trim();
        if (uid.Length == 0) { _state.Text = "先填 UID"; return; }
        if (_zoneId == 0) { _state.Text = "先选区服"; return; }

        _state.Text = "查询中…";
        string json;
        try { json = await Task.Run(() => Api.Get($"/api/village?uid={Uri.EscapeDataString(uid)}&zone={_zoneId}")); }
        catch (Exception ex) { _state.Text = "取数失败：" + ex.Message; return; }
        if (string.IsNullOrEmpty(json)) { _state.Text = "后端无响应"; return; }

        var rows = new List<VillageRow>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!(r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True))
            {
                _state.Text = Str(r, "message") is { Length: > 0 } m ? m : "查询失败";
                ShowRows(rows, _state.Text);
                return;
            }
            if (r.TryGetProperty("rows", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var x in arr.EnumerateArray())
                {
                    rows.Add(new VillageRow
                    {
                        Rank = x.TryGetProperty("rank", out var rk) ? rk.GetRawText() : "-",
                        Name = Str(x, "name"),
                        World = x.TryGetProperty("worldid", out var w) ? w.GetRawText() : "-",
                        Position = Str(x, "position"),
                        Contribution = x.TryGetProperty("contribution", out var c) ? c.GetRawText() : "0",
                    });
                }
        }
        catch (Exception ex) { _state.Text = "解析失败：" + ex.Message; }

        ShowRows(rows, rows.Count == 0 ? "该玩家在这个区服没有村庄贡献记录" : "");
        _state.Text = rows.Count > 0 ? $"{rows.Count} 条 · UID {uid}" : "没查到";
    }

    void ShowRows(List<VillageRow> rows, string emptyText)
    {
        _rows.Children.Clear();
        if (rows.Count == 0)
        {
            _rows.Children.Add(new TextBlock
            {
                Text = emptyText,
                FontSize = 13,
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                Margin = new Thickness(0, 16, 0, 0),
            });
            return;
        }

        foreach (var row in rows)
            _rows.Children.Add(BuildRow(new[]
            {
                row.Rank, row.Name, row.World, row.Position, row.Contribution,
            }, row));
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
}
