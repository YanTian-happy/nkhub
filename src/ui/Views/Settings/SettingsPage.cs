using System.Windows;
using NkHubNative.Views.Shared;

namespace NkHubNative.Views;

/// <summary>设置页的注册项。加功能就改这个文件里的 Create()，或在同目录新建 View。</summary>
public sealed class SettingsPage : IPage
{
    public string Id => "settings";
    public string Title => "设置";
    public string Group => "其他";
    public int Order => 90;

    public bool InNav => false;   // 设置走顶栏按钮，不占左侧导航

    public FrameworkElement Create() => new SettingsView();
}