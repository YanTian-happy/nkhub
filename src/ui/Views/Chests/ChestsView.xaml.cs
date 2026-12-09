using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NkHubNative.Views;

/// <summary>
/// 箱子内容页（对齐 0.30.2 的 ui/src/js/50-chest.js）：
/// 统计条 + 搜索 + 全仓聚合 / 单箱视图 / 检索结果，侧栏是箱子列表。
/// </summary>
public partial class ChestsView : UserControl, IRefreshable, IShellPage, IEditableShell, ISseAware
{
    // 与 10-core.js 的 STACK_SIZE / NO_STACK_PAT 保持一致
    const int StackSize = 99;
    static readonly Regex NoStack = new(
        "weaponry:|armory:|tool_|_tool|_ring_|_ring$|necklace|hairdress|gemstone|jewel|trinket|cloak|belt|_armor|armor_|_sword|_bow|_staff|_axe|_pickaxe|_shovel",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    // 抓包事件很密：自动刷新最多 2 秒一次，避免页面被反复重建
    readonly DispatcherTimer _sseThrottle = new() { Interval = TimeSpan.FromSeconds(2) };

    // 聚合卡片：先建前 120 张，其余点「显示全部」再补；分批往 UI 里加，别一次把 UI 线程卡住
    const int AggFirstPage = 120;
    const int AggBatch = 20;
    readonly ObservableCollection<AggCard> _aggItems = new();
    List<AggCard> _aggAll = new();
    CancellationTokenSource? _aggCts;
    int _aggGen;
    bool _aggDirty = true, _aggComplete, _showAllAgg, _ssePending;

    List<ChestCard> _chests = new();
    ListBox _sideList = null!;
    TextBlock _sideEmpty = null!;
    Grid _sideHost = null!;
    ChestCard? _cur;
    string _view = "agg";
    string _filter = "";
    bool _editMode, _syncing, _suppressSearch, _bootSwitchLoading;

    public ChestsView()
    {
        InitializeComponent();
        AggFlow.ItemsSource = _aggItems;
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); RunSearch(); };
        _sseThrottle.Tick += (_, _) =>
        {
            _sseThrottle.Stop();
            if (!_ssePending) return;
            _ssePending = false;
            LoadAll();
        };
        SearchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _searchDebounce.Stop(); RunSearch(); } };
        Loaded += (_, _) => LoadBootSwitch();
    }

    // ==================== IShellPage ====================

    public string SideTitle => "箱子列表";
    public string SideActionText => "刷新箱子";
    public bool ShowSideEditButton => true;

    public FrameworkElement CreateSide()
    {
        _sideEmpty = new TextBlock
        {
            Text = "还没有抓到箱子",
            FontSize = 12,
            Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        _sideList = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Style = (Style)Application.Current.FindResource("NkSideList"),
            ItemContainerStyle = (Style)Application.Current.FindResource("SideItem"),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_sideList, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_sideList, true);
        VirtualizingPanel.SetVirtualizationMode(_sideList, VirtualizationMode.Recycling);
        // 关键一行：WPF 虚拟化列表默认按"项"滚动（ScrollUnit=Item，.NET 8 仍是默认），
        // 滚轮一格跳一整行，看起来一顿一顿；改 Pixel 才是连续滚动。
        // 这是桌面特有的坑：Web 的 overflow:auto 天生像素滚动，WPF 不是。
        VirtualizingPanel.SetScrollUnit(_sideList, ScrollUnit.Pixel);
        _sideList.ItemTemplate = BuildSideTemplate();
        _sideList.SelectionChanged += Side_SelectionChanged;

        _sideHost = new Grid();
        _sideHost.Children.Add(_sideList);
        _sideHost.Children.Add(_sideEmpty);
        return _sideHost;
    }

    static DataTemplate BuildSideTemplate()
    {
        var sp = new FrameworkElementFactory(typeof(StackPanel));

        var top = new FrameworkElementFactory(typeof(Grid));
        var c0 = new FrameworkElementFactory(typeof(ColumnDefinition)); c0.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        var c1 = new FrameworkElementFactory(typeof(ColumnDefinition)); c1.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        top.AppendChild(c0); top.AppendChild(c1);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("DisplayName"));
        name.SetValue(TextBlock.FontSizeProperty, 12.0);
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        name.SetValue(TextBlock.ForegroundProperty, Application.Current.FindResource("InkBrush"));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetValue(Grid.ColumnProperty, 0);
        top.AppendChild(name);

        var count = new FrameworkElementFactory(typeof(TextBlock));
        count.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("CountText"));
        count.SetValue(TextBlock.FontSizeProperty, 12.0);
        count.SetValue(TextBlock.ForegroundProperty, Application.Current.FindResource("Text3Brush"));
        count.SetValue(TextBlock.FontWeightProperty, FontWeights.Normal);
        count.SetValue(TextBlock.FontFamilyProperty, Application.Current.FindResource("MonoFont"));
        count.SetValue(Grid.ColumnProperty, 1);
        top.AppendChild(count);
        sp.AppendChild(top);

        var sub = new FrameworkElementFactory(typeof(TextBlock));
        sub.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("SubText"));
        sub.SetValue(TextBlock.FontSizeProperty, 11.0);
        sub.SetValue(TextBlock.ForegroundProperty, Application.Current.FindResource("Text3Brush"));
        sub.SetValue(TextBlock.MarginProperty, new Thickness(0, 2, 0, 0));
        sub.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        sp.AppendChild(sub);

        return new DataTemplate { VisualTree = sp };
    }

    /// <summary>命令面板里点物品时跳过来直接检索</summary>
    public void SearchFor(string q)
    {
        _suppressSearch = true;
        SearchBox.Text = q;
        _suppressSearch = false;
        SearchHint.Visibility = Visibility.Collapsed;
        RunSearch();
    }

    public void SideAction() => LoadAll();

    public void OnSideFilterChanged(string text)
    {
        _filter = text.Trim();
        RenderSide();
    }

    // ==================== 载入 ====================

    public void OnShown()
    {
        LoadAll();
        if (AppArgs.Current.View is { Length: > 0 } v) SetView(v);
        if (AppArgs.Current.Coord is { Length: > 0 } coord && _chests.FirstOrDefault(c => c.Coord == coord) is { } chest)
        {
            _sideList.SelectedItem = chest;
        }
        if (AppArgs.Current.Query is { Length: > 0 } q)
        {
            _suppressSearch = true;
            SearchBox.Text = q;
            _suppressSearch = false;
            SearchHint.Visibility = Visibility.Collapsed;
            BtnClearSearch.Visibility = Visibility.Visible;
            RunSearch();
        }
    }

    public void OnServerEvent(string name)
    {
        if (!name.Contains("chest", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("box", StringComparison.OrdinalIgnoreCase))
            return;

        // 只标记待刷新，由 2 秒节流统一触发：开箱事件很密，直接重载会把页面反复重建
        _ssePending = true;
        if (!_sseThrottle.IsEnabled) _sseThrottle.Start();
    }

    // 加载代际：SSE 事件/连点刷新会反复触发，只认最后一次的结果，
    // 避免旧请求晚回来把新数据覆盖掉（后台线程回 UI 的经典竞态）。
    int _loadGen;

    void LoadAll() => _ = LoadAllAsync();

    async Task LoadAllAsync()
    {
        int gen = ++_loadGen;
        Api.Probe();
        if (!Api.Online)
        {
            ChCount.Text = ChTypes.Text = ChTotal.Text = "-";
            return;
        }

        // Api.Get 内部是 GetAwaiter().GetResult()（同步阻塞），必须挪到线程池。
        // 放在 UI 线程会把页面渲染和动画一起卡住——这就是切页/刷新"卡一下"的根因。
        // 同时取 /api/overview：它已经有全仓数量总和（totalCount = Σ每件物品数量），
        // 不用在界面上自己再求和，也不会和后端口径不一致。
        string json = "", ovJson = "";
        try
        {
            (json, ovJson) = await Task.Run(() => (Api.Get(Routes.Chests), Api.Get(Routes.Overview)));
        }
        catch (Exception ex) { Diag.Warn("箱子列表请求失败: " + ex.Message); return; }

        if (gen != _loadGen) return;   // 期间又发起了新的加载，这次结果作废

        var list = new List<ChestCard>();
        long types = 0, total = 0;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            foreach (var c in doc.RootElement.EnumerateArray())
            {
                int slots = Int(c, "slotCount");
                int cap = Int(c, "capacity");
                long entries = Long(c, "itemEntries");
                types += entries;
                total += slots;
                string coord = Str(c, "coord");
                string label = Str(c, "label");
                long lastMs = Long(c, "lastSeenMs");
                list.Add(new ChestCard
                {
                    Coord = coord,
                    Label = label,
                    DisplayName = label.Length > 0 ? label : "（无标签）",
                    CountText = cap > 0 ? $"{slots}/{cap}" : slots.ToString(),
                    SubText = $"{coord} · {slots} 格 · {Ago(lastMs)}",
                    LastSeenMs = lastMs,
                    ColorHex = Str(c, "color"),
                    DotBrush = ColorBrush(Str(c, "color")),
                });
            }
        }
        catch (Exception ex) { Diag.Warn("箱子列表解析失败: " + ex.Message); }

        _chests = list.OrderByDescending(c => c.LastSeenMs).ToList();
        ChCount.Text = Fmt(_chests.Count);
        ChTypes.Text = Fmt(types);

        // 物品总件数 = 全仓数量总和。以前这里取 ΣslotCount，而落库时
        // itemEntries 和 slotCount 被写成同一个数（57-capture-import.cs），
        // 于是「物品种类」和「物品总件数」永远显示成一样的两个数字。
        long totalQty = 0;
        try
        {
            using var ov = JsonDocument.Parse(string.IsNullOrEmpty(ovJson) ? "{}" : ovJson);
            if (ov.RootElement.TryGetProperty("totalCount", out var tc) &&
                tc.ValueKind == JsonValueKind.Number)
                tc.TryGetInt64(out totalQty);
        }
        catch (Exception ex) { Diag.Warn("总览统计解析失败: " + ex.Message); }
        ChTotal.Text = Fmt(totalQty > 0 ? totalQty : total);

        var keep = _cur != null ? _chests.FirstOrDefault(c => c.Coord == _cur.Coord) : null;
        _cur = keep ?? _chests.FirstOrDefault();

        _aggDirty = true;
        RenderSide();
        // 只有当前是聚合视图才建聚合卡片；单箱/检索视图不再白建 400 张卡
        if (_view == "agg") LoadAgg();
        else if (_view == "one" && _cur != null) LoadItems();
    }

    void RenderSide()
    {
        if (_sideList == null) return;
        var rows = _chests.Where(c =>
            _filter.Length == 0 ||
            c.Label.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
            c.Coord.Contains(_filter, StringComparison.OrdinalIgnoreCase)).ToList();

        _syncing = true;
        _sideList.ItemsSource = rows;
        if (_cur != null && rows.Contains(_cur)) _sideList.SelectedItem = _cur;
        _sideList.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _sideEmpty.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _syncing = false;
    }

    // ==================== 聚合卡片（分批建，避免一次卡住 UI） ====================

    void LoadAgg()
    {
        _aggDirty = false;
        _aggComplete = false;

        _aggCts?.Cancel();
        var cts = new CancellationTokenSource();
        _aggCts = cts;
        int gen = ++_aggGen;

        AggFooter.Visibility = Visibility.Visible;
        AggNote.Text = "正在加载聚合…";
        BtnShowAll.Visibility = Visibility.Collapsed;
        // 页脚已经写着「正在加载聚合…」，页头不再重复一句

        _ = LoadAggAsync(gen, cts);
    }

    async Task LoadAggAsync(int gen, CancellationTokenSource cts)
    {
        List<AggCard> cards;
        try
        {
            // HTTP + 解析放后台线程；回来的第一批卡片再分批倒进 UI
            cards = await Task.Run(() => ParseAggCards(Api.Get("/api/rank?limit=400")));
        }
        catch (Exception ex) { Diag.Warn("聚合加载失败: " + ex.Message); cards = new(); }

        if (cts.IsCancellationRequested || gen != _aggGen) return;

        _aggAll = cards;
        _aggItems.Clear();
        int limit = _showAllAgg ? cards.Count : Math.Min(AggFirstPage, cards.Count);
        FillAgg(gen, 0, limit);
    }

    void FillAgg(int gen, int start, int end)
    {
        if (gen != _aggGen || _aggCts?.IsCancellationRequested == true) return;
        if (!_showAllAgg) end = Math.Min(end, AggFirstPage);

        int stop = Math.Min(end, _aggAll.Count);
        int batchEnd = Math.Min(stop, start + AggBatch);
        for (int i = start; i < batchEnd; i++) _aggItems.Add(_aggAll[i]);

        if (batchEnd < stop)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => FillAgg(gen, batchEnd, end)));
        else
        {
            _aggComplete = true;
            UpdateAggFooter();
        }
    }

    /// <summary>箱子没有标签时显示的占位名，页面各处统一用这一份，避免出现「当前： @ 1,2,3」。</summary>
    static string ChestLabel(ChestCard c) => c.Label.Length > 0 ? c.Label : "（无标签）";

    /// <summary>
    /// 页头副标题：只有真的有话说时才显示。
    /// 以前各处直接写 ChestSub.Text = ""，TextBlock 虽然没字，外层 Margin 还留着 10px，
    /// 标题右边会多一道空缝；统一走这里，空串就整体收起。
    /// </summary>
    void SetSub(string? text)
    {
        ChestSub.Text = text ?? "";
        ChestSub.Visibility = string.IsNullOrEmpty(ChestSub.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateAggFooter()
    {
        if (_aggAll.Count == 0)
        {
            AggFooter.Visibility = Visibility.Collapsed;
            if (_view == "agg") SetSub("这个仓库还没有物品记录");
            return;
        }

        AggFooter.Visibility = Visibility.Visible;
        // 「共 N 种 · 显示前 M 种」只在页脚说一次，页头不再重复
        if (_view == "agg") SetSub("");
        bool limited = !_showAllAgg && _aggAll.Count > AggFirstPage && _aggItems.Count >= AggFirstPage;
        if (limited)
        {
            AggNote.Text = $"共 {_aggAll.Count} 种 · 显示前 {AggFirstPage} 种";
            BtnShowAll.Content = $"显示全部 {_aggAll.Count} 种";
            BtnShowAll.Visibility = Visibility.Visible;
        }
        else
        {
            AggNote.Text = $"共 {_aggAll.Count} 种";
            BtnShowAll.Visibility = Visibility.Collapsed;
        }
    }

    void BtnShowAll_Click(object sender, RoutedEventArgs e)
    {
        if (_showAllAgg || _aggAll.Count <= AggFirstPage) return;
        _showAllAgg = true;
        UpdateAggFooter();
        FillAgg(_aggGen, _aggItems.Count, _aggAll.Count);
    }

    /// <summary>离开聚合视图时停掉还在补的卡片，回来时按需重建。</summary>
    void StopAggFill()
    {
        _aggCts?.Cancel();
        if (!_aggComplete) _aggDirty = true;
    }

    static List<AggCard> ParseAggCards(string json)
    {
        var cards = new List<AggCard>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            foreach (var it in doc.RootElement.EnumerateArray())
            {
                string name = Str(it, "name");
                if (name.Length == 0) name = Str(it, "itemId");
                long tot = Long(it, "total");
                int slots = Int(it, "slots");
                int chests = Int(it, "chests");
                bool stackable = it.TryGetProperty("stackable", out var st) && st.ValueKind == JsonValueKind.True;
                int gems = Int(it, "gems");
                string sub = $"{chests} 个箱子 · {slots} 格";
                if (stackable && tot >= StackSize) sub += $" · {tot / StackSize}/组";
                if (gems > 0) sub += $" · 宝石 {gems}";
                cards.Add(new AggCard
                {
                    ItemId = Str(it, "itemId"),
                    Name = name,
                    IconUrl = IconUrl(Str(it, "icon")),
                    StacksText = stackable ? GroupText(tot) : null,
                    NumText = Fmt(tot),
                    SubText = sub,
                });
            }
        }
        catch (Exception ex) { Diag.Warn("聚合解析失败: " + ex.Message); }
        return cards;
    }

    // 单箱物品也走异步：点箱子时同步 HTTP 会让"点击→列表"之间卡一下
    int _itemsGen;

    void LoadItems() => _ = LoadItemsAsync();

    async Task LoadItemsAsync()
    {
        if (_cur == null) return;
        int gen = ++_itemsGen;
        var cur = _cur;
        ChEditName.Text = ChestLabel(cur) + " @ " + cur.Coord;
        // 选到箱子之后页头就不用再提示「左侧选择箱子」了（启动时 SetView 早于选箱）
        if (_view == "one") SetSub("");

        string json;
        try { json = await Task.Run(() => Api.Get($"/api/chest/items?coord={Uri.EscapeDataString(cur.Coord)}")); }
        catch (Exception ex) { Diag.Warn("单箱物品请求失败: " + ex.Message); return; }

        if (gen != _itemsGen || !ReferenceEquals(_cur, cur)) return;   // 用户已经切到别的箱子

        var rows = new List<ItemLine>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            foreach (var it in doc.RootElement.EnumerateArray())
                rows.Add(ParseItem(it));
        }
        catch (Exception ex) { Diag.Warn("单箱物品解析失败: " + ex.Message); }

        var groups = Group(rows);
        OneList.ItemsSource = groups;
        OneEmpty.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderChange();
    }

    // 与 50-chest.js 保持一致的分组：可堆叠按 itemId 合并，装备按槽位单独成组
    static List<GroupRow> Group(List<ItemLine> rows)
    {
        var map = new Dictionary<string, List<ItemLine>>();
        var order = new List<string>();
        foreach (var r in rows)
        {
            bool stackable = IsStackable(r.ItemId);
            string key = stackable ? (r.ItemId.Length > 0 ? r.ItemId : "s" + r.Slot) : "eq:" + r.Slot;
            if (!map.TryGetValue(key, out var g)) { g = new(); map[key] = g; order.Add(key); }
            g.Add(r);
        }

        var list = new List<GroupRow>();
        foreach (var key in order)
        {
            var slots = map[key];
            long total = slots.Sum(s => s.Count);
            bool stackable = IsStackable(slots[0].ItemId);
            int stacks = stackable ? (int)(total / StackSize) : 0;
            var rep = slots[0];
            list.Add(new GroupRow
            {
                Slots = slots.Count,
                Rep = rep,
                TotalText = Fmt(total),
                StackTag = stacks > 0 ? $"({stacks}/组)" : null,
                GroupText = stackable ? GroupText(total) : "—",
                Kids = slots.Count > 1 ? slots : new List<ItemLine>(),
            });
        }
        return list.OrderByDescending(g => ParseNum(g.TotalText)).ToList();
    }

    static long ParseNum(string s) => long.TryParse(s.Replace(",", ""), out var v) ? v : 0;

    ItemLine ParseItem(JsonElement it)
    {
        string name = Str(it, "name");
        string itemId = Str(it, "itemId");
        int count = Int(it, "count");
        string icon = Str(it, "icon");

        var enchants = new List<string>();
        if (it.TryGetProperty("enchants", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray())
            {
                string text = Str(e, "text");
                if (text.Length == 0) text = Str(e, "name");
                if (text.Length > 0) enchants.Add(text);
            }

        var gems = new List<GemRow>();
        if (it.TryGetProperty("gemList", out var gl) && gl.ValueKind == JsonValueKind.Array)
        {
            int idx = 1;
            foreach (var g in gl.EnumerateArray())
            {
                string gname = Str(g, "name");
                if (gname.Length == 0) gname = "宝石 #" + Int(g, "gem_id");
                var chips = new List<string>();
                if (g.TryGetProperty("effects", out var eff) && eff.ValueKind == JsonValueKind.Array)
                    foreach (var e in eff.EnumerateArray())
                    {
                        string en = Str(e, "name");
                        int lv = Int(e, "level");
                        chips.Add(en.Length > 0 ? en + (lv > 0 ? lv.ToString() : "") : "#" + Int(e, "id"));
                    }
                if (chips.Count == 0) chips.Add("未记录词条");
                gems.Add(new GemRow { IndexText = (idx++).ToString(), GemName = gname, Chips = chips });
            }
        }

        string durText = "";
        bool showDur = false;
        double barW = 0;
        string barColor = "#34D399";
        int worn = Int(it, "durableWorn");
        if (worn > 0)
        {
            int left = Math.Max(0, 65535 - worn);
            int pct = (int)Math.Round(left * 100.0 / 65535);
            durText = $"耐久 {Fmt(worn)}  {pct}%";
            showDur = true;
            barW = 52.0 * pct / 100.0;
            barColor = pct <= 10 ? "#E06C75" : pct <= 30 ? "#FBBF24" : "#34D399";
        }

        return new ItemLine
        {
            Slot = Int(it, "slot"),
            Name = name.Length > 0 ? name : "未知道具",
            Count = count,
            ItemId = itemId,
            IconUrl = IconUrl(icon),
            CountText = Fmt(count),
            GroupText = IsStackable(itemId) ? GroupText(count) : "—",
            DurabilityText = durText,
            ShowDurability = showDur,
            DurabilityBarWidth = barW,
            DurabilityColor = barColor,
            Enchants = enchants,
            Gems = gems,
        };
    }

    void RenderChange() => ChangeBox.Visibility = Visibility.Collapsed;

    // ==================== 检索 ====================

    void RunSearch()
    {
        string kw = SearchBox.Text.Trim();
        BtnClearSearch.Visibility = kw.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (kw.Length == 0)
        {
            SetView("agg");
            return;
        }

        SetView("search", reload: false);
        var json = Api.Get($"/api/item/search?q={Uri.EscapeDataString(kw)}&limit=200");
        var rows = new List<SearchRow>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            foreach (var it in doc.RootElement.EnumerateArray())
            {
                string name = Str(it, "name");
                string label = Str(it, "chestLabel");
                string match = Str(it, "match");
                rows.Add(new SearchRow
                {
                    Coord = Str(it, "coord"),
                    Name = name.Length > 0 ? name : "未知道具",
                    IconUrl = IconUrl(Str(it, "icon")),
                    WhereText = (label.Length > 0 ? label + "  " : "") + Str(it, "coord"),
                    CountText = Fmt(Long(it, "count")),
                    MatchText = match switch
                    {
                        "gem" => "宝石命中：" + Str(it, "gemText"),
                        "enchant" => "附魔命中：" + Str(it, "enchText"),
                        _ => "",
                    },
                });
            }
        }
        catch (Exception ex) { Diag.Warn("检索解析失败: " + ex.Message); }

        SearchList.ItemsSource = rows;
        SearchEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchEmpty.Text = $"没有匹配「{kw}」的物品";
        ChestTitle.Text = "检索结果";
        // 空态的引导语只在 SearchEmpty 里说一次，页头不再重复
        SetSub(rows.Count > 0 ? $"共 {rows.Count} 条 · 点条目跳到所在箱子" : "");
    }

    // ==================== 视图切换 ====================

    void SetView(string view, bool reload = true)
    {
        if (AggArea == null) return;
        _view = view;
        bool agg = view == "agg", one = view == "one", search = view == "search";
        AggArea.Visibility = agg ? Visibility.Visible : Visibility.Collapsed;
        OneArea.Visibility = one ? Visibility.Visible : Visibility.Collapsed;
        SearchArea.Visibility = search ? Visibility.Visible : Visibility.Collapsed;

        _syncing = true;
        ViewAgg.IsChecked = agg; ViewOne.IsChecked = one; ViewSearch.IsChecked = search;
        _syncing = false;

        if (!agg) StopAggFill();   // 离开聚合视图就停掉还没补完的卡片
        if (!reload) return;
        if (agg)
        {
            ChestTitle.Text = "全仓物品聚合";
            // 卡片自带 ToolTip 说明点击行为，页头不再重复一句
            if (_aggDirty || _aggItems.Count == 0) LoadAgg();
            else SetSub("");
        }
        else if (one)
        {
            ChestTitle.Text = "单箱视图";
            // 箱子名 / 坐标已经在下面工具栏里紧挨「删除此箱」，页头不再写第二遍
            SetSub(_cur != null ? "" : "左侧选择箱子");
            LoadItems();
        }
    }

    void View_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        if (sender is RadioButton rb && rb.Tag is string v) SetView(v);
    }

    // ==================== 交互 ====================

    void Side_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (_sideList.SelectedItem is not ChestCard c) return;
        _cur = c;
        if (_view == "one") LoadItems();
        else if (_view == "agg") SetView("one");
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnClearSearch.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_suppressSearch) return;
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    void BtnClearSearch_Click(object sender, RoutedEventArgs e)
    {
        _suppressSearch = true;
        SearchBox.Text = "";
        _suppressSearch = false;
        SearchHint.Visibility = Visibility.Visible;
        BtnClearSearch.Visibility = Visibility.Collapsed;
        SetView("agg");
    }

    void AggCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not AggCard card) return;
        _suppressSearch = true;
        SearchBox.Text = card.Name;
        _suppressSearch = false;
        SearchHint.Visibility = Visibility.Collapsed;
        RunSearch();
    }

    void JumpToChest_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not SearchRow row) return;
        var chest = _chests.FirstOrDefault(c => c.Coord == row.Coord);
        if (chest == null) { Msg("这个箱子已不在列表里（可能刚被删除）"); return; }

        _suppressSearch = true;
        SearchBox.Text = "";
        _suppressSearch = false;
        SearchHint.Visibility = Visibility.Visible;

        _cur = chest;
        _syncing = true;
        _sideList.SelectedItem = chest;
        _syncing = false;
        SetView("one", reload: false);
        LoadItems();
    }

    void GroupRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not GroupRow g) return;
        if (g.Expandable) g.IsOpen = !g.IsOpen;
    }

    // ==================== 删除 / 编辑 ====================

    void BtnDeleteChest_Click(object sender, RoutedEventArgs e)
    {
        if (_cur == null) { Msg("先在左侧选一个箱子"); return; }
        DeleteChests(new[] { _cur.Coord }, $"删除箱子「{_cur.DisplayName}」及其物品记录？");
    }

    void DeleteChests(IEnumerable<string> coords, string confirm)
    {
        var list = coords.ToList();
        if (list.Count == 0) return;
        if (MessageBox.Show(Window.GetWindow(this)!, confirm + "\n\n（只删箱子内容页的数据，不动抓包缓存）", "确认",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        string json = list.Count == 1
            ? Api.PostJson("/api/chest/delete", new { coord = list[0] })
            : Api.PostJson("/api/chest/delete-batch", new { coords = list });
        Msg(Api.MessageOf(json) is { Length: > 0 } m ? m : "已删除");
        _cur = null;
        ChEditName.Text = "未选择箱子";
        if (_view == "one") SetSub("左侧选择箱子");
        LoadAll();
    }

    public void ToggleSideEdit()
    {
        _editMode = !_editMode;
        (Window.GetWindow(this) as MainWindow)?.SetEditBar(_editMode);
        _sideList.SelectionMode = _editMode ? SelectionMode.Extended : SelectionMode.Single;
        if (!_editMode) _sideList.UnselectAll();
    }

    public void SelectAll()
    {
        if (!_editMode) return;
        _sideList.SelectAll();
    }

    public void DeleteSelected()
    {
        var coords = _sideList.SelectedItems.OfType<ChestCard>().Select(c => c.Coord).ToList();
        if (coords.Count == 0) { Msg("先在左侧点选箱子"); return; }
        DeleteChests(coords, $"删除选中的 {coords.Count} 个箱子及其物品记录？");
        ExitEdit();
    }

    public void RenameSelected()
    {
        var coords = _sideList.SelectedItems.OfType<ChestCard>().Select(c => c.Coord).ToList();
        if (coords.Count == 0) { Msg("先在左侧点选箱子"); return; }

        string? name = PromptDialog.Text(Window.GetWindow(this), "批量改名",
            $"给选中的 {coords.Count} 个箱子设置标签（留空 = 清除标签）：", "");
        if (name == null) return;

        int ok = 0;
        foreach (var c in coords)
            if (Api.OkOf(Api.PostJson("/api/chest/update", new { coord = c, label = name }))) ok++;
        Msg($"已改名 {ok}/{coords.Count}");
        LoadAll();
    }

    public void MarkColorSelected()
    {
        var coords = _sideList.SelectedItems.OfType<ChestCard>().Select(c => c.Coord).ToList();
        if (coords.Count == 0) { Msg("先在左侧点选箱子"); return; }

        string? color = PromptDialog.PickColor(Window.GetWindow(this), "标记颜色");
        if (color == null) return;

        int ok = 0;
        foreach (var c in coords)
            if (Api.OkOf(Api.PostJson("/api/chest/update", new { coord = c, color }))) ok++;
        Msg(color.Length == 0 ? $"已清除 {ok}/{coords.Count} 个箱子的颜色" : $"已标记 {ok}/{coords.Count} 个箱子");
        LoadAll();
    }
    public void ExitEdit()
    {
        _editMode = false;
        (Window.GetWindow(this) as MainWindow)?.SetEditBar(false);
        _sideList.SelectionMode = SelectionMode.Single;
        _sideList.UnselectAll();
    }

    // ==================== 开机自动抓包 ====================

    void LoadBootSwitch()
    {
        if (!Api.Probe()) return;
        var json = Api.Get(Routes.Settings);
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("autoCaptureChest", out var v))
            {
                _bootSwitchLoading = true;
                ChkAuto.IsChecked = v.ValueKind == JsonValueKind.True;
                _bootSwitchLoading = false;
            }
        }
        catch { }
    }

    void ChkAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (_bootSwitchLoading || !Api.Online) return;
        var r = Api.PostJson("/api/settings/save", new { autoCaptureChest = ChkAuto.IsChecked == true });
        if (!Api.OkOf(r)) Msg("保存失败（需要设置页权限）");
    }

    // ==================== 小工具 ====================

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static bool IsStackable(string itemId) =>
        itemId.Length > 0 && !NoStack.IsMatch(itemId) && (itemId.Contains(':') || true);

    static string GroupText(long total) => (total / (double)StackSize).ToString("0.00") + " 组";

    static string Fmt(long n) => n.ToString("N0");

    static string IconUrl(string icon)
    {
        if (!Api.Online) return "";
        var name = string.IsNullOrEmpty(icon) ? "no_icon.png" : icon;
        return $"{Api.BaseUrl}/icon/{Uri.EscapeDataString(name)}?k=20261113a";
    }

    static Brush? ColorBrush(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return (Brush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return null; }
    }

    static string Ago(long ms)
    {
        if (ms <= 0) return "-";
        var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
        var span = DateTimeOffset.Now - t;
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalHours < 1) return (int)span.TotalMinutes + " 分钟前";
        if (span.TotalDays < 1) return (int)span.TotalHours + " 小时前";
        if (span.TotalDays < 30) return (int)span.TotalDays + " 天前";
        return t.ToString("yyyy-MM-dd");
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    static long Long(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;
}
