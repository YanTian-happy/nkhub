// NkHub · 极简 XLSX 读取器与生成器（由 src\NkHub.cs 拆出，纯移动不改逻辑）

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
// ==================== 极简 XLSX 读取器 ====================
    /// <summary>
    /// 手写 OOXML 的最小 xlsx 读取器（不依赖 EPPlus/NPOI）。
    /// 支持 sharedStrings 与 inlineStr 两种单元格，按 r="A1" 属性定位列。
    /// </summary>
    public static class XlsxReader
    {
        static string Unesc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"")
                    .Replace("&apos;", "'").Replace("&amp;", "&");
        }

        static string ReadEntry(System.IO.Compression.ZipArchiveEntry e)
        {
            using (var st = e.Open())
            using (var sr = new StreamReader(st, Encoding.UTF8))
                return sr.ReadToEnd();
        }

        static int ColIndex(string cellRef)
        {
            // "AB12" -> 27 (0-based)
            int n = 0, i = 0;
            while (i < cellRef.Length && char.IsLetter(cellRef[i]))
            {
                n = n * 26 + (char.ToUpperInvariant(cellRef[i]) - 'A' + 1);
                i++;
            }
            return n - 1;
        }

        /// <summary>读取第一个工作表，返回二维字符串数组（行 -> 列）</summary>
        public static List<string[]> Read(byte[] data, int maxRows)
        {
            var rows = new List<string[]>();
            using (var ms = new MemoryStream(data))
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read))
            {
                // ---- sharedStrings ----
                var shared = new List<string>();
                var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
                if (ssEntry != null)
                {
                    string ssXml = ReadEntry(ssEntry);
                    foreach (Match m in Regex.Matches(ssXml, "<si>(.*?)</si>", RegexOptions.Singleline))
                    {
                        var sb = new StringBuilder();
                        foreach (Match t in Regex.Matches(m.Groups[1].Value, "<t[^>]*>(.*?)</t>", RegexOptions.Singleline))
                            sb.Append(Unesc(t.Groups[1].Value));
                        shared.Add(sb.ToString());
                    }
                }

                // ---- 找第一个工作表 ----
                System.IO.Compression.ZipArchiveEntry sheet = null;
                sheet = zip.GetEntry("xl/worksheets/sheet1.xml");
                if (sheet == null)
                {
                    foreach (var e in zip.Entries)
                    {
                        string n = e.FullName;
                        if (n.StartsWith("xl/worksheets/") && n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                        { sheet = e; break; }
                    }
                }
                if (sheet == null) return rows;

                string xml = ReadEntry(sheet);

                // ---- 逐行逐格 ----
                foreach (Match rm in Regex.Matches(xml, "<row[^>]*>(.*?)</row>", RegexOptions.Singleline))
                {
                    if (rows.Count >= maxRows) break;
                    string body = rm.Groups[1].Value;

                    // 先收集 (列索引, 值)
                    var cells = new List<KeyValuePair<int, string>>();
                    int maxCol = -1;

                    foreach (Match cm in Regex.Matches(body, "<c\\s[^>]*?(?:/>|>.*?</c>)", RegexOptions.Singleline))
                    {
                        string tag = cm.Value;
                        var rm2 = Regex.Match(tag, "r=\"([A-Z]+)\\d+\"");
                        if (!rm2.Success) continue;
                        int ci = ColIndex(rm2.Groups[1].Value);
                        if (ci < 0) continue;

                        string type = "";
                        var tm = Regex.Match(tag, "\\st=\"([^\"]+)\"");
                        if (tm.Success) type = tm.Groups[1].Value;

                        string val = "";
                        if (type == "inlineStr")
                        {
                            var ism = Regex.Match(tag, "<is>(.*?)</is>", RegexOptions.Singleline);
                            if (ism.Success)
                            {
                                var sb = new StringBuilder();
                                foreach (Match t in Regex.Matches(ism.Groups[1].Value, "<t[^>]*>(.*?)</t>", RegexOptions.Singleline))
                                    sb.Append(Unesc(t.Groups[1].Value));
                                val = sb.ToString();
                            }
                        }
                        else
                        {
                            var vm = Regex.Match(tag, "<v>(.*?)</v>", RegexOptions.Singleline);
                            if (vm.Success)
                            {
                                string raw = Unesc(vm.Groups[1].Value);
                                if (type == "s")
                                {
                                    int idx;
                                    if (int.TryParse(raw, out idx) && idx >= 0 && idx < shared.Count)
                                        val = shared[idx];
                                }
                                else val = raw;
                            }
                        }

                        if (val.Length > 0) cells.Add(new KeyValuePair<int, string>(ci, val));
                        if (ci > maxCol) maxCol = ci;
                    }

                    if (maxCol < 0) { rows.Add(new string[0]); continue; }
                    var arr = new string[maxCol + 1];
                    for (int i = 0; i < arr.Length; i++) arr[i] = "";
                    foreach (var kv in cells)
                        if (kv.Key >= 0 && kv.Key < arr.Length) arr[kv.Key] = kv.Value;
                    rows.Add(arr);
                }
            }
            return rows;
        }

        // ---- 表头别名：把 Excel 列名映射到 Account 字段 ----
        static readonly Dictionary<string, string> HeaderMap = new Dictionary<string, string>
        {
            { "分类", "group" }, { "分组", "group" }, { "组", "group" },
            { "账号名称", "name" }, { "名称", "name" }, { "备注名", "name" }, { "昵称", "name" },
            { "登录账号", "account" }, { "账号", "account" }, { "帐号", "account" },
            { "登录密码", "password" }, { "密码", "password" },
            { "二级密码", "secondPwd" }, { "2级密码", "secondPwd" }, { "二级", "secondPwd" },
            { "角色名", "roleName" }, { "角色", "roleName" },
            { "职业", "job" }, { "等级", "level" }, { "坐骑", "mount" },
            { "任务进度", "progress" }, { "进度", "progress" },
            { "挂机位置", "farmSpot" }, { "挂机点", "farmSpot" }, { "位置", "farmSpot" },
            { "主要培养", "focus" }, { "培养", "focus" },
            { "每日任务", "daily" }, { "日常", "daily" },
            { "T5装备", "t5" }, { "T5", "t5" },
            { "T6装备", "t6" }, { "T6", "t6" },
            { "T7装备", "t7" }, { "T7", "t7" },
            { "T8装备", "t8" }, { "T8", "t8" },
            { "备注", "note" }, { "说明", "note" },
        };

        /// <summary>
        /// 把二维表解析成账号列表。
        /// 自动找表头行（前 10 行内，命中列名最多的一行），按列名映射字段。
        /// </summary>
        public static List<Account> ParseAccounts(List<string[]> rows, out string diagnostic)
        {
            var list = new List<Account>();
            diagnostic = "";

            // 1) 找表头行
            int headerRow = -1, bestHit = 0;
            Dictionary<int, string> colMap = null;

            for (int r = 0; r < Math.Min(rows.Count, 10); r++)
            {
                var cand = new Dictionary<int, string>();
                var row = rows[r];
                for (int c = 0; c < row.Length; c++)
                {
                    string key = (row[c] ?? "").Trim();
                    if (key.Length == 0) continue;
                    string field;
                    if (HeaderMap.TryGetValue(key, out field) && !cand.ContainsValue(field))
                        cand[c] = field;
                }
                if (cand.Count > bestHit) { bestHit = cand.Count; headerRow = r; colMap = cand; }
            }

            if (headerRow < 0 || bestHit < 2)
            {
                diagnostic = "没找到表头行（前 10 行里没有匹配到「账号名称」「登录账号」等列名）";
                return list;
            }
            if (!colMap.ContainsValue("name") && !colMap.ContainsValue("account"))
            {
                diagnostic = "表头里缺少「账号名称」或「登录账号」列";
                return list;
            }

            // 2) 逐行解析
            int skipped = 0;
            for (int r = headerRow + 1; r < rows.Count; r++)
            {
                var row = rows[r];
                if (row == null || row.Length == 0) continue;

                var a = new Account();
                bool any = false;
                foreach (var kv in colMap)
                {
                    if (kv.Key >= row.Length) continue;
                    string v = (row[kv.Key] ?? "").Trim();
                    if (v.Length == 0) continue;
                    any = true;
                    switch (kv.Value)
                    {
                        case "group": a.group = v; break;
                        case "name": a.name = v; break;
                        case "account": a.account = v; break;
                        case "password": a.password = v; break;
                        case "secondPwd": a.secondPwd = v; break;
                        case "roleName": a.roleName = v; break;
                        case "job": a.job = v; break;
                        case "level": a.level = v; break;
                        case "mount": a.mount = v; break;
                        case "progress": a.progress = v; break;
                        case "farmSpot": a.farmSpot = v; break;
                        case "focus": a.focus = v; break;
                        case "daily": a.daily = v; break;
                        case "t5": a.t5 = v; break;
                        case "t6": a.t6 = v; break;
                        case "t7": a.t7 = v; break;
                        case "t8": a.t8 = v; break;
                        case "note": a.note = v; break;
                    }
                }

                if (!any) { continue; }

                // 跳过「序号」行（只有数字）、分组标题行（只有分类没有账号）
                string nm = (a.name ?? "").Trim();
                string ac = (a.account ?? "").Trim();
                if (nm.Length == 0 && ac.Length == 0) { skipped++; continue; }
                if (nm.Length > 0 && ac.Length == 0 && a.group == null) { skipped++; continue; }

                if (nm.Length == 0) a.name = ac;
                if (string.IsNullOrEmpty(a.group)) a.group = "未分类";
                list.Add(a);
            }

            diagnostic = string.Format(
                "表头在第 {0} 行，识别 {1} 列；解析出 {2} 个账号" + (skipped > 0 ? "（跳过 {3} 行标题/空行）" : ""),
                headerRow + 1, colMap.Count, list.Count, skipped);
            return list;
        }
    }

// ==================== 极简 XLSX 生成器 ====================
    /// <summary>
    /// 手写 OOXML 的最小 xlsx 写出器（不依赖 EPPlus/NPOI）。
    /// 只用 inlineStr，避免 sharedStrings 表，结构最简。
    /// </summary>
    public static class XlsxWriter
    {
        static string Esc(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                    .Replace("\"", "&quot;").Replace("'", "&apos;");
        }

        static string ColName(int i)
        {
            // 1 -> A, 27 -> AA
            string s = "";
            while (i > 0)
            {
                int m = (i - 1) % 26;
                s = (char)('A' + m) + s;
                i = (i - 1) / 26;
            }
            return s;
        }

        /// <summary>
        /// rows: 每行是字符串数组。第一行会被设为表头（加粗+底色）。
        /// </summary>
        public static byte[] Build(string sheetName, List<string[]> rows, int[] colWidths)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");

            // 列宽
            if (colWidths != null && colWidths.Length > 0)
            {
                sb.Append("<cols>");
                for (int i = 0; i < colWidths.Length; i++)
                    sb.Append("<col min=\"").Append(i + 1).Append("\" max=\"").Append(i + 1)
                      .Append("\" width=\"").Append(colWidths[i]).Append("\" customWidth=\"1\"/>");
                sb.Append("</cols>");
            }

            sb.Append("<sheetData>");
            for (int r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                if (row == null) continue;
                sb.Append("<row r=\"").Append(r + 1).Append("\">");
                for (int c = 0; c < row.Length; c++)
                {
                    string v = row[c] ?? "";
                    if (v.Length == 0) continue;
                    string cell = ColName(c + 1) + (r + 1);
                    if (r == 0)
                        sb.Append("<c r=\"").Append(cell).Append("\" t=\"inlineStr\" s=\"1\">");
                    else
                        sb.Append("<c r=\"").Append(cell).Append("\" t=\"inlineStr\">");
                    sb.Append("<is><t xml:space=\"preserve\">").Append(Esc(v)).Append("</t></is></c>");
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData>");

            // 冻结首行
            sb.Append("<sheetViews><sheetView workbookViewId=\"0\">");
            sb.Append("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>");
            sb.Append("</sheetView></sheetViews>");
            sb.Append("</worksheet>");

            string ct = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                "</Types>";

            string rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                "</Relationships>";

            string wb = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
                "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                "<sheets><sheet name=\"" + Esc(sheetName) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>";

            string wbRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                "</Relationships>";

            // 样式：s=0 默认，s=1 表头（加粗 + 灰底 + 边框）
            string styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                "<fonts count=\"2\">" +
                  "<font><sz val=\"11\"/><name val=\"微软雅黑\"/></font>" +
                  "<font><b/><sz val=\"11\"/><name val=\"微软雅黑\"/></font>" +
                "</fonts>" +
                "<fills count=\"3\">" +
                  "<fill><patternFill patternType=\"none\"/></fill>" +
                  "<fill><patternFill patternType=\"gray125\"/></fill>" +
                  "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE9C97C\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                "</fills>" +
                "<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border>" +
                  "<border><left style=\"thin\"/><right style=\"thin\"/><top style=\"thin\"/><bottom style=\"thin\"/><diagonal/></border>" +
                "</borders>" +
                "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
                "<cellXfs count=\"2\">" +
                  "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                  "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
                "</cellXfs>" +
                "</styleSheet>";

            using (var ms = new MemoryStream())
            {
                using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    Action<string, string> put = (name, content) =>
                    {
                        var e = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
                        using (var st = e.Open())
                        {
                            var b = Encoding.UTF8.GetBytes(content);
                            st.Write(b, 0, b.Length);
                        }
                    };
                    put("[Content_Types].xml", ct);
                    put("_rels/.rels", rels);
                    put("xl/workbook.xml", wb);
                    put("xl/_rels/workbook.xml.rels", wbRels);
                    put("xl/styles.xml", styles);
                    put("xl/worksheets/sheet1.xml", sb.ToString());
                }
                return ms.ToArray();
            }
        }

        /// <summary>账号列表 -> xlsx 字节</summary>
        public static byte[] Accounts(List<Account> list)
        {
            var rows = new List<string[]>();
            rows.Add(new[] { "分类", "账号名称", "登录账号", "登录密码", "二级密码", "角色名",
                             "职业", "等级", "坐骑", "任务进度", "挂机位置", "主要培养",
                             "每日任务", "T5装备", "T6装备", "T7装备", "T8装备", "备注" });
            foreach (var a in list)
            {
                rows.Add(new[] {
                    a.group ?? "", a.name ?? "", a.account ?? "", a.password ?? "", a.secondPwd ?? "",
                    a.roleName ?? "", a.job ?? "", a.level ?? "", a.mount ?? "", a.progress ?? "",
                    a.farmSpot ?? "", a.focus ?? "", a.daily ?? "", a.t5 ?? "", a.t6 ?? "",
                    a.t7 ?? "", a.t8 ?? "", a.note ?? ""
                });
            }
            int[] w = { 10, 16, 18, 18, 14, 16, 10, 8, 14, 14, 14, 16, 14, 12, 12, 12, 12, 20 };
            return Build("账号数据", rows, w);
        }
    }

}
