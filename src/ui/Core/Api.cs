using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace NkHubNative;

/// <summary>NkHub 本地 HTTP 后端客户端（127.0.0.1:18800 起自动探测）。</summary>
public static class Api
{
    public static string BaseUrl { get; private set; } = "";
    public static bool Online => BaseUrl.Length > 0;
    public static int Port => Online ? new Uri(BaseUrl).Port : 0;

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(1500) };

    /// <summary>同进程里已经知道端口时直接指定，省掉 40 次探测。</summary>
    public static void UseBaseUrl(string url)
    {
        BaseUrl = (url ?? "").TrimEnd('/');
    }

    /// <summary>探测端口。任何页面首次取数据前都要先调，否则拿到空数据。</summary>
    public static bool Probe()
    {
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
