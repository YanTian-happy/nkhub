using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NkHubNative.Views;

/// <summary>
/// 聊天分析（对齐 0.30.2 的 page-chat / 80-chat.js）：
/// 消息流表格 + 扫描筛选 + 新消息提醒 / 历史搜索 / 聊天雷达 / 屏蔽词 / 运行诊断。
/// </summary>
public partial class ChatsView : UserControl, IRefreshable
{
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };

    List<RadarRule> _radar = new();
    List<string> _block = new();
    string _source = "live", _channel = "all", _server = "all", _colorCur = "";
    int _freqLevel = 4;
    long _lastTotal = -1;
    bool _bootLoading, _loading, _historyMode;

    public ChatsView()
    {
        InitializeComponent();
        _poll.Tick += (_, _) => Load();
        _debounce.Tick += (_, _) => { _debounce.Stop(); Load(); };
        Loaded += (_, _) =>
        {
            LoadBootSwitch();
            LoadBlockWords();
            LoadRadar();
            LoadDiag();
            Load();
            _poll.Start();
        };
        Unloaded += (_, _) => _poll.Stop();
        HistSearch.Click += (_, _) => LoadHistory();
    }

    public void OnShown()
    {
        LoadRadar();
        Load();
        _poll.Start();
    }

    // ==================== 取数 ====================

    // 2 秒轮询 / 切频道 / 搜索都会触发，必须异步：
    // 同步 HTTP 占着 UI 线程时，页面入场动画和表格重绘都会"顿一下、再一跳"。
    void Load() => _ = LoadAsync();

    async Task LoadAsync()
    {
        if (_loading || !IsLoaded) return;
        _loading = true;
        try
        {
            if (!await Api.ProbeAsync())
            {
                ChatSub.Text = "后端未连接";
                _poll.Stop();
                return;
            }

            string url = _source switch
            {
                "tail" => "/api/chat/tail?" + Query(),
                "log" => "/api/chat?" + Query(),
                _ => "/api/chat/live?limit=1500&" + Query(),
            };

            string json;
            try { json = await Task.Run(() => Api.Get(url)); }
            catch (Exception ex) { Diag.Warn("聊天取数失败: " + ex.Message); return; }

            if (string.IsNullOrEmpty(json)) return;
            _historyMode = _source != "live";
            Render(json, _historyMode ? "历史记录" : "实时");
        }
        finally { _loading = false; }
    }

    string Query()
    {
        var parts = new List<string>
        {
            "channel=" + Uri.EscapeDataString(_channel),
            "server=" + Uri.EscapeDataString(_server),
            "q=" + Uri.EscapeDataString(ChatQ.Text.Trim()),
        };
        if (_source == "tail" || _source == "log") parts.Add("limit=800");
        return string.Join("&", parts);
    }

    void Render(string json, string mode)
    {
        var rows = new List<ChatLine>();
        long total = 0, filtered = 0, uniq = 0;
        var servers = new List<(string name, long count)>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;

            // 部分接口把真实数据包在 total 里（/api/chat/tail）
            if (r.TryGetProperty("total", out var tot) && tot.ValueKind == JsonValueKind.Object) r = tot;

            total = Long(r, "total");
            filtered = Long(r, "filtered");
            uniq = Long(r, "uniq");

            if (r.TryGetProperty("serverList", out var sl) && sl.ValueKind == JsonValueKind.Array)
                foreach (var s in sl.EnumerateArray())
                    servers.Add((Str(s, "name"), Long(s, "count")));
            else if (r.TryGetProperty("servers", out var sv) && sv.ValueKind == JsonValueKind.Array)
                foreach (var s in sv.EnumerateArray())
                {
                    if (s.ValueKind == JsonValueKind.String) servers.Add((s.GetString() ?? "", 0));
                    else servers.Add((Str(s, "name"), Long(s, "count")));
                }

            if (r.TryGetProperty("rows", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in arr.EnumerateArray())
                {
                    string ch = Str(it, "ch");
                    if (ch.Length == 0) ch = Str(it, "channel");
                    string nick = Str(it, "nick");
                    string content = Str(it, "content");
                    if (_block.Count > 0 && _block.Any(b =>
                            content.Contains(b, StringComparison.OrdinalIgnoreCase) ||
                            nick.Contains(b, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    rows.Add(new ChatLine
                    {
                        Time = Str(it, "t"),
                        Channel = ch,
                        Nick = nick,
                        Uid = Str(it, "uid"),
                        Server = Str(it, "server"),
                        Content = content,
                        ChannelBrush = ChannelBrush(ch),
                    });
                }
            }
        }
        catch (Exception ex) { Diag.Warn("聊天解析失败: " + ex.Message); }

        CTotal.Text = total.ToString("N0");
        CFiltered.Text = (filtered > 0 ? filtered : rows.Count).ToString("N0");
        CUniq.Text = uniq.ToString("N0");
        ChatList.ItemsSource = rows;
        ChatEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string extra = "";
        if (!string.IsNullOrEmpty(_colorCur) && _colorCur != "全部服务器") extra += " · " + _colorCur;
        if (_block.Count > 0 && _source == "live" && rows.Count > 0) extra += " · 已屏蔽 " + _block.Count + " 词";
        ChatSub.Text = $"{mode} · 显示 {rows.Count} 条{extra}{(_historyMode ? " · 历史" : "")}";

        if (servers.Count == 0)
            servers = rows.Where(x => x.Server.Length > 0)
                          .GroupBy(x => x.Server)
                          .Select(g => (g.Key, (long)g.Count()))
                          .ToList();
        if (servers.Count > 0) BuildServerButtons(servers);

        // 新消息提醒：比对总条数
        if (_source == "live")
        {
            if (_lastTotal >= 0 && total > _lastTotal) ShowNewCount(total - _lastTotal);
            _lastTotal = total;
        }
    }

    void ShowNewCount(long newCount)
    {
        long threshold = _freqLevel switch { 0 => long.MaxValue, 1 => 20, 2 => 10, 3 => 5, _ => 1 };
        FreqNow.Text = newCount >= threshold ? $"{newCount} 条（可刷新）" : $"{newCount} 条";
        FreqNow.Foreground = newCount >= threshold
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("Text3Brush");
    }

    void BuildServerButtons(List<(string name, long count)> servers)
    {
        if (ServerHost.Children.Count == servers.Count + 1) return;

        ServerHost.Children.Clear();
        var all = new RadioButton
        {
            Content = "全部服务器", Tag = "all", GroupName = "chsv", IsChecked = _server == "all",
            Style = (Style)FindResource("SegButton"),
        };
        all.Checked += (s, _) => { if (s is RadioButton rb && rb.Tag is string v) SelectServer(v); };
        ServerHost.Children.Add(all);

        foreach (var (name, count) in servers.OrderByDescending(s => s.count).Take(6))
        {
            if (name.Length == 0) continue;
            var rb = new RadioButton
            {
                Content = count > 0 ? $"{name}（{count}）" : name,
                Tag = name, GroupName = "chsv", IsChecked = _server == name,
                Style = (Style)FindResource("SegButton"),
            };
            rb.Checked += (s, _) => { if (s is RadioButton b && b.Tag is string v2) SelectServer(v2); };
            ServerHost.Children.Add(rb);
        }
    }

    void SelectServer(string name)
    {
        _server = name;
        _colorCur = name == "all" ? "" : name;
        Load();
    }

    // ==================== 筛选交互 ====================

    void ChatQ_TextChanged(object sender, TextChangedEventArgs e)
    {
        ChatQHint.Visibility = ChatQ.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _debounce.Stop();
        _debounce.Start();
    }

    void Channel_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string ch) { _channel = ch; Load(); }
    }

    void Source_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string src) { _source = src; Load(); }
    }

    void Freq_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string v && int.TryParse(v, out var n)) _freqLevel = n;
    }

    // ==================== 历史搜索 ====================

    void HistSearch_Click(object sender, RoutedEventArgs e) => LoadHistory();
    async void LoadHistory()
    {
        string kw = HistQ.Text.Trim();
        string url = "/api/chat?limit=500&channel=" + Uri.EscapeDataString(_channel) +
                     "&q=" + Uri.EscapeDataString(kw);
        string json;
        try { json = await Task.Run(() => Api.Get(url)); }
        catch (Exception ex) { Diag.Warn("历史搜索失败: " + ex.Message); return; }
        if (string.IsNullOrEmpty(json)) { HistResult.Text = "没有结果"; return; }
        _source = "log";
        SrcLog.IsChecked = true;
        Render(json, "历史搜索");
        HistResult.Text = kw.Length > 0 ? $"「{kw}」的结果已显示在左侧消息流" : "全部历史已显示在左侧消息流";
    }

    // ==================== 聊天雷达 ====================

    int _radarGen;

    void LoadRadar() => _ = LoadRadarAsync();

    async Task LoadRadarAsync()
    {
        int gen = ++_radarGen;
        string json;
        try { json = await Task.Run(() => Api.Get("/api/chat/radar?after=0")); }
        catch (Exception ex) { Diag.Warn("雷达取数失败: " + ex.Message); return; }
        if (gen != _radarGen) return;

        _radar = new List<RadarRule>();
        string topic = "";
        string hits = "";
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            var r = doc.RootElement;
            topic = Str(r, "topic");
            if (r.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array)
                foreach (var it in rules.EnumerateArray())
                {
                    _radar.Add(new RadarRule
                    {
                        Id = Str(it, "id"),
                        Kind = Str(it, "kind"),
                        Pattern = Str(it, "pattern"),
                        Enabled = !(it.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False),
                        Sound = !(it.TryGetProperty("sound", out var so) && so.ValueKind == JsonValueKind.False),
                        Voice = it.TryGetProperty("voice", out var vo) && vo.ValueKind == JsonValueKind.True,
                        Push = it.TryGetProperty("push", out var pu) && pu.ValueKind == JsonValueKind.True,
                    });
                }
            if (r.TryGetProperty("hits", out var hs) && hs.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var h in hs.EnumerateArray().TakeLast(4))
                    list.Add(Str(h, "t") + " " + Str(h, "nick") + "：" + Str(h, "content"));
                hits = string.Join("\n", list);
            }
        }
        catch (Exception ex) { Diag.Warn("雷达解析失败: " + ex.Message); }

        RadarTopic.Text = topic;
        RadarList.ItemsSource = null;
        RadarList.ItemsSource = _radar;
        RadarSub.Text = _radar.Count + " 条规则";
        RadarHits.Text = hits.Length > 0 ? hits : "还没有命中";
    }

    async void SaveRadar()
    {
        var rules = _radar.Select(r => new
        {
            id = r.Id, kind = r.Kind, pattern = r.Pattern,
            enabled = r.Enabled, sound = r.Sound, voice = r.Voice, push = r.Push,
        }).ToList();
        string topic = RadarTopic.Text.Trim();
        var resp = await Task.Run(() => Api.PostJson("/api/chat/radar/save", new { topic, rules }));
        if (!Api.OkOf(resp)) Msg("雷达保存失败");
        LoadRadar();
    }

    // ==================== 输入框占位提示 ====================
    // 控制面板这三个框原来都是空白无提示，用户猜不出要填什么；
    // 提示显隐跟历史搜索框同一套做法：有内容就收起来。

    void InputHint_Update(TextBox box, TextBlock hint) =>
        hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void RadarInput_TextChanged(object sender, TextChangedEventArgs e) => InputHint_Update(RadarInput, RadarHint);
    void RadarTopic_TextChanged(object sender, TextChangedEventArgs e) => InputHint_Update(RadarTopic, RadarTopicHint);
    void BlkInput_TextChanged(object sender, TextChangedEventArgs e) => InputHint_Update(BlkInput, BlkHint);

    /// <summary>规则输入框提示随「关键词 / 正则 / 玩家」切换，告诉用户这一栏该填什么。</summary>
    void RadarKind_Checked(object sender, RoutedEventArgs e)
    {
        if (RadarHint == null) return;   // InitializeComponent 期间 RkKw 先触发，提示框还没建出来
        RadarHint.Text = RkRe.IsChecked == true ? "输入正则"
            : RkPlayer.IsChecked == true ? "输入玩家名" : "输入关键词";
        InputHint_Update(RadarInput, RadarHint);
    }

    void RadarAdd_Click(object sender, RoutedEventArgs e) => AddRadar();

    void RadarInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddRadar();
    }

    void AddRadar()
    {
        string pattern = RadarInput.Text.Trim();
        if (pattern.Length == 0) return;
        string kind = RkRe.IsChecked == true ? "re" : RkPlayer.IsChecked == true ? "player" : "kw";
        _radar.Add(new RadarRule
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Kind = kind,
            Pattern = pattern,
            Enabled = true,
            Sound = true,
        });
        RadarInput.Text = "";
        SaveRadar();
    }

    void RadarToggle_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not RadarRule rule) return;
        int i = _radar.IndexOf(rule);
        if (i < 0) return;
        _radar[i] = new RadarRule
        {
            Id = rule.Id, Kind = rule.Kind, Pattern = rule.Pattern,
            Enabled = !rule.Enabled, Sound = rule.Sound, Voice = rule.Voice, Push = rule.Push,
        };
        SaveRadar();
    }

    void RadarDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not RadarRule rule) return;
        _radar.RemoveAll(r => r.Id == rule.Id);
        SaveRadar();
    }

    async void RadarTest_Click(object sender, RoutedEventArgs e)
    {
        var r = await Task.Run(() => Api.PostJson("/api/chat/radar/test", new { }));
        Msg(Api.MessageOf(r) is { Length: > 0 } m ? m : "已触发");
    }

    void RadarTopicSave_Click(object sender, RoutedEventArgs e) => SaveRadar();

    // ==================== 屏蔽词 ====================

    void LoadBlockWords() => _ = LoadBlockWordsAsync();

    async Task LoadBlockWordsAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get("/api/chat/blockwords")); }
        catch (Exception ex) { Diag.Warn("屏蔽词取数失败: " + ex.Message); return; }
        _block = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var w in doc.RootElement.EnumerateArray())
                    if (w.ValueKind == JsonValueKind.String) _block.Add(w.GetString() ?? "");
        }
        catch { }
        RenderBlockWords();
    }

    void RenderBlockWords()
    {
        BlkSub.Text = _block.Count + " 个";
        BlkList.ItemsSource = null;
        BlkList.ItemsSource = _block.ToList();
    }

    async void SaveBlockWords()
    {
        RenderBlockWords();
        var list = _block.ToList();
        await Task.Run(() => Api.PostJson("/api/chat/blockwords/save", new { list }));
        Load();
    }

    void AddBlockWord()
    {
        string w = BlkInput.Text.Trim();
        if (w.Length == 0) return;
        if (!_block.Contains(w)) _block.Add(w);
        BlkInput.Text = "";
        SaveBlockWords();
    }

    void BlkAdd_Click(object sender, RoutedEventArgs e) => AddBlockWord();

    void BlkInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddBlockWord();
    }

    void BlkChip_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not string w) return;
        _block.Remove(w);
        SaveBlockWords();
    }

    void BlkClear_Click(object sender, RoutedEventArgs e)
    {
        _block.Clear();
        SaveBlockWords();
    }

    // ==================== 诊断 / 开关 ====================

    void LoadDiag() => _ = LoadDiagAsync();

    async Task LoadDiagAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get(Routes.CaptureStatus)); }
        catch (Exception ex) { Diag.Warn("诊断取数失败: " + ex.Message); return; }
        if (string.IsNullOrEmpty(json)) { DiagText.Text = "后端未连接"; return; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var lines = new List<string>();
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) continue;
                lines.Add(p.Name + "：" + (p.Value.ValueKind == JsonValueKind.String
                    ? p.Value.GetString()
                    : p.Value.GetRawText()));
            }
            DiagText.Text = lines.Count > 0 ? string.Join("\n", lines) : "无数据";
        }
        catch (Exception ex) { DiagText.Text = "解析失败：" + ex.Message; }
    }

    void LoadBootSwitch() => _ = LoadBootSwitchAsync();

    async Task LoadBootSwitchAsync()
    {
        string json;
        try { json = await Task.Run(() => Api.Get(Routes.Settings)); }
        catch (Exception ex) { Diag.Warn("开关状态取数失败: " + ex.Message); return; }
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("autoCaptureChat", out var v))
            {
                _bootLoading = true;
                ChkAuto.IsChecked = v.ValueKind == JsonValueKind.True;
                _bootLoading = false;
            }
        }
        catch { }
    }

    async void ChkAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (_bootLoading || !Api.Online) return;
        bool on = ChkAuto.IsChecked == true;
        var r = await Task.Run(() => Api.PostJson("/api/settings/save", new { autoCaptureChat = on }));
        if (!Api.OkOf(r)) Msg("保存失败");
    }

    // ==================== 小工具 ====================

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static Brush ChannelBrush(string ch) => ch switch
    {
        "公屏" => new SolidColorBrush(Color.FromRgb(0x7C, 0xB3, 0xFF)),
        "附近" => new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)),
        "私聊" => new SolidColorBrush(Color.FromRgb(0xC7, 0x92, 0xEA)),
        _ => new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
    };

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static long Long(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;
}
