using System.ComponentModel;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>侧栏箱子列表的一行（对应 renderChestSide 的 .li）。</summary>
public sealed class ChestCard
{
    public string Coord { get; init; } = "";
    public string Label { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string SubText { get; init; } = "";
    public string CountText { get; init; } = "";
    public string ColorHex { get; init; } = "";
    public long LastSeenMs { get; init; }
    public Brush? DotBrush { get; init; }

    public override string ToString() => DisplayName;
}

/// <summary>全仓聚合卡片（对应 aggCard）。</summary>
public sealed class AggCard
{
    public string ItemId { get; init; } = "";
    public string Name { get; init; } = "";
    public string IconUrl { get; init; } = "";
    public string? StacksText { get; init; }
    public string NumText { get; init; } = "";
    public string SubText { get; init; } = "";
}

/// <summary>宝石显示行（gemRowsHtml 的一行）。</summary>
public sealed class GemRow
{
    public string IndexText { get; init; } = "";
    public string GemName { get; init; } = "";
    public List<string> Chips { get; init; } = new();
}

/// <summary>单箱表格的一行（对应 loadChestItems 的 itemCell 部分）。</summary>
public sealed class ItemLine
{
    public int Slot { get; init; }
    public string SlotText => Slot.ToString();
    public long Count { get; init; }
    public string Name { get; init; } = "";
    public string ItemId { get; init; } = "";
    public string IconUrl { get; init; } = "";
    public string CountText { get; init; } = "";
    public string GroupText { get; init; } = "—";
    public string DurabilityText { get; init; } = "";
    public bool ShowDurability { get; init; }
    public double DurabilityBarWidth { get; init; }
    public string DurabilityColor { get; init; } = "#34D399";
    public List<string> Enchants { get; init; } = new();
    public List<GemRow> Gems { get; init; } = new();
    public string ElfName { get; init; } = "";
}

/// <summary>表格里的一个物品组：可堆叠物品合并，装备按槽位独立成组。</summary>
public sealed class GroupRow : INotifyPropertyChanged
{
    public int Slots { get; init; }
    public string SlotsText => Slots + " 格";
    public ItemLine Rep { get; init; } = new();
    public string TotalText { get; init; } = "";
    public string? StackTag { get; init; }
    public string GroupText { get; init; } = "—";
    public List<ItemLine> Kids { get; init; } = new();
    public bool Expandable => Kids.Count > 0;

    bool _open;
    public bool IsOpen
    {
        get => _open;
        set { if (_open == value) return; _open = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOpen))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>检索结果行（/api/item/search）。</summary>
public sealed class SearchRow
{
    public string Coord { get; init; } = "";
    public string Name { get; init; } = "";
    public string IconUrl { get; init; } = "";
    public string WhereText { get; init; } = "";
    public string CountText { get; init; } = "";
    public string MatchText { get; init; } = "";
}
