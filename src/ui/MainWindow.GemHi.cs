using NkHubNative.Views;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NkHubNative;

/// <summary>
/// 宝石高亮面板：按「物理输出 / 法师输出 / 骑士 / 治疗 / 其他」分组列词条，
/// 点词条在 金 → 紫 → 浅蓝 → 无 之间循环，立即保存。
/// </summary>
public partial class MainWindow
{
    sealed class GemCat
    {
        public string Name = "";
        public List<string> Gems = new();
    }

    List<GemCat> _gemCats = new();
    bool _gemCatsLoaded;

    void BtnGemHi_Click(object sender, RoutedEventArgs e)
    {
        MoreOverlay.Visibility = Visibility.Collapsed;
        GemHiOverlay.Visibility = Visibility.Visible;
        Motion.FadeIn(GemHiOverlay, Motion.Overlay);
        BuildGemHiList();
    }

    void CloseGemHi_Click(object sender, RoutedEventArgs e) => GemHiOverlay.Visibility = Visibility.Collapsed;

    void GemHiClear_Click(object sender, RoutedEventArgs e)
    {
        GemHighlight.ClearAll();
        BuildGemHiList();
        Toast("已清除全部宝石高亮色");
    }

    void GemHiSearch_TextChanged(object sender, TextChangedEventArgs e) => BuildGemHiList();

    // ==================== 渲染 ====================

    void BuildGemHiList()
    {
        GemHiList.Children.Clear();
        var cats = LoadGemCats();
        string filter = GemHiSearch.Text.Trim();
        int shown = 0;

        foreach (var cat in cats)
        {
            var gems = cat.Gems
                .Where(g => filter.Length == 0 || g.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (gems.Count == 0) continue;
            shown += gems.Count;

            GemHiList.Children.Add(new TextBlock
            {
                Text = cat.Name,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(2, 8, 0, 6),
                Foreground = (Brush)FindResource("NkTextBrush"),
            });

            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var g in gems) wrap.Children.Add(GemChip(g));
            GemHiList.Children.Add(wrap);
        }

        if (shown == 0)
            GemHiList.Children.Add(new TextBlock
            {
                Text = "没有匹配的宝石属性",
                FontSize = 12,
                Foreground = (Brush)FindResource("NkText3Brush"),
                Margin = new Thickness(2, 8, 0, 0),
            });
    }

    FrameworkElement GemChip(string name)
    {
        string hex = GemHighlight.HexOf(name);
        bool colored = hex.Length > 0;

        var text = new TextBlock
        {
            Text = name,
            FontSize = 12,
            Foreground = colored
                ? GemHighlight.BrushOf(name) ?? (Brush)FindResource("NkTextBrush")
                : (Brush)FindResource("NkTextBrush"),
        };

        var chip = new Border
        {
            Child = text,
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 6, 6),
            CornerRadius = new CornerRadius(6),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = colored
                ? GemHighlight.TintOf(name, 0x2E) ?? (Brush)FindResource("NkWellBrush")
                : (Brush)FindResource("NkWellBrush"),
            BorderBrush = colored
                ? GemHighlight.BrushOf(name) ?? (Brush)FindResource("NkLineBrush")
                : (Brush)FindResource("NkLineBrush"),
            BorderThickness = new Thickness(colored ? 1.6 : 1),
        };

        chip.MouseLeftButtonUp += (_, _) =>
        {
            // 金 → 紫 → 浅蓝 → 无 循环
            string cur = GemHighlight.HexOf(name);
            string next = cur switch
            {
                "#E9C97C" => "#C792EA",
                "#C792EA" => "#7CB3FF",
                "#7CB3FF" => "",
                _ => "#E9C97C",
            };
            GemHighlight.Set(name, next);
            BuildGemHiList();
        };
        return chip;
    }

    // ==================== 分类词条数据 ====================

    List<GemCat> LoadGemCats()
    {
        if (_gemCatsLoaded && _gemCats.Count > 0) return _gemCats;

        var json = Api.Get("/api/gem/inlay/meta");
        if (string.IsNullOrEmpty(json))
        {
            try
            {
                string path = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NkHub", "data", "gem_inlay.json");
                if (System.IO.File.Exists(path)) json = System.IO.File.ReadAllText(path);
            }
            catch { }
        }

        var cats = new List<GemCat>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            if (doc.RootElement.TryGetProperty("categories", out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in arr.EnumerateArray())
                {
                    var cat = new GemCat
                    {
                        Name = c.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                            ? n.GetString() ?? "" : "",
                    };
                    if (c.TryGetProperty("gems", out var gems) && gems.ValueKind == JsonValueKind.Array)
                        foreach (var g in gems.EnumerateArray())
                        {
                            string s = g.ValueKind == JsonValueKind.String
                                ? g.GetString() ?? ""
                                : g.TryGetProperty("name", out var gn) && gn.ValueKind == JsonValueKind.String
                                    ? gn.GetString() ?? ""
                                    : "";
                            if (s.Length > 0 && !cat.Gems.Contains(s)) cat.Gems.Add(s);
                        }
                    if (cat.Name.Length > 0 && cat.Gems.Count > 0) cats.Add(cat);
                }
            }
        }
        catch (Exception ex) { Diag.Warn("宝石分类读取失败: " + ex.Message); }

        if (cats.Count == 0)
        {
            // 兜底：平铺 /api/gem/effects
            var flat = new GemCat { Name = "其他" };
            var fx = Api.Get("/api/gem/effects");
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(fx) ? "[]" : fx);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var g in doc.RootElement.EnumerateArray())
                    {
                        string s = g.ValueKind == JsonValueKind.String
                            ? g.GetString() ?? ""
                            : g.TryGetProperty("name", out var gn) && gn.ValueKind == JsonValueKind.String
                                ? gn.GetString() ?? ""
                                : "";
                        if (s.Length > 0 && !flat.Gems.Contains(s)) flat.Gems.Add(s);
                    }
            }
            catch { }
            if (flat.Gems.Count > 0) cats.Add(flat);
        }

        _gemCats = cats;
        _gemCatsLoaded = cats.Count > 0;
        return _gemCats;
    }

    // ==================== 全局宝石选择器（窗口级弹窗）====================

    GemPicker? _activePicker;

    public static void PickGem(Action<string> onPick)
    {
        if (Application.Current?.MainWindow is not MainWindow mw) return;
        mw.CloseGemPicker();
        var picker = new GemPicker(onPick);
        Grid.SetRowSpan(picker, 9);
        Grid.SetColumnSpan(picker, 9);
        Panel.SetZIndex(picker, 60);
        mw.TopOverlayHost.Children.Add(picker);
        mw._activePicker = picker;
        picker.Show();
    }

    void CloseGemPicker()
    {
        if (_activePicker == null) return;
        TopOverlayHost.Children.Remove(_activePicker);
        _activePicker = null;
    }
}
