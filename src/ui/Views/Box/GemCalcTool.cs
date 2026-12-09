using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>
/// 宝石点数计算（对齐 0.30.2 的 tool-gemcalc / 90-gemcalc.js）：
/// 行 = 部位孔位，列 = 宝石；每格填该孔位这颗宝石提供的点数；下方是目标与差值。
/// </summary>
public sealed class GemCalcTool : UserControl, BoxTool
{
    sealed class Part
    {
        public string Name = "";
        public int Sockets = 1;
        public int Min = 1;
        public int Max = 3;
        public bool Fix;
    }

    static readonly string[] DefaultCols = { "穿刺", "扩散", "突刺", "瞄准", "灼热", "会心", "触须" };
    static readonly (string name, int sockets)[] DefaultParts =
    {
        ("副手", 2), ("主手", 3), ("头", 2), ("胸", 3), ("裤", 3), ("鞋", 2), ("指环", 3),
    };

    readonly List<Part> _parts = new();
    readonly List<string> _cols = new();
    readonly Dictionary<string, int> _targets = new();
    readonly Dictionary<(string part, int idx, string gem), int> _slots = new();

    readonly TextBlock _stSockets = Num("0"), _stUsed = Num("0"), _stTotal = Num("0"), _stNeed = Num("0");
    readonly Grid _table = new() { Background = (Brush)Application.Current.FindResource("NkCardBrush") };
    int _pickerCol = -1;

    readonly List<string> _gemNames = new();

    public GemCalcTool()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 统计条
        var stats = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        string[] labels = { "装备总孔位", "已装宝石", "宝石总点数", "距目标还差" };
        TextBlock[] values = { _stSockets, _stUsed, _stTotal, _stNeed };
        for (int i = 0; i < 4; i++)
        {
            stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (i < 3) stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });

            var sp = new StackPanel();
            sp.Children.Add(values[i]);
            sp.Children.Add(new TextBlock
            {
                Text = labels[i], FontSize = 11,
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                Margin = new Thickness(0, 2, 0, 0),
            });
            var border = new Border
            {
                BorderBrush = (Brush)Application.Current.FindResource("RuleBrush"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 0, 0, 14),
                Child = sp,
            };
            Grid.SetColumn(border, i * 2);
            stats.Children.Add(border);
        }

        // 工具条
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(new TextBlock
        {
            Text = "宝石点数面板", FontSize = 17, FontWeight = FontWeights.Black,
            FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        bar.Children.Add(new TextBlock
        {
            Text = "行 = 装备孔位，列 = 宝石，填该孔位宝石提供的点数",
            FontSize = 11, FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        });
        var spacer = new Border { Width = 20 };
        bar.Children.Add(spacer);
        bar.Children.Add(SmallBtn("清空点数", Reset_Click));
        bar.Children.Add(SmallBtn("导出 CSV", Export_Click, 6));
        bar.Children.Add(SmallBtn("保存配置", Save_Click, 6, primary: true));

        // 表格
        var scroll = new ScrollViewer
        { Style = (Style)Application.Current.FindResource("NkScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _table,
        };



        Grid.SetRow(stats, 0);
        Grid.SetRow(bar, 1);
        Grid.SetRow(scroll, 2);
        root.Children.Add(stats);
        root.Children.Add(bar);
        root.Children.Add(scroll);
        Content = root;
    }

    static TextBlock Num(string text) => new()
    {
        Text = text,
        FontSize = 28,
        FontWeight = FontWeights.Black,
        FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
    };

    static Button SmallBtn(string text, RoutedEventHandler click, double marginLeft = 0, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(primary ? "MiniButtonPrimary" : "MiniButton"),
            Margin = new Thickness(marginLeft, 0, 0, 0),
        };
        b.Click += click;
        return b;
    }

    // ==================== 数据 ====================

    public void OnOpen() => _ = OpenAsync();

    // 打开工具时取数统一异步：同步 HTTP 占 UI 线程会让人点一下工具卡就"顿一下"
    async Task OpenAsync()
    {
        await Api.ProbeAsync();
        await LoadAsync();
        await LoadGemNamesAsync();
    }

    void Load() => _ = LoadAsync();

    async Task LoadAsync()
    {
        ResetToDefault();
        string json;
        try { json = await Task.Run(() => Api.Get("/api/gem/calc")); }
        catch (Exception ex) { Diag.Warn("宝石点数取数失败: " + ex.Message); return; }
        if (!string.IsNullOrEmpty(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                if (r.TryGetProperty("cols", out var cols) && cols.ValueKind == JsonValueKind.Array)
                {
                    _cols.Clear();
                    foreach (var c in cols.EnumerateArray())
                        if (c.ValueKind == JsonValueKind.String) _cols.Add(c.GetString() ?? "");
                }
                if (r.TryGetProperty("targets", out var tg) && tg.ValueKind == JsonValueKind.Object)
                    foreach (var p in tg.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.Number) _targets[p.Name] = p.Value.GetInt32();

                if (r.TryGetProperty("parts", out var ps) && ps.ValueKind == JsonValueKind.Array)
                {
                    _parts.Clear();
                    foreach (var p in ps.EnumerateArray())
                    {
                        var part = new Part { Name = Str(p, "name"), Sockets = Int(p, "sockets") };
                        ApplyRule(part);
                        _parts.Add(part);
                    }
                }
                if (r.TryGetProperty("slots", out var sl) && sl.ValueKind == JsonValueKind.Array)
                    foreach (var s in sl.EnumerateArray())
                    {
                        string part = Str(s, "part"), gem = Str(s, "gem");
                        int idx = Int(s, "idx"), points = Int(s, "points");
                        if (part.Length > 0 && gem.Length > 0) _slots[(part, idx, gem)] = points;
                    }
            }
            catch (Exception ex) { Diag.Warn("宝石点数解析失败: " + ex.Message); }
        }
        EnsureConfig();
        Render();
    }

    void LoadGemNames() => _ = LoadGemNamesAsync();

    async Task LoadGemNamesAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get("/api/gem/effects")); }
        catch (Exception ex) { Diag.Warn("宝石词条取数失败: " + ex.Message); return; }
        _gemNames.Clear();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var g in doc.RootElement.EnumerateArray())
                {
                    string name = g.ValueKind == JsonValueKind.String ? g.GetString() ?? "" : Str(g, "name");
                    if (name.Length > 0 && !_gemNames.Contains(name)) _gemNames.Add(name);
                }
        }
        catch (Exception ex) { Diag.Warn("宝石词条解析失败: " + ex.Message); }
        if (_gemNames.Count == 0) _gemNames.AddRange(DefaultCols);
    }

    void ResetToDefault()
    {
        _cols.Clear();
        _cols.AddRange(DefaultCols);
        _targets.Clear();
        foreach (var c in _cols) _targets[c] = 30;
        _parts.Clear();
        foreach (var (name, sockets) in DefaultParts)
        {
            var p = new Part { Name = name, Sockets = sockets };
            ApplyRule(p);
            _parts.Add(p);
        }
        _slots.Clear();
    }

    void EnsureConfig()
    {
        if (_cols.Count == 0) _cols.AddRange(DefaultCols);
        foreach (var c in _cols) if (!_targets.ContainsKey(c)) _targets[c] = 30;
        if (_parts.Count == 0)
            foreach (var (name, sockets) in DefaultParts)
            {
                var p = new Part { Name = name, Sockets = sockets };
                ApplyRule(p);
                _parts.Add(p);
            }
        foreach (var p in _parts) ApplyRule(p);
    }

    static void ApplyRule(Part p)
    {
        if (p.Name is "胸" or "裤") { p.Fix = true; p.Min = p.Max = p.Sockets = 3; }
        else if (p.Name is "头" or "鞋") { p.Fix = true; p.Min = p.Max = p.Sockets = 2; }
        else
        {
            p.Fix = false;
            p.Min = 1; p.Max = 3;
            p.Sockets = Math.Clamp(p.Sockets <= 0 ? 1 : p.Sockets, 1, 3);
        }
    }

    // ==================== 渲染 ====================

    void Render()
    {
        _table.Children.Clear();
        _table.ColumnDefinitions.Clear();
        _table.RowDefinitions.Clear();

        int cols = _cols.Count;
        _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        for (int i = 0; i < cols; i++) _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });

        int row = 0;
        AddRow();

        // 表头
        AddCell(Head("部位"), 0, row, 1, 1, tint: true);
        for (int i = 0; i < cols; i++)
        {
            int idx = i;
            var colBrush = GemHighlight.BrushOf(_cols[i]);
            var btn = new Button
            {
                Content = _cols[i] + " ▾",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(0),
            };
            if (colBrush != null) btn.Foreground = colBrush;
            btn.Click += (_, _) => OpenColPicker(idx);
            AddCell(btn, i + 1, row, 1, 1, tint: true);
        }
        AddCell(Head("总值"), cols + 1, row, 1, 1, tint: true);
        AddCell(Head("孔位"), cols + 2, row, 1, 1, tint: true);
        row++;

        // 目标行
        AddRow();
        AddCell(Text("目标", 12, muted: true), 0, row);
        for (int i = 0; i < cols; i++)
        {
            string col = _cols[i];
            var tb = NumberBox(_targets.TryGetValue(col, out var t) ? t.ToString() : "0");
            tb.LostFocus += (_, _) => { _targets[col] = ParseInt(tb.Text); RenderSummary(); };
            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) { RenderSummary(); } };
            AddCell(tb, i + 1, row, bg: GemHighlight.TintOf(col, 0x14) ?? Theme.Brush("NkSep"));
        }
        AddCell(Text("0", 12, mono: true, name: "TargetSum"), cols + 1, row);
        AddCell(Text("", 12), cols + 2, row);
        row++;

        // 主体
        for (int pi = 0; pi < _parts.Count; pi++)
        {
            var part = _parts[pi];
            if (part.Sockets <= 0) continue;
            if (pi > 0) { AddRow(); row++; }

            for (int i = 0; i < part.Sockets; i++)
            {
                AddRow();
                if (i == 0)
                {
                    var nameSp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    nameSp.Children.Add(new TextBlock { Text = part.Name, FontSize = 13, FontWeight = FontWeights.Bold });
                    nameSp.Children.Add(new TextBlock
                    {
                        Text = part.Fix ? "固定 " + part.Sockets : part.Sockets + "/" + part.Max,
                        FontSize = 10,
                        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                        Margin = new Thickness(0, 2, 0, 0),
                    });
                    AddCell(nameSp, 0, row, part.Sockets, 1, tint: true);
                }

                int socketIdx = i;
                for (int ci = 0; ci < cols; ci++)
                {
                    string col = _cols[ci];
                    int val = _slots.TryGetValue((part.Name, socketIdx, col), out var v) ? v : 0;
                    var tb = NumberBox(val == 0 ? "" : val.ToString());
                    tb.LostFocus += (_, _) =>
                    {
                        int n = ParseInt(tb.Text);
                        if (n <= 0) _slots.Remove((part.Name, socketIdx, col));
                        else _slots[(part.Name, socketIdx, col)] = n;
                        tb.Text = n > 0 ? n.ToString() : "";
                        RenderSummary();
                    };
                    tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) Keyboard.ClearFocus(); };
                    AddCell(tb, ci + 1, row, bg: GemHighlight.TintOf(col, 0x10) ?? Theme.Brush("NkSep"));
                }

                int rowSum = _slots
                    .Where(kv => kv.Key.part == part.Name && kv.Key.idx == socketIdx)
                    .Sum(kv => kv.Value);
                AddCell(Text(rowSum > 0 ? rowSum.ToString() : "0", 12, mono: true), cols + 1, row);

                if (i == 0)
                {
                    if (part.Fix)
                    {
                        AddCell(Text("固定", 11, mono: true, muted: true), cols + 2, row, part.Sockets, 1, tint: true);
                    }
                    else
                    {
                        var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                        var minus = SmallBtn("-", (_, _) => ChangeSockets(part, -1), 0);
                        minus.Width = 24; minus.Padding = new Thickness(0); minus.FontSize = 14;
                        var plus = SmallBtn("+", (_, _) => ChangeSockets(part, 1), 4);
                        plus.Width = 24; plus.Padding = new Thickness(0); plus.FontSize = 14;
                        sp.Children.Add(minus);
                        sp.Children.Add(new TextBlock
                        {
                            Text = part.Sockets.ToString(),
                            FontSize = 12,
                            Margin = new Thickness(8, 0, 8, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                        sp.Children.Add(plus);
                        AddCell(sp, cols + 2, row, part.Sockets, 1, tint: true);
                    }
                }
                row++;
            }
        }

        // 综合 / 差值
        AddRow();
        AddCell(Text("综合", 12, muted: true), 0, row, tint: true);
        for (int i = 0; i < cols; i++) AddCell(Text("0", 12, mono: true, name: "Sum_" + _cols[i]), i + 1, row);
        AddCell(Text("0", 12, mono: true, name: "SumTotal"), cols + 1, row);
        AddCell(Text("", 12), cols + 2, row);
        row++;

        AddRow();
        AddCell(Text("差值", 12, muted: true), 0, row, tint: true);
        for (int i = 0; i < cols; i++) AddCell(Text("", 12, mono: true, name: "Diff_" + _cols[i]), i + 1, row);
        AddCell(Text("0", 12, mono: true, name: "DiffTotal"), cols + 1, row);
        AddCell(Text("", 12), cols + 2, row);

        RenderSummary();
    }

    void AddRow() => _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

    void AddCell(UIElement el, int col, int row, int rowSpan = 1, int colSpan = 1,
                 bool tint = false, Brush? bg = null)
    {
        var border = new Border
        {
            BorderBrush = Theme.Brush("NkSep2"),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(6, 5, 6, 5),
            Background = bg ?? (tint ? Theme.Brush("NkSep") : Brushes.Transparent),
            Child = el,
        };
        Grid.SetColumn(border, col);
        Grid.SetRow(border, row);
        Grid.SetRowSpan(border, rowSpan);
        Grid.SetColumnSpan(border, colSpan);
        _table.Children.Add(border);
    }

    static TextBlock Head(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
        VerticalAlignment = VerticalAlignment.Center,
    };

    static TextBlock Text(string text, double size, bool mono = false, bool muted = false, string? name = null) => new()
    {
        Text = text,
        FontSize = size,
        Name = name ?? "",
        FontFamily = (FontFamily)Application.Current.FindResource(mono ? "MonoFont" : "UiFont"),
        Foreground = muted
            ? (Brush)Application.Current.FindResource("Text3Brush")
            : (Brush)Application.Current.FindResource("InkBrush"),
        VerticalAlignment = VerticalAlignment.Center,
    };

    static TextBox NumberBox(string text) => new()
    {
        Text = text,
        Width = 88,
        Height = 26,
        FontSize = 12,
        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
        BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(6, 0, 6, 0),
        VerticalContentAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Right,
    };

    static SolidColorBrush Brush(string hex)
    {
        try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return Brushes.Transparent; }
    }

    // ==================== 汇总 ====================

    void RenderSummary()
    {
        int totalSockets = _parts.Sum(p => p.Sockets);
        int used = _slots.Count(kv => kv.Value > 0);
        int totalPoints = _slots.Values.Sum();

        int need = 0;
        int diffTotal = 0;
        for (int i = 0; i < _cols.Count; i++)
        {
            string col = _cols[i];
            int actual = _slots.Where(kv => kv.Key.gem == col).Sum(kv => kv.Value);
            int target = _targets.TryGetValue(col, out var t) ? t : 0;
            int diff = actual - target;
            int gap = Math.Max(0, target - actual);
            need += gap;
            diffTotal += diff;

            SetNamedText("Sum_" + col, actual.ToString());
            var diffTb = FindText("Diff_" + col);
            if (diffTb != null)
            {
                diffTb.Text = diff == 0 ? "0" : (diff > 0 ? "+" + diff : diff.ToString());
                diffTb.Foreground = diff >= 0
                    ? Brush("#7CB3FF")
                    : Brush("#F87171");
            }
        }

        int targetSum = _cols.Sum(c => _targets.TryGetValue(c, out var t) ? t : 0);
        SetNamedText("TargetSum", targetSum.ToString());
        SetNamedText("SumTotal", totalPoints.ToString());
        SetNamedText("DiffTotal", (diffTotal == 0 ? "0" : (diffTotal > 0 ? "+" + diffTotal : diffTotal.ToString())));

        _stSockets.Text = totalSockets.ToString();
        _stUsed.Text = used.ToString();
        _stTotal.Text = totalPoints.ToString();
        _stNeed.Text = need.ToString();
    }

    void SetNamedText(string name, string text)
    {
        if (FindText(name) is { } tb) tb.Text = text;
    }

    TextBlock? FindText(string name)
    {
        foreach (var child in _table.Children)
            if (child is Border b && b.Child is TextBlock tb && tb.Name == name) return tb;
        return null;
    }

    // ==================== 交互 ====================

    void ChangeSockets(Part part, int delta)
    {
        int next = Math.Clamp(part.Sockets + delta, part.Min, part.Max);
        if (next == part.Sockets) return;
        part.Sockets = next;
        foreach (var key in _slots.Keys.Where(k => k.part == part.Name && k.idx >= next).ToList())
            _slots.Remove(key);
        Render();
    }

    void OpenColPicker(int colIndex)
    {
        _pickerCol = colIndex;
        MainWindow.PickGem(name => ApplyColPick(name));
    }

    void ApplyColPick(string name)
    {
        int idx = _pickerCol;
        if (idx >= 0 && idx < _cols.Count)
        {
            string old = _cols[idx];
            if (old != name)
            {
                // 换列时把该列的点数带过去，目标沿用
                var moved = _slots.Where(kv => kv.Key.gem == old).ToList();
                foreach (var kv in moved) _slots.Remove(kv.Key);
                foreach (var kv in moved) _slots[(kv.Key.part, kv.Key.idx, name)] = kv.Value;
                _cols[idx] = name;
                if (!_targets.ContainsKey(name)) _targets[name] = _targets.TryGetValue(old, out var t) ? t : 30;
            }
        }
        Render();
    }
    void Reset_Click(object sender, RoutedEventArgs e)
    {
        _slots.Clear();
        Render();
        Msg("已清空点数");
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出宝石点数 CSV",
            FileName = "gem-calc.csv",
            Filter = "CSV|*.csv",
        };
        if (dlg.ShowDialog() != true) return;
        var bytes = Api.GetBytes("/api/gem/calc/csv");
        if (bytes.Length == 0) { Msg("导出失败（后端无响应）"); return; }
        System.IO.File.WriteAllBytes(dlg.FileName, bytes);
        Msg("已导出：" + System.IO.Path.GetFileName(dlg.FileName));
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var payload = new
        {
            targets = _targets,
            cols = _cols,
            parts = _parts.Select(p => new
            {
                name = p.Name, sockets = p.Sockets,
                minSockets = p.Min, maxSockets = p.Max,
            }).ToList(),
            slots = _slots.Select(kv => new
            {
                part = kv.Key.part, idx = kv.Key.idx, gem = kv.Key.gem, points = kv.Value,
            }).ToList(),
        };
        var resp = Api.PostJson("/api/gem/calc/save", payload);
        Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "已保存" : "保存失败"));
    }

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static int ParseInt(string s) =>
        int.TryParse(s.Trim(), out var v) ? Math.Max(0, v) : 0;

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
}