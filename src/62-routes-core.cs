// NkHub ; HTTP routes part (62-routes-core.cs) - split out of BuildRoutes() 2026-11-29, call order unchanged.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
#if !NET8_0_OR_GREATER
using System.Web.Script.Serialization;
#endif
using System.Windows.Forms;
using System.Security.Cryptography;
namespace NkHub
{
    public partial class Server
    {
        static void BuildRoutesCore()
        {

            // ---- 设置 ----
            Map("GET", "/api/settings", ctx => Capture.SettingsJson());
            Map("POST", "/api/settings/save", ctx => Capture.SaveSettings(ReadJson(ctx)));

            // ---- 反馈 ----

            // ---- 在线：更新 / 反馈回传 ----
            Map("*", "/api/online/status", ctx => Online.Status());
            Map("POST", "/api/online/check", ctx => Online.Check());
            Map("POST", "/api/online/download", ctx => Online.Download());
            Map("POST", "/api/update/apply", ctx => Online.ApplyDownloaded());

            // ---- v0.21.3：背包快照（只读）----
            // v0.21.5：容器诊断（最近 30 个，用来判断哪一段才是背包）
            Map("*", "/api/versions", ctx => Versions.List());
            Map("POST", "/api/versions/backup", ctx => Versions.Backup());
            Map("*", "/api/versions/remote", ctx => Versions.Remote());
            Map("POST", "/api/versions/restore", ctx =>
            {
                var d = ReadJson(ctx);
                return Versions.Restore(d.ContainsKey("file") ? Convert.ToString(d["file"]) : "");
            });
            Map("POST", "/api/versions/download", ctx =>
            {
                var d = ReadJson(ctx);
                return Versions.Download(
                    d.ContainsKey("url") ? Convert.ToString(d["url"]) : "",
                    d.ContainsKey("version") ? Convert.ToString(d["version"]) : "");
            });
            Map("POST", "/api/online/feedback", ctx => Online.PushFeedback());

            // ---- 环境检查 ----
            Map("*", "/api/env/status", ctx => EnvStatus());
            Map("POST", "/api/env/repair", ctx => EnvRepair());

            // ---- 全服状态 ----
            Map("*", "/api/servers/status", ctx => Capture.ServerStatsView());
        }
    }
}
