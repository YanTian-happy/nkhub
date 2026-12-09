using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace NkHubNative;

/// <summary>NkHub 本地 HTTP 后端客户端（127.0.0.1:18800 起自动探测）。</summary>
public static class Api
{
    public static string BaseUrl { get; private set; } = "";
    public static bool Online => Mock || BaseUrl.Length > 0;
    public static int Port => Online && !Mock ? new Uri(BaseUrl).Port : 0;

    /// <summary>
    /// --mock：不起本地服务、不抓包，接口直接返回内置示例数据。
    /// 只用于界面开发/无头截图（--mock --page=overview --shot=x.png）。
    /// </summary>
    public static bool Mock { get; private set; }

    public static void UseMock()
    {
        Mock = true;
        BaseUrl = "";
    }

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(1500) };

    /// <summary>同进程里已经知道端口时直接指定，省掉 40 次探测。</summary>
    public static void UseBaseUrl(string url)
    {
        BaseUrl = (url ?? "").TrimEnd('/');
    }

    /// <summary>探测端口。任何页面首次取数据前都要先调，否则拿到空数据。</summary>
    public static bool Probe()
    {
        if (Mock) return true;
        if (Online) return true;
        for (int i = 0; i < 40; i++)
        {
            var b = $"http://127.0.0.1:{18800 + i}";
            try
            {
                using var r = Http.GetAsync(b + "/api/settings").GetAwaiter().GetResult();
                if (r.IsSuccessStatusCode) { BaseUrl = b; return true; }
            }
            catch { }
        }
        BaseUrl = "";
        return false;
    }

    /// <summary>上次探测失败的时刻（TickCount64），0 表示没失败过。</summary>
    static long _probeFailMs;

    /// <summary>
    /// 离线时的重探冷却：后端没起来时，Probe 要把 40 个端口挨个连一遍才死心，
    /// 而切页 / 3 秒状态轮询 / 页面 OnShown 都会触发它。不冷却的话界面线程被反复占住，
    /// 表现就是"导航点一下顿一下"。冷却期内直接认离线，不再扫。
    /// </summary>
    const long ProbeRetryMs = 3000;

    /// <summary>
    /// Probe 的异步版：扫端口挪到线程池，界面线程不阻塞。
    /// 页面取数前一律用这个，别用同步 Probe()。
    /// 同一时刻只允许一次探测：并发调用共享同一个 Task，避免多页同时切进来时
    /// 各扫 40 个端口。
    /// </summary>
    static Task<bool>? _probeInflight;
    static readonly object _probeLock = new();

    public static Task<bool> ProbeAsync()
    {
        if (Mock || Online) return Task.FromResult(true);
        lock (_probeLock)
        {
            long now = Environment.TickCount64;
            if (_probeFailMs != 0 && now - _probeFailMs < ProbeRetryMs) return Task.FromResult(false);
            if (_probeInflight is { IsCompleted: false }) return _probeInflight;
            _probeInflight = ProbeCoreAsync();
            return _probeInflight;
        }
    }

    static async Task<bool> ProbeCoreAsync()
    {
        bool ok = await Task.Run(Probe).ConfigureAwait(false);
        _probeFailMs = ok ? 0 : Environment.TickCount64;
        return ok;
    }

    public static string Get(string path)
    {
        if (Mock) return MockGet(path);
        if (!Online) return "";
        try
        {
            using var r = Http.GetAsync(BaseUrl + path).GetAwaiter().GetResult();
            return r.IsSuccessStatusCode ? r.Content.ReadAsStringAsync().GetAwaiter().GetResult() : "";
        }
        catch { return ""; }
    }

    public static string Post(string path, string json)
    {
        if (Mock) return MockPost(path);
        if (!Online) return "";
        try
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var r = Http.PostAsync(BaseUrl + path, content).GetAwaiter().GetResult();
            return r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }
        catch { return ""; }
    }

    public static string PostJson(string path, object body) => Post(path, JsonSerializer.Serialize(body));

    /// <summary>慢接口（一键上号等，需要几十秒）</summary>
    public static string PostLong(string path, object body, int seconds = 90)
    {
        if (!Online) return "";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(seconds) };
            using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var r = http.PostAsync(BaseUrl + path, content).GetAwaiter().GetResult();
            return r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }
        catch { return ""; }
    }

    public static byte[] GetBytes(string path)
    {
        if (Mock) return Array.Empty<byte>();
        if (!Online) return Array.Empty<byte>();
        try
        {
            using var r = Http.GetAsync(BaseUrl + path).GetAwaiter().GetResult();
            return r.IsSuccessStatusCode ? r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult() : Array.Empty<byte>();
        }
        catch { return Array.Empty<byte>(); }
    }

    public static string MessageOf(string json)
    {
        if (string.IsNullOrEmpty(json)) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                return m.GetString() ?? "";
        }
        catch { }
        return "";
    }

    public static bool OkOf(string json)
    {
        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        }
        catch { }
        return false;
    }

    // ==================== --mock 内置示例数据 ====================

    static string MockPost(string path) => "{\"ok\":true,\"message\":\"mock 模式：写操作不落盘\"}";

    static string MockGet(string path)
    {
        if (path.StartsWith("/api/overview", StringComparison.OrdinalIgnoreCase))
            return "{\"version\":\"0.30.8\",\"lastSync\":\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\"," +
                   "\"accounts\":35,\"groups\":6,\"chests\":159,\"items\":5187," +
                   "\"itemTypes\":812,\"totalCount\":20134,\"chats\":4621}";

        if (path.StartsWith("/api/servers/status", StringComparison.OrdinalIgnoreCase))
        {
            var names = new[] { "生命之树", "暮色森林", "晨曦平原", "星辉城", "赤月峡谷", "白雪岭",
                                "熔岩谷", "幽影沼泽", "黄金海岸", "云海高原", "黑石矿脉", "翡翠林地",
                                "落日沙丘", "冰封港湾", "古树秘境", "苍穹之巅" };
            var online = new long[] { 1680, 1420, 1268, 1105, 986, 842, 742, 676, 590, 512, 430, 366, 302, 248, 186, 120 };
            var sb = new StringBuilder();
            sb.Append("{\"updated\":\"").Append(DateTime.Now.ToString("HH:mm")).Append("\",\"rows\":[");
            for (int i = 0; i < names.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"name\":\"").Append(names[i]).Append("\",\"online\":").Append(online[i])
                  .Append(",\"onlineFlag\":").Append(i < 14 ? "true" : "false").Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        if (path.StartsWith("/api/settings", StringComparison.OrdinalIgnoreCase))
            return "{\"ok\":true}";

        // 版本管理：mock 下给三条本地备份，形状和后端 Versions.List() 完全一致
        // （文件名/版本/大小/时间/是否当前），用来验证列表渲染和「当前运行」置灰
        if (path.StartsWith("/api/versions", StringComparison.OrdinalIgnoreCase))
            return "{\"ok\":true,\"current\":\"0.30.8\",\"dir\":\"C:\\\\Users\\\\Administrator\\\\AppData\\\\Roaming\\\\NkHub\\\\data\\\\versions\"," +
                   "\"exe\":\"C:\\\\奶块中枢\\\\build\\\\nkhub.exe\",\"rows\":[" +
                   "{\"file\":\"nkhub-0.30.8.exe\",\"version\":\"0.30.8\",\"size\":99229744,\"time\":\"2026-12-10 01:51\",\"current\":true}," +
                   "{\"file\":\"nkhub-0.30.6.exe\",\"version\":\"0.30.6\",\"size\":99221200,\"time\":\"2026-12-09 14:06\",\"current\":false}," +
                   "{\"file\":\"nkhub-0.30.5.exe\",\"version\":\"0.30.5\",\"size\":99188032,\"time\":\"2026-12-07 23:18\",\"current\":false}]}";

        // 2026-12-10：抓包状态在 mock 下按「只有单向」给样例，方便验证顶部方向灯和排查提示
        // （真实场景就是只收到本机发出的包，服务器下发为 0，箱子永远识别不到）
        if (path.StartsWith("/api/capture/status", StringComparison.OrdinalIgnoreCase))
            return "{\"running\":true,\"oneWay\":true,\"inFrames\":0,\"outFrames\":326," +
                   "\"inBytes\":0,\"outBytes\":41872,\"localIp\":\"10.6.12.116\",\"elapsed\":412," +
                   "\"oneWayHint\":\"只抓到了本机发出的包，服务器下发的包一帧都没收到 —— 箱子内容走的是下发方向，所以识别不到箱子。\"}";

        // 箱子页/聚合卡片在 mock 下也要有数据，否则没法验证卡片流、滚动和虚拟化
        if (path.StartsWith("/api/chests", StringComparison.OrdinalIgnoreCase)) return MockChests();
        if (path.StartsWith("/api/chest/items", StringComparison.OrdinalIgnoreCase)) return MockChestItems();
        if (path.StartsWith("/api/rank", StringComparison.OrdinalIgnoreCase)) return MockRank();

        // 常用词组：mock 下给几条，方便验证「点文字直接复制」
        if (path.StartsWith("/api/phrases", StringComparison.OrdinalIgnoreCase))
            return "[\"ASP院长||附近:\",\"ASP院长||私信【】：\",\"匿名||附近:\",\"旋转300\",\"解除匿名\",\"2颗闪光弹 2颗信号弹\"]";

        return "";
    }

    // ==================== mock 示例：箱子页（40 箱 / 每箱 30 件 / 400 种聚合） ====================

    static string MockChests()
    {
        var sb = new StringBuilder("[");
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (int i = 0; i < 40; i++)
        {
            if (i > 0) sb.Append(',');
            int slots = 10 + (i * 7) % 30;
            sb.Append("{\"coord\":\"w1,").Append(i * 3).Append(',').Append(i * 5)
              .Append("\",\"label\":\"仓库").Append((char)('A' + i % 8)).Append(i)
              .Append("\",\"slotCount\":").Append(slots)
              .Append(",\"capacity\":40,\"itemEntries\":").Append(5 + i % 25)
              .Append(",\"color\":\"").Append(i % 3 == 0 ? "#3B82F6" : "")
              .Append("\",\"lastSeenMs\":").Append(now - i * 60000L)
              .Append('}');
        }
        return sb.Append(']').ToString();
    }

    static string MockChestItems()
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < 30; i++)
        {
            if (i > 0) sb.Append(',');
            bool equip = i % 3 == 0;   // 每三件一个装备，带附魔/宝石/耐久，验证芯片渲染
            sb.Append("{\"slot\":").Append(i)
              .Append(",\"name\":\"").Append(equip ? "测试装备" : "测试物品").Append(i % 10)
              .Append("\",\"itemId\":\"").Append(equip ? "weaponry:test_" : "item_").Append(i % 12)
              .Append("\",\"count\":").Append(equip ? 1 : 1 + i % 64)
              .Append(",\"icon\":\"\"");
            if (equip)
            {
                sb.Append(",\"enchants\":[{\"name\":\"锋利\",\"text\":\"锋利Ⅲ\"}]")
                  .Append(",\"gemList\":[{\"name\":\"穿刺宝石\",\"effects\":[{\"name\":\"穿刺\",\"level\":3}]}]")
                  .Append(",\"durableWorn\":").Append(65535 - (i * 1000) % 30000);
            }
            sb.Append('}');
        }
        return sb.Append(']').ToString();
    }

    static string MockRank()
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < 400; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"itemId\":\"item_").Append(i)
              .Append("\",\"name\":\"测试物品").Append(i)
              .Append("\",\"icon\":\"\",\"total\":").Append(100 + (i * 37) % 9900)
              .Append(",\"slots\":").Append(10 + i % 30)
              .Append(",\"chests\":").Append(1 + i % 12)
              .Append(",\"stackable\":").Append(i % 5 != 0 ? "true" : "false")
              .Append(",\"gems\":").Append(i % 7 == 0 ? 2 : 0)
              .Append('}');
        }
        return sb.Append(']').ToString();
    }
}

/// <summary>
/// 接口地址集中在这。加接口 = 这里加一个常量，
/// 页面里写 Api.Get(Routes.Overview)，不散落字符串。
/// </summary>
public static class Routes
{
    public const string Overview = "/api/overview";
    public const string Chests = "/api/chests";
    public const string ChestItems = "/api/chest/items";
    public const string ItemSearch = "/api/item/search";
    public const string Shelves = "/api/shelves";
    public const string Accounts = "/api/accounts";
    public const string ChatLive = "/api/chat/live";
    public const string Settings = "/api/settings";
    public const string CaptureStatus = "/api/capture/status";
    public const string Modules = "/api/modules";
}
