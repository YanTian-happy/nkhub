using System.Windows;
using NkHubNative.Views.Shared;

namespace NkHubNative.Views;

/// <summary>百宝箱页的注册项。加功能就改这个文件里的 Create()，或在同目录新建 View。</summary>
public sealed class BoxPage : IPage
{
    public string Id => "box";
    public string Title => "百宝箱";
    public string Group => "工作台";
    public int Order => 70;

    public FrameworkElement Create() => new BoxView();
}