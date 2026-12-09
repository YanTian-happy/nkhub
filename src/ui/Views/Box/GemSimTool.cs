using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>模拟里的一颗宝石。</summary>
public sealed class SimGem
{
    public int Id { get; set; }
    public string Type { get; set; } = "penta";
    public List<SimAttr> Attrs { get; set; } = new();
    public int Total => Attrs.Where(a => a.Name.Length > 0).Sum(a => a.Points);
}

public sealed class SimAttr
{
    public string Name { get; set; } = "";
    public int Points { get; set; }
}

/// <summary>
/// 装备模拟（对齐 0.30.2 的 tool-gemsim / 90-sim.js）：
/// 左侧宝石存放区随机生成，点选后镶嵌到 2/3 孔装备；能顶掉就顶，否则随机替换。状态存本地 JSON。
/// </summary>
public sealed class GemSimTool : UserControl, BoxTool
{
    static readonly Dictionary<string, (string name, string icon, int maxSum, int minPts, int maxPts, double[] counts)> Types = new()
    {
        ["tri"] = ("三角宝石", "gemstone_level_1_1.png", 5, 1, 3, new[] { 0.08, 0.46, 0.46 }),
        ["quad"] = ("四角宝石", "gemstone_level_2_2.png", 10, 2, 6, new[] { 0.36, 0.27, 0.36 }),
        ["penta"] = ("五角宝石", "gemstone_level_3_2.png", 12, 3, 6, new[] { 0.19, 0.54, 0.27 }),
    };
    static readonly string[] FallbackAttrs =
    {
        "警惕", "屏障", "流血", "抗寒", "专注", "耐热", "统御", "会心", "穿刺", "扩散",
        "灼热", "炎爆", "护盾", "祈福", "急愈", "清醒", "虚弱", "触须", "致伤", "守势",
    };

    const int MaxPool = 30, MaxLog = 40;
    static readonly string StatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NkHub", "native-gemsim.json");

    int _holes = 3;
    readonly SimGem?[] _slots = new SimGem?[3];
    readonly List<SimGem> _pool = new();
    (string src, int id) _sel = ("", 0);
    int _target = -1, _seq;
    int _rolls, _eat, _rand;
    readonly List<string> _log = new();
    readonly List<string> _attrPool = new();

    readonly TextBlock _stHoles = Num("3"), _stFilled = Num("3/3"), _stPool = Num("0"), _stRolls = Num("0");
    readonly TextBlock _rollSub = Muted("顶掉 0 · 随机 0");
    readonly StackPanel _poolList = new(), _slotHost = new(), _logList = new();
    readonly TextBlock _equipSub = Muted("孔位 3 · 已镶嵌 3/3");

    readonly Border _editor;
    readonly StackPanel _editorRows = new();
    readonly TextBlock _editorMsg = Muted("");
    string _editorType = "penta";

    public GemSimTool()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 统计
        var stats = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        string[] labels = { "装备孔位", "已镶嵌", "宝石库存", "镶嵌次数" };
        string[] subs = { "可切 2 / 3 孔", "空孔优先填入", "左侧存放区", "" };
        TextBlock[] vals = { _stHoles, _stFilled, _stPool, _stRolls };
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
            sp.Children.Add(i == 3 ? _rollSub : new TextBlock
            {
                Text = subs[i], FontSize = 11,
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                Margin = new Thickness(0, 2, 0, 0), Opacity = 0.75,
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

        // 主体两栏
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(420) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左：存放区
        var poolPanel = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        poolPanel.Children.Add(Head("宝石存放区", "点卡片选中，点「镶嵌」装到装备"));
        var addRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        addRow.Children.Add(AddBtn("＋ 三角", () => AddRandom("tri")));
        addRow.Children.Add(AddBtn("＋ 四角", () => AddRandom("quad")));
        addRow.Children.Add(AddBtn("＋ 五角", () => AddRandom("penta")));
        addRow.Children.Add(AddBtn("＋ 随机", () => AddRandom("")));
        addRow.Children.Add(AddBtn("自定义…", () => OpenEditor(), primary: true));
        poolPanel.Children.Add(addRow);
        var poolScroll = new ScrollViewer
        { Style = (Style)Application.Current.FindResource("NkScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 430,
            Content = _poolList,
        };
        poolPanel.Children.Add(poolScroll);

        // 右：装备
        var equipPanel = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var eqHead = new StackPanel { Orientation = Orientation.Horizontal };
        eqHead.Children.Add(Head("装备", ""));
        eqHead.Children.Add(_equipSub);
        equipPanel.Children.Add(eqHead);

        var ctl = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        ctl.Children.Add(AddBtn("2 孔", () => SetHoles(2)));
        ctl.Children.Add(AddBtn("3 孔", () => SetHoles(3)));
        ctl.Children.Add(AddBtn("随机装备", FillEquip, 10));
        ctl.Children.Add(AddBtn("清空", () =>
        {
            for (int i = 0; i < 3; i++) _slots[i] = null;
            Save(); Render();
        }, 6));
        ctl.Children.Add(AddBtn("镶嵌", InlaySelected, 10, primary: true));
        equipPanel.Children.Add(ctl);
        equipPanel.Children.Add(_slotHost);
        equipPanel.Children.Add(new TextBlock
        {
            Text = "点装备上的宝石设为「吞并目标」；镶嵌时优先填空孔，其次顶掉可顶的，都不行就随机替换。",
            FontSize = 11, FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        });

        Grid.SetColumn(poolPanel, 0);
        Grid.SetColumn(equipPanel, 2);
        split.Children.Add(poolPanel);
        split.Children.Add(equipPanel);

        // 底部：记录 + 规则
        var foot = new Grid { Margin = new Thickness(0, 10, 8, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });

        var logPanel = new StackPanel();
        var logHead = new StackPanel { Orientation = Orientation.Horizontal };
        logHead.Children.Add(Head("镶嵌记录", "顶掉 / 随机替换 / 填入空孔都会记在这里"));
        var clearLog = AddBtn("清空记录", () => { _log.Clear(); Save(); Render(); }, 10);
        logHead.Children.Add(clearLog);
        logPanel.Children.Add(logHead);
        logPanel.Children.Add(new ScrollViewer
        { Style = (Style)Application.Current.FindResource("NkScrollViewer"),
            MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _logList,
        });

        var rulePanel = new StackPanel();
        rulePanel.Children.Add(Head("规则说明", ""));
        rulePanel.Children.Add(new TextBlock
        {
            FontSize = 11, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            Text = "· 三角：单条 1–3、总值 ≤ 5；四角：2–6、≤ 10；五角：3–6、≤ 12。\n" +
                   "· 每颗最多 3 条不同属性；三角只有 1 条属性时必定 3 点。\n" +
                   "· 顶掉条件：旧宝石每条属性都被新宝石包含，且旧总点数 < 新总点数。\n" +
                   "· 区间来自 591 颗真实宝石统计。",
        });

        Grid.SetColumn(logPanel, 0);
        Grid.SetColumn(rulePanel, 2);
        foot.Children.Add(logPanel);
        foot.Children.Add(rulePanel);

        var scroll = new ScrollViewer { Style = (Style)Application.Current.FindResource("NkScrollViewer"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var body = new StackPanel { Margin = new Thickness(0, 0, 8, 8) };
        body.Children.Add(split);
        body.Children.Add(foot);
        scroll.Content = body;

        // 自定义编辑器（覆盖层）
        var edType = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 6),
            Children =
            {
                AddBtn("三角", () => { _editorType = "tri"; RenderEditorRows(); }),
                AddBtn("四角", () => { _editorType = "quad"; RenderEditorRows(); }),
                AddBtn("五角", () => { _editorType = "penta"; RenderEditorRows(); }),
            },
        };
        var edSp = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "自定义宝石", FontSize = 17, FontWeight = FontWeights.Black },
                edType,
                _editorRows,
                _editorMsg,
            },
        };
        var edButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
            Children =
            {
                AddBtn("取消", () => _editor.Visibility = Visibility.Collapsed),
                AddBtn("添加", () =>
                {
                    if (EditorCheck(out var gem)) { _pool.Add(gem); _sel = ("pool", gem.Id); Save(); _editor.Visibility = Visibility.Collapsed; Render(); }
                }, 8, primary: true),
            },
        };
        edSp.Children.Add(edButtons);
        _editor = new Border
        {
            Background = (Brush)Application.Current.FindResource("NkCardBrush"),
            BorderBrush = Theme.Brush("NkSep2"),
            BorderThickness = new Thickness(1),
            Width = 420,
            Padding = new Thickness(18),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = edSp,
        };

        Grid.SetRow(stats, 0);
        Grid.SetRow(scroll, 1);
        root.Children.Add(stats);
        root.Children.Add(scroll);
        root.Children.Add(_editor);
        Content = root;

        RenderEditorRows();
    }

    // ==================== 小部件 ====================

    static TextBlock Num(string text) => new()
    {
        Text = text, FontSize = 24, FontWeight = FontWeights.Black,
        FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
    };

    static TextBlock Muted(string text) => new()
    {
        Text = text, FontSize = 11,
        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0),
    };

    static FrameworkElement Head(string title, string sub)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        sp.Children.Add(new TextBlock
        {
            Text = title, FontSize = 17, FontWeight = FontWeights.Black,
            FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
        });
        if (sub.Length > 0) sp.Children.Add(Muted(sub));
        return sp;
    }

    static Button AddBtn(string text, Action click, double left = 0, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(primary ? "MiniButtonPrimary" : "MiniButton"),
            Margin = new Thickness(left, 0, 6, 6),
        };
        b.Click += (_, _) => click();
        return b;
    }

    static SolidColorBrush Brush(string hex)
    {
        try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return Brushes.Transparent; }
    }

    // ==================== 数据 / 持久化 ====================

    public void OnOpen() => _ = OpenAsync();

    async Task OpenAsync()
    {
        await Api.ProbeAsync();
        await LoadAttrPoolAsync();
        Load();
        Render();
    }

    void LoadAttrPool() => _ = LoadAttrPoolAsync();

    async Task LoadAttrPoolAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get("/api/gem/inlay/meta")); }
        catch (Exception ex) { Diag.Warn("模拟属性池取数失败: " + ex.Message); return; }
        _attrPool.Clear();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            if (doc.RootElement.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                foreach (var c in cats.EnumerateArray())
                    if (c.TryGetProperty("gems", out var gems) && gems.ValueKind == JsonValueKind.Array)
                        foreach (var g in gems.EnumerateArray())
                        {
                            string name = g.ValueKind == JsonValueKind.String ? g.GetString() ?? "" : Str(g, "name");
                            if (name.Length > 0 && !_attrPool.Contains(name)) _attrPool.Add(name);
                        }
        }
        catch (Exception ex) { Diag.Warn("模拟属性池解析失败: " + ex.Message); }
        foreach (var f in FallbackAttrs) if (!_attrPool.Contains(f)) _attrPool.Add(f);
    }

    void Load()
    {
        if (File.Exists(StatePath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
                var r = doc.RootElement;
                _holes = r.TryGetProperty("holes", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : 3;
                _rolls = Int(r, "rolls");
                _eat = Int(r, "eat");
                _rand = Int(r, "rand");
                _seq = Int(r, "seq");
                if (r.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Array)
                {
                    int i = 0;
                    foreach (var s in slots.EnumerateArray()) { if (i < 3) _slots[i++] = ReadGem(s); }
                }
                if (r.TryGetProperty("pool", out var pool) && pool.ValueKind == JsonValueKind.Array)
                    foreach (var g in pool.EnumerateArray())
                    {
                        var gem = ReadGem(g);
                        if (gem != null && _pool.Count < MaxPool) _pool.Add(gem);
                    }
                if (r.TryGetProperty("log", out var log) && log.ValueKind == JsonValueKind.Array)
                    foreach (var l in log.EnumerateArray())
                        if (l.ValueKind == JsonValueKind.String) _log.Add(l.GetString() ?? "");
            }
            catch (Exception ex) { Diag.Warn("模拟状态读取失败: " + ex.Message); }
        }

        if (_slots.All(s => s == null))
            for (int i = 0; i < 3; i++) _slots[i] = Make("penta", Roll("penta", 3));
    }

    void Save()
    {
        try
        {
            var state = new
            {
                holes = _holes,
                slots = _slots.Select(s => s == null ? null : new
                {
                    id = s.Id, type = s.Type,
                    attrs = s.Attrs.Select(a => new { name = a.Name, points = a.Points }).ToList(),
                }).ToList(),
                pool = _pool.Select(g => new
                {
                    id = g.Id, type = g.Type,
                    attrs = g.Attrs.Select(a => new { name = a.Name, points = a.Points }).ToList(),
                }).ToList(),
                seq = _seq, rolls = _rolls, eat = _eat, rand = _rand,
                log = _log.TakeLast(MaxLog).ToList(),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(state));
        }
        catch (Exception ex) { Diag.Warn("模拟状态保存失败: " + ex.Message); }
    }

    static SimGem? ReadGem(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var gem = new SimGem { Id = Int(e, "id"), Type = Str(e, "type") };
        if (!Types.ContainsKey(gem.Type)) gem.Type = "penta";
        if (e.TryGetProperty("attrs", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var a in arr.EnumerateArray())
            {
                string name = Str(a, "name");
                if (name.Length == 0 || gem.Attrs.Count >= 3 || gem.Attrs.Any(x => x.Name == name)) continue;
                gem.Attrs.Add(new SimAttr { Name = name, Points = Math.Clamp(Int(a, "points"), 1, 12) });
            }
        return gem.Attrs.Count > 0 ? gem : null;
    }

    // ==================== 生成 ====================

    SimGem Make(string type, List<SimAttr> attrs)
    {
        _seq++;
        return new SimGem { Id = _seq, Type = type, Attrs = attrs };
    }

    List<SimAttr> Roll(string typeKey, int forceCount = 0)
    {
        var t = Types[typeKey];
        int n = forceCount;
        if (n <= 0)
        {
            double r = Random.Shared.NextDouble();
            n = r < t.counts[0] ? 1 : r < t.counts[0] + t.counts[1] ? 2 : 3;
        }
        n = Math.Clamp(n, 1, 3);

        var names = _attrPool.OrderBy(_ => Random.Shared.Next()).Take(n).ToList();
        if (typeKey == "tri" && n == 1)
            return new List<SimAttr> { new() { Name = names[0], Points = 3 } };

        var attrs = new List<SimAttr>();
        int left = t.maxSum;
        for (int i = 0; i < n; i++)
        {
            int minLeft = (n - 1 - i) * t.minPts;
            int maxVal = Math.Max(t.minPts, Math.Min(t.maxPts, left - minLeft));
            int v = Random.Shared.Next(t.minPts, maxVal + 1);
            attrs.Add(new SimAttr { Name = names[i], Points = v });
            left -= v;
        }
        return attrs;
    }

    void AddRandom(string typeKey)
    {
        if (typeKey.Length == 0) typeKey = Types.Keys.ElementAt(Random.Shared.Next(Types.Count));
        if (_pool.Count >= MaxPool) { Msg($"存放区最多 {MaxPool} 颗，先删几颗"); return; }
        var g = Make(typeKey, Roll(typeKey));
        _pool.Add(g);
        _sel = ("pool", g.Id);
        _target = -1;
        Save();
        Render();
        Msg($"已生成 {Types[typeKey].name}：{g.Total} 点");
    }

    void FillEquip()
    {
        for (int i = 0; i < _holes; i++)
        {
            string type = Types.Keys.ElementAt(Random.Shared.Next(Types.Count));
            _slots[i] = Make(type, Roll(type, 3));
        }
        Save();
        Render();
    }

    void SetHoles(int n)
    {
        _holes = Math.Clamp(n, 2, 3);
        for (int i = _holes; i < 3; i++) _slots[i] = null;
        Save();
        Render();
    }

    void InlaySelected()
    {
        var gem = _pool.FirstOrDefault(g => g.Id == _sel.id);
        if (gem == null) { Msg("先点选一颗宝石"); return; }

        bool full = Enumerable.Range(0, _holes).All(i => _slots[i] != null);
        int idx;
        if (!full)
        {
            idx = Enumerable.Range(0, _holes).First(i => _slots[i] == null);
            _slots[idx] = gem;
            PushLog($"填入 → 孔 {idx + 1}（空孔）：{Summary(gem)}");
            Msg($"已填入 孔 {idx + 1}");
        }
        else
        {
            var cand = Enumerable.Range(0, _holes).Where(i => _slots[i] != null && CanEat(gem, _slots[i]!)).ToList();
            if (cand.Count > 0)
            {
                idx = cand.Contains(_target) ? _target : cand[0];
                var old = _slots[idx];
                _slots[idx] = gem;
                _eat++;
                PushLog($"顶掉 → 孔 {idx + 1}：{Summary(gem)} 顶掉 {Summary(old!)}");
                Msg($"已顶掉 孔 {idx + 1}");
            }
            else
            {
                idx = Random.Shared.Next(_holes);
                var old = _slots[idx];
                _slots[idx] = gem;
                _rand++;
                PushLog($"随机 → 无可顶掉宝石，孔 {idx + 1} 被随机替换：{Summary(gem)} 换掉 {Summary(old!)}");
                Msg($"随机镶嵌：孔 {idx + 1} 被替换");
            }
        }

        _rolls++;
        _pool.RemoveAll(g => g.Id == gem.Id);
        _sel = ("", 0);
        _target = -1;
        Save();
        Render();
    }

    static bool CanEat(SimGem newGem, SimGem oldGem)
    {
        var olds = oldGem.Attrs.Where(a => a.Name.Length > 0).ToList();
        var news = newGem.Attrs.Where(a => a.Name.Length > 0).ToList();
        if (olds.Count == 0 || news.Count == 0) return false;
        if (olds.Any(o => news.All(n => n.Name != o.Name))) return false;
        return oldGem.Total < newGem.Total;
    }

    static string Summary(SimGem g) =>
        string.Join(" ", g.Attrs.Where(a => a.Name.Length > 0).Select(a => a.Name + a.Points));

    void PushLog(string text)
    {
        _log.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + text);
        while (_log.Count > MaxLog) _log.RemoveAt(0);
    }

    // ==================== 渲染 ====================

    void Render()
    {
        _stHoles.Text = _holes.ToString();
        int filled = Enumerable.Range(0, _holes).Count(i => _slots[i] != null);
        _stFilled.Text = $"{filled}/{_holes}";
        _stPool.Text = _pool.Count.ToString();
        _stRolls.Text = _rolls.ToString();
        _rollSub.Text = $"顶掉 {_eat} · 随机 {_rand}";
        _equipSub.Text = $"孔位 {_holes} · 已镶嵌 {filled}/{_holes}";

        RenderPool();
        RenderSlots();
        RenderLog();
    }

    void RenderPool()
    {
        _poolList.Children.Clear();
        if (_pool.Count == 0)
        {
            _poolList.Children.Add(new TextBlock
            {
                Text = "存放区是空的，点上面「＋ 三角 / 四角 / 五角 / 随机」生成宝石。",
                FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                Margin = new Thickness(0, 8, 0, 0),
            });
            return;
        }

        foreach (var g in _pool)
        {
            bool sel = _sel.id == g.Id;
            var card = GemCard(g, sel, () =>
            {
                _sel = ("pool", g.Id);
                RenderPool();
            }, () =>
            {
                _pool.Remove(g);
                if (_sel.id == g.Id) _sel = ("", 0);
                Save();
                Render();
            });
            _poolList.Children.Add(card);
        }
    }

    FrameworkElement GemCard(SimGem g, bool selected, Action click, Action? remove)
    {
        var t = Types[g.Type];
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new NkHubNative.AsyncImage
        {
            Url = IconUrl(t.icon), Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 8, 0),
        });

        var info = new StackPanel { Width = 220 };
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(new TextBlock { Text = t.name, FontSize = 12, FontWeight = FontWeights.Bold });
        top.Children.Add(new TextBlock
        {
            Text = g.Total + " 点", FontSize = 12, Margin = new Thickness(8, 0, 0, 0),
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("AccentBrush"),
        });
        info.Children.Add(top);
        info.Children.Add(new TextBlock
        {
            Text = Summary(g), FontSize = 11, TextWrapping = TextWrapping.Wrap,
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            Margin = new Thickness(0, 3, 0, 0),
        });
        content.Children.Add(info);

        var root = new Grid();
        root.Children.Add(content);
        if (remove != null)
        {
            var del = new Button
            {
                Content = "✕", Style = (Style)Application.Current.FindResource("InlineClearButton"),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            };
            del.Click += (_, _) => remove();
            root.Children.Add(del);
        }

        var border = new Border
        {
            BorderBrush = selected ? Theme.Brush("NkBadBrush") : Theme.Brush("NkSep2"),
            BorderThickness = new Thickness(selected ? 2 : 1),
            Background = (Brush)Application.Current.FindResource("NkCardBrush"),
            Padding = new Thickness(10, 8, 8, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.Hand,
            Child = root,
        };
        border.MouseLeftButtonUp += (_, _) => click();
        return border;
    }

    void RenderSlots()
    {
        _slotHost.Children.Clear();
        for (int i = 0; i < _holes; i++)
        {
            var g = _slots[i];
            int idx = i;
            if (g == null)
            {
                _slotHost.Children.Add(new Border
                {
                    BorderBrush = Theme.Brush("NkSep2"),
                    BorderThickness = new Thickness(1),
                    Background = (Brush)Application.Current.FindResource("NkCardBrush"),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 6),
                    Child = new TextBlock
                    {
                        Text = $"孔 {i + 1} · 空", FontSize = 12,
                        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                    },
                });
                continue;
            }

            bool target = _target == i;
            var info = new StackPanel { Orientation = Orientation.Horizontal };
            info.Children.Add(new NkHubNative.AsyncImage
            {
                Url = IconUrl(Types[g.Type].icon), Width = 28, Height = 28,
                Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top,
            });
            var sp = new StackPanel { Width = 260 };
            sp.Children.Add(new TextBlock
            {
                Text = $"孔 {i + 1} · {Types[g.Type].name} · {g.Total} 点",
                FontSize = 12, FontWeight = FontWeights.Bold,
            });
            sp.Children.Add(new TextBlock
            {
                Text = Summary(g), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                Margin = new Thickness(0, 3, 0, 0),
            });
            info.Children.Add(sp);

            var border = new Border
            {
                BorderBrush = target ? Theme.Brush("NkBadBrush") : Theme.Brush("NkSep2"),
                BorderThickness = new Thickness(target ? 2 : 1),
                Background = (Brush)Application.Current.FindResource("NkCardBrush"),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
                Child = info,
            };
            border.MouseLeftButtonUp += (_, _) =>
            {
                _target = _target == idx ? -1 : idx;
                RenderSlots();
            };
            _slotHost.Children.Add(border);
        }
    }

    void RenderLog()
    {
        _logList.Children.Clear();
        if (_log.Count == 0)
        {
            _logList.Children.Add(new TextBlock
            {
                Text = "还没有镶嵌记录。",
                FontSize = 12,
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            });
            return;
        }
        foreach (var line in Enumerable.Reverse(_log))
            _logList.Children.Add(new TextBlock
            {
                Text = line, FontSize = 11, TextWrapping = TextWrapping.Wrap,
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                Foreground = (Brush)Application.Current.FindResource("Text2Brush"),
                Margin = new Thickness(0, 0, 0, 3),
            });
    }

    // ==================== 自定义编辑器 ====================

    void OpenEditor()
    {
        _editorType = "penta";
        RenderEditorRows();
        _editor.Visibility = Visibility.Visible;
    }

    void RenderEditorRows()
    {
        _editorRows.Children.Clear();
        _editorRows.Children.Add(new TextBlock
        {
            Text = $"类型：{Types[_editorType].name}（单条 {Types[_editorType].minPts}–{Types[_editorType].maxPts}，总值 ≤ {Types[_editorType].maxSum}）",
            FontSize = 12,
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            Margin = new Thickness(0, 0, 0, 6),
        });

        for (int i = 0; i < 3; i++)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

            var idx = new TextBlock
            {
                Text = (i + 1).ToString(), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            };
            Grid.SetColumn(idx, 0);
            row.Children.Add(idx);

            var pick = new Button
            {
                Content = "选择属性",
                Style = (Style)Application.Current.FindResource("MiniButton"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 6, 0),
                Tag = "",
            };
            pick.Click += (_, _) =>
            {
                var target = pick;
                MainWindow.PickGem(name =>
                {
                    target.Tag = name;
                    target.Content = name;
                    ApplyAttrColor(target, name);
                });
            };
            Grid.SetColumn(pick, 1);
            row.Children.Add(pick);

            var pts = new TextBox
            {
                Width = 64, Height = 26, FontSize = 12,
                BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 0, 6, 0),
                HorizontalContentAlignment = HorizontalAlignment.Right,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(pts, 2);
            row.Children.Add(pts);

            var unit = new TextBlock
            {
                Text = "点", FontSize = 11, Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            };
            Grid.SetColumn(unit, 3);
            row.Children.Add(unit);

            row.Tag = (pick, pts);
            _editorRows.Children.Add(row);
        }
        _editorMsg.Text = "";
    }

    bool EditorCheck(out SimGem gem)
    {
        gem = new SimGem { Type = _editorType };
        var t = Types[_editorType];
        var rows = _editorRows.Children.OfType<Grid>().ToList();
        foreach (var row in rows)
        {
            if (row.Tag is not ValueTuple<Button, TextBox> pair) continue;
            string name = pair.Item1.Tag as string ?? "";
            if (name.Length == 0) continue;
            if (gem.Attrs.Any(a => a.Name == name)) { _editorMsg.Text = "属性重复：" + name; return false; }
            int pts = int.TryParse(pair.Item2.Text.Trim(), out var v) ? v : 0;
            if (pts < t.minPts || pts > t.maxPts) { _editorMsg.Text = $"{name} 的点数要在 {t.minPts}–{t.maxPts}"; return false; }
            gem.Attrs.Add(new SimAttr { Name = name, Points = pts });
        }

        if (gem.Attrs.Count == 0) { _editorMsg.Text = "至少填一条属性"; return false; }
        if (gem.Total > t.maxSum) { _editorMsg.Text = $"总值 {gem.Total} 超过上限 {t.maxSum}"; return false; }
        if (_editorType == "tri" && gem.Attrs.Count == 1 && gem.Attrs[0].Points != 3)
        {
            _editorMsg.Text = "三角单属性必定 3 点";
            return false;
        }

        var g = Make(_editorType, gem.Attrs);
        gem = g;
        return true;
    }

    static void ApplyAttrColor(Button b, string name)
    {
        var brush = GemHighlight.BrushOf(name);
        if (brush == null)
        {
            b.Foreground = (Brush)Application.Current.FindResource("NkTextBrush");
            b.BorderBrush = (Brush)Application.Current.FindResource("NkLineBrush");
            b.Background = (Brush)Application.Current.FindResource("NkWellBrush");
            return;
        }
        b.Foreground = brush;
        b.BorderBrush = brush;
        b.Background = GemHighlight.TintOf(name, 0x1F);
    }

    public sealed class ComboItem
    {
        public string Key { get; init; } = "";
        public string Label { get; init; } = "";
        public override string ToString() => Label;
    }

    // ==================== 小工具 ====================

    static string IconUrl(string icon) =>
        Api.Online ? $"{Api.BaseUrl}/icon/{Uri.EscapeDataString(icon)}?k=20261113a" : "";

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
}
