using System.Windows;
using NkHubNative.Views.Shared;

namespace NkHubNative.Views;

/// <summary>总览页的注册项。加功能就改这个文件里的 Create()，或在同目录新建 View。</summary>
public sealed class OverviewPage : IPage
{
    public string Id => "overview";
    public string Title => "总览";
    public string Group => "工作台";
    public int Order => 10;

    public FrameworkElement Create() => new OverviewView();
}