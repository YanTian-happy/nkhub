using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NkHubNative;

public partial class MainWindow : Window
{
    readonly Dictionary<string, FrameworkElement> _views = new();
    readonly Dictionary<string, RadioButton> _navs = new();
    string _current = "";

    /// <summary>当前页 id（换主题重建窗口时要跳回来）</summary>
    public string CurrentPageId => _current;

    DispatcherTimer _probeTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.4) };

    // SSE 事件合并：抓包事件很密（开箱/开箱连续触发），250ms 内的合并成一批再分发，
    // 避免 Dispatcher 队列堆积、页面被反复重建。用集合而不是单个变量，是为了不丢事件类型。
    readonly HashSet<string> _ssePending = new();
    readonly DispatcherTimer _sseMergeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    // 导航编号（对应 ui/src/css/30-scheme-d.css 的 #nav button::before content；04 是设置，不在导航里）
    static readonly Dictionary<string, string> NavNo = new()
    {
        ["overview"] = "01", ["accounts"] = "02", ["chests"] = "03", ["shelves"] = "05",
        ["chat"] = "06", ["risk"] = "07", ["box"] = "08",
    };

    public MainWindow()
    {
        InitializeComponent();
        // 深色标题栏必须在窗口句柄创建后调；SourceInitialized 比 Loaded 更早，
        // 窗口出现前就改好，用户看不到白条（对应 Web 的 <meta name="theme-color">）。
        // 老系统调用失败会自动忽略，不影响功能。浅色主题下要传 false 让标题栏回到浅色。
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this, !Theme.IsLight);
        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            // 换主题会重建窗口：旧窗必须退订，否则事件表里越积越多，一次开箱会刷 N 遍
            Sse.Event -= OnSseEvent;
            Sse.Stop();
        };
        PreviewKeyDown += OnPreviewKeyDown;

        // Toast 用同一个 timer 复用：原来每次 Toast 都 new 一个，
        // 连发两条时第一条的 timer 会先把第二条藏掉（"提示一闪就没"就是这个）。
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (Motion.Enabled)
                ToastBox.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, Motion.Fast) { EasingFunction = Motion.EaseOut });
            ToastBox.Visibility = Visibility.Collapsed;
        };

        // SSE 合并计时器：到点把这一批事件分发出去
        _sseMergeTimer.Tick += (_, _) => FlushSse();
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        PlayWindowEnter();              // 窗口入场（导航滑入），必须先于首屏渲染
        _ = Api.ProbeAsync();           // 取数前必须先探测（异步：扫端口不占 UI 线程）
        BuildNav();

        var start = PageRegistry.Find(Theme.PendingPage)?.Id
                    ?? PageRegistry.Find(AppArgs.Current.Page)?.Id
                    ?? PageRegistry.Nav.FirstOrDefault()?.Id ?? "";
        Theme.PendingPage = "";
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
            else if (shellView == "versions")
            {
                // 版本管理在设置页里，先进设置页，由页面自己在 OnShown 里弹出
                Views.SettingsView.AutoOpenVersions = true;
                GoPage("settings");
            }
        }

        // 无头验收：--switch-theme=light 启动后真的走一次「切换主题 → 重建窗口」，
        // 用来验证运行时切换路径（而不只是启动时选配色）
        if (AppArgs.Current.SwitchTheme is { Length: > 0 } sw)
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                await Task.Delay(600);
                Theme.Apply(sw);
            }));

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

        // 先播入场动画，再把可能阻塞的取数放到渲染之后的 Background 优先级。
        // 为什么：ChestsView.LoadAll 里是同步 HTTP（Api.Get 内部 GetAwaiter().GetResult()），
        // 在 UI 线程上会卡住渲染——动画时钟照走、画面不更新，松手后一跳。
        // Background 保证"新页面先画出来"，再用旧数据/空态占位，然后取数。
        // 彻底解法（页面内部 async 化）见 docs/UI-POLISH.md §3.2 P1-2。
        PlayPageEnter();

        if (view is IRefreshable r)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                try { r.OnShown(); }
                catch (Exception ex) { Diag.Error($"页面 {page.Id} 刷新失败: {ex.Message}"); }
            }));

        UpdateStatus();
    }

    /// <summary>
    /// 窗口入场：左侧导航从外滑入 + 淡入；右侧内容直接到位（淡入交给页面自己的 PlayPageEnter）。
    /// 从 XAML 的 Window.Triggers 挪过来，原因：
    ///   1) Storyboard 读不到系统「减少动画」开关；
    ///   2) 原来导航 0.4s + 内容延迟 0.2s 再 0.5s，和 SelectPage 的页面淡入叠成"双层淡入"，
    ///      首屏看起来慢半拍。现在只保留导航一组，内容由 PlayPageEnter 负责。
    /// </summary>
    void PlayWindowEnter()
    {
        if (NavShell.RenderTransform is not TranslateTransform nx)
        {
            nx = new TranslateTransform();
            NavShell.RenderTransform = nx;
        }
        if (ContentShell.RenderTransform is not TranslateTransform cy)
        {
            cy = new TranslateTransform();
            ContentShell.RenderTransform = cy;
        }

        if (!Motion.Enabled)
        {
            NavShell.Opacity = 1; nx.X = 0;
            ContentShell.Opacity = 1; cy.Y = 0;
            return;
        }

        NavShell.Opacity = 0; nx.X = -40;
        NavShell.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, Motion.Page) { EasingFunction = Motion.EaseOut });
        nx.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, Motion.Page) { EasingFunction = Motion.EaseOut });

        // 右侧内容直接到位，别再叠一层淡入
        ContentShell.Opacity = 1; cy.Y = 0;
    }

    /// <summary>
    /// 页面切换微过渡：内容淡入 + 8px 上浮。
    /// 只动 HostFrame 一个容器，不进 DataTemplate，长列表零额外动画。
    /// 改点：
    ///   1) 时长交给 Motion（220ms），比原来的 260/300 更"跟手"；
    ///   2) 尊重系统「减少动画」设置，直接到位；
    ///   3) RenderTransform 不在时兜底，避免页面被外部替换后静默失效。
    /// </summary>
    void PlayPageEnter()
    {
        if (!Motion.Enabled)
        {
            HostFrame.Opacity = 1;
            if (HostFrame.RenderTransform is TranslateTransform tt0) tt0.Y = 0;
            return;
        }

        // 先置 0 再播：BeginAnimation 默认 SnapshotAndReplace，
        // 连点导航时新动画会从 0 重新开始（页面内容本来就在换，可接受）。
        HostFrame.Opacity = 0;
        HostFrame.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, Motion.Page) { EasingFunction = Motion.EaseOut });

        if (HostFrame.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            HostFrame.RenderTransform = tt;
        }
        tt.Y = 8;
        tt.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, Motion.Page) { EasingFunction = Motion.EaseOut });
    }

    // ==================== 状态条 ====================
    void UpdateStatus() => _ = UpdateStatusAsync();

    DateTime _capCheckedAt = DateTime.MinValue;
    bool _capWarned;

    async Task UpdateStatusAsync()
    {
        bool online = await Api.ProbeAsync();
        SrvState.Text = online ? "本地服务正常" : "本地服务离线";
        LiveState.Text = Sse.Connected ? "实时·已连接" : "实时·连接中";

        SrvDot.Fill = (Brush)FindResource(online ? "NkOkBrush" : "NkBadBrush");
        LiveDot.Fill = (Brush)FindResource(Sse.Connected ? "NkOkBrush" : "NkWarnBrush");

        if (online) SrvChip.Opacity = 1; else SrvChip.Opacity = 0.65;
        LiveChip.Opacity = Sse.Connected ? 1 : 0.6;

        _ = UpdateCaptureChipAsync(online);
    }

    /// <summary>
    /// 2026-12-10：抓包方向灯。RCVALL 在加速器 / 虚拟网卡 / WFP 代理上可能只回显本机发出的包，
    /// 界面却一直显示「抓包中」，用户只看到「识别不到箱子」。这里把「只有单向」直接亮出来。
    /// 5 秒节流：状态条每 3 秒刷一次，没必要每次都打一遍接口。
    /// </summary>
    async Task UpdateCaptureChipAsync(bool online)
    {
        if (!online) { CapChip.Visibility = Visibility.Collapsed; _capWarned = false; return; }
        if ((DateTime.Now - _capCheckedAt).TotalSeconds < 5) return;
        _capCheckedAt = DateTime.Now;

        string json;
        try { json = await Task.Run(() => Api.Get(Routes.CaptureStatus)); }
        catch { return; }
        if (string.IsNullOrWhiteSpace(json)) { CapChip.Visibility = Visibility.Collapsed; return; }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            bool running = r.TryGetProperty("running", out var rv) && rv.ValueKind == JsonValueKind.True;
            bool oneWay = r.TryGetProperty("oneWay", out var ow) && ow.ValueKind == JsonValueKind.True;
            long inF = JsonLong(r, "inFrames"), outF = JsonLong(r, "outFrames");
            string hint = JsonStr(r, "oneWayHint");

            CapChip.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            if (!running) { _capWarned = false; return; }

            CapState.Text = oneWay ? "抓包·只有单向" : "抓包·正常";
            CapDot.Fill = (Brush)FindResource(oneWay ? "NkWarnBrush" : "NkOkBrush");
            CapChip.ToolTip = oneWay
                ? "服务器→本机 " + inF + " 帧 / 本机→服务器 " + outF + " 帧\n" + hint
                : "服务器→本机 " + inF + " 帧 · 本机→服务器 " + outF + " 帧";

            if (oneWay && !_capWarned)
            {
                _capWarned = true;
                Toast("抓包只收到一个方向，识别不到箱子；把鼠标停到顶部「抓包·只有单向」看原因");
            }
            else if (!oneWay) _capWarned = false;
        }
        catch { }
    }

    static long JsonLong(System.Text.Json.JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out var v)) return 0;
        return v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
    }

    static string JsonStr(System.Text.Json.JsonElement e, string key)
        => e.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
            ? (v.GetString() ?? "") : "";

    void OnSseEvent(string name)
    {
        // Sse.Event 在后台线程触发；集合和 DispatcherTimer 只能在 UI 线程碰，
        // 所以这里只做「入队 + 确保计时器在跑」，真正分发交给 FlushSse。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _ssePending.Add(name);
            if (!_sseMergeTimer.IsEnabled) _sseMergeTimer.Start();
        }));
    }

    /// <summary>把 250ms 内攒下的 SSE 事件一次性分发（去重后逐个给当前页面）。</summary>
    void FlushSse()
    {
        _sseMergeTimer.Stop();
        if (_ssePending.Count == 0) return;

        var batch = _ssePending.ToArray();
        _ssePending.Clear();

        UpdateStatus();
        if (Host.Content is ISseAware aware)
            foreach (var name in batch) aware.OnServerEvent(name);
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

    public void Toast(string message)
    {
        ToastText.Text = message;
        ToastBox.Visibility = Visibility.Visible;
        Motion.FadeIn(ToastBox, Motion.Fast);   // 出现淡入；消失直接切（越快越好）
        _toastTimer.Stop();                      // 重新计时，而不是新开一个 timer
        _toastTimer.Start();
    }

    // ==================== 无头截图 ====================
    async Task ShotAndExit(string path)
    {
        await Task.Delay(1400);
        try
        {
            // 换主题会重建窗口，this 可能已经不是当前窗口了，截图要抓当前主窗口
            var target = Application.Current?.MainWindow as Window ?? this;
            SaveShot(target, path);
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
