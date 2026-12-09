using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NkHubNative.Views;

/// <summary>
/// 总览页（暗黑科技风，MVVM）。
/// 视图只做三件事：把 ViewModel 挂到 DataContext、首次显示时触发加载、把 VM 的跳页请求转给主窗口。
/// </summary>
public partial class OverviewView : UserControl, IRefreshable, IDarkSurface
{
    public OverviewViewModel ViewModel { get; }

    public OverviewView()
    {
        InitializeComponent();

        ViewModel = new OverviewViewModel();
        ViewModel.NavigationRequested += id =>
        {
            if (Window.GetWindow(this) is MainWindow mw) mw.GoPage(id);
        };
        DataContext = ViewModel;

        // 进场动效原来写在 XAML 的 <UserControl.Triggers> 里，挪到 C# 的原因：
        //   1) Storyboard 读不到系统「减少动画」开关（Motion.Enabled），不做降级；
        //   2) 时长/缓动散落在 XAML 里（280/300/320/340ms），和 Motion 的 220ms 不统一。
        // Host 缓存复用后，元素重新挂回视觉树会再次触发 Loaded，所以每次切回本页都会播一次。
        Loaded += (_, _) => PlayIntro();
    }

    public void OnShown() => _ = ViewModel.LoadAsync();

    /// <summary>
    /// 总览页进场：标题 → 四张 KPI 卡错峰 → 表格卡。
    /// 只动 Opacity + TranslateTransform（合成层，不触发布局）；减少动效时直接到位。
    /// </summary>
    void PlayIntro()
    {
        if (!Motion.Enabled) return;   // 元素默认 Opacity=1，不播动画就是直接可见

        var items = new (FrameworkElement El, int DelayMs, double FromY)[]
        {
            (HeaderStrip, 0, 10d),
            (CardAccounts, 50, 14d),
            (CardChests, 100, 14d),
            (CardItems, 150, 14d),
            (CardChats, 200, 14d),
            (TableCard, 240, 12d),
        };

        foreach (var (el, delayMs, fromY) in items)
        {
            if (el == null) continue;
            var begin = TimeSpan.FromMilliseconds(delayMs);

            el.Opacity = 0;
            el.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(1, Motion.Page) { EasingFunction = Motion.EaseOut, BeginTime = begin });

            // 这几个元素在 XAML 里自带 TransformGroup（Children[0] 是 TranslateTransform），
            // 沿用它做上浮，不要替换 RenderTransform（否则会丢掉其它变换）。
            if (el.RenderTransform is TransformGroup tg && tg.Children.Count > 0 &&
                tg.Children[0] is TranslateTransform tt)
            {
                tt.Y = fromY;
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, Motion.Page) { EasingFunction = Motion.EaseOut, BeginTime = begin });
            }
        }
    }
}
