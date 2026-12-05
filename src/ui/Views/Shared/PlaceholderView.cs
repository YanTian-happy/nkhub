using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NkHubNative.Views.Shared;

/// <summary>
/// 占位页：给还没移植的页面一个正经样子，并写清「这一页将来放什么、源文件在哪」。
/// 换成真界面时把对应 *Page.cs 的 Create() 改成 return new XxxView() 即可。
/// </summary>
public sealed class PlaceholderView : UserControl
{
    public PlaceholderView(string title, string sourceFile, string desc, string[] steps)
    {
        var stack = new StackPanel();

        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
        });
        stack.Children.Add(new TextBlock
        {
            Text = "页面已注册，内容待移植",
            FontSize = 12,
            Foreground = Brush("AccentBrush"),
            Margin = new Thickness(0, 6, 0, 0),
        });
        stack.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 12.5,
            Foreground = Brush("Ink2Brush"),
            Margin = new Thickness(0, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });

        var stepsPanel = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        foreach (var step in steps)
        {
            stepsPanel.Children.Add(new TextBlock
            {
                Text = "· " + step,
                FontSize = 12,
                Foreground = Brush("Ink3Brush"),
                Margin = new Thickness(0, 0, 0, 5),
                TextWrapping = TextWrapping.Wrap,
            });
        }
        stack.Children.Add(stepsPanel);

        stack.Children.Add(new TextBlock
        {
            Text = "源文件：" + sourceFile,
            FontSize = 11,
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            Foreground = Brush("Ink3Brush"),
            Margin = new Thickness(0, 14, 0, 0),
            Opacity = 0.8,
        });

        Content = new Border
        {
            Background = Brush("SheetBrush"),
            BorderBrush = Brush("RuleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(22, 20, 22, 20),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            MinWidth = 520,
            Child = stack,
        };
    }

    static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
}
