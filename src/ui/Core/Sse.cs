using System.IO;
using System.Net.Http;

namespace NkHubNative;

/// <summary>SSE 长连接（/api/events）：抓到箱子/货架时通知界面刷新，对应 0.30.2 的「实时·已连接」。</summary>
public static class Sse
{
    public static bool Connected { get; private set; }
    public static event Action<string>? Event;

    static CancellationTokenSource? _cts;
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => Loop(token), token);
    }

    public static void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        Connected = false;
    }

    static async Task Loop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!Api.Probe()) { await Task.Delay(2000, token); continue; }
                using var req = new HttpRequestMessage(HttpMethod.Get, Api.BaseUrl + "/api/events");
                req.Headers.Accept.ParseAdd("text/event-stream");
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                if (!resp.IsSuccessStatusCode) { await Task.Delay(2000, token); continue; }

                Connected = true;
                using var stream = await resp.Content.ReadAsStreamAsync(token);
                using var reader = new StreamReader(stream);
                string? line;
                string evtName = "";
                while (!token.IsCancellationRequested && (line = await reader.ReadLineAsync(token)) != null)
                {
                    if (line.Length == 0) { evtName = ""; continue; }
                    if (line.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
                        evtName = line[6..].Trim();
                    else if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && evtName.Length > 0)
                        Raise(evtName);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Diag.Warn("SSE 断开: " + ex.Message); }
            finally { Connected = false; }

            try { await Task.Delay(2000, token); } catch (OperationCanceledException) { }
        }
    }

    static void Raise(string name)
    {
        try { Event?.Invoke(name); }
        catch (Exception ex) { Diag.Warn("SSE 事件处理失败: " + ex.Message); }
    }
}
