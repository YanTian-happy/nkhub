using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace NkHubNative;

/// <summary>
/// 全项目唯一的动效参数源（时长 / 缓动 / 开关）。
///
/// 为什么要有它：
///   1) 时长和缓动原来散在 6 个文件里（260/280/300/320/400/500ms 混用），改一处漏一处；
///   2) 系统「减少动画」开关在 WPF 里是 SystemParameters.ClientAreaAnimation，
///      和 Web 的 prefers-reduced-motion 等价，但它不会自动作用到你写的 Storyboard，必须自己判断。
///
/// 注意：这个值在系统设置里改完不会发通知给 WPF，
/// 所以每次播放前现读（读 SPI 的开销可以忽略）。
/// </summary>
public static class Motion
{
    /// <summary>false = 用户在系统里关掉了「动画效果」，所有过渡应退化为"直接到位"。</summary>
    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    // ---- 时长（毫秒）----
    // 经验值：桌面 UI 的"感知即时"在 100ms 以内，超过 300ms 就觉得慢。
    // Web 上常见的 400~500ms 在桌面会显得拖沓（浏览器有加载预期，桌面没有）。
    public const int FastMs = 120;     // hover / 按下反馈
    public const int BaseMs = 180;     // 按钮、状态、Toast
    public const int PageMs = 220;     // 页面切换（不要再超过 260）
    public const int OverlayMs = 160;  // 弹层出现

    public static readonly Duration Fast = new(TimeSpan.FromMilliseconds(FastMs));
    public static readonly Duration Base = new(TimeSpan.FromMilliseconds(BaseMs));
    public static readonly Duration Page = new(TimeSpan.FromMilliseconds(PageMs));
    public static readonly Duration Overlay = new(TimeSpan.FromMilliseconds(OverlayMs));

    // ---- 缓动 ----
    // 缓动对象是 Freezable：冻结后可以在所有动画之间共享，省掉每次 new 的分配。
    // 这点和 Web 不同：CSS 的 cubic-bezier 是声明式字符串，WPF 是对象，可以（也应该）预冻结。
    public static readonly IEasingFunction EaseOut = MakeEase(EasingMode.EaseOut);
    public static readonly IEasingFunction EaseInOut = MakeEase(EasingMode.EaseInOut);

    static IEasingFunction MakeEase(EasingMode mode)
    {
        var e = new CubicEase { EasingMode = mode };
        e.Freeze();
        return e;
    }

    /// <summary>
    /// 淡入：把元素不透明度补到 1。
    /// 先把 Opacity 置 0 再播——元素基值本来就是 1，不置 0 的话动画等于没效果（WPF 的坑）。
    /// </summary>
    public static void FadeIn(UIElement el, Duration? duration = null)
    {
        if (el == null) return;
        if (!Enabled) { el.Opacity = 1; return; }

        el.Opacity = 0;
        el.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, duration ?? Base) { EasingFunction = EaseOut });
    }

    /// <summary>淡入 + 轻微上浮，用于弹层和卡片组。要求元素自带 RenderTransform 或这里帮你建一个。</summary>
    public static void RiseIn(UIElement el, double fromY = 8, Duration? duration = null)
    {
        if (el == null) return;
        FadeIn(el, duration);
        if (!Enabled) return;

        if (el.RenderTransform is not System.Windows.Media.TranslateTransform tt)
        {
            tt = new System.Windows.Media.TranslateTransform();
            el.RenderTransform = tt;
        }
        tt.Y = fromY;
        tt.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(0, duration ?? Base) { EasingFunction = EaseOut });
    }

    /// <summary>
    /// 状态点的脉冲：只在"状态变化"时播一次，不做无限循环。
    /// 桌面界面里无限闪的指示器很烦，而且会持续占用合成帧。
    /// </summary>
    public static void Pulse(UIElement el)
    {
        if (el == null || !Enabled) return;
        el.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, 0.35, Fast) { AutoReverse = true, EasingFunction = EaseInOut },
            HandoffBehavior.SnapshotAndReplace);
    }
}
