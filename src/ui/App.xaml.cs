using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace NkHubNative;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (AppArgs.Current.Page == null && AppArgs.Current.Shot == null)
            AppArgs.Current = CmdArgs.Parse(e.Args);
        base.OnStartup(e);

        DispatcherUnhandledException += (_, ev) =>
        {
            Diag.Error("UI: " + ev.Exception);
            ev.Handled = true;   // 界面出错不炸程序，日志里查
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
            Diag.Error("AppDomain: " + ev.ExceptionObject);

        Diag.Write("INFO", $"启动 v{typeof(App).Assembly.GetName().Version} " +
                           $"page={AppArgs.Current.Page ?? "(默认)"} shot={AppArgs.Current.Shot ?? "-"}");
    }
}
