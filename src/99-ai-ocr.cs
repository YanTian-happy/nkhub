// NkHub · 截图识别（v0.28.0）
// Windows 自带 OCR（离线、免费、无需模型）：截图 → 文字 → 匹配本地装备表。
// 传图方式：C# 把图写到数据目录 ocr_in.png，脚本用自身目录定位它（不靠命令行传参）；
// 结果由脚本写数据目录 ocr_out.txt，C# 轮询读文件 —— 不重定向子进程 stdio。
// 2026-11-29 定位：拉起的 powershell 若处于低完整性/受限身份，WinRT 的
// StorageFile.GetFileFromPathAsync 会以「不在应用程序可访问位置」拒绝任何文件（连 C:\Windows 也拒）。
// 所以脚本改走 System.IO 读字节 + 内存流解码，C# 改读结果文件，不依赖子进程 stdout。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace NkHub
{
    public static class AiOcr
    {
        static string DataDir { get { return Store.DataDir; } }

        // 每次都用随包版本覆盖，避免旧脚本残留
        static string EnsureScript()
        {
            try
            {
                if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                string txt = Store.ReadStaticText("ocr.ps1");
                if (string.IsNullOrEmpty(txt)) return null;
                // 内嵌包是原始字节，Encoding.UTF8.GetString 不去 BOM；这里再带 BOM 写就会出现双 BOM，
                // PowerShell 5.1 把第二个 BOM 当普通字符，整份脚本解析失败（2026-11-29 踩过）。
                txt = txt.TrimStart('\uFEFF');
                string p = Path.Combine(DataDir, "ocr.ps1");
                if (File.Exists(p)) { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); }
                File.WriteAllText(p, txt, new UTF8Encoding(true));
                return p;
            }
            catch { return null; }
        }

        /// <summary>跑系统 OCR：图片路径 → 原始文字（脚本写 ocr_out.txt，这里轮询读）</summary>
        public static string RawText(string imagePath)
        {
            string script = EnsureScript();
            if (script == null) return "__NOFILE__";
            string outp = Path.Combine(DataDir, "ocr_out.txt");
            string outTmp = outp + ".tmp";
            try { if (File.Exists(outTmp)) { File.SetAttributes(outTmp, FileAttributes.Normal); File.Delete(outTmp); } }
            catch { Diag.Swallowed++; }
            try { if (File.Exists(outp)) { File.SetAttributes(outp, FileAttributes.Normal); File.Delete(outp); } }
            catch { Diag.Swallowed++; }

            Process proc;
            try
            {
                var psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -File " + Q(script))
                {
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = DataDir
                };
                proc = Process.Start(psi);
            }
            catch (Exception ex) { return "__ERR__拉起 PowerShell 失败：" + ex.Message; }

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 25000)
            {
                Thread.Sleep(120);
                if (File.Exists(outp))
                {
                    try
                    {
                        string txt = File.ReadAllText(outp, Encoding.UTF8);
                        if (!string.IsNullOrEmpty(txt) && txt.Trim().Length > 0) return txt.Trim();
                    }
                    catch { Thread.Sleep(80); }   // 正在写，下一轮再试
                }
                bool exited = false;
                try { exited = proc.HasExited; } catch { Diag.Swallowed++; }
                if (exited)
                {
                    // 退出后给 400ms 落盘余量，再判失败
                    Thread.Sleep(400);
                    if (File.Exists(outp))
                        try { return File.ReadAllText(outp, Encoding.UTF8).Trim(); } catch { Diag.Swallowed++; }
                    int code = -1;
                    try { code = proc.ExitCode; } catch { Diag.Swallowed++; }
                    return "__ERR__OCR 脚本没有写出结果（退出码 " + code + "）";
                }
            }
            try { proc.Kill(); } catch { Diag.Swallowed++; }
            return "__TIMEOUT__";
        }

        static string Q(string s) { return "\"" + s + "\""; }

        /// <summary>清洗：Windows OCR 会把汉字逐字分开，这里把汉字之间的空格去掉</summary>
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string t = text.Replace("\r", "\n");
            t = Regex.Replace(t, "(?<=[\u4e00-\u9fa5])\\s+(?=[\u4e00-\u9fa5])", "");
            t = Regex.Replace(t, "[ \t]{2,}", " ");
            return t.Trim();
        }

        /// <summary>从文本里匹配我方装备名（最长优先）</summary>
        public static List<string> MatchItems(string clean)
        {
            var hits = new List<string>();
            try
            {
                string j = Store.ReadStaticText("damage_equipment.json");
                if (string.IsNullOrEmpty(j)) return hits;
                var root = Store.Ser.Deserialize<Dictionary<string, object>>(j);
                var names = new List<string>();
                foreach (var k in new[] { "equipment", "advanced" })
                {
                    object sec;
                    if (root == null || !root.TryGetValue(k, out sec)) continue;
                    var d = sec as Dictionary<string, object>;
                    if (d != null) names.AddRange(d.Keys);
                }
                foreach (var n in names.OrderByDescending(x => x.Length))
                    if (n.Length >= 2 && clean.Contains(n) && !hits.Contains(n)) hits.Add(n);
            }
            catch { Diag.Swallowed++; }
            return hits;
        }

        /// <summary>识别接口：base64 → 文字 + 装备名</summary>
        public static object Scan(Dictionary<string, object> d)
        {
            string img = d != null && d.ContainsKey("image") ? Convert.ToString(d["image"]) : "";
            if (string.IsNullOrEmpty(img)) return new { ok = false, error = "没有图片数据" };
            int comma = img.IndexOf(',');
            string b64 = (img.StartsWith("data:") && comma > 0) ? img.Substring(comma + 1) : img;
            string tmp = Path.Combine(DataDir, "ocr_in.png");
            try
            {
                if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                if (File.Exists(tmp)) { File.SetAttributes(tmp, FileAttributes.Normal); File.Delete(tmp); }
                File.WriteAllBytes(tmp, Convert.FromBase64String(b64));

                string raw = RawText(tmp);
                if (raw == "__TIMEOUT__") return new { ok = false, error = "OCR 超时（图片过大或系统繁忙）" };
                if (raw == "__NOFILE__") return new { ok = false, error = "缺少 OCR 脚本（data\\ocr.ps1）" };
                if (raw == "__NOIMG__") return new { ok = false, error = "找不到截图文件（data\\ocr_in.png），图片可能没写成功" };
                if (raw.StartsWith("__ERR__"))
                {
                    string msg = raw.Substring(7).Trim();
                    // WinRT 解码器对非图片/损坏图片报 0x88982F50，原文对用户没意义
                    if (msg.IndexOf("0x88982F50", StringComparison.OrdinalIgnoreCase) >= 0)
                        msg = "图片格式无法识别（请用 PNG / JPG 截图）";
                    return new { ok = false, error = "OCR 脚本报错：" + msg };
                }
                if (raw == "__NOENGINE__") return new { ok = false, error = "系统没有中文 OCR 引擎" };

                string clean = Clean(raw);
                var items = MatchItems(clean);
                return new
                {
                    ok = true,
                    engine = "Windows.Media.Ocr（离线免费）",
                    text = clean,
                    items,
                    hint = items.Count == 0 ? "没认出装备名，可以换张更清晰的截图，或直接在面板里手选" : null
                };
            }
            catch (Exception ex) { return new { ok = false, error = ex.Message }; }
            finally
            {
                try { if (File.Exists(tmp)) { File.SetAttributes(tmp, FileAttributes.Normal); File.Delete(tmp); } }
                catch { Diag.Swallowed++; }
                try
                {
                    string outp = Path.Combine(DataDir, "ocr_out.txt");
                    if (File.Exists(outp)) { File.SetAttributes(outp, FileAttributes.Normal); File.Delete(outp); }
                    if (File.Exists(outp + ".tmp")) { File.SetAttributes(outp + ".tmp", FileAttributes.Normal); File.Delete(outp + ".tmp"); }
                }
                catch { Diag.Swallowed++; }
            }
        }
    }
}
