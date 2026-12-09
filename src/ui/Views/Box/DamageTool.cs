using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>
/// 伤害 / 破甲计算（对齐 0.30.2 的 tool-damage / 94-damage.js）。
/// 表单由 /api/damage/meta 生成，数值全部后端 /api/damage/calc 算。
/// </summary>
public sealed class DamageTool : UserControl, BoxTool
{
    static readonly string[] Slots = { "头盔", "胸甲", "裤子", "鞋子", "主手", "副手" };
    static readonly Dictionary<string, string> ClassLabel = new()
    {
        ["dragonKnight"] = "龙骑士", ["ranger"] = "弓箭手", ["shadowBlade"] = "影刃",
        ["mage"] = "法师", ["summoner"] = "召唤师", ["hunter"] = "猎人",
    };

    readonly Dictionary<string, ComboBox> _boxes = new();
    readonly Dictionary<string, TextBox> _nums = new();
    readonly StackPanel _pets = new(), _colls = new();
    readonly TextBlock _ver = Muted("数据加载中…");
    readonly TextBlock _stPen = Num("-"), _stReduce = Num("-"), _stAtk = Num("-"), _stHit = Num("-");
    readonly StackPanel _result = new();
    readonly TextBlock _outSub = Muted("");
    readonly CheckBox _detail = new() { Content = "详细", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    JsonDocument? _meta;
    List<(string name, string tier, string mobType)> _mobs = new();
    List<string> _petNames = new(), _collIds = new();

    public DamageTool()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var stats = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        string[] labels = { "破甲率", "防御免伤", "攻击力", "单次伤害" };
        string[] subs = { "你对目标", "目标对你", "装备合计 / 手填", "× 技能倍率" };
        TextBlock[] vals = { _stPen, _stReduce, _stAtk, _stHit };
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
            sp.Children.Add(new TextBlock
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

        var scroll = new ScrollViewer { Style = (Style)Application.Current.FindResource("NkScrollViewer"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var body = new StackPanel { Margin = new Thickness(0, 0, 8, 8) };

        var warn = new Border
        {
            Background = Brush("#1FF87171"),
            BorderBrush = (Brush)Application.Current.FindResource("BadBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = new TextBlock
            {
                Text = "⚠ 未完成功能：数据存在偏差，仅供参考。",
                FontSize = 12,
                Foreground = (Brush)Application.Current.FindResource("BadBrush"),
            },
        };
        body.Children.Add(warn);

        // 输入面板
        var head = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(new TextBlock
        {
            Text = "输入", FontSize = 17, FontWeight = FontWeights.Black,
            FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
        });
        left.Children.Add(_ver);
        head.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock
        {
            Text = "计算", FontSize = 1, Visibility = Visibility.Collapsed,
        });
        right.Children.Add(_detail);
        var calcBtn = new Button
        {
            Content = "计算", Style = (Style)Application.Current.FindResource("MiniButtonPrimary"),
            Margin = new Thickness(10, 0, 0, 0),
        };
        calcBtn.Click += async (_, _) => await CalcAsync();
        right.Children.Add(calcBtn);
        head.Children.Add(right);
        body.Children.Add(head);

        var form = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        for (int i = 0; i < 4; i++)
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(form);
        _form = form;

        // 结果
        body.Children.Add(SectionTitle("结果", _outSub));
        body.Children.Add(_result);

        var helpTitle = SectionTitle("公式与数据出处", Muted(""));
        body.Children.Add(helpTitle);
        body.Children.Add(new TextBlock
        {
            Text = "破甲率直接查表（boss / elite / normal × T2~T8）；装备属性取自内置装备表；改 modules\\data\\damage_*.json 即可更新数据。",
            FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
        });

        scroll.Content = body;
        Grid.SetRow(stats, 0);
        Grid.SetRow(scroll, 1);
        root.Children.Add(stats);
        root.Children.Add(scroll);
        Content = root;
    }

    readonly Grid _form;
    int _formRow = 1;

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
        Margin = new Thickness(10, 0, 0, 0),
    };

    static FrameworkElement SectionTitle(string title, TextBlock sub)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 6) };
        sp.Children.Add(new TextBlock
        {
            Text = title, FontSize = 17, FontWeight = FontWeights.Black,
            FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
        });
        sp.Children.Add(sub);
        return sp;
    }

    // ==================== 载入 ====================

    public void OnOpen() => _ = OpenAsync();

    async Task OpenAsync()
    {
        await Api.ProbeAsync();
        if (_meta == null) await LoadMetaAsync();
    }

    void LoadMeta() => _ = LoadMetaAsync();

    async Task LoadMetaAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get("/api/damage/meta")); }
        catch (Exception ex) { _ver.Text = "伤害数据取数失败：" + ex.Message; return; }
        if (string.IsNullOrEmpty(json)) { _ver.Text = "伤害数据加载失败"; return; }
        try
        {
            _meta = JsonDocument.Parse(json);
            if (!(_meta.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True))
            {
                _ver.Text = Str(_meta.RootElement, "loadError") is { Length: > 0 } err ? err : "数据缺失";
                return;
            }
        }
        catch (Exception ex)
        {
            _ver.Text = "伤害数据解析失败：" + ex.Message;
            return;
        }

        var m = _meta.RootElement;
        int equipCount = Int(m, "equipCount");
        int worldCount = m.TryGetProperty("worlds", out var ws) && ws.ValueKind == JsonValueKind.Array
            ? ws.GetArrayLength() : 0;
        _ver.Text = $"装备 {equipCount} 件 · 世界 {worldCount} 个";
        BuildForm();
        FillAll();
        // 和网页版一样，填完自动算一次
        Dispatcher.BeginInvoke(new Action(async () => await CalcAsync()));
    }

    void BuildForm()
    {
        if (_form.Children.Count > 0) return;

        AddCombo("世界", "world");
        AddCombo("副本", "dungeon");
        AddCombo("目标", "target");
        AddCombo("主手 T 级", "mainTier");
        foreach (var slot in Slots) AddCombo(slot, "slot_" + slot);
        AddNum("我的防御值", "myDef");
        AddNum("面板攻击力", "panelAtk");
        AddNum("增伤 %", "buff", "0");
        AddNum("技能倍率", "mul", "1");
        AddCombo("跨T增益：从", "fromTier");
        AddNum("额外 T 级", "extra", "0");
        AddCombo("职业", "classKey");
        AddCombo("精灵", "spirit");
        AddNum("精灵等级", "spiritLevel", "1");
        AddNum("物理宝石 %", "gemPhys", "0");
        AddNum("魔法宝石 %", "gemMagic", "0");
        AddNum("附魔法强", "enchant", "0");
        AddCombo("祝福", "bless");
        AddCombo("祝福档位", "blessTier");

        // 宠物 / 收藏
        var petsRow = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        petsRow.Children.Add(new TextBlock
        {
            Text = "宠物（可多选）", FontSize = 12,
            Foreground = (Brush)Application.Current.FindResource("Text2Brush"),
            Margin = new Thickness(0, 0, 0, 4),
        });
        _pets.Orientation = Orientation.Horizontal;
        var petWrap = new WrapPanel();
        petWrap.Children.Add(_pets);
        petsRow.Children.Add(petWrap);
        _form.Children.Add(petsRow);

        var collRow = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        collRow.Children.Add(new TextBlock
        {
            Text = "收藏（可多选）", FontSize = 12,
            Foreground = (Brush)Application.Current.FindResource("Text2Brush"),
            Margin = new Thickness(0, 0, 0, 4),
        });
        _colls.Orientation = Orientation.Horizontal;
        var collWrap = new WrapPanel();
        collWrap.Children.Add(_colls);
        collRow.Children.Add(collWrap);
        _form.Children.Add(collRow);

        int nextRow = (_fieldIndex + 3) / 4;
        while (_form.RowDefinitions.Count <= nextRow + 1)
            _form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(petsRow, nextRow);
        Grid.SetColumnSpan(petsRow, 4);
        Grid.SetRow(collRow, nextRow + 1);
        Grid.SetColumnSpan(collRow, 4);
    }

    void AddCombo(string label, string key)
    {
        var box = new ComboBox
        {
            FontSize = 12,
            Height = 28,
            Margin = new Thickness(0, 3, 0, 0),
            MinWidth = 120,
        };
        _boxes[key] = box;
        AddField(label, box);
        if (key == "world") box.SelectionChanged += (_, _) => FillDungeons();
        if (key == "dungeon") box.SelectionChanged += (_, _) => FillTargets();
        if (key == "target") box.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(new Action(async () => await CalcAsync()));
    }

    void AddNum(string label, string key, string def = "")
    {
        var tb = new TextBox
        {
            Text = def,
            FontSize = 12,
            Height = 28,
            Margin = new Thickness(0, 3, 0, 0),
            BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 0, 6, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _nums[key] = tb;
        AddField(label, tb);
    }

    int _fieldIndex;

    void AddField(string label, FrameworkElement control)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 6) };
        sp.Children.Add(new TextBlock
        {
            Text = label, FontSize = 12,
            Foreground = (Brush)Application.Current.FindResource("Text2Brush"),
        });
        sp.Children.Add(control);

        int row = _fieldIndex / 4, col = _fieldIndex % 4;
        while (_form.RowDefinitions.Count <= row)
            _form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(sp, row);
        Grid.SetColumn(sp, col);
        _form.Children.Add(sp);
        _fieldIndex++;
    }

    // ==================== 填充 ====================

    void FillAll()
    {
        if (_meta == null) return;
        var m = _meta.RootElement;

        if (m.TryGetProperty("worlds", out var worlds) && worlds.ValueKind == JsonValueKind.Array)
            SetItems("world", worlds.EnumerateArray().Select(w => Str(w, "world")).Where(s => s.Length > 0).ToList());

        if (m.TryGetProperty("classes", out var classes) && classes.ValueKind == JsonValueKind.Array)
            SetItems("classKey", classes.EnumerateArray()
                .Select(c => Str(c, "key"))
                .Where(k => k.Length > 0)
                .Select(k => (k, ClassLabel.TryGetValue(k, out var lb) ? lb : k))
                .Cast<object>().ToList(), keyLabel: true);

        SetItems("mainTier", Enumerable.Range(1, 10).Select(i => (i.ToString(), "T" + i)).Cast<object>().ToList(), keyLabel: true);
        if (_boxes.TryGetValue("mainTier", out var tierBox))
            for (int i = 0; i < tierBox.Items.Count; i++)
                if (tierBox.Items[i] is ComboItem tc && tc.Key == "5") { tierBox.SelectedIndex = i; break; }
        var fromItems = new List<object> { ("0", "不计算") };
        foreach (var i in Enumerable.Range(1, 10)) fromItems.Add((i.ToString(), "T" + i));
        SetItems("fromTier", fromItems, keyLabel: true);
        SetItems("blessTier", new List<object> { ("0", "不选"), ("7", "t7"), ("8", "t8") }, keyLabel: true);

        SetItems("spirit", StrList(m, "spirits"));
        SetItems("bless", StrList(m, "blessings"));

        if (m.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Object)
            foreach (var slot in Slots)
            {
                var list = new List<object> { ("", "（不选）") };
                if (slots.TryGetProperty(slot, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var e in arr.EnumerateArray())
                        list.Add((Str(e, "name"), Str(e, "name") + "（" + Str(e, "tier") + "）"));
                SetItems("slot_" + slot, list, keyLabel: true);
            }

        // 宠物 / 收藏
        _pets.Children.Clear();
        if (m.TryGetProperty("pets", out var pets) && pets.ValueKind == JsonValueKind.Array)
            foreach (var p in pets.EnumerateArray())
            {
                var cb = new CheckBox
                {
                    Content = $"{Str(p, "name")}（{Str(p, "tier")}·{Str(p, "stat")}+{Int(p, "value")}）",
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 14, 4),
                    Tag = Str(p, "name"),
                };
                _pets.Children.Add(cb);
            }

        _colls.Children.Clear();
        if (m.TryGetProperty("collections", out var colls) && colls.ValueKind == JsonValueKind.Array)
            foreach (var c in colls.EnumerateArray())
            {
                string desc = "";
                if (c.TryGetProperty("bonuses", out var bs) && bs.ValueKind == JsonValueKind.Array)
                    desc = string.Join("、", bs.EnumerateArray().Select(b =>
                        Str(b, "desc") is { Length: > 0 } d ? d : Str(b, "stat") + "+" + Int(b, "value")));
                var cb = new CheckBox
                {
                    Content = $"{Str(c, "name")}（{desc}）",
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 14, 4),
                    Tag = Str(c, "id"),
                };
                _colls.Children.Add(cb);
            }

        FillDungeons();
    }

    static List<string> StrList(JsonElement m, string key)
    {
        var list = new List<string>();
        if (m.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var x in arr.EnumerateArray())
            {
                if (x.ValueKind == JsonValueKind.String) list.Add(x.GetString() ?? "");
                else list.Add(Str(x, "name"));
            }
        return list.Where(s => s.Length > 0).ToList();
    }

    void SetItems(string key, List<string> items)
        => SetItems(key, items.Cast<object>().ToList(), keyLabel: false);

    void SetItems(string key, List<object> items, bool keyLabel = false)
    {
        if (!_boxes.TryGetValue(key, out var box)) return;
        box.Items.Clear();
        foreach (var item in items)
        {
            if (keyLabel && item is ValueTuple<string, string> kv)
                box.Items.Add(new ComboItem { Key = kv.Item1, Label = kv.Item2 });
            else if (item is string s)
                box.Items.Add(new ComboItem { Key = s, Label = s });
        }
        box.DisplayMemberPath = "Label";
        box.SelectedValuePath = "Key";
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    public sealed class ComboItem
    {
        public string Key { get; init; } = "";
        public string Label { get; init; } = "";
        public override string ToString() => Label;
    }

    void FillDungeons()
    {
        // 副本 = damage_dungeons.json 的 key（就是世界名），目标 = 该副本里的怪
        var dungeons = new List<object>();
        if (_meta != null && _meta.RootElement.TryGetProperty("worlds", out var worlds) &&
            worlds.ValueKind == JsonValueKind.Array)
            foreach (var w in worlds.EnumerateArray())
            {
                string name = Str(w, "world");
                if (name.Length > 0) dungeons.Add((name, name));
            }

        string world = Selected("world");
        SetItems("dungeon", dungeons, keyLabel: true);
        if (_boxes.TryGetValue("dungeon", out var box))
            for (int i = 0; i < box.Items.Count; i++)
                if (box.Items[i] is ComboItem ci && ci.Key == world) { box.SelectedIndex = i; break; }

        FillTargets();
    }

    void FillTargets()
    {
        _mobs.Clear();
        string dungeon = Selected("dungeon");
        if (_meta != null && _meta.RootElement.TryGetProperty("worlds", out var worlds) &&
            worlds.ValueKind == JsonValueKind.Array)
            foreach (var w in worlds.EnumerateArray())
            {
                if (Str(w, "world") != dungeon) continue;
                if (w.TryGetProperty("mobs", out var mobs) && mobs.ValueKind == JsonValueKind.Array)
                    foreach (var mob in mobs.EnumerateArray())
                        _mobs.Add((Str(mob, "name"), Str(mob, "tier"), Str(mob, "mobType")));
                break;
            }

        var opts = _mobs.Select(x => (x.name, x.name + "（" + x.tier + " / " + x.mobType + "）"))
                        .Cast<object>().ToList();
        SetItems("target", opts, keyLabel: true);
        if (opts.Count > 0) Dispatcher.BeginInvoke(new Action(async () => await CalcAsync()));
    }

    string Selected(string key) =>
        _boxes.TryGetValue(key, out var b) && b.SelectedValue is string s ? s : "";

    int NumOf(string key, int def = 0) =>
        _nums.TryGetValue(key, out var tb) && int.TryParse(tb.Text.Trim(), out var v) ? v : def;

    double NumD(string key, double def = 0) =>
        _nums.TryGetValue(key, out var tb) && double.TryParse(tb.Text.Trim(), out var v) ? v : def;

    // ==================== 计算 ====================

    async System.Threading.Tasks.Task CalcAsync()
    {
        if (_meta == null) return;
        var body = new Dictionary<string, object?>
        {
            ["world"] = Selected("world"),
            ["dungeon"] = Selected("dungeon"),
            ["target"] = Selected("target"),
            ["mainTier"] = NumOf("mainTier", 5),
            ["fromTier"] = NumOf("fromTier", 0),
            ["myDef"] = NumOf("myDef"),
            ["panelAtk"] = NumOf("panelAtk"),
            ["buffPct"] = NumD("buff"),
            ["skillMul"] = NumD("mul", 1),
            ["extraTier"] = NumOf("extra"),
            ["classKey"] = Selected("classKey"),
            ["spirit"] = Selected("spirit"),
            ["spiritLevel"] = NumOf("spiritLevel", 1),
            ["gemPhysPct"] = NumD("gemPhys"),
            ["gemMagicPct"] = NumD("gemMagic"),
            ["enchantSpell"] = NumOf("enchant"),
            ["blessing"] = Selected("bless"),
            ["blessingTier"] = NumOf("blessTier"),
            ["pets"] = _pets.Children.OfType<CheckBox>().Where(c => c.IsChecked == true)
                              .Select(c => c.Tag as string).Where(s => s != null).ToList(),
            ["collections"] = _colls.Children.OfType<CheckBox>().Where(c => c.IsChecked == true)
                                   .Select(c => c.Tag as string).Where(s => s != null).ToList(),
            ["detail"] = _detail.IsChecked == true,
        };
        foreach (var slot in Slots) body["slot_" + slot] = Selected("slot_" + slot);

        var resp = await System.Threading.Tasks.Task.Run(() => Api.PostJson("/api/damage/calc", body));
        RenderResult(resp);
    }

    void RenderResult(string json)
    {
        _result.Children.Clear();
        if (string.IsNullOrEmpty(json)) { _result.Children.Add(Muted("计算失败：后端无响应")); return; }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!(r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True))
            {
                _result.Children.Add(Muted(Str(r, "message") is { Length: > 0 } m ? m : "计算失败"));
                return;
            }

            double pen = r.TryGetProperty("pen", out var p1) && p1.ValueKind == JsonValueKind.Number ? p1.GetDouble() : 0;
            double reduce = r.TryGetProperty("defenseReduce", out var p2) && p2.ValueKind == JsonValueKind.Number ? p2.GetDouble() : 0;

            var skills = new List<(string name, double atk, double dmg)>();
            if (r.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array)
                foreach (var s in sk.EnumerateArray())
                    skills.Add((Str(s, "name"), Dbl(s, "attack"), Dbl(s, "damage")));

            var best = skills.OrderByDescending(s => s.dmg).FirstOrDefault();
            _stPen.Text = (pen * 100).ToString("0.0") + "%";
            _stReduce.Text = reduce > 0 ? (reduce * 100).ToString("0.0") + "%" : "未填防御";
            _stAtk.Text = skills.Count > 0 ? Math.Round(best.atk).ToString("N0") : "—";
            _stHit.Text = skills.Count > 0 ? Math.Round(best.dmg).ToString("N0") : "—";
            _outSub.Text = $"{Str(r, "dungeon")} · {Str(r, "target")}（{Str(r, "targetTier")}）· 最高伤害技能：{(skills.Count > 0 ? best.name : "—")}";

            // 面板
            if (r.TryGetProperty("panel", out var panel))
            {
                var pg = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                string[] names = { "护甲", "魔抗", "锋利(近物攻)", "力量(远物攻)", "法强", "精灵近战加成" };
                string[] keys = { "armor", "resistance", "sharp", "force", "spell", "meleeAtk" };
                for (int i = 0; i < keys.Length; i++)
                {
                    pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = Math.Round(Dbl(panel, keys[i])).ToString("N0"),
                        FontSize = 17, FontWeight = FontWeights.Black,
                        FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
                    });
                    sp.Children.Add(new TextBlock
                    {
                        Text = names[i], FontSize = 11,
                        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                    });
                    Grid.SetColumn(sp, i);
                    pg.Children.Add(sp);
                }
                _result.Children.Add(pg);
            }

            AddRow("目标", $"{Str(r, "dungeon")} · {Str(r, "target")}（{Str(r, "targetTier")} / {Str(r, "mobType")}）");
            AddRow($"主手 T{Int(r, "mainTier")}", "破甲值 " + Int(r, "tierValue"));
            AddRow("破甲率", $"{pen * 100:0.0}%（{pen:0.0000}）");
            AddRow("副本攻等", r.TryGetProperty("atkLevel", out var al) ? al.GetRawText() : "-");
            AddRow("跨T增益", Dbl(r, "crossGain") > 1 ? "×" + Dbl(r, "crossGain").ToString("0.0000") : "未计算");
            if (reduce > 0) AddRow($"防御免伤（防御 {Dbl(r, "myDefense"):N0}）", (reduce * 100).ToString("0.0") + "%");

            if (skills.Count > 0)
            {
                _result.Children.Add(new TextBlock
                {
                    Text = "分技能伤害", FontSize = 13, FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 12, 0, 4),
                });
                var head = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                string[] hs = { "技能", "攻击力", "单次伤害" };
                for (int i = 0; i < 3; i++)
                {
                    var tb = new TextBlock
                    {
                        Text = hs[i], FontSize = 11,
                        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                        HorizontalAlignment = i > 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    };
                    Grid.SetColumn(tb, i);
                    head.Children.Add(tb);
                }
                _result.Children.Add(head);

                foreach (var (name, atk, dmg) in skills)
                {
                    var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                    var a = new TextBlock { Text = name, FontSize = 12 };
                    var b = new TextBlock
                    {
                        Text = Math.Round(atk).ToString("N0"), FontSize = 12,
                        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                        HorizontalAlignment = HorizontalAlignment.Right,
                    };
                    var c = new TextBlock
                    {
                        Text = Math.Round(dmg).ToString("N0"), FontSize = 12,
                        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                        HorizontalAlignment = HorizontalAlignment.Right,
                    };
                    Grid.SetColumn(a, 0); Grid.SetColumn(b, 1); Grid.SetColumn(c, 2);
                    row.Children.Add(a); row.Children.Add(b); row.Children.Add(c);
                    _result.Children.Add(row);
                }
            }

            if (r.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
            {
                _result.Children.Add(new TextBlock
                {
                    Text = "计算过程", FontSize = 13, FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 12, 0, 4),
                });
                foreach (var s in steps.EnumerateArray())
                    _result.Children.Add(new TextBlock
                    {
                        Text = "· " + (s.GetString() ?? ""), FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                        Margin = new Thickness(0, 0, 0, 2),
                    });
            }
        }
        catch (Exception ex)
        {
            _result.Children.Add(Muted("结果解析失败：" + ex.Message));
        }
    }

    void AddRow(string label, string value)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var a = new TextBlock
        {
            Text = label, FontSize = 12,
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
        };
        var b = new TextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(a, 0); Grid.SetColumn(b, 1);
        g.Children.Add(a); g.Children.Add(b);
        _result.Children.Add(g);
    }

    // ==================== 小工具 ====================

    static SolidColorBrush Brush(string hex)
    {
        try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return Brushes.Transparent; }
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    static double Dbl(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}
