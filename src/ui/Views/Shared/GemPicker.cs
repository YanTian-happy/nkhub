using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>
/// 全局宝石选择器（物理输出 / 法师输出 / 骑士 / 治疗 / 其他），
/// 芯片按宝石高亮色上色，点一下回调名字。宝石点数/镶嵌/模拟共用这一个。
/// </summary>
public sealed class GemPicker : Border
{
    readonly Action<string> _onPick;
    readonly TextBox _search;
    readonly StackPanel _list;

    public GemPicker(Action<string> onPick)
    {
        _onPick = onPick;

        Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0));
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Visibility = Visibility.Collapsed;
        Panel.SetZIndex(this, 50);

        _search = new TextBox
        {
            Style = (Style)Application.Current.FindResource("SearchBox"),
            Height = 30,
            Margin = new Thickness(0, 10, 0, 6),
        };
        _search.TextChanged += (_, _) => Build(_search.Text.Trim());
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) Hide();
        };

        _list = new StackPanel();

        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x11, 0x11, 0x11)),
            BorderThickness = new Thickness(1),
            Width = 560,
            MaxHeight = 560,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Children =
                {
                    new Grid
                    {
                        Children =
                        {
                            new TextBlock
                            {
                                Text = "选择宝石属性",
                                FontSize = 17,
                                FontWeight = FontWeights.Black,
                                FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
                            },
                        },
                    },
                    _search,
                    new ScrollViewer
                    {
                        MaxHeight = 400,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = _list,
                    },
                    MakeFooter(),
                },
            },
        };

        Child = card;
    }

    FrameworkElement MakeFooter()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        panel.Children.Add(new Button
        {
            Content = "取消",
            Style = (Style)Application.Current.FindResource("MiniButton"),
            Padding = new Thickness(14, 0, 14, 0),
        });
        ((Button)panel.Children[0]).Click += (_, _) => Hide();
        return panel;
    }

    public void Show()
    {
        _search.Text = "";
        Build("");
        Visibility = Visibility.Visible;
        _search.Focus();
    }

    public void Hide() => Visibility = Visibility.Collapsed;

    void Build(string filter)
    {
        _list.Children.Clear();
        int shown = 0;

        foreach (var (name, gems) in GemHighlight.Categories())
        {
            var hits = gems
                .Where(g => filter.Length == 0 || g.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (hits.Count == 0) continue;
            shown += hits.Count;

            _list.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(2, 8, 0, 6),
                Foreground = (Brush)Application.Current.FindResource("InkBrush"),
            });

            var wrap = new WrapPanel();
            foreach (var g in hits) wrap.Children.Add(Chip(g));
            _list.Children.Add(wrap);
        }

        if (shown == 0)
            _list.Children.Add(new TextBlock
            {
                Text = "没有匹配的宝石属性",
                FontSize = 12,
                Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
                Margin = new Thickness(2, 8, 0, 0),
            });
    }

    Button Chip(string name)
    {
        string hex = GemHighlight.HexOf(name);
        var chip = new Button
        {
            Content = name,
            FontSize = 12,
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = hex.Length > 0
                ? GemHighlight.TintOf(name, 0x2E) ?? Brushes.White
                : Brushes.White,
            BorderBrush = hex.Length > 0
                ? GemHighlight.BrushOf(name) ?? (Brush)Application.Current.FindResource("LineBrush")
                : (Brush)Application.Current.FindResource("LineBrush"),
            BorderThickness = new Thickness(hex.Length > 0 ? 2 : 1),
            Foreground = hex.Length > 0
                ? GemHighlight.BrushOf(name) ?? (Brush)Application.Current.FindResource("InkBrush")
                : (Brush)Application.Current.FindResource("InkBrush"),
        };
        chip.Click += (_, _) =>
        {
            Hide();
            _onPick(name);
        };
        return chip;
    }
}
