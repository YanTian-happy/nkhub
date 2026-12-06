using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>
/// 两个小模态框：输入文字、选颜色。用普通 Window + ShowDialog，
/// 不用 Popup / AllowsTransparency（这台机器上会卡死）。
/// </summary>
public static class PromptDialog
{
    /// <summary>取全局暗色资源（Nk* 在 Dark.xaml 里定义）</summary>
    static Brush R(string key) => (Brush)Application.Current.FindResource(key);

    static Window Shell(string title, out StackPanel body)
    {
        var win = new Window
        {
            Title = title,
            Width = 420,
            Height = 220,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = R("NkBgBrush"),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 12.5,
        };
        body = new StackPanel { Margin = new Thickness(18) };
        TextElement.SetForeground(body, R("NkTextBrush"));
        win.Content = body;
        DarkTitleBar.Apply(win);
        return win;
    }

    static Button Btn(string text, bool primary = false)
    {
        return new Button
        {
            Content = text,
            Width = 76,
            Height = 28,
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)Application.Current.FindResource(primary ? "NkBtnPrimarySm" : "NkBtnSm"),
        };
    }

    /// <summary>输入一行文字；取消返回 null。</summary>
    public static string? Text(Window? owner, string title, string label, string initial = "")
    {
        var win = Shell(title, out var body);
        if (owner != null) win.Owner = owner;

        body.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = R("NkText3Brush"),
            Margin = new Thickness(0, 0, 0, 8),
        });

        var input = new TextBox
        {
            Text = initial,
            Height = 32,
            Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.FindResource("NkTextBox"),
        };
        body.Children.Add(input);

        string? result = null;
        var ok = Btn("确定", true);
        ok.Click += (_, _) => { result = input.Text.Trim(); win.DialogResult = true; };
        var cancel = Btn("取消");
        cancel.Click += (_, _) => { win.DialogResult = false; };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        row.Children.Add(cancel);
        row.Children.Add(ok);
        body.Children.Add(row);

        input.Focus();
        input.SelectAll();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { result = input.Text.Trim(); win.DialogResult = true; }
            if (e.Key == System.Windows.Input.Key.Escape) win.DialogResult = false;
        };

        return win.ShowDialog() == true ? result : null;
    }

    public static readonly (string Name, string Hex)[] Colors =
    {
        ("无", ""),
        ("红", "#F87171"),
        ("橙", "#FBBF24"),
        ("金", "#E9C97C"),
        ("绿", "#34D399"),
        ("蓝", "#7CB3FF"),
        ("紫", "#C792EA"),
    };

    /// <summary>选颜色；返回 null = 取消，返回 "" = 清除颜色。</summary>
    public static string? PickColor(Window? owner, string title, string current = "")
    {
        var win = Shell(title, out var body);
        if (owner != null) win.Owner = owner;
        win.Height = 190;

        body.Children.Add(new TextBlock
        {
            Text = "选一个颜色标记（作用在当前选中的箱子上）",
            Foreground = R("NkText3Brush"),
            Margin = new Thickness(0, 0, 0, 12),
        });

        var wrap = new WrapPanel();
        string? result = null;
        foreach (var (name, hex) in Colors)
        {
            var b = new Button
            {
                Content = name,
                Width = 76,
                Height = 34,
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = hex.Length > 0
                    ? (Brush)new BrushConverter().ConvertFromString(hex)!
                    : R("NkWellBrush"),
                Foreground = hex.Length > 0 ? Brushes.Black : R("NkTextBrush"),
                BorderBrush = R("NkLineBrush"),
                BorderThickness = new Thickness(current == hex ? 2 : 1),
            };
            b.Click += (_, _) => { result = hex; win.DialogResult = true; };
            wrap.Children.Add(b);
        }
        body.Children.Add(wrap);

        var cancel = Btn("取消");
        cancel.Click += (_, _) => win.DialogResult = false;
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
            Children = { cancel },
        });

        return win.ShowDialog() == true ? result : null;
    }
}
