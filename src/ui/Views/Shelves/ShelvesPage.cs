using System.Windows;
using NkHubNative.Views.Shared;

namespace NkHubNative.Views;

/// <summary>货架页的注册项。加功能就改这个文件里的 Create()，或在同目录新建 View。</summary>
public sealed class ShelvesPage : IPage
{
    public string Id => "shelves";
    public string Title => "货架";
    public string Group => "工作台";
    public int Order => 40;

    public FrameworkElement Create() => new ShelvesView();
}