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
            return "{\"version\":\"0.30.5\",\"lastSync\":\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\"," +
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

        return "";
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
