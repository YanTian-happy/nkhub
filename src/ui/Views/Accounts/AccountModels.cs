using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>账号清单的一行（对应 /api/accounts 的一条）。</summary>
public sealed class AccountRow
{
    public string Group { get; init; } = "";
    public string Name { get; init; } = "";
    public string Account { get; init; } = "";
    public bool HasPwd { get; init; }
    public bool HasSecondPwd { get; init; }
    public string Job { get; init; } = "";
    public string Mount { get; init; } = "";
    public string FarmSpot { get; init; } = "";
    public string Note { get; init; } = "";
    public bool CanEdit { get; init; }

    public string PwdText => HasPwd ? "••••••" : "-";
    public string SecondText => HasSecondPwd ? "••••" : "-";
    public Brush GroupBrush => Group switch
    {
        "主号" => new SolidColorBrush(Color.FromRgb(0x7C, 0xB3, 0xFF)),
        "挂机号" => new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)),
        _ => new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
    };
}
