using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>镶嵌里的一条属性（名字 + 点数）。</summary>
public sealed class GiAttr
{
    public string Name { get; set; } = "";
    public int Points { get; set; }
}

/// <summary>一颗成品/垫子宝石（3 个属性位）。</summary>
public sealed class GiGem
{
    public List<GiAttr> Attributes { get; } = Enumerable.Range(0, 3).Select(_ => new GiAttr()).ToList();
    public int Total => Attributes.Where(a => a.Name.Length > 0).Sum(a => a.Points);
}

/// <summary>一个垫子的判定结果。</summary>
public sealed class GiVerdict
{
    public bool CanTake { get; init; }
    public int Percent { get; init; }
    public string Label { get; init; } = "";
    public string Reason { get; init; } = "";
    public int TotalPoints { get; init; }
}

/// <summary>
/// 装备镶嵌数据表（对齐 0.30.2 的 tool-geminlay / 90-inlay.js）：
/// 成品 1 颗 + 垫子若干，按「属性被成品包含 + 点数更小」判必吞，并按点数差估概率。
/// </summary>
public sealed class GemInlayTool : UserControl, BoxTool
{
    const int MaxPoints = 12;

    readonly GiGem _prod = new();
    readonly List<GiGem> _mats = new() { new GiGem(), new GiGem(), new GiGem() };
    int _swallow = -1;

    readonly TextBlock _stProdTotal = Num("0"), _stTop = Num("-"), _stBest = Num("-"), _stAvail = Num("0/3");
    readonly StackPanel _prodRows = new(), _swallowBtns = new(), _result = new();
    readonly Grid _matCards = new();   // 垫子卡等宽排布，列宽在 RenderMats 里按数量重建
    readonly List<string> _attrNames = new();

    // 属性选择器（全局宝石选择器：分组 + 高亮色）
    Action<string>? _pickerApply;



    public GemInlayTool()
    {
        _swallowBtns.Orientation = Orientation.Horizontal;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 统计
        var stats = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        string[] labels = { "成品总点数", "最优垫子", "最高概率", "可顶掉数量" };
        TextBlock[] vals = { _stProdTotal, _stTop, _stBest, _stAvail };
        for (int i = 0; i < 4; i++)
        {
            stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (i < 3) stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            var sp = new StackPanel();
            sp.Children.Add(vals[i]);
            sp.Children.Add(new TextBlock
            {
                Text = labels[i], FontSize = 11,
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                Margin = new Thickness(0, 2, 0, 0),
            });
            var b = new Border
            {
                BorderBrush = (Brush)Application.Current.FindResource("RuleBrush"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 0, 0, 14),
                Child = sp,
            };
            Grid.SetColumn(b, i * 2);
            stats.Children.Add(b);
        }

        var scroll = new ScrollViewer { Style = (Style)Application.Current.FindResource("NkScrollViewer"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var body = new StackPanel { Margin = new Thickness(0, 0, 8, 8) };

        // 成品
        var prodPanel = Panel("成品 · 待镶嵌", "目标宝石；可指定要吞并哪个垫子", out var prodRight);
        prodRight.Children.Add(SmallBtn("清空成品", (_, _) => { ResetGem(_prod); RenderAll(); }));
        prodRight.Children.Add(SmallBtn("保存", (_, _) => Save(), 6, primary: true));
        var prodBox = (StackPanel)prodPanel;
        prodBox.Children.Add(_prodRows);
        var swWrap = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 10) };
        swWrap.Children.Add(new TextBlock
        {
            Text = "吞并目标", FontSize = 11,
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
        });
        swWrap.Children.Add(_swallowBtns);
        prodBox.Children.Add(swWrap);
        body.Children.Add(prodPanel);

        // 垫子
        var matPanel = Panel("垫子 · 已镶嵌", "未打的孔可留空；颜色表示能否被成品顶掉", out var matRight);
        matRight.Children.Add(SmallBtn("＋ 加垫子", (_, _) => { _mats.Add(new GiGem()); RenderAll(); }));
        matRight.Children.Add(SmallBtn("清空垫子", (_, _) =>
        {
            _mats.Clear();
            _mats.AddRange(new[] { new GiGem(), new GiGem(), new GiGem() });
            _swallow = -1;
            RenderAll();
        }, 6));
        var matBox = (StackPanel)matPanel;
        // 原来这里是横向 ScrollViewer + 定宽 StackPanel：三张 300 宽的卡加起来超过视口，
        // 第三张被裁掉一半，还没有任何提示。改成等宽三列，跟着窗口缩放。
        matBox.Children.Add(_matCards);
        matBox.Children.Add(new TextBlock
        {
            Text = "可顶掉（必吞） / 概率偏低 / 不可顶掉 · 点击垫子标题可切换「吞并目标」",
            FontSize = 11, FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            Margin = new Thickness(0, 4, 0, 10),
        });
        body.Children.Add(matPanel);

        // 结论
        var resPanel = Panel("判定结论", "", out _);
        ((StackPanel)resPanel).Children.Add(_result);
        body.Children.Add(resPanel);

        // 规则
        var rulePanel = Panel("规则说明", "来源 nkwiki 宝石镶嵌计算器", out _);
        ((StackPanel)rulePanel).Children.Add(new TextBlock
        {
            Text = "· 成品与垫子各有 3 个属性位，每颗宝石最多 12 点。\n" +
                   "· 属性顺序与点数请与游戏内镶嵌界面保持一致。\n" +
                   "· 垫子可被顶掉需同时满足：① 垫子每个属性都被成品包含 ② 垫子总点数 < 成品总点数。\n" +
                   "· 全部垫子都不可顶掉时，说明没有必吞项，打宝石基本是随机上，不建议继续。",
            FontSize = 12,
            LineHeight = 22,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("Text2Brush"),
        });
        body.Children.Add(rulePanel);

        scroll.Content = body;


        Grid.SetRow(stats, 0);
        Grid.SetRow(scroll, 1);
        root.Children.Add(stats);
        root.Children.Add(scroll);
        Content = root;
        RenderAll();
    }

    static TextBlock Num(string text) => new()
    {
        Text = text, FontSize = 28, FontWeight = FontWeights.Black,
        FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
    };

    static Button SmallBtn(string text, RoutedEventHandler click, double left = 0, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(primary ? "MiniButtonPrimary" : "MiniButton"),
            Margin = new Thickness(left, 0, 0, 0),
        };
        b.Click += click;
        return b;
    }

    static StackPanel Panel(string title, string sub, out StackPanel right)
    {
        var root = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(new TextBlock
        {
            Text = title, FontSize = 17, FontWeight = FontWeights.Black,
            FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
        });
        if (sub.Length > 0)
            left.Children.Add(new TextBlock
            {
                Text = sub, FontSize = 11, Margin = new Thickness(10, 0, 0, 0),
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
        head.Children.Add(left);
        right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        head.Children.Add(right);
        root.Children.Add(head);
        root.Children.Add(new Border
        {
            BorderBrush = (Brush)Application.Current.FindResource("RuleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, 0, 0, 8),
        });
        return root;
    }

    // ==================== 数据 ====================

    public void OnOpen() => _ = OpenAsync();

    async Task OpenAsync()
    {
        await Api.ProbeAsync();
        await LoadAttrNamesAsync();
        await LoadAsync();
    }

    void LoadAttrNames() => _ = LoadAttrNamesAsync();

    async Task LoadAttrNamesAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get("/api/gem/effects")); }
        catch (Exception ex) { Diag.Warn("镶嵌属性取数失败: " + ex.Message); return; }
        _attrNames.Clear();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var g in doc.RootElement.EnumerateArray())
                {
                    string name = g.ValueKind == JsonValueKind.String ? g.GetString() ?? "" : Str(g, "name");
                    if (name.Length > 0 && !_attrNames.Contains(name)) _attrNames.Add(name);
                }
        }
        catch (Exception ex) { Diag.Warn("镶嵌属性解析失败: " + ex.Message); }
    }

    void Load() => _ = LoadAsync();

    async Task LoadAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get("/api/gem/inlay")); }
        catch (Exception ex) { Diag.Warn("镶嵌数据取数失败: " + ex.Message); return; }
        if (!string.IsNullOrEmpty(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                if (r.TryGetProperty("product", out var prod) && prod.ValueKind == JsonValueKind.Array)
                {
                    foreach (var g in prod.EnumerateArray()) { ReadGem(_prod, g); break; }
                }
                if (r.TryGetProperty("mats", out var mats) && mats.ValueKind == JsonValueKind.Array)
                {
                    _mats.Clear();
                    foreach (var g in mats.EnumerateArray())
                    {
                        var gem = new GiGem();
                        ReadGem(gem, g);
                        _mats.Add(gem);
                    }
                }
                if (r.TryGetProperty("swallow", out var sw) && sw.ValueKind == JsonValueKind.Number)
                    _swallow = sw.GetInt32();
            }
            catch (Exception ex) { Diag.Warn("镶嵌数据解析失败: " + ex.Message); }
        }
        if (_mats.Count == 0) _mats.AddRange(new[] { new GiGem(), new GiGem(), new GiGem() });
        RenderAll();
    }

    static void ReadGem(GiGem gem, JsonElement e)
    {
        if (!e.TryGetProperty("attributes", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        int i = 0;
        foreach (var a in arr.EnumerateArray())
        {
            if (i >= 3) break;
            gem.Attributes[i].Name = Str(a, "name");
            gem.Attributes[i].Points = Math.Clamp(Int(a, "points"), 0, MaxPoints);
            i++;
        }
    }

    static void ResetGem(GiGem gem)
    {
        foreach (var a in gem.Attributes) { a.Name = ""; a.Points = 0; }
    }

    // ==================== 判定 ====================

    static int ProdTotal(GiGem prod) => prod.Total;

    static GiVerdict Verdict(GiGem prod, GiGem mat)
    {
        var used = mat.Attributes.Where(a => a.Name.Length > 0).ToList();
        int totalPts = used.Sum(a => a.Points);
        var prodUsed = prod.Attributes.Where(a => a.Name.Length > 0).ToList();
        int prodTotal = prodUsed.Sum(a => a.Points);

        if (used.Count == 0)
            return new GiVerdict { Reason = "垫子还没填属性", TotalPoints = 0 };
        if (prodTotal == 0)
            return new GiVerdict { Reason = "成品还没填属性或点数为 0", TotalPoints = totalPts };

        var bad = used.FirstOrDefault(a => prodUsed.All(p => p.Name != a.Name));
        if (bad != null)
            return new GiVerdict { Reason = $"属性「{bad.Name}」不在成品中，无法被顶掉", TotalPoints = totalPts };

        if (totalPts >= prodTotal)
            return new GiVerdict
            {
                Reason = $"垫子 {totalPts} 点 ≥ 成品 {prodTotal} 点，点数不够压制",
                TotalPoints = totalPts,
            };

        int diff = prodTotal - totalPts;
        int pct = Math.Min(95, 35 + diff * 6);
        if (used.Count >= 2) pct = Math.Min(95, pct + 5);
        string label = pct >= 80 ? "大概率顶掉" : pct >= 60 ? "较可能顶掉" : pct >= 40 ? "概率一般" : "概率偏低";
        return new GiVerdict
        {
            CanTake = true,
            Percent = pct,
            Label = label,
            Reason = $"点数差 {diff}（成品 {prodTotal} − 垫子 {totalPts}），属性全部被成品包含",
            TotalPoints = totalPts,
        };
    }

    // ==================== 渲染 ====================

    void RenderAll()
    {
        RenderProdRows();
        RenderSwallow();
        RenderMats();
        RenderStats();
        RenderResult();
    }

    void RenderProdRows()
    {
        _prodRows.Children.Clear();
        for (int k = 0; k < 3; k++) _prodRows.Children.Add(AttrRow(_prod, k));
    }

    /// <summary>
    /// 属性行。stretch = true 时属性按钮吃满剩余宽度（垫子卡等宽布局用，卡片随窗口变窄也不裁切）；
    /// 成品行保持固定 210，避免在整行宽度里把按钮拉成一条长条。
    /// </summary>
    FrameworkElement AttrRow(GiGem gem, int k, bool stretch = false)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4), Height = 32 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = stretch ? new GridLength(1, GridUnitType.Star) : new GridLength(210),
        });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var lab = new TextBlock
        {
            Text = "属性 " + (k + 1), FontSize = 11,
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(lab, 0);
        grid.Children.Add(lab);

        var attr = gem.Attributes[k];
        var pick = new Button
        {
            Content = attr.Name.Length > 0 ? attr.Name : "选择属性",
            Style = (Style)Application.Current.FindResource("MiniButton"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 0, 6, 0),
        };
        if (attr.Name.Length == 0) pick.Opacity = 0.75;
        var attrBrush = GemHighlight.BrushOf(attr.Name);
        if (attrBrush != null)
        {
            pick.Foreground = attrBrush;
            pick.BorderBrush = attrBrush;
            pick.Background = GemHighlight.TintOf(attr.Name, 0x1F);
        }
        pick.Click += (_, _) => OpenPicker(name =>
        {
            attr.Name = name;
            if (attr.Points <= 0) attr.Points = 0;
            RenderAll();
        });
        Grid.SetColumn(pick, 1);
        grid.Children.Add(pick);

        var pts = new TextBox
        {
            Text = attr.Name.Length > 0 ? attr.Points.ToString() : "",
            Width = 62, Height = 26, FontSize = 12,
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(6, 0, 6, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            IsEnabled = attr.Name.Length > 0,
        };
        pts.LostFocus += (_, _) =>
        {
            attr.Points = Math.Clamp(ParseInt(pts.Text), 0, MaxPoints);
            pts.Text = attr.Points.ToString();
            RenderStats();
            RenderMats();
            RenderResult();
        };
        Grid.SetColumn(pts, 2);
        grid.Children.Add(pts);

        var unit = new TextBlock
        {
            Text = "点", FontSize = 11, Margin = new Thickness(6, 0, 0, 0),
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(unit, 3);
        grid.Children.Add(unit);
        return grid;
    }

    void RenderSwallow()
    {
        _swallowBtns.Children.Clear();
        _swallowBtns.Children.Add(SwallowBtn("不指定", -1));
        for (int i = 0; i < _mats.Count; i++) _swallowBtns.Children.Add(SwallowBtn("垫子 " + (i + 1), i));
    }

    Button SwallowBtn(string text, int idx)
    {
        bool on = _swallow == idx;
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(on ? "MiniButtonPrimary" : "MiniButton"),
            Margin = new Thickness(0, 0, 6, 0),
        };
        b.Click += (_, _) =>
        {
            _swallow = idx;
            RenderSwallow();
            RenderMats();
            RenderStats();
        };
        return b;
    }

    void RenderMats()
    {
        // 垫子卡放进等宽列：卡片跟着窗口伸缩，不再固定 300 宽把第三张挤出视口
        _matCards.Children.Clear();
        _matCards.ColumnDefinitions.Clear();
        int cols = Math.Max(3, _mats.Count);
        for (int i = 0; i < cols; i++)
            _matCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < _mats.Count; i++)
        {
            var card = MatCard(_mats[i], i);
            Grid.SetColumn(card, i);
            _matCards.Children.Add(card);
        }
    }

    FrameworkElement MatCard(GiGem gem, int idx)
    {
        var v = Verdict(_prod, gem);
        bool chosen = _swallow == idx;
        Brush brush = !v.CanTake ? Theme.Brush("NkText3Brush")
            : v.Percent >= 60 ? Theme.Brush("NkOkBrush") : Theme.Brush("NkWarnBrush");

        var box = new StackPanel { Margin = new Thickness(0) };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand };
        head.Children.Add(new TextBlock { Text = "垫子 " + (idx + 1), FontSize = 13, FontWeight = FontWeights.Bold });
        head.Children.Add(new TextBlock
        {
            Text = v.TotalPoints + " 点", FontSize = 13,
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        head.MouseLeftButtonUp += (_, _) =>
        {
            _swallow = idx;
            RenderSwallow();
            RenderMats();
            RenderStats();
        };
        box.Children.Add(head);

        for (int k = 0; k < 3; k++) box.Children.Add(AttrRow(gem, k, stretch: true));

        var prob = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(new TextBlock
        {
            Text = v.CanTake ? v.Percent + "%" : "—",
            FontSize = 15, FontWeight = FontWeights.Bold,
            Foreground = brush,
        });
        top.Children.Add(new TextBlock
        {
            Text = v.Label, FontSize = 11, Margin = new Thickness(8, 0, 0, 0),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        prob.Children.Add(top);

        var track = new Grid
        {
            Height = 6, Background = Theme.Brush("NkBarTrack"), Margin = new Thickness(0, 4, 0, 4),
        };
        // 进度条按比例分列，宽度跟着卡片走（原来写死 260，卡片一窄就溢出）
        double pct = v.CanTake ? Math.Max(0, Math.Min(100, v.Percent)) : 0;
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pct, GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - pct, GridUnitType.Star) });
        var fillBar = new Border { Height = 6, Background = brush, HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(fillBar, 0);
        track.Children.Add(fillBar);
        prob.Children.Add(track);
        prob.Children.Add(new TextBlock
        {
            Text = v.Reason, FontSize = 11, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
        });
        box.Children.Add(prob);

        return new Border
        {
            BorderBrush = chosen ? Theme.Brush("NkBadBrush") : Theme.Brush("NkSep2"),
            BorderThickness = new Thickness(chosen ? 2 : 1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, idx == _mats.Count - 1 ? 0 : 10, 0),
            Background = (Brush)Application.Current.FindResource("NkCardBrush"),
            Child = box,
        };
    }

    void RenderStats()
    {
        var verdicts = _mats.Select(m => Verdict(_prod, m)).ToList();
        int avail = verdicts.Count(v => v.CanTake);
        int best = verdicts.Where(v => v.CanTake).Select(v => v.Percent).DefaultIfEmpty(0).Max();
        int bestIdx = verdicts.FindIndex(v => v.CanTake && v.Percent == best);

        _stProdTotal.Text = _prod.Total.ToString();
        _stAvail.Text = avail + "/" + _mats.Count;
        _stBest.Text = best > 0 ? best + "%" : "-";
        _stTop.Text = bestIdx >= 0 ? "垫子 " + (bestIdx + 1) : "-";
    }

    void RenderResult()
    {
        _result.Children.Clear();
        for (int i = 0; i < _mats.Count; i++)
        {
            var v = Verdict(_prod, _mats[i]);
            var line = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4),
            };
            line.Inlines.Add(new System.Windows.Documents.Run("垫子 " + (i + 1) + "：")
            {
                FontWeight = FontWeights.Bold,
            });
            line.Inlines.Add(new System.Windows.Documents.Run(v.CanTake ? $"{v.Percent}%（{v.Label}）" : "不可顶掉 ")
            {
                Foreground = v.CanTake ? Theme.Brush("NkOkBrush") : Theme.Brush("NkBadBrush"),
            });
            line.Inlines.Add(new System.Windows.Documents.Run(" " + v.Reason)
            {
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            });
            _result.Children.Add(line);
        }
    }

    // ==================== 属性选择器 ====================

    void OpenPicker(Action<string> apply)
    {
        _pickerApply = apply;
        MainWindow.PickGem(name => _pickerApply?.Invoke(name));
    }
    // ==================== 保存 ====================

    void Save()
    {
        var payload = new
        {
            product = new[]
            {
                new { attributes = _prod.Attributes.Select(a => new { name = a.Name, points = a.Points }).ToList() },
            },
            mats = _mats.Select(m => new
            {
                attributes = m.Attributes.Select(a => new { name = a.Name, points = a.Points }).ToList(),
            }).ToList(),
            swallow = _swallow,
        };
        var resp = Api.PostJson("/api/gem/inlay/save", payload);
        Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "已保存" : "保存失败"));
    }

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static SolidColorBrush Brush(string hex)
    {
        try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return Brushes.Transparent; }
    }

    static int ParseInt(string s) => int.TryParse(s.Trim(), out var v) ? v : 0;

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
}