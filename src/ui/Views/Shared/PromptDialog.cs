using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>
/// 两个小模态框：输入文字、选颜色。用普通 Window + ShowDialog，
/// 不用 Popup / AllowsTransparency（这台机器上会卡死）。
/// </summary>
public static class PromptDialog
{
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
            Background = Brushes.White,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 12.5,
        };
        body = new StackPanel { Margin = new Thickness(18) };
        win.Content = body;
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
            Background = primary ? new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)) : Brushes.White,
            Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x11, 0x11, 0x11)),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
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
            Foreground = new SolidColorBrush(Color.FromRgb(0x76, 0x76, 0x76)),
            Margin = new Thickness(0, 0, 0, 8),
        });

        var input = new TextBox
        {
            Text = initial,
            Height = 32,
            Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x11, 0x11, 0x11)),
            BorderThickness = new Thickness(1),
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
        ("红", "#E30613"),
        ("橙", "#E07A00"),
        ("金", "#E9C97C"),
        ("绿", "#1F7A3D"),
        ("蓝", "#1B4FD8"),
        ("紫", "#8A4FD8"),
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
            Foreground = new SolidColorBrush(Color.FromRgb(0x76, 0x76, 0x76)),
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
                    : Brushes.White,
                Foreground = hex.Length > 0 ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x11, 0x11, 0x11)),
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
