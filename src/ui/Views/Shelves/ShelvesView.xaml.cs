using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace NkHubNative.Views;

/// <summary>
/// 货架（对齐 0.30.2 的 page-shelf / 90-shelf.js）：
/// 统计 + 搜索/在售筛选 + 商品台账（图标、位置、售价、状态、属性、更新、删除）。
/// </summary>
public partial class ShelvesView : UserControl, IRefreshable
{
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    List<ShelfLine> _all = new();
    string _seg = "";

    public ShelvesView()
    {
        InitializeComponent();
        _debounce.Tick += (_, _) => { _debounce.Stop(); Load(); };
        Loaded += (_, _) => Load();
    }

    public void OnShown() => Load();

    // 加载代际：搜索/切段/刷新会反复触发，只认最后一次结果，
    // 避免后台旧请求晚回来覆盖新数据。
    int _loadGen;

    void Load() => _ = LoadAsync();

    async Task LoadAsync()
    {
        if (SfList == null) return;   // InitializeComponent 期间 IsChecked 会先触发一次
        int gen = ++_loadGen;
        if (!await Api.ProbeAsync()) { SetHint("后端未连接"); return; }

        // 同步 HTTP 挪到线程池，否则切到这一页时会把入场动画一起卡住
        string q = SfQ.Text.Trim();
        string json;
        try { json = await Task.Run(() => Api.Get("/api/shelves?q=" + Uri.EscapeDataString(q))); }
        catch (Exception ex) { Diag.Warn("货架取数失败: " + ex.Message); return; }
        if (gen != _loadGen) return;

        var lines = new List<ShelfLine>();
        string? parseError = null;

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            var r = doc.RootElement;

            // 统计
            if (r.TryGetProperty("stats", out var st))
            {
                SfCount.Text = Long(st, "shelves").ToString("N0");
                SfItems.Text = Long(st, "items").ToString("N0");
                SfSale.Text = Long(st, "sale").ToString("N0");
                SfSold.Text = Long(st, "sold").ToString("N0");
            }

            if (r.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
                foreach (var s in rows.EnumerateArray())
                {
                    string coord = Str(s, "coord");
                    string worldName = Str(s, "worldName");
                    int worldNo = Int(s, "worldNo");
                    int worldId = Int(s, "world");
                    string where = (worldName.Length > 0 ? worldName : worldNo > 0 ? "世界" + worldNo : "世界未知")
                                   + " · " + coord;
                    string lastText = Str(s, "lastText");

                    if (!s.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) continue;
                    foreach (var it in items.EnumerateArray())
                    {
                        bool sold = it.TryGetProperty("sold", out var so) && so.ValueKind == JsonValueKind.True;
                        if (_seg == "sale" && sold) continue;
                        if (_seg == "sold" && !sold) continue;

                        int slot = Int(it, "slot");
                        long priceCount = Long(it, "priceCount");
                        string priceName = Str(it, "priceName");

                        var attrs = new List<AttrChip>();
                        if (it.TryGetProperty("enchants", out var en) && en.ValueKind == JsonValueKind.Array)
                            foreach (var e in en.EnumerateArray())
                            {
                                string nm = Str(e, "name");
                                if (nm.Length > 0) attrs.Add(new AttrChip { Text = nm, Brush = Ink() });
                            }
                        bool hasDur = it.TryGetProperty("hasDurability", out var hd) && hd.ValueKind == JsonValueKind.True;
                        if (hasDur)
                        {
                            long worn = Long(it, "durableWorn");
                            long max = Long(it, "durableMax");
                            attrs.Add(new AttrChip
                            {
                                Text = "耐久 " + worn.ToString("N0") + (max > 0 ? " / " + max.ToString("N0") : ""),
                                Brush = Gray(),
                            });
                        }
                        if (it.TryGetProperty("gemList", out var gl) && gl.ValueKind == JsonValueKind.Array)
                            foreach (var g in gl.EnumerateArray())
                            {
                                string gn = Str(g, "name");
                                if (gn.Length > 0)
                                    attrs.Add(new AttrChip { Text = gn, Brush = Blue(), Kind = "gem" });
                                if (g.TryGetProperty("effects", out var eff) && eff.ValueKind == JsonValueKind.Array)
                                    foreach (var e in eff.EnumerateArray())
                                    {
                                        string en2 = Str(e, "name");
                                        if (en2.Length > 0)
                                            attrs.Add(new AttrChip
                                            {
                                                Text = en2 + (Int(e, "level") > 0 ? Int(e, "level").ToString() : ""),
                                                Brush = Blue(),
                                                Kind = "gemEff",
                                            });
                                    }
                            }

                        lines.Add(new ShelfLine
                        {
                            Coord = coord,
                            WorldId = worldId,
                            WorldNo = worldNo,
                            WorldNoSrc = Str(s, "worldNoSrc"),
                            IconUrl = IconUrl(Str(it, "icon")),
                            CountText = Long(it, "count").ToString("N0"),
                            Name = Str(it, "name"),
                            Where = where + " · 槽" + (slot > 0 ? slot.ToString() : "-"),
                            PriceText = priceCount > 0 ? priceCount.ToString("N0") + " " + priceName : "价格未知",
                            PriceIconUrl = priceCount > 0 ? IconUrl(Str(it, "priceIcon")) : "",
                            Sold = sold,
                            Attrs = attrs,
                            LastText = lastText,
                        });
                    }
                }
        }
        catch (Exception ex)
        {
            Diag.Warn("货架解析失败: " + ex.Message);
            parseError = "解析失败：" + ex.Message;
        }

        if (gen != _loadGen) return;   // 解析期间又发起了新加载，别用旧结果覆盖

        // 没有错误就把标题旁的提示收起来（以前写完不清理，「后端未连接」会一直挂着）
        SetHint(parseError);
        _all = lines;
        SfList.ItemsSource = null;
        SfList.ItemsSource = _all;
        SfEmpty.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 标题旁的提示只在有话说时显示：原来它是常驻解释文案，删掉默认文案后
    /// 空串还留着 Margin 会多一道缝，所以统一在这里收起 / 展开。
    /// </summary>
    void SetHint(string? text)
    {
        SfHint.Text = text ?? "";
        SfHint.Visibility = string.IsNullOrEmpty(SfHint.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    static Brush Ink() => new SolidColorBrush(Color.FromRgb(0xE9, 0xC9, 0x7C));    static Brush Gray() => new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
    static Brush Blue() => new SolidColorBrush(Color.FromRgb(0x7C, 0xB3, 0xFF));

    static string IconUrl(string icon)
    {
        if (!Api.Online) return "";
        var name = string.IsNullOrEmpty(icon) ? "no_icon.png" : icon;
        return $"{Api.BaseUrl}/icon/{Uri.EscapeDataString(name)}?k=20261113a";
    }

    // ==================== 交互 ====================

    void SfQ_TextChanged(object sender, TextChangedEventArgs e)
    {
        SfQHint.Visibility = SfQ.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _debounce.Stop();
        _debounce.Start();
    }

    void Seg_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string v)
        {
            _seg = v;
            Load();
        }
    }

    void Refresh_Click(object sender, RoutedEventArgs e) => Load();

    async void DeleteShelf_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not ShelfLine line) return;
        if (MessageBox.Show(Window.GetWindow(this)!,
                $"删除这个摊位（{line.Where}）的货架记录？\n\n坐标相同的商品会一起删掉。", "确认",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var resp = await Task.Run(() => Api.PostJson("/api/shelves/delete", new { coord = line.Coord }));
        Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : "已删除");
        Load();
    }

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    static long Long(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;
}
