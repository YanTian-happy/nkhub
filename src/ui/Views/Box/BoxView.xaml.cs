using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NkHubNative.Views;

/// <summary>百宝箱里的一张工具卡。</summary>
public sealed class ToolCard
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Desc { get; init; } = "";
    public string Tag { get; init; } = "";
    public string Icon { get; init; } = "";
    public string IconUrl => Api.Online
        ? $"{Api.BaseUrl}/icon/{Uri.EscapeDataString(Icon)}?k=20261113a"
        : "";
}

/// <summary>
/// 百宝箱（对齐 0.30.2 的 page-box）：工具卡首页 + 子工具页。
/// 已接入：常用词组、玩家村庄查询、奶块数据总览；其余工具标「待移植」，不假装可用。
/// </summary>
public partial class BoxView : UserControl, IRefreshable
{
    static readonly ToolCard[] Tools =
    {
        new() { Key="gemcalc", Name="宝石点数计算", Tag="计算器", Icon="gemstone_level_12_4.png",
                Desc="按孔位记录装备上的宝石与点数，对照目标值算出还差多少" },
        new() { Key="ai", Name="AI 助手", Tag="实验", Icon="bookshelf.png",
                Desc="用中文问装备 / 附魔 / 伤害 / 更新公告；数值走本地表" },
        new() { Key="damage", Name="伤害 / 破甲计算", Tag="计算器", Icon="items_w_t8_torso.png",
                Desc="完整伤害模拟：装备 T 级、精灵、宠物、buff 与副本 BOSS" },
        new() { Key="phrases", Name="常用词组", Tag="快捷复制", Icon="book.png",
                Desc="把常发的句子存起来，点一下直接复制到剪贴板" },
        new() { Key="village", Name="玩家村庄查询", Tag="查询", Icon="default_village_box.png",
                Desc="输入玩家 UID + 区服，查他在哪些村庄有贡献" },
        new() { Key="geminlay", Name="装备镶嵌数据表", Tag="镶嵌", Icon="items_christmas_fix_table.png",
                Desc="成品与垫子属性对照，判断垫子是否必吞" },
        new() { Key="gemsim", Name="装备模拟", Tag="模拟", Icon="items_w_t8_torso.png",
                Desc="模拟宝石镶嵌：随机生成或自定义宝石，看它顶掉哪一颗" },
        new() { Key="catalog", Name="奶块数据总览", Tag="图鉴", Icon="bookshelf.png",
                Desc="建材、装备、炼金、植物、食物、宝石……全部物品按类浏览与搜索" },
    };

    readonly Dictionary<string, FrameworkElement> _tools = new();

    public BoxView()
    {
        InitializeComponent();
        ToolGrid.ItemsSource = Tools;
    }

    public void OnShown()
    {
        _ = Api.ProbeAsync();
        // 无头验收：--view=catalog 直接进某个子工具
        if (AppArgs.Current.View is { Length: > 0 } key &&
            Tools.FirstOrDefault(t => t.Key == key) is { } card)
            OpenTool(card);
    }

    void ToolCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not ToolCard card) return;
        OpenTool(card);
    }

    void OpenTool(ToolCard card)
    {
        ToolTitle.Text = card.Name;
        HomePanel.Visibility = Visibility.Collapsed;
        ToolPanel.Visibility = Visibility.Visible;

        if (!_tools.TryGetValue(card.Key, out var view))
        {
            view = card.Key switch
            {
                "gemcalc" => new GemCalcTool(),
                "geminlay" => new GemInlayTool(),
                "damage" => new DamageTool(),
                "gemsim" => new GemSimTool(),
                "ai" => new AiTool(),
                "phrases" => new PhrasesTool(),
                "village" => new VillageTool(),
                "catalog" => new CatalogTool(),
                _ => MissingTool($"「{card.Name}」还没移植到原生界面", "源码在 F:\\奶块中枢\\ui\\src 对应的 90-*.js，下一轮接着搬。"),
            };
            _tools[card.Key] = view;
        }

        ToolHint.Text = card.Tag;
        ToolHost.Content = view;
        if (view is BoxTool tool) tool.OnOpen();
    }

    void Back_Click(object sender, RoutedEventArgs e)
    {
        ToolPanel.Visibility = Visibility.Collapsed;
        HomePanel.Visibility = Visibility.Visible;
    }

    static FrameworkElement MissingTool(string title, string note)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.Bold });
        sp.Children.Add(new TextBlock
        {
            Text = note,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Text3Brush"),
        });
        return sp;
    }

    void Wiki_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://nkwiki.cc/") { UseShellExecute = true }); }
        catch (Exception ex) { Diag.Warn("打开链接失败: " + ex.Message); }
    }
}

/// <summary>子工具的统一接口：每次切进来时刷一下数据。</summary>
public interface BoxTool
{
    void OnOpen();
}
