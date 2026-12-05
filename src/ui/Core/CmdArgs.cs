namespace NkHubNative;

/// <summary>命令行参数。全部可选，正常双击启动就是全默认。</summary>
public sealed class CmdArgs
{
    /// <summary>--page=chests 启动直接进某页（页面 id，见 PageRegistry 自动注册结果）</summary>
    public string? Page { get; init; }

    /// <summary>--shot=out.png 渲染截图后自动退出，用于无头验收</summary>
    public string? Shot { get; init; }

    /// <summary>--mock 只开界面，不起本地服务、不抓包，接口返回内置示例数据（界面开发 / 无头截图用）</summary>
    public bool Mock { get; init; }

    /// <summary>--view=one 页面内的子视图（目前只有箱子页支持 agg/one/search），方便无头截子视图</summary>
    public string? View { get; init; }

    /// <summary>--coord=x,y,z 箱子页直接选中这个箱子（截图/排查用）</summary>
    public string? Coord { get; init; }

    /// <summary>--q=关键词 箱子页直接检索（截图/排查用）</summary>
    public string? Query { get; init; }

    public static CmdArgs Parse(string[] argv)
    {
        string? Get(string name) => argv
            .FirstOrDefault(a => a.StartsWith("--" + name + "=", StringComparison.OrdinalIgnoreCase))
            ?.Substring(name.Length + 3);

        return new CmdArgs
        {
            Page = Get("page"),
            Shot = Get("shot"),
            View = Get("view"),
            Coord = Get("coord"),
            Query = Get("q"),
            Mock = argv.Any(a => a.Equals("--mock", StringComparison.OrdinalIgnoreCase)),
        };
    }
}

public static class AppArgs
{
    public static CmdArgs Current { get; set; } = new();
}
