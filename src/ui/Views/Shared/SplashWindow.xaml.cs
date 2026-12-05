using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NkHubNative;

/// <summary>
/// 启动画面（WPF，独立 STA 线程运行，不依赖 App 资源/Application 实例）。
/// 视觉与主窗口一致：#1C1C1C 圆角面板、橙/蓝强调、无发光。
/// 由 NkHub.SplashForm 静态门面驱动：ShowSplash / Status / CloseSplash。
/// </summary>
public partial class SplashWindow : Window
{
    double _targetPct;
    bool _closing;

    public SplashWindow()
    {
        InitializeComponent();

        var v = typeof(SplashWindow).Assembly.GetName().Version;
        VersionText.Text = "v" + (v != null ? v.ToString(3) : "0.0.0");

        Loaded += (_, _) =>
        {
            ((Storyboard)FindResource("FadeInSb")).Begin(this);
            ApplyProgress();
        };
    }

    /// <summary>更新进度：单调递增 + 320ms 平滑增长（进度条从当前值缓动到目标值）。</summary>
    public void SetProgress(int pct, string? msg)
    {
        if (_closing) return;

        if (pct > _targetPct) _targetPct = Math.Clamp(pct, 0, 100);
        if (!string.IsNullOrWhiteSpace(msg)) StatusText.Text = msg;
        PctText.Text = ((int)Math.Round(_targetPct)) + "%";

        ApplyProgress();
    }

    void ApplyProgress()
    {
        double trackWidth = Track.ActualWidth;
        if (trackWidth <= 0) return;   // 还没测量，等 Loaded/SizeChanged 再补

        double target = trackWidth * _targetPct / 100.0;
        Fill.BeginAnimation(WidthProperty,
            new DoubleAnimation(target, TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
    }

    /// <summary>淡出后关闭；窗口 Closed 时负责停掉本线程的 Dispatcher。</summary>
    public void FadeOutAndClose()
    {
        if (_closing) return;
        _closing = true;

        var sb = ((Storyboard)FindResource("FadeOutSb")).Clone();
        sb.Completed += (_, _) =>
        {
            try { Close(); } catch { }
            Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        };
        sb.Begin(this);
    }
}
