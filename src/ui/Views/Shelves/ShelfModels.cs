using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>货架上的一条商品（展平后的行）。</summary>
public sealed class ShelfLine
{
    public string Coord { get; init; } = "";
    public int WorldId { get; init; }
    public int WorldNo { get; init; }
    public string WorldNoSrc { get; init; } = "";
    public string IconUrl { get; init; } = "";
    public string CountText { get; init; } = "";
    public string Name { get; init; } = "";
    public string Where { get; init; } = "";
    public string PriceText { get; init; } = "";
    public string PriceIconUrl { get; init; } = "";
    public bool Sold { get; init; }
    public string StateText => Sold ? "sold" : "sale";
    public Brush StateBrush => Sold
        ? new SolidColorBrush(Color.FromRgb(0x76, 0x76, 0x76))
        : new SolidColorBrush(Color.FromRgb(0x1B, 0x4F, 0xD8));
    public List<AttrChip> Attrs { get; init; } = new();
    public string LastText { get; init; } = "";
}

/// <summary>属性芯片（附魔 / 耐久 / 宝石 / 宝石词条）。</summary>
public sealed class AttrChip
{
    public string Text { get; init; } = "";
    public Brush Brush { get; init; } = Brushes.Black;
    public string Kind { get; init; } = "";
}
