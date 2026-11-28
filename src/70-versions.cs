// NkHub : 70-versions.cs - split from 70-tools.cs on 2026-11-29 (no logic change).
// NkHub · 工具模块（版本备份 / 内存探测 / 自检 / 快捷移动 / 强化 / 物品刷新 / 学习 / 表格导出）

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
// .NET 8 没有 System.Web.Script.Serialization；用 src\JsonCompat.cs 里的替身
using System.Web.Script.Serialization;
#endif
using System.Windows.Forms;
using System.Security.Cryptography;

namespace NkHub
{
    // ==================== 自检 ====================
    /// <summary>
    /// v0.21.2：本地版本库（历史版本 + 任选下载 + 回滚）。
    /// 启动后把当前 exe 存一份到 %APPDATA%\NkHub\versions（同版本已存在就跳过）；
    /// 回滚 = 生成一个临时 cmd，等本进程退出后覆盖 exe 再重启。
    /// 远程清单是可选的：更新源目录下放 versions.json 即可，没有就只显示本地版本。
    /// </summary>
    public static class Versions
    {
        public class Row
        {
            public string file;
            public string version;
            public long size;
            public string time;
            public bool current;
            public string url;     // 远程清单用
            public string notes;   // 远程清单用
        }

        public static string Dir
        {
            get
            {
                string d = Path.Combine(Store.DataDir, "versions");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        static string Safe(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in (s ?? ""))
                if (char.IsLetterOrDigit(ch) || ch == '.' || ch == '-') sb.Append(ch);
            return sb.Length > 0 ? sb.ToString() : "unknown";
        }

        public static string FileFor(string ver)
        {
            return Path.Combine(Dir, "nkhub-" + Safe(ver) + ".exe");
        }

        /// <summary>启动后自动备份当前版本（后台复制，不挡启动）</summary>
        public static void AutoBackup()
        {
            try
            {
                string src = Online.ExePath();
                if (string.IsNullOrEmpty(src) || !File.Exists(src)) return;
                string dst = FileFor(Online.Version);
                if (File.Exists(dst) && new FileInfo(dst).Length == new FileInfo(src).Length) return;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { File.Copy(src, dst, true); } catch { Diag.Swallowed++; }
                    // 2026-11-29：每个版本约 96MB，保留 5 个就 480MB；改成 3 个（当前版本永远不删）
                    try { Prune(3); } catch { Diag.Swallowed++; }
                });
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>
        /// v0.23.00：版本库保留策略。每个版本约 96~126MB，以前只增不删，用久了几个 GB。
        /// 默认保留最近 3 个（2026-11-29 从 5 下调），当前运行的版本永远不删。
        /// </summary>
        public static int Prune(int keep)
        {
            try
            {
                if (keep < 1) keep = 1;
                var files = Directory.GetFiles(Dir, "nkhub-*.exe")
                                     .Select(f => new FileInfo(f))
                                     .OrderByDescending(f => f.LastWriteTime)
                                     .ToList();
                string current = FileFor(Online.Version);
                int removed = 0;
                for (int i = 0; i < files.Count; i++)
                {
                    if (i < keep) continue;
                    if (string.Equals(files[i].FullName, current, StringComparison.OrdinalIgnoreCase)) continue;
                    try { files[i].Delete(); removed++; } catch { Diag.Swallowed++; }
                }
                return removed;
            }
            catch { return 0; }
        }

        public static object List()
        {
            var rows = new List<Row>();
            try
            {
                foreach (var f in Directory.GetFiles(Dir, "nkhub-*.exe"))
                {
                    var fi = new FileInfo(f);
                    string name = Path.GetFileNameWithoutExtension(f);
                    string ver = name.StartsWith("nkhub-", StringComparison.OrdinalIgnoreCase) ? name.Substring(6) : name;
                    rows.Add(new Row
                    {
                        file = fi.Name,
                        version = ver,
                        size = fi.Length,
                        time = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        current = ver == Online.Version
                    });
                }
            }
            catch { Diag.Swallowed++; }
            rows = rows.OrderByDescending(r => Online.CompareVersion(r.version, "0")).ToList();
            return new { ok = true, current = Online.Version, dir = Dir, exe = Online.ExePath(), rows = rows };
        }

        public static object Backup()
        {
            try
            {
                string src = Online.ExePath();
                if (string.IsNullOrEmpty(src) || !File.Exists(src))
                    return new { ok = false, message = "找不到当前 exe" };
                string dst = FileFor(Online.Version);
                File.Copy(src, dst, true);
                return new { ok = true, message = "已备份 v" + Online.Version, file = Path.GetFileName(dst) };
            }
            catch (Exception ex) { return new { ok = false, message = "备份失败：" + ex.Message }; }
        }

        /// <summary>回滚：写一个等待脚本，进程退出后覆盖 exe 并重启</summary>
        public static object Restore(string file)
        {
            try
            {
                string name = Path.GetFileName(file ?? "");
                string src = Path.Combine(Dir, name);
                if (!File.Exists(src)) return new { ok = false, message = "版本文件不存在：" + name };
                string exe = Online.ExePath();
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                    return new { ok = false, message = "找不到当前 exe 路径" };

                string tmp = Path.Combine(Path.GetTempPath(), "nkhub-rollback-" + Guid.NewGuid().ToString("N") + ".cmd");
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("timeout /t 2 /nobreak >nul");
                sb.AppendLine("taskkill /f /im \"" + Path.GetFileName(exe) + "\" >nul 2>&1");
                sb.AppendLine("timeout /t 1 /nobreak >nul");
                sb.AppendLine("copy /y \"" + src + "\" \"" + exe + "\" >nul");
                sb.AppendLine("start \"\" \"" + exe + "\"");
                sb.AppendLine("del \"%~f0\" >nul 2>&1");
                File.WriteAllText(tmp, sb.ToString(), Encoding.Default);

                var psi = new ProcessStartInfo("cmd.exe", "/c \"" + tmp + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Thread.Sleep(1500);
                    try { Capture.ExitApp(); } catch { try { Environment.Exit(0); } catch { Diag.Swallowed++; } }
                });
                return new { ok = true, message = "正在回滚到 " + name + " 并重启…" };
            }
            catch (Exception ex) { return new { ok = false, message = "回滚失败：" + ex.Message }; }
        }

        /// <summary>下载指定版本到本地版本库（更新源 versions.json 里的 url）</summary>
        public static object Download(string url, string version)
        {
            try
            {
                if (string.IsNullOrEmpty(url)) return new { ok = false, message = "没有下载地址" };
                string dst = FileFor(string.IsNullOrEmpty(version) ? "remote-" + DateTime.Now.ToString("yyyyMMddHHmmss") : version);
                using (var wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "NkHub/" + Online.Version);
                    wc.DownloadFile(url, dst);
                }
                return new { ok = true, message = "已下载 v" + version + "（可在列表里回滚）", file = Path.GetFileName(dst), size = new FileInfo(dst).Length };
            }
            catch (Exception ex) { return new { ok = false, message = "下载失败：" + ex.Message }; }
        }

        /// <summary>更新源上的历史版本清单（{updateBase}/versions.json，可选）</summary>
        public static object Remote()
        {
            var errs = new List<string>();
            foreach (var baseUrl in Online.Bases())
            {
                try
                {
                    string txt = Net.GetText(baseUrl + "/versions.json", Net.MaxJson, 12000);
                    var d = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                    if (d == null) throw new Exception("versions.json 格式不对");
                    object arr = null;
                    if (!d.TryGetValue("versions", out arr) || arr == null)
                        throw new Exception("versions.json 里没有 versions 数组");
                    var rows = Store.Ser.ConvertToType<List<Row>>(arr);
                    if (rows == null) rows = new List<Row>();
                    rows = rows.OrderByDescending(r => r == null ? -1 : Online.CompareVersion(r.version, "0")).ToList();
                    return new { ok = true, baseUrl = baseUrl, rows = rows };
                }
                catch (Exception ex) { errs.Add(ex.Message); }
            }
            if (errs.Count == 0) return new { ok = false, message = "还没在设置里填更新源地址" };
            return new { ok = false, message = "更新源没有 versions.json（可选文件）——" + string.Join("；", errs.ToArray()) };
        }
    }
}
