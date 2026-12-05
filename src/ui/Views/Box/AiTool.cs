using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NkHubNative.Views;

/// <summary>
/// AI 助手（对齐 0.30.2 的 tool-ai / 95-ai.js 的对话部分）：
/// 本地规则问答优先，答不了且勾了「联网」再去网上找；贴图识别走 /api/ai/ocr。
/// </summary>
public sealed class AiTool : UserControl, BoxTool
{
    readonly StackPanel _log = new();
    readonly TextBox _input;
    readonly TextBlock _status = Muted("就绪（本地规则 + 系统 OCR）");
    readonly CheckBox _web = new() { Content = "联网", FontSize = 12, IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    readonly ScrollViewer _scroll;
    bool _busy;

    public AiTool()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var warn = new Border
        {
            Background = Brush("#1FF87171"),
            BorderBrush = (Brush)Application.Current.FindResource("BadBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock
            {
                Text = "⚠️ 未完成功能：数据存在偏差，仅供参考。",
                FontSize = 12,
                Foreground = (Brush)Application.Current.FindResource("BadBrush"),
            },
        };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(new TextBlock
        {
            Text = "对话", FontSize = 17, FontWeight = FontWeights.Black,
            FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
        });
        head.Children.Add(_status);
        var headRight = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        headRight.Children.Add(_web);
        var shotBtn = Btn("贴图识别", PickImage);
        var clearBtn = Btn("清空", () => { _log.Children.Clear(); });
        headRight.Children.Add(shotBtn);
        headRight.Children.Add(clearBtn);
        var headGrid = new Grid();
        headGrid.Children.Add(head);
        headGrid.Children.Add(headRight);

        var top = new StackPanel();
        top.Children.Add(warn);
        top.Children.Add(headGrid);

        _scroll = new ScrollViewer { Style = (Style)Application.Current.FindResource("NkScrollViewer"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _scroll.Content = _log;

        var bottom = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _input = new TextBox
        {
            Style = (Style)Application.Current.FindResource("SearchBox"),
            Height = 40,
            AcceptsReturn = false,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; _ = SendAsync(); }
        };
        Grid.SetColumn(_input, 0);
        bottom.Children.Add(_input);

        var send = new Button
        {
            Content = "发送",
            Style = (Style)Application.Current.FindResource("MiniButtonPrimary"),
            Height = 40,
            Padding = new Thickness(20, 0, 20, 0),
            Margin = new Thickness(8, 0, 0, 0),
        };
        send.Click += async (_, _) => await SendAsync();
        Grid.SetColumn(send, 1);
        bottom.Children.Add(send);

        Grid.SetRow(top, 0);
        Grid.SetRow(_scroll, 1);
        Grid.SetRow(bottom, 2);
        root.Children.Add(top);
        root.Children.Add(_scroll);
        root.Children.Add(bottom);
        Content = root;

        Bubble("sys", "本地规则问答 + 系统 OCR，不用配置；本地表里没有的，勾着「联网」我会去网上找。");
        Bubble("sys", "可问：毁灭套是多少T · 吞噬套属于什么 · 4阶火铳属性 · 毁灭套打无尽3人T压是多少");
    }

    // ==================== 交互 ====================

    public void OnOpen()
    {
        Api.Probe();
        // 无头验收：--q="问题" 直接发一条
        if (AppArgs.Current.Query is { Length: > 0 } q && !_busy)
        {
            _input.Text = q;
            Dispatcher.BeginInvoke(new Action(async () => await SendAsync()));
        }
    }

    async System.Threading.Tasks.Task SendAsync()
    {
        string q = _input.Text.Trim();
        if (q.Length == 0 || _busy) return;
        _busy = true;

        _input.Text = "";
        Bubble("me", q);
        _status.Text = "思考中…";

        try
        {
            bool answered = await AskLocal(q);
            if (!answered && _web.IsChecked == true) answered = await AskWeb(q);
            if (!answered) Bubble("ai", "本地表里没有这条，联网也没搜到可用结果。换个问法或把装备截图贴进来试试。");
        }
        catch (Exception ex)
        {
            Bubble("ai", "出错了：" + ex.Message);
        }
        finally
        {
            _status.Text = "就绪（本地规则 + 系统 OCR）";
            _busy = false;
            _scroll.ScrollToEnd();
        }
    }

    async System.Threading.Tasks.Task<bool> AskLocal(string q)
    {
        var json = await System.Threading.Tasks.Task.Run(() =>
            Api.PostJson("/api/ai/ask", new { q, rulesOnly = false }));

        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;

            string answer = Str(r, "answer");
            if (answer.Length == 0) answer = Str(r, "text");
            if (answer.Length == 0) answer = Str(r, "reply");
            if (answer.Length == 0 && r.TryGetProperty("data", out var d)) answer = Str(d, "answer");

            if (answer.Length > 0) { Bubble("ai", answer); return true; }

            string err = Str(r, "error");
            if (err.Length > 0)
            {
                Bubble("sys", "本地规则：" + err);
                return false;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    async System.Threading.Tasks.Task<bool> AskWeb(string q)
    {
        _status.Text = "联网搜索中…";
        var json = await System.Threading.Tasks.Task.Run(() =>
            Api.PostJson("/api/ai/websearch", new { q, limit = 5 }));

        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!(r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)) return false;

            JsonElement arr = default;
            if (!r.TryGetProperty("results", out arr) && !r.TryGetProperty("rows", out arr)) return false;
            if (arr.ValueKind != JsonValueKind.Array) return false;

            var lines = new List<string>();
            foreach (var it in arr.EnumerateArray())
            {
                string title = Str(it, "title");
                string url = Str(it, "url");
                string snippet = Str(it, "snippet");
                if (snippet.Length == 0) snippet = Str(it, "desc");
                if (title.Length == 0 && url.Length == 0) continue;
                lines.Add($"· {title}\n  {url}\n  {snippet}");
            }
            if (lines.Count == 0) return false;

            Bubble("ai", "网上找到这些（仅供参考）：\n" + string.Join("\n", lines));
            return true;
        }
        catch { return false; }
    }

    // ==================== 贴图识别 ====================

    void PickImage()
    {
        try
        {
            if (!Clipboard.ContainsImage()) { Msg("剪贴板里没有图片"); return; }
            var img = Clipboard.GetImage();
            if (img == null) { Msg("读取剪贴板图片失败"); return; }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            string b64 = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());

            _status.Text = "识别中…";
            _ = Task.Run(() => Api.PostJson("/api/ai/ocr", new { image = b64 }))
                .ContinueWith(t =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string text = "";
                        try
                        {
                            using var doc = JsonDocument.Parse(t.Result);
                            text = Str(doc.RootElement, "text");
                            if (text.Length == 0) text = Str(doc.RootElement, "message");
                        }
                        catch { }
                        if (text.Length > 0) _input.Text = text;
                        else Msg("没识别出文字");
                        _status.Text = "就绪（本地规则 + 系统 OCR）";
                    }));
                });
        }
        catch (Exception ex) { Msg("贴图识别失败：" + ex.Message); }
    }

    // ==================== 气泡 ====================

    void Bubble(string role, string text)
    {
        var wrap = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 6),
            HorizontalAlignment = role == "me" ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };

        var bubble = new Border
        {
            MaxWidth = 640,
            Padding = new Thickness(12, 8, 12, 8),
            Background = role switch
            {
                "me" => Brush("#2600E5FF"),
                "ai" => (Brush)Application.Current.FindResource("NkCardBrush"),
                _ => Brushes.Transparent,
            },
            BorderBrush = role switch
            {
                "me" => Brush("#6600E5FF"),
                "ai" => (Brush)Application.Current.FindResource("NkLineBrush"),
                _ => Brushes.Transparent,
            },
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = text,
                FontSize = role == "sys" ? 11.5 : 13,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21,
                Foreground = role == "sys"
                    ? (Brush)Application.Current.FindResource("Text3Brush")
                    : (Brush)Application.Current.FindResource("InkBrush"),
            },
        };
        wrap.Children.Add(bubble);

        if (role == "me") _log.Children.Add(wrap);
        else _log.Children.Add(wrap);
        _scroll.ScrollToEnd();
    }

    // ==================== 小工具 ====================

    static TextBlock Muted(string text) => new()
    {
        Text = text, FontSize = 11,
        FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
        Foreground = (Brush)Application.Current.FindResource("Text3Brush"),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(10, 0, 0, 0),
    };

    static Button Btn(string text, Action click)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource("MiniButton"),
            Margin = new Thickness(8, 0, 0, 0),
        };
        b.Click += (_, _) => click();
        return b;
    }

    static SolidColorBrush Brush(string hex)
    {
        try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return Brushes.Transparent; }
    }

    void Msg(string text)
    {
        if (Window.GetWindow(this) is MainWindow mw) mw.Toast(text);
    }

    static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
