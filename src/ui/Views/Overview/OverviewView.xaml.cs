using System.Windows.Controls;
using System.Windows;

namespace NkHubNative.Views;

/// <summary>
/// 总览页（暗黑科技风，MVVM）。
/// 视图只做三件事：把 ViewModel 挂到 DataContext、首次显示时触发加载、把 VM 的跳页请求转给主窗口。
/// </summary>
public partial class OverviewView : UserControl, IRefreshable, IDarkSurface
{
    public OverviewViewModel ViewModel { get; }

    public OverviewView()
    {
        InitializeComponent();

        ViewModel = new OverviewViewModel();
        ViewModel.NavigationRequested += id =>
        {
            if (Window.GetWindow(this) is MainWindow mw) mw.GoPage(id);
        };
        DataContext = ViewModel;
    }

    public void OnShown() => _ = ViewModel.LoadAsync();
}
