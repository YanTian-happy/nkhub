using System.Windows;
using NkHubNative.Views.Shared;

namespace NkHubNative.Views;

/// <summary>箱子内容页的注册项。加功能就改这个文件里的 Create()，或在同目录新建 View。</summary>
public sealed class ChestsPage : IPage
{
    public string Id => "chests";
    public string Title => "箱子内容";
    public string Group => "工作台";
    public int Order => 30;

    public FrameworkElement Create() => new ChestsView();
}