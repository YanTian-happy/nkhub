using System.Windows;
using NkHubNative.Views.Shared;

namespace NkHubNative.Views;

/// <summary>账号管理页的注册项。加功能就改这个文件里的 Create()，或在同目录新建 View。</summary>
public sealed class AccountsPage : IPage
{
    public string Id => "accounts";
    public string Title => "账号管理";
    public string Group => "工作台";
    public int Order => 20;

    public FrameworkElement Create() => new AccountsView();
}