namespace NkHubNative.Views;

/// <summary>顶部 KPI 卡的数据（一个实例对应一张卡，刷新时整对象替换）。</summary>
public sealed class OverviewKpi : ObservableObject
{
    string _label = "";
    string _value = "-";
    string _sub = "";

    public OverviewKpi(string label) => _label = label;

    public string Label { get => _label; set => Set(ref _label, value); }

    /// <summary>大号数字，界面用 NkStatValue（Consolas + 发光）</summary>
    public string Value { get => _value; set => Set(ref _value, value); }

    /// <summary>数字下面的小字说明</summary>
    public string Sub { get => _sub; set => Set(ref _sub, value); }
}

/// <summary>全服实时状态表的一行。文案与宽度全部在模型里算好，XAML 只负责画。</summary>
public sealed class ServerStatusRow : ObservableObject
{
    public string Index { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsOnline { get; init; }

    public string StateText => IsOnline ? "在线" : "离线";

    public string ShareText { get; init; } = "";
    public string OnlineText { get; init; } = "";

    /// <summary>负荷条满格像素宽（表里负荷列按固定 170px 画，窗口拉宽也不跟着变形）</summary>
    public double LoadBarWidth { get; init; }

    /// <summary>超载警告：负荷占满格 90% 以上时进度条用橙色（纯展示用）</summary>
    public bool IsOverload { get; init; }
}

/// <summary>/api/overview 的解析结果（纯数据，不引用任何 UI 类型）。</summary>
public sealed class OverviewData
{
    public string Version { get; init; } = "";
    public string LastSync { get; init; } = "";
    public long Accounts { get; init; }
    public long Groups { get; init; }
    public long Chests { get; init; }
    public long Items { get; init; }
    public long ItemTypes { get; init; }
    public long TotalCount { get; init; }
    public long Chats { get; init; }

    public static OverviewData Empty { get; } = new();
}
