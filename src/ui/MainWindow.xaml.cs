using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NkHubNative;

public partial class MainWindow : Window
{
    // ===== 覆盖层：全局热键 / 自动隐藏 =====
    const int WM_HOTKEY = 0x0312;
    const int HotkeyId = 0x4E4B;          // 'NK'
    const uint MOD_NOREPEAT = 0x4000;
    const uint VK_F2 = 0x71;              // 呼出/隐藏热键：F2（想换 Alt+C 改这里：0x43 + MOD_ALT=0x1 去掉 NOREPEAT）

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    IntPtr _hwnd;
    HwndSource? _hwndSource;
    bool _hiding;

    readonly Dictionary<string, FrameworkElement> _views = new();
    readonly Dictionary<string, RadioButton> _navs = new();
    string _current = "";
    DispatcherTimer _probeTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    // 导航编号（对应 ui/src/css/30-scheme-d.css 的 #nav button::before content；04 是设置，不在导航里）
    static readonly Dictionary<string, string> NavNo = new()
    {
        ["overview"] = "01", ["accounts"] = "02", ["chests"] = "03", ["shelves"] = "05",
        ["chat"] = "06", ["risk"] = "07", ["box"] = "08",
    };

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SourceInitialized += OnSourceInitialized;
        Deactivated += OnDeactivated;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // ============ 覆盖层：热键与显隐 ============

    void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        if (!RegisterHotKey(_hwnd, HotkeyId, MOD_NOREPEAT, VK_F2))
            Diag.Warn("全局热键 F2 注册失败（可能被其他程序占用），可用标题栏右侧「隐藏」按钮");
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            ToggleOverlay();
            handled = true;
        }
        return IntPtr.Zero;
    }

    void OnClosed(object? sender, EventArgs e)
    {
        try { UnregisterHotKey(_hwnd, HotkeyId); } catch { }
        _hwndSource?.RemoveHook(WndProc);
        Sse.Stop();
    }

    /// <summary>点击游戏画面（窗口失焦）→ 自动隐藏。延迟 150ms 再判断，
    /// 避免打开编辑弹窗时（弹窗还没显示）把主窗口一起藏掉；有其它可见窗口时不隐藏。</summary>
    void OnDeactivated(object? sender, EventArgs e)
    {
        if (AppArgs.Current.Shot is { Length: > 0 }) return;   // 无头截图模式不自动隐藏
        if (_hiding || !IsVisible) return;

        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (!IsActive && IsVisible && !_hiding && !HasOtherVisibleWindow())
                HideOverlayAnimated();
        };
        t.Start();
    }

    bool HasOtherVisibleWindow()
    {
        var wins = Application.Current?.Windows;
        if (wins == null) return false;
        foreach (Window w in wins)
            if (!ReferenceEquals(w, this) && w.IsVisible) return true;
        return false;
    }

    void ToggleOverlay()
    {
        if (IsVisible && IsActive) HideOverlayAnimated();
        else ShowOverlayAnimated();
    }

    void ShowOverlayAnimated()
    {
        _hiding = false;
        Show();
        Topmost = true;
        Activate();

        var sb = ((Storyboard)FindResource("OverlayInSb")).Clone();
        // 收尾兜底：动画被打断/快速连按时把面板锁回最终状态
        sb.Completed += (_, _) => ResetOverlayTransform();
        sb.Begin(this);
    }

    void ResetOverlayTransform()
    {
        RootShell.BeginAnimation(OpacityProperty, null);
        RootShell.Opacity = 1;
        if (RootShell.RenderTransform is TranslateTransform tt)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.X = 0;
        }
    }

    void HideOverlayAnimated()
    {
        if (!IsVisible || _hiding) return;
        _hiding = true;

        var sb = ((Storyboard)FindResource("OverlayOutSb")).Clone();
        sb.Completed += (_, _) =>
        {
            Hide();
            _hiding = false;
        };
        sb.Begin(this);
    }

    void HideOverlay_Click(object sender, RoutedEventArgs e) => HideOverlayAnimated();

    void HeaderDrag_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        try { DragMove(); } catch { }
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        Api.Probe();                    // 取数前必须先探测
        BuildNav();

        var start = PageRegistry.Find(AppArgs.Current.Page)?.Id
                    ?? PageRegistry.Nav.FirstOrDefault()?.Id ?? "";
        SelectPage(start);

        LblBuild.Text = $"v{typeof(App).Assembly.GetName().Version?.ToString(3)}";

        _probeTimer.Tick += (_, _) => UpdateStatus();
        _probeTimer.Start();
        UpdateStatus();

        Sse.Event += OnSseEvent;
        if (!Api.Mock) Sse.Start();   // mock 模式没有后端，不建实时通道

        // 无头验收：--view=palette / more 直接打开壳层浮层
        if (AppArgs.Current.View is { Length: > 0 } shellView)
        {
            if (shellView == "palette")
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    TogglePalette(true);
                    string q = AppArgs.Current.Query ?? "箱";
                    PaletteInput.Text = q;
                    BuildPalette(q);
                }));
            else if (shellView == "more") Dispatcher.BeginInvoke(new Action(ToggleMore));
        }

        if (AppArgs.Current.Shot is { Length: > 0 } shot)
            Dispatcher.BeginInvoke(new Action(async () => await ShotAndExit(shot)));

        // 主窗口已加载并显示：让启动画面淡出关闭（重复调用安全）
        try { NkHub.SplashForm.CloseSplash(); } catch { }
    }

    // ==================== 导航 ====================
    void BuildNav()
    {
        foreach (var page in PageRegistry.Nav)
        {
            string icon = (NavNo.TryGetValue(page.Id, out var no) ? no : "  ") + "    ";
            var rb = new RadioButton
            {
                Content = icon + page.Title,
                Tag = page.Id,
                GroupName = "nav",
                Style = (Style)FindResource("NkNavButton"),
                Margin = new Thickness(0, 0, 0, 4),
            };
            rb.Checked += (s, _) =>
            {
                if (s is RadioButton r && r.Tag is string id) SelectPage(id);
            };
            NavHost.Children.Add(rb);
            _navs[page.Id] = rb;
        }
    }

    void SelectPage(string id)
    {
        var page = PageRegistry.Find(id);
        if (page == null) return;

        if (!_views.TryGetValue(page.Id, out var view))
        {
            try { view = page.Create(); }
            catch (Exception ex)
            {
                Diag.Error($"页面 {page.Id} 创建失败: {ex}");
                view = new TextBlock
                {
                    Text = $"「{page.Title}」创建失败：{ex.Message}",
                    Margin = new Thickness(16),
                    Foreground = (Brush)FindResource("BadBrush"),
                    TextWrapping = TextWrapping.Wrap,
                };
            }
            _views[page.Id] = view;
        }

        if (_current == page.Id && ReferenceEquals(Host.Content, view)) return;
        _current = page.Id;

        Host.Content = view;

        // 深色页自己铺满 NkBgBrush，内容宿主外框也跟着刷深，避免深色页四周出现白边；
        // 还没迁移的旧页仍是白纸底。
        HostFrame.Background = view is IDarkSurface
            ? (Brush)FindResource("NkBgBrush")
            : (Brush)FindResource("BodyBrush");

        ShTitle.Text = page.Title;

        if (_navs.TryGetValue(page.Id, out var rb) && rb.IsChecked != true) rb.IsChecked = true;

        // 侧栏：页面自己提供列表内容
        if (view is IShellPage sp)
        {
            SideArea.Visibility = Visibility.Visible;
            SideColumn.Width = new GridLength(272);
            SideTitle.Text = sp.SideTitle;
            SideListHost.Content = sp.CreateSide();
            BtnSideAction.Content = sp.SideActionText;
            BtnSideEdit.Visibility = sp.ShowSideEditButton ? Visibility.Visible : Visibility.Collapsed;
            SideArea.Tag = sp;
        }
        else
        {
            SideArea.Visibility = Visibility.Collapsed;
            SideColumn.Width = new GridLength(0);
            SideArea.Tag = null;
        }

        if (view is IRefreshable r)
        {
            try { r.OnShown(); }
            catch (Exception ex) { Diag.Error($"页面 {page.Id} 刷新失败: {ex.Message}"); }
        }

        PlayPageEnter();
        UpdateStatus();
    }

    /// <summary>
    /// 页面切换微过渡：内容淡入 + 10px 上浮。
    /// 只动 HostFrame 一个容器，不进 DataTemplate，长列表零额外动画。
    /// </summary>
    void PlayPageEnter()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        HostFrame.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });

        if (HostFrame.RenderTransform is TranslateTransform tt)
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
    }

    // ==================== 状态条 ====================
    void UpdateStatus()
    {
        Api.Probe();
        SrvState.Text = Api.Online ? "本地服务正常" : "本地服务离线";
        LiveState.Text = Sse.Connected ? "实时·已连接" : "实时·连接中";

        SrvDot.Fill = (Brush)FindResource(Api.Online ? "NkOkBrush" : "NkBadBrush");
        LiveDot.Fill = (Brush)FindResource(Sse.Connected ? "NkOkBrush" : "NkWarnBrush");

        if (Api.Online) SrvChip.Opacity = 1; else SrvChip.Opacity = 0.65;
        LiveChip.Opacity = Sse.Connected ? 1 : 0.6;
    }

    void OnSseEvent(string name)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateStatus();
            if (Host.Content is ISseAware aware) aware.OnServerEvent(name);
        }));
    }

    // ==================== 顶栏 / 侧栏按钮 ====================
    void BtnTodo_Click(object sender, RoutedEventArgs e) => Toast("该功能还没移植（当前只接了箱子页）");

    void BtnPalette_Click(object sender, RoutedEventArgs e) => TogglePalette(true);
    void BtnMore_Click(object sender, RoutedEventArgs e) => ToggleMore();

    void BtnSettings_Click(object sender, RoutedEventArgs e) => GoPage("settings");

    void BtnSideEdit_Click(object sender, RoutedEventArgs e)
    {
        if (Host.Content is IShellPage sp && Host.Content is IEditableShell ed) ed.ToggleSideEdit();
    }

    void BtnSelAll_Click(object sender, RoutedEventArgs e) =>
        (Host.Content as IEditableShell)?.SelectAll();

    void BtnSelDelete_Click(object sender, RoutedEventArgs e) =>
        (Host.Content as IEditableShell)?.DeleteSelected();

    void BtnSelDone_Click(object sender, RoutedEventArgs e) =>
        (Host.Content as IEditableShell)?.ExitEdit();

    void BtnSideAction_Click(object sender, RoutedEventArgs e) =>
        (Host.Content as IShellPage)?.SideAction();

    void SideFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        SideFilterHint.Visibility = SideFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        (Host.Content as IShellPage)?.OnSideFilterChanged(SideFilter.Text);
    }

    /// <summary>供页面内部跳转（总览的快捷按钮等）</summary>
    public void GoPage(string id) => SelectPage(id);

    /// <summary>箱子页点「编辑」时展开侧栏的多选条</summary>
    public void SetEditBar(bool show) =>
        EditBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    public void Toast(string message)    {
        ToastText.Text = message;
        ToastBox.Visibility = Visibility.Visible;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        t.Tick += (_, _) => { t.Stop(); ToastBox.Visibility = Visibility.Collapsed; };
        t.Start();
    }

    // ==================== 无头截图 ====================
    async Task ShotAndExit(string path)
    {
        await Task.Delay(1400);
        try
        {
            SaveShot(this, path);
            File.WriteAllText(path + ".txt",
                $"page={_current}\n" +
                $"pages={PageRegistry.All.Count}\n" +
                $"nav={string.Join(",", PageRegistry.Nav.Select(p => p.Id))}\n" +
                $"api_online={Api.Online}\n" +
                $"api_port={Api.Port}\n" +
                $"sse={Sse.Connected}\n" +
                $"shot={path}\n");
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".err.txt", ex.ToString()); } catch { }
        }
        Application.Current.Shutdown();
    }

    public static void SaveShot(Window w, string path)
    {
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        int width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight));
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}

/// <summary>接收服务端 SSE 事件（抓到箱子/货架时即时刷新）</summary>
public interface ISseAware
{
    void OnServerEvent(string name);
}

/// <summary>侧栏可编辑页（多选、批量删）</summary>
public interface IEditableShell
{
    void ToggleSideEdit();
    void SelectAll();
    void DeleteSelected();
    void RenameSelected();
    void MarkColorSelected();
    void ExitEdit();
}
