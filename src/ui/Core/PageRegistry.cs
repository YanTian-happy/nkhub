using System.Reflection;

namespace NkHubNative;

/// <summary>
/// 页面注册表：反射扫描本程序集里所有 IPage 实现（无需无参构造以外的约定）。
/// 想加一页，只写一个类，什么都不用在这里登记。
/// </summary>
public static class PageRegistry
{
    static readonly Dictionary<string, int> GroupOrder = new(StringComparer.Ordinal)
    {
        ["工作台"] = 0,
        ["工具"] = 1,
        ["其他"] = 2,
    };

    public static IReadOnlyList<IPage> All { get; } = Discover();

    /// <summary>左侧导航里要显示的页</summary>
    public static IReadOnlyList<IPage> Nav { get; } = All.Where(p => p.InNav).ToList();

    public static IPage? Find(string? id) =>
        id == null ? null : All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    static List<IPage> Discover()
    {
        var asm = typeof(PageRegistry).Assembly;
        var pages = new List<IPage>();

        foreach (var t in asm.GetTypes())
        {
            if (t.IsAbstract || t.IsInterface || !typeof(IPage).IsAssignableFrom(t)) continue;
            if (t.GetConstructor(BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes) == null) continue;
            try { pages.Add((IPage)Activator.CreateInstance(t)!); }
            catch (Exception ex) { Diag.Warn($"页面 {t.Name} 实例化失败：{ex.Message}"); }
        }

        return pages
            .OrderBy(p => GroupOrder.TryGetValue(p.Group, out var g) ? g : 99)
            .ThenBy(p => p.Order)
            .ThenBy(p => p.Title, StringComparer.Ordinal)
            .ToList();
    }
}
