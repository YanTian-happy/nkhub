using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>聊天消息流的一行（时间/频道/昵称/UID/服务器/内容）。</summary>
public sealed class ChatLine
{
    public string Time { get; init; } = "";
    public string Channel { get; init; } = "";
    public string Nick { get; init; } = "";
    public string Uid { get; init; } = "";
    public string Server { get; init; } = "";
    public string Content { get; init; } = "";
    public Brush ChannelBrush { get; init; } = Brushes.Black;
}

/// <summary>聊天雷达规则（/api/chat/radar 的 rules[]）。</summary>
public sealed class RadarRule
{
    public string Id { get; init; } = "";
    public string Kind { get; init; } = "kw";
    public string Pattern { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public bool Sound { get; init; } = true;
    public bool Voice { get; init; }
    public bool Push { get; init; }

    public string KindLabel => Kind switch
    {
        "re" => "正则",
        "player" => "玩家",
        _ => "词",
    };

    public string Display => $"{KindLabel}·{Pattern}";
    public double Opacity => Enabled ? 1 : 0.45;
}
