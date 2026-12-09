using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NkHubNative.Views;

/// <summary>图鉴里的一条物品。</summary>
public sealed class CatalogItem
{
    public string ItemId { get; init; } = "";
    public string Name { get; init; } = "";
    public string CatName { get; init; } = "";
    public string IconUrl { get; init; } = "";
    public int Variants { get; init; }
    public string VariantText => Variants > 1 ? $"x{Variants} 变体" : "";
}

/// <summary>
/// 奶块数据总览（对齐 0.30.2 的 tool-catalog / 90-catalog.js）：
/// 统计 + 搜索 + 分类条 + 图鉴网格 + 分页。
/// </summary>
public partial class CatalogTool : UserControl, BoxTool
{
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    string _cat = "all";
    int _page = 1;
    int _pages = 1;

    public CatalogTool()
    {
        InitializeComponent();
        _debounce.Tick += (_, _) => { _debounce.Stop(); _page = 1; Load(); };
    }

    public void OnOpen() => _ = OpenAsync();

    async Task OpenAsync()
    {
        await Api.ProbeAsync();
        await LoadAsync();
    }

    int _loadGen;

    void Load() => _ = LoadAsync();

    async Task LoadAsync()
    {
        int gen = ++_loadGen;
        string url = $"/api/catalog?cat={Uri.EscapeDataString(_cat)}&q={Uri.EscapeDataString(CatQ.Text.Trim())}&page={_page}&size=120";

        string json;
        try { json = await Task.Run(() => Api.Get(url)); }
        catch (Exception ex) { PageText.Text = "取数失败：" + ex.Message; return; }
        if (gen != _loadGen) return;
        if (string.IsNullOrEmpty(json)) { PageText.Text = "后端无响应"; return; }

        var items = new List<CatalogItem>();
        var cats = new List<(string key, string name, long count)>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;

            CatAll.Text = Long(r, "allCount").ToString("N0");
            CatShown.Text = Long(r, "total").ToString("N0");
            CatNoIcon.Text = Long(r, "noIconCount").ToString("N0");
            _pages = Math.Max(1, Int(r, "pages"));
            _page = Math.Max(1, Int(r, "page"));

            if (r.TryGetProperty("cats", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var c in cs.EnumerateArray())
                    cats.Add((Str(c, "key"), Str(c, "name"), Long(c, "count")));

            if (r.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
                foreach (var it in rows.EnumerateArray())
                    items.Add(new CatalogItem
                    {
                        ItemId = Str(it, "itemId"),
                        Name = Str(it, "name"),
                        CatName = Str(it, "catName"),
                        IconUrl = IconUrl(Str(it, "icon")),
                        Variants = Int(it, "variants"),
                    });
        }
        catch (Exception ex)
        {
            Diag.Warn("图鉴解析失败: " + ex.Message);
            PageText.Text = "解析失败：" + ex.Message;
        }

        CatCount.Text = cats.Count.ToString();
        CatGrid.ItemsSource = null;
        CatGrid.ItemsSource = items;
        BuildChips(cats);
        PageText.Text = $"第 {_page} / {_pages} 页 · 本页 {items.Count} 条";
    }

    void BuildChips(List<(string key, string name, long count)> cats)
    {
        Chips.Children.Clear();
        Chips.Children.Add(Chip("全部", "all", 0));
        foreach (var (key, name, count) in cats) Chips.Children.Add(Chip(name, key, count));
    }

    RadioButton Chip(string label, string key, long count)
    {
        string text = label;
        if (label != "全部") text = count > 0 ? $"{label}（{count}）" : label;
        var rb = new RadioButton
        {
            Content = text,
            Tag = key,
            GroupName = "cat",
            Style = (Style)FindResource("SegButton"),
            IsChecked = _cat == key,
            Margin = new Thickness(0, 0, 6, 6),
        };
        rb.Checked += (s, _) =>
        {
            if (s is RadioButton r && r.Tag is string v)
            {
                _cat = v;
                _page = 1;
                Load();
            }
        };
        return rb;
    }

    // ==================== 交互 ====================

    void CatQ_TextChanged(object sender, TextChangedEventArgs e)
    {
        CatQHint.Visibility = CatQ.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _debounce.Stop();
        _debounce.Start();
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        CatQ.Text = "";
        CatQHint.Visibility = Visibility.Visible;
        _page = 1;
        Load();
    }

    void Prev_Click(object sender, RoutedEventArgs e)
    {
        if (_page <= 1) return;
        _page--;
        Load();
    }

    void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_page >= _pages) return;
        _page++;
        Load();
    }

    // ==================== 小工具 ====================

    static string IconUrl(string icon)
    {
        if (!Api.Online) return "";
        var name = string.IsNullOrEmpty(icon) ? "no_icon.png" : icon;
        return $"{Api.BaseUrl}/icon/{Uri.EscapeDataString(name)}?k=20261113a";
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    static long Long(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;
}
