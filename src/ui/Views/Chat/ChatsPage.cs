using System.Windows;
using NkHubNative.Views.Shared;

namespace NkHubNative.Views;

/// <summary>聊天分析页的注册项。加功能就改这个文件里的 Create()，或在同目录新建 View。</summary>
public sealed class ChatsPage : IPage
{
    public string Id => "chat";
    public string Title => "聊天分析";
    public string Group => "工作台";
    public int Order => 50;

    public FrameworkElement Create() => new ChatsView();
}