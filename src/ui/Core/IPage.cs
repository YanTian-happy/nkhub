using System.Windows;

namespace NkHubNative;

/// <summary>
/// 一个页面。加新页面 = 新建一个实现此接口的类（放 Views\&lt;名字&gt;\ 下），
/// 导航栏由 PageRegistry 反射扫描自动生成，不用改壳、不改菜单、不改路由表。
/// </summary>
public interface IPage
{
    /// <summary>稳定 id，用于 --page=xxx 和页面缓存，改成小写英文</summary>
    string Id { get; }

    /// <summary>导航栏显示名</summary>
    string Title { get; }

    /// <summary>导航分组名（工作台 / 其他），同组连续排列</summary>
    string Group { get; }

    /// <summary>组内排序，建议 10/20/30 留空位</summary>
    int Order { get; }

    /// <summary>是否出现在左侧导航（设置页走顶栏「设置」按钮，不占导航位）</summary>
    bool InNav => true;

    /// <summary>创建页面根元素；会被缓存，同一页只创建一次</summary>
    FrameworkElement Create();
}

/// <summary>需要右侧「列表 + 操作按钮」侧栏的页面（箱子页）</summary>
public interface IShellPage
{
    string SideTitle { get; }
    string SideActionText { get; }
    FrameworkElement CreateSide();
    void SideAction();
    void OnSideFilterChanged(string text);
    bool ShowSideEditButton { get; }
}

/// <summary>页面每次被切到前台时刷新数据（可选实现）</summary>
public interface IRefreshable
{
    void OnShown();
}

/// <summary>
/// 深色页标记：页面自己铺满 NkBgBrush，主窗口把内容宿主也刷成深色，
/// 不再露出旧白底（没实现这个接口的页面仍按原来的白纸底渲染）。
/// </summary>
public interface IDarkSurface
{
}
