using System.Windows;
using NkHubNative.Views.Shared;

namespace NkHubNative.Views;

/// <summary>风险层页的注册项。加功能就改这个文件里的 Create()，或在同目录新建 View。</summary>
public sealed class RiskPage : IPage
{
    public string Id => "risk";
    public string Title => "风险层";
    public string Group => "工作台";
    public int Order => 60;

    public FrameworkElement Create() => new RiskView();
}