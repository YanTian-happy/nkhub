// 奶块中枢 · 示例模块（独立进程）
// 证明：模块崩溃/被杀不会影响主程序；主程序通过 /api/m/demo/* 反向代理访问它。
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

static class DemoModule
{
    static readonly DateTime StartedAt = DateTime.Now;
    static int Port = 19100;
    static int Calls;

    static void Main(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--port") int.TryParse(args[i + 1], out Port);

        var http = new HttpListener();
        http.Prefixes.Add("http://127.0.0.1:" + Port + "/");
        try { http.Start(); }
        catch (Exception ex)
        {
            Console.Error.WriteLine("listen failed: " + ex.Message);
            Environment.Exit(1);
        }
        Console.WriteLine("demo module on " + Port);

        while (true)
        {
            HttpListenerContext ctx;
            try { ctx = http.GetContext(); }
            catch { break; }
            ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
        }
    }

    static void Handle(HttpListenerContext ctx)
    {
        string path = ctx.Request.Url.AbsolutePath;
        try
        {
            Interlocked.Increment(ref Calls);
            if (path == "/health") { Send(ctx, "{\"ok\":true}", "application/json"); return; }
            if (path == "/panel.html") { Send(ctx, Panel(), "text/html; charset=utf-8"); return; }
            if (path == "/api/status")
            {
                var d = new Dictionary<string, object>
                {
                    { "ok", true },
                    { "module", "demo" },
                    { "pid", System.Diagnostics.Process.GetCurrentProcess().Id },
                    { "port", Port },
                    { "calls", Calls },
                    { "uptimeSeconds", (int)(DateTime.Now - StartedAt).TotalSeconds },
                    { "time", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }
                };
                Send(ctx, new JavaScriptSerializer().Serialize(d), "application/json");
                return;
            }
            if (path == "/api/boom")
            {
                // 故意让模块进程崩溃，用来验证主程序不受影响
                Environment.FailFast("demo module intentional crash");
            }
            Send(ctx, "{\"ok\":false,\"error\":\"not found\"}", "application/json");
        }
        catch { }
    }

    static void Send(HttpListenerContext ctx, string body, string ct)
    {
        try
        {
            var b = Encoding.UTF8.GetBytes(body);
            ctx.Response.ContentType = ct;
            ctx.Response.ContentLength64 = b.Length;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.OutputStream.Write(b, 0, b.Length);
            ctx.Response.OutputStream.Close();
        }
        catch { }
    }

    static string Panel()
    {
        return @"<!doctype html><meta charset=""utf-8"">
<style>
body{font:13px/1.7 system-ui,'Microsoft YaHei';background:#161a21;color:#e8e4da;padding:16px;margin:0}
h3{margin:0 0 10px;font-size:14px;color:#e9c97c}
.row{display:flex;gap:10px;align-items:center;margin:8px 0}
code{background:#232832;padding:2px 6px;border-radius:5px}
button{background:#8fc150;border:0;color:#fff;padding:7px 14px;border-radius:7px;cursor:pointer;font:inherit}
button.danger{background:#c75c5c}
pre{background:#0f1218;padding:10px;border-radius:8px;overflow:auto;max-height:200px}
</style>
<h3>示例模块（独立进程）</h3>
<p>这个模块跑在单独的 exe 里，崩了不会影响主程序。</p>
<div class=""row"">
  <button onclick=""ping()"">调用 /api/status</button>
  <button class=""danger"" onclick=""boom()"">让模块崩溃（测试隔离）</button>
</div>
<pre id=""out"">点上面的按钮试试</pre>
<script>
async function ping(){
  const r = await fetch('/api/m/demo/api/status');
  document.getElementById('out').textContent = JSON.stringify(await r.json(), null, 2);
}
async function boom(){
  if(!confirm('这会杀掉模块进程（主程序不受影响），确定？')) return;
  try { await fetch('/api/m/demo/api/boom'); } catch(e) {}
  setTimeout(ping, 800);
}
</script>";
    }
}
