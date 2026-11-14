// 奶块中枢 NkHub v0.2
// 本地 HTTP 服务 + Web 前端 + 自研抓包引擎
// 编译: build.bat (csc .NET Framework 4.8, 前端以嵌入资源打包)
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
    // ==================== 模型 ====================
    public class Account
    {
        public string group, name, account, password, secondPwd, roleName, job, level;
        public string mount, progress, farmSpot, focus, daily, t5, t6, t7, t8, note;
    }

    public class Chest
    {
        public int cx, cy, cz, slotCount, itemEntries, syncCount;
        public int capacity;   // v4.27：容器容量（150=海盗箱，30=储物箱，8=杂货架；0=未知，实时抓包解析不到）
        public string label;
        public string color;   // v3.40 侧栏标记色，如 "#8fc150"
        public double firstSeen, lastSeen;
        // v3.90：最近一次变动（借鉴仓库管理中枢 v2.5 的 diff.latest）
        public string lastKind;      // added / removed / changed
        public int lastSlot;         // 槽位
        public string lastItemId;    // 物品 id
        public string lastName;      // 物品中文名
        public int lastCount;        // 数量（added/removed 为绝对值，changed 为差值）
        public double lastAt;        // 变动时间
    }

    public class ChestItem
    {
        public int cx, cy, cz, slot, count, durable, gemCount, isChest;
        public string itemId, name;
        // v3.91：精灵装备词条（对齐 v2.5 的 elf_equip）
        public string elfCode;    // HLE / BHLE / DRT …
        public int elfSuit;       // 词条 id
        public int elfLevel;      // 层级
        public string elfRaw;     // 原始 hex，便于核对
        public List<EnchantInfo> enchants;
        public List<GemInfo> gems;
    }

    public class EnchantInfo
    {
        public int id;
        public string name;
    }

    public class GemEffect
    {
        public int id, level;
        public string name;
    }

    public class GemEffectDef
    {
        public string name, label, kind, job, category, desc;
        public int tier;
    }

    public class GemInfo
    {
        public int gem_id;
        public string name;
        public List<GemEffect> effects;
    }

    /// <summary>v4.18：nkwiki 数值百科「第一章 1.0.1~1.2.1」的一条附魔数值规则</summary>
    public class EnchRow
    {
        public string grade, stage, note;
        public Dictionary<string, double> v;    // le4 / t5 / ge5 / ge6 档
    }

    public class EnchRule
    {
        public string mode, unit, formula;      // direct / text / mapped / byTier / tiered
        public int minTier;
        public Dictionary<string, double> values;   // 直接档（罗马数字键）
        public Dictionary<string, double> ring;     // 戒指档
        public Dictionary<string, string> text;     // 直接文本（暴击率等）
        public Dictionary<string, double> t5;       // byTier：T5 及以上
        public Dictionary<string, double> t4;       // byTier：T4 及以下
        public List<EnchRow> rows;                  // tiered：按阶 + T 档
    }

    public class EnchantNumFile
    {
        public string source, scope, fetchedAt;
        public List<int> articleIds;
        public Dictionary<string, EnchRule> enchants;
    }

    // ===== v4.19：传说装备（按阶）与戒指技能 =====
    public class LegendStage
    {
        public string stage, baseStats;
        public List<string> enchants;
    }

    public class LegendSkill
    {
        public string skill, note, desc, stages;
    }

    public class RingSkillLv
    {
        public string lv, desc, cd;
    }

    public class LegendFile
    {
        public string source, fetchedAt;
        public Dictionary<string, List<RingSkillLv>> ringSkills;
        public Dictionary<string, List<LegendStage>> stages;
        public Dictionary<string, LegendSkill> skills;
    }

    // ===== v4.20：魔灵 / 召唤物数据 =====
    public class SummonRow
    {
        public string lv, dmg, mult, name, infusionPct;
        public bool infusion;
    }

    public class SummonLegend
    {
        public string note;
        public List<SummonRow> rows;
    }

    // ===== v4.21：职业基础数值（倍率 / 免伤 / 卡槽等）=====
    public class JobRow
    {
        public string label, value;
    }

    public class JobGroup
    {
        public string title;
        public List<JobRow> rows;
    }

    public class JobEntry
    {
        public string job, note;
        public List<JobGroup> groups;
    }

    public class JobBaseFile
    {
        public string source, fetchedAt;
        public List<JobEntry> jobs;
        public Dictionary<string, Dictionary<string, string>> enchants;
    }

    public class SummonFile
    {
        public string source, fetchedAt, infusion;
        public Dictionary<string, string> speed;
        public Dictionary<string, List<SummonRow>> families;
        public Dictionary<string, string> aliases;
        public Dictionary<string, SummonLegend> legends;
    }

    public class ItemMeta
    {
        public string name, icon;   // 中文名 + 图标文件名
    }

    public class ChatEntry
    {
        public DateTime time;
        public string channel, uid, nick, server, content;
    }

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

    // ==================== 数据仓库 ====================
    public static class Store
    {
        public static List<Account> Accounts = new List<Account>();
        public static List<Chest> Chests = new List<Chest>();
        public static List<ChestItem> Items = new List<ChestItem>();
        public static readonly object ChestLock = new object();   // v3.38 抓包导入会写 chests.json
        public static List<ChatEntry> Chats = new List<ChatEntry>();
        public static string DataDir = "";
        // 聊天日志默认目录：基于当前用户的 UserProfile 拼接，不写死绝对路径
        public static string ChatDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "奶块消息捕获器v4.0", "历史记录");
#if NET8_0_OR_GREATER
        // .NET 8：System.Text.Json 替身，成员签名与 JavaScriptSerializer 一致
        public static readonly JsonSerializerCompat Ser = new JsonSerializerCompat { MaxJsonLength = int.MaxValue };
#else
        public static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
#endif
        public static Dictionary<string, ItemMeta> Meta = new Dictionary<string, ItemMeta>();

        public static void Init(string baseDir)
        {
            // 用户数据固定放 %APPDATA%\NkHub\data，不污染 exe 所在目录。
            // exe 旁边不再生成 data\，真正做到"只有一个 exe"。
            string appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NkHub", "data");
            Directory.CreateDirectory(appData);
            DataDir = appData;
            // 先把内嵌的用户数据落盘，再加载（否则首次启动读不到）
            Program.FlushUserFiles();
            // v3.34：登录层已移除。老版本的账号在 users\<id>\accounts.json，
            // 开库之前搬到 data\accounts.json，否则升级后会看到 0 个账号。
            Program.MigrateLegacyAccounts();
            LoadAccounts();
            LoadChests();
            LoadMeta();
            LoadGemDefs();
            LoadElfSuits();
            LoadEnchantDesc();
            LoadEnchantMap();
            ResolveStoredEnchantNames();   // v4.32：映射表补齐后，把老记录里写死的 #id 重解析
            LoadGemNameMaps();
            Learn.Load();
            LoadEnchantNum();
            LoadLegend();
            LoadSummon();
            LoadJobBase();
            LoadEquipMeta();
            GemCalc.Init(DataDir);
            GemInlay.Init(DataDir);
            Capture.InitSettings(DataDir);
            try { AutoClick.Init(DataDir); } catch { }   // v0.17.0：恢复连点配置（默认不自动开跑）
        }

        /// <summary>wiki 2.6.1 宝石效果定义（与物品无关，按词条名索引）</summary>
        public static List<GemEffectDef> GemDefs = new List<GemEffectDef>();
        public static Dictionary<string, GemEffectDef> GemDefMap = new Dictionary<string, GemEffectDef>();
        public static string GemDefSource = "";

        /// <summary>v3.91：精灵套装词条表（id -> 名称/说明）</summary>
        public static Dictionary<string, Dictionary<string, string>> ElfSuits =
            new Dictionary<string, Dictionary<string, string>>();

        public static void LoadElfSuits()
        {
            try
            {
                string txt = ReadStaticText("elf_suits.json");
                if (string.IsNullOrEmpty(txt)) return;
                ElfSuits = Ser.Deserialize<Dictionary<string, Dictionary<string, string>>>(txt)
                           ?? new Dictionary<string, Dictionary<string, string>>();
            }
            catch { ElfSuits = new Dictionary<string, Dictionary<string, string>>(); }
        }

        /// <summary>v4.09：附魔词条说明（从 nkwiki 数据摘要 DOCX 提取）</summary>
        public static Dictionary<string, string> EnchantDesc = new Dictionary<string, string>();
        /// <summary>v0.10.13：词条 id → 名字（enchant_map.json，如 5033→锋利 / 3006→坚固）</summary>
        public static Dictionary<string, string> EnchantMap = new Dictionary<string, string>();

        /// <summary>v0.10.15：宝石 id → 名字 / 宝石词条 id → 名字（从 warehouse.db 提取）</summary>
        public static Dictionary<string, string> GemNames = new Dictionary<string, string>();
        public static Dictionary<string, string> GemEffectNames = new Dictionary<string, string>();
        public static Dictionary<string, string> LearnedGemNames = new Dictionary<string, string>();
        public static Dictionary<string, string> LearnedGemEffectNames = new Dictionary<string, string>();

        public static void LoadGemNameMaps()
        {
            try
            {
                string t1 = ReadStaticText("gem_names.json");
                GemNames = string.IsNullOrEmpty(t1) ? new Dictionary<string, string>()
                    : (Ser.Deserialize<Dictionary<string, string>>(t1) ?? new Dictionary<string, string>());
                string t2 = ReadStaticText("gem_effect_names.json");
                GemEffectNames = string.IsNullOrEmpty(t2) ? new Dictionary<string, string>()
                    : (Ser.Deserialize<Dictionary<string, string>>(t2) ?? new Dictionary<string, string>());
            }
            catch
            {
                GemNames = new Dictionary<string, string>();
                GemEffectNames = new Dictionary<string, string>();
            }
        }

        public static void LoadEnchantMap()
        {
            try
            {
                string txt = ReadStaticText("enchant_map.json");
                if (string.IsNullOrEmpty(txt)) { EnchantMap = new Dictionary<string, string>(); return; }
                EnchantMap = Ser.Deserialize<Dictionary<string, string>>(txt) ?? new Dictionary<string, string>();
            }
            catch { EnchantMap = new Dictionary<string, string>(); }
        }

        /// <summary>
        /// v4.32：chests.json 里的附魔名是抓包时写死的（映射表缺 id 时会存成 "#5527"）。
        /// 映射表补齐后，启动时按 id 重新解析一遍；只在内存里改，不主动回写用户数据。
        /// </summary>
        public static void ResolveStoredEnchantNames()
        {
            if (EnchantMap == null || EnchantMap.Count == 0) return;
            var items = Items;
            if (items == null) return;
            try
            {
                foreach (var it in items)
                {
                    if (it == null || it.enchants == null) continue;
                    foreach (var e in it.enchants)
                    {
                        if (e == null) continue;
                        string nm;
                        if (EnchantMap.TryGetValue(e.id.ToString(), out nm) && !string.IsNullOrEmpty(nm))
                            e.name = nm;
                    }
                }
            }
            catch { }
        }

        public static void LoadEnchantDesc()
        {
            try
            {
                string txt = ReadStaticText("enchant_desc.json");
                if (string.IsNullOrEmpty(txt)) return;
                EnchantDesc = Ser.Deserialize<Dictionary<string, string>>(txt) ?? new Dictionary<string, string>();
            }
            catch { EnchantDesc = new Dictionary<string, string>(); }
        }

        // ===== v4.19：传说装备阶数表 + 戒指技能表 =====
        public static LegendFile Legend = new LegendFile();

        public static void LoadLegend()
        {
            try
            {
                string txt = ReadStaticText("legendary.json");
                if (string.IsNullOrEmpty(txt)) return;
                var f = Ser.Deserialize<LegendFile>(txt);
                if (f == null) return;
                Legend = f;
                if (Legend.ringSkills == null) Legend.ringSkills = new Dictionary<string, List<RingSkillLv>>();
                if (Legend.stages == null) Legend.stages = new Dictionary<string, List<LegendStage>>();
                if (Legend.skills == null) Legend.skills = new Dictionary<string, LegendSkill>();
            }
            catch { Legend = new LegendFile(); }
        }

        static int Cnlv(string s)
        {
            if (s == "一级") return 1;
            if (s == "二级") return 2;
            if (s == "三级") return 3;
            return 0;
        }

        // ===== v4.20：魔灵 / 召唤物 =====
        public static SummonFile Summon = new SummonFile();

        public static void LoadSummon()
        {
            try
            {
                string txt = ReadStaticText("summon.json");
                if (string.IsNullOrEmpty(txt)) return;
                var f = Ser.Deserialize<SummonFile>(txt);
                if (f == null) return;
                Summon = f;
                if (Summon.families == null) Summon.families = new Dictionary<string, List<SummonRow>>();
                if (Summon.aliases == null) Summon.aliases = new Dictionary<string, string>();
                if (Summon.legends == null) Summon.legends = new Dictionary<string, SummonLegend>();
                if (Summon.speed == null) Summon.speed = new Dictionary<string, string>();
            }
            catch { Summon = new SummonFile(); }
        }

        /// <summary>v4.20：魔灵/火灵/水灵/死灵 按等级返回「增伤 + 召唤物倍率」</summary>
        static string SummonText(string baseName, int lv)
        {
            if (Summon == null || Summon.families == null || string.IsNullOrEmpty(baseName)) return "";
            string fam = baseName;
            string alias;
            if (Summon.aliases.TryGetValue(baseName, out alias)) fam = alias;
            List<SummonRow> list;
            if (!Summon.families.TryGetValue(fam, out list) || list == null) return "";
            SummonRow hit = null;
            foreach (var x in list) if (x != null && RomanIndex(x.lv) == lv) { hit = x; break; }
            if (hit == null) return "";
            string d = hit.dmg ?? "";
            if (!string.IsNullOrEmpty(hit.mult)) d += (d.Length > 0 ? "，" : "") + "召唤物倍率" + hit.mult + "倍";
            if (hit.infusion) d += "，含灵能灌注";
            string sp;
            if (Summon.speed.TryGetValue(fam, out sp) && !string.IsNullOrEmpty(sp)) d += "（" + sp + "）";
            return d;
        }

        /// <summary>v4.19：戒指技能按等级返回「LvN：说明（CD）」</summary>
        static string RingSkillText(string baseName, int lv)
        {
            if (Legend == null || Legend.ringSkills == null) return "";
            List<RingSkillLv> list;
            if (!Legend.ringSkills.TryGetValue(baseName, out list) || list == null) return "";
            foreach (var x in list)
            {
                if (x == null || Cnlv(x.lv) != lv) continue;
                string d = x.desc ?? "";
                if (!string.IsNullOrEmpty(x.cd)) d += "（" + x.cd + "）";
                return d;
            }
            return "";
        }
        // ===== v4.18：数值百科 1.0.1~1.2.1（带 T 级 / 戒指档的附魔数值）=====
        public static Dictionary<string, EnchRule> EnchantNum = new Dictionary<string, EnchRule>();
        public static string EnchantNumSource = "";

        static readonly string[] ROMAN =
            { "", "Ⅰ", "Ⅱ", "Ⅲ", "Ⅳ", "Ⅴ", "Ⅵ", "Ⅶ", "Ⅷ", "Ⅸ", "Ⅹ", "Ⅺ", "Ⅻ" };

        public static void LoadEnchantNum()
        {
            try
            {
                string txt = ReadStaticText("enchant_num.json");
                if (string.IsNullOrEmpty(txt)) return;
                var f = Ser.Deserialize<EnchantNumFile>(txt);
                if (f == null || f.enchants == null) return;
                EnchantNum = f.enchants;
                EnchantNumSource = f.scope ?? "";
            }
            catch { EnchantNum = new Dictionary<string, EnchRule>(); }
        }

        /// <summary>罗马数字（含拉丁 I/II 与阿拉伯数字）转序号，认不出返回 0</summary>
        static int RomanIndex(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            for (int i = 1; i < ROMAN.Length; i++) if (ROMAN[i] == s) return i;
            switch (s.ToUpperInvariant())
            {
                case "I": return 1; case "II": return 2; case "III": return 3; case "IV": return 4;
                case "V": return 5; case "VI": return 6; case "VII": return 7; case "VIII": return 8;
                case "IX": return 9; case "X": return 10;
            }
            int n;
            if (int.TryParse(s, out n) && n >= 1 && n <= 12) return n;
            return 0;
        }

        /// <summary>「坚固Ⅲ」→ base=坚固 level=3</summary>
        static void SplitEnchName(string name, out string baseName, out int level)
        {
            baseName = name ?? "";
            level = 0;
            if (string.IsNullOrEmpty(name)) return;
            int i = name.Length;
            while (i > 0 && name[i - 1] >= '\u2160' && name[i - 1] <= '\u217F') i--;
            if (i < name.Length)
            {
                int lv = RomanIndex(name.Substring(i));
                if (lv > 0) { baseName = name.Substring(0, i); level = lv; return; }
            }
            // 少数词条用拉丁字母（如「治愈I」）
            int j = name.Length;
            while (j > 0)
            {
                char c = name[j - 1];
                if (char.IsDigit(c) || "IVXivx".IndexOf(c) >= 0) j--; else break;
            }
            if (j < name.Length)
            {
                int lv = RomanIndex(name.Substring(j));
                if (lv > 0) { baseName = name.Substring(0, j); level = lv; }
            }
        }

        /// <summary>从物品 id 取 T 级：weaponry:t7_ring / weaponry:w_t8_head → 7 / 8</summary>
        public static int ItemTier(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return 0;
            var m = System.Text.RegularExpressions.Regex.Match(
                itemId.ToLowerInvariant(), @"(?:^|[:_])t(\d+)(?=[:_]|$)");
            int t;
            return (m.Success && int.TryParse(m.Groups[1].Value, out t)) ? t : 0;
        }

        static bool IsRingItem(string itemId)
        {
            return !string.IsNullOrEmpty(itemId) && itemId.IndexOf("ring", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string FmtVal(double a)
        {
            string s = (Math.Abs(a - Math.Round(a)) < 0.001)
                ? ((long)Math.Round(a)).ToString()
                : a.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            return a >= 0 ? "+" + s : s;
        }

        static string BandLabel(string key, bool t45)
        {
            // 坚固/耐久原文按 T5 分档（T5以下/T5/T5以上）；挑衅/隐蔽按 T4 分档（T4及以下/T5及以上）
            if (key == "le4") return t45 ? "T4及以下" : "T5以下";
            if (key == "ge5") return "T5及以上";
            if (key == "t5") return "T5";
            if (key == "ge6") return "T5以上";
            return key;
        }

        static string ResolveNum(EnchRule r, int lv, string itemId)
        {
            string rom = (lv >= 1 && lv < ROMAN.Length) ? ROMAN[lv] : "";
            if (rom.Length == 0) return "";
            int tier = ItemTier(itemId);
            bool ring = IsRingItem(itemId);
            double a = 0, b = 0;

            if (r.mode == "text")
            {
                string t;
                return (r.text != null && r.text.TryGetValue(rom, out t)) ? t : "";
            }

            if (r.mode == "direct")
            {
                if (ring && r.ring != null && r.ring.TryGetValue(rom, out a))
                    return FmtVal(a) + r.unit + "（戒指档）";
                if (r.values != null && r.values.TryGetValue(rom, out a))
                    return FmtVal(a) + r.unit;
                return "";
            }

            if (r.mode == "byTier")
            {
                if (ring && r.ring != null && r.ring.TryGetValue(rom, out a))
                    return FmtVal(a) + r.unit + "（戒指档）";
                if (tier > 0)
                {
                    var tbl = tier >= 5 ? r.t5 : r.t4;
                    string band = tier >= 5 ? "T5及以上" : "T4及以下";
                    if (tbl != null && tbl.TryGetValue(rom, out a))
                        return FmtVal(a) + r.unit + "（" + band + "）";
                    return "T" + tier + " 无" + rom + "档（" + band + "）";
                }
                var parts = new List<string>();
                if (r.t4 != null && r.t4.TryGetValue(rom, out a)) parts.Add("T4及以下 " + FmtVal(a));
                if (r.t5 != null && r.t5.TryGetValue(rom, out a)) parts.Add("T5及以上 " + FmtVal(a));
                return parts.Count > 0 ? string.Join(" / ", parts.ToArray()) + r.unit : "";
            }

            if (r.mode == "mapped")
            {
                // 灵咒：映射等级 = 装备T级 + 属性等级 - 3（T3 及以上）
                if (tier >= r.minTier)
                {
                    int mapped = tier + lv - 3;
                    if (mapped < 1) mapped = 1;
                    if (mapped > 12) mapped = 12;
                    if (r.values != null && r.values.TryGetValue(ROMAN[mapped], out a))
                        return FmtVal(a) + r.unit + "（映射 " + ROMAN[mapped] + "：T" + tier + "+" + rom + "-3）";
                }
                if (r.values != null && r.values.TryGetValue(rom, out a))
                    return FmtVal(a) + r.unit + (tier > 0 ? "（按 " + rom + " 原值）" : "");
                return "";
            }

            if (r.mode == "tiered")
            {
                EnchRow row = null;
                if (r.rows != null)
                    foreach (var x in r.rows) if (x.grade == rom) { row = x; break; }
                if (row == null || row.v == null) return "";

                bool found = false;
                bool t45 = row.v.ContainsKey("ge5");   // 挑衅/隐蔽 → T4 分档
                string band = "";
                if (tier > 0 && t45)
                {
                    string[] keys = tier <= 4 ? new[] { "le4" } : new[] { "ge5" };
                    foreach (var k in keys) if (row.v.TryGetValue(k, out b)) { a = b; found = true; band = BandLabel(k, true); break; }
                }
                else if (tier > 0)
                {
                    string[] keys = tier <= 4 ? new[] { "le4" }
                                  : (tier == 5 ? new[] { "t5", "ge6" } : new[] { "ge6", "t5" });
                    foreach (var k in keys) if (row.v.TryGetValue(k, out b)) { a = b; found = true; band = BandLabel(k, false); break; }
                }

                if (found)
                {
                    string txt = FmtVal(a) + r.unit + "（" + row.stage + " · " + band + "）";
                    if (!string.IsNullOrEmpty(row.note)) txt += "；注：" + row.note;
                    return txt;
                }
                var all = new List<string>();
                foreach (var k in new[] { "le4", "t5", "ge5", "ge6" })
                    if (row.v.TryGetValue(k, out b)) all.Add(BandLabel(k, t45) + " " + FmtVal(b));
                string s2 = string.Join(" / ", all.ToArray()) + r.unit;
                if (!string.IsNullOrEmpty(row.note)) s2 += "；注：" + row.note;
                return all.Count > 0 ? s2 : "";
            }
            return "";
        }

        // ===== v4.21：职业基础数值 =====
        public static JobBaseFile JobBase = new JobBaseFile();

        public static void LoadJobBase()
        {
            try
            {
                string txt = ReadStaticText("jobbase.json");
                if (string.IsNullOrEmpty(txt)) return;
                var f = Ser.Deserialize<JobBaseFile>(txt);
                if (f == null) return;
                JobBase = f;
                if (JobBase.jobs == null) JobBase.jobs = new List<JobEntry>();
                if (JobBase.enchants == null) JobBase.enchants = new Dictionary<string, Dictionary<string, string>>();
            }
            catch { JobBase = new JobBaseFile(); }
        }

        /// <summary>v4.21：职业基础数值里的附魔倍率（盾墙/强化影袭/突袭/寒冰/治愈/星辰共鸣…）</summary>
        static string JobBaseText(string baseName, int lv)
        {
            if (JobBase == null || JobBase.enchants == null || string.IsNullOrEmpty(baseName)) return "";
            Dictionary<string, string> byLv;
            if (!JobBase.enchants.TryGetValue(baseName, out byLv) || byLv == null) return "";
            string rom = (lv >= 1 && lv < ROMAN.Length) ? ROMAN[lv] : "";
            if (rom.Length == 0) return "";
            string t;
            return byLv.TryGetValue(rom, out t) ? (t ?? "") : "";
        }

        public static string EnchantText(string name)
        {
            return EnchantText(name, null);
        }

        /// <summary>v4.18：优先用 1.0.1~1.2.1 数值表（按 T 级 / 戒指档解析），退回旧的扁平说明表</summary>
        public static string EnchantText(string name, string itemId)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string baseName;
            int lv;
            SplitEnchName(name, out baseName, out lv);
            if (lv > 0 && EnchantNum != null)
            {
                EnchRule rule;
                if (EnchantNum.TryGetValue(baseName, out rule) && rule != null)
                {
                    string r = ResolveNum(rule, lv, itemId);
                    if (!string.IsNullOrEmpty(r)) return r;
                }
            }
            string v;
            // v4.20：魔灵/火灵/水灵/死灵 的增伤与召唤物倍率
            string sum = SummonText(baseName, lv);
            if (!string.IsNullOrEmpty(sum)) return sum;
            if (EnchantDesc.TryGetValue(name, out v)) return v;
            // v4.19：戒指技能（龙吼/致伤/弹射…）用等级说明兜底
            string ring = RingSkillText(baseName, lv);
            if (!string.IsNullOrEmpty(ring)) return ring;
            // 去掉罗马数字再找一次（坚固III → 坚固）
            string stripped = System.Text.RegularExpressions.Regex.Replace(name, "[ⅠⅡⅢⅣⅤⅥⅦ0-9]+$", "");
            if (stripped != name && EnchantDesc.TryGetValue(stripped, out v)) return v;
            // v4.21：职业基础数值表兜底（盾墙/强化影袭/突袭/寒冰/治愈/星辰共鸣…）
            string jb = JobBaseText(baseName, lv);
            if (!string.IsNullOrEmpty(jb)) return jb;
            return "";
        }

        public static string ElfSuitName(int id)
        {
            Dictionary<string, string> d;
            if (ElfSuits.TryGetValue(id.ToString(), out d) && d.ContainsKey("name")) return d["name"];
            return "词条 #" + id;
        }

        public static void LoadGemDefs()
        {
            string txt = ReadStaticText("gem_effects.json");
            if (string.IsNullOrEmpty(txt)) return;
            try
            {
                var d = Ser.Deserialize<Dictionary<string, object>>(txt);
                if (d == null) return;
                object arr;
                if (d.TryGetValue("effects", out arr))
                    GemDefs = Ser.ConvertToType<List<GemEffectDef>>(arr) ?? new List<GemEffectDef>();
                object src;
                if (d.TryGetValue("source", out src) && src != null) GemDefSource = Convert.ToString(src);
                GemDefMap = new Dictionary<string, GemEffectDef>();
                foreach (var g in GemDefs)
                    if (!string.IsNullOrEmpty(g.name)) GemDefMap[g.name] = g;
            }
            catch { }
        }

        // ---- 装备元数据（精灵装备套装 / 耐久上限）----
        public static Dictionary<string, Dictionary<string, object>> EquipItems =
            new Dictionary<string, Dictionary<string, object>>();
        public static Dictionary<string, Dictionary<string, object>> EquipSeries = new Dictionary<string, Dictionary<string, object>>();
        public static List<Dictionary<string, object>> EquipBaseAttrs = new List<Dictionary<string, object>>();
        public static Dictionary<string, List<Dictionary<string, object>>> EquipBasePool = new Dictionary<string, List<Dictionary<string, object>>>();
        public static Dictionary<string, Dictionary<string, object>> EquipSets =
            new Dictionary<string, Dictionary<string, object>>();
        public static Dictionary<string, string> EquipSlots = new Dictionary<string, string>();
        public static Dictionary<string, long> DurabilityMax = new Dictionary<string, long>();
        public static Dictionary<string, long> DurLearned = new Dictionary<string, long>();

        public static void LoadEquipMeta()
        {
            // 耐久上限：不再按等级臆测，改为从数据学习 + 显式配置覆盖
            DurabilityMax = new Dictionary<string, long>();

            // 1) 精灵装备结构（items / series / slots）
            string fp = Path.Combine(DataDir, "fairy_equip.json");
            if (File.Exists(fp))
            {
                try
                {
                    var d = Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                    if (d != null)
                    {
                        object o;
                        if (d.TryGetValue("items", out o) && o is Dictionary<string, object>)
                            EquipItems = ToDict(o);
                        if (d.TryGetValue("series", out o) && o is Dictionary<string, object>)
                            EquipSeries = ToDict(o);
                        if (d.TryGetValue("slots", out o) && o is Dictionary<string, object>)
                        {
                            EquipSlots = new Dictionary<string, string>();
                            foreach (var kv in ToDict(o))
                                EquipSlots[kv.Key] = Convert.ToString(kv.Value["_value"] ?? "");
                        }
                        // 基础属性池：slot → [{name, values[]}]
                        if (d.TryGetValue("baseAttrs", out o) && o is Dictionary<string, object>)
                        {
                            EquipBasePool = new Dictionary<string, List<Dictionary<string, object>>>();
                            foreach (var kv in (Dictionary<string, object>)o)
                            {
                                var arr = kv.Value as System.Collections.IEnumerable;
                                if (arr == null || kv.Value is string) continue;
                                var lst = new List<Dictionary<string, object>>();
                                foreach (var el in arr)
                                {
                                    var dd = el as Dictionary<string, object>;
                                    if (dd != null) lst.Add(dd);
                                }
                                EquipBasePool[kv.Key] = lst;
                            }
                        }
                    }
                }
                catch { }
            }

            // 2) 耐久上限覆盖（保留旧文件）
            string eqTxt = ReadStaticText("equip_meta.json");
            if (!string.IsNullOrEmpty(eqTxt))
            {
                try
                {
                    var d = Ser.Deserialize<Dictionary<string, object>>(eqTxt);
                    if (d != null)
                    {
                        object o;
                        if (d.TryGetValue("durabilityMax", out o) && o is Dictionary<string, object>)
                        {
                            foreach (var kv in (Dictionary<string, object>)o)
                            {
                                long v;
                                if (long.TryParse(Convert.ToString(kv.Value), out v)) DurabilityMax[kv.Key] = v;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        static Dictionary<string, Dictionary<string, object>> ToDict(object o)
        {
            var res = new Dictionary<string, Dictionary<string, object>>();
            var src = o as Dictionary<string, object>;
            if (src == null) return res;
            foreach (var kv in src)
            {
                var inner = kv.Value as Dictionary<string, object>;
                if (inner == null) res[kv.Key] = new Dictionary<string, object> { { "_value", kv.Value } };
                else res[kv.Key] = inner;
            }
            return res;
        }

        /// <summary>
        /// 装备耐久上限。
        /// 经实测校正：报文/数据库里的 durable 是「已损耗量」，不是剩余耐久。
        /// 数值越大越破：达到 65534（=取值上限）表示磨损殆尽、不可用；
        /// 数值小（如 7、125）表示几乎全新。所以剩余 = 65535 - durable。
        /// </summary>
        public const long DurabilityCap = 65535;

        /// <summary>剩余耐久 = 上限 - 已损耗量（65534 已达上限，剩余按 0 处理）</summary>
        public static long DurabilityLeft(long worn)
        {
            if (worn >= DurabilityCap - 1) return 0;      // 磨损到顶 → 完全报废
            long left = DurabilityCap - worn;
            return left < 0 ? 0 : left;
        }

        /// <summary>v0.10.16：给宝石/词条补名字（映射为空时按 id 查表）</summary>
        public static List<GemInfo> EnrichGems(List<GemInfo> src)
        {
            if (src == null) return new List<GemInfo>();
            foreach (var g in src)
            {
                if (string.IsNullOrEmpty(g.name))
                {
                    string n;
                    if (GemNames.TryGetValue(g.gem_id.ToString(), out n)) g.name = n;
                }
                if (g.effects == null) continue;
                foreach (var e in g.effects)
                {
                    if (!string.IsNullOrEmpty(e.name)) continue;
                    string n2;
                    if (GemEffectNames.TryGetValue(e.id.ToString(), out n2)) e.name = n2;
                }
            }
            return src;
        }

        public static long MaxDurability(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return 0;
            long custom;
            if (DurabilityMax.TryGetValue(itemId.ToLowerInvariant(), out custom) && custom > 0)
                return custom;
            return DurabilityCap;
        }

        static string DurKey(string id)
        {
            string s = id;
            int c = s.IndexOf(':');
            if (c >= 0) s = s.Substring(c + 1);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"_?t\d+_?", "_");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"_+", "_").Trim('_');
            return s;
        }

        /// <summary>把观测值向上取整到常见耐久档位，缓解「样本不全导致上限偏低」</summary>
        static long RoundUpDur(long v)
        {
            foreach (long step in new long[] { 1000, 2000, 5000, 10000, 15000, 20000,
                                               25000, 30000, 35000, 40000, 45000, 50000,
                                               55000, 60000, 65000, 65535 })
                if (v <= step) return step;
            return 65535;
        }

        /// <summary>从现有箱子数据统计各类型耐久最高值，作为上限依据</summary>
        public static void LearnDurability()
        {
            var best = new Dictionary<string, long>();
            foreach (var it in Items)
            {
                if (it.durable <= 0 || string.IsNullOrEmpty(it.itemId)) continue;
                string key = DurKey(it.itemId.ToLowerInvariant());
                long cur;
                if (!best.TryGetValue(key, out cur) || it.durable > cur) best[key] = it.durable;
            }
            DurLearned = best;
        }

        /// <summary>精灵装备信息：套装名 / 部位 / 是否需鉴定 / 基础属性</summary>
        /// <summary>
        /// 精灵装备信息。
        /// 机制：鉴定后获得 1 条附魔加成 + 1 条套装加成；套装按概率表随机，不按系列固定。
        /// 所以这里只返回「系列 + 专属精灵」，套装名从装备实际数据取（取不到就是未鉴定）。
        /// </summary>
        public static object EquipInfo(string itemId)
        {
            Dictionary<string, object> it;
            if (!EquipItems.TryGetValue(itemId, out it)) return null;
            string series = it.ContainsKey("series") ? Convert.ToString(it["series"]) : "";
            string slot = it.ContainsKey("slot") ? Convert.ToString(it["slot"]) : "";

            // 系列 → 专属精灵 / 描述
            string fairy = "", seriesDesc = "";
            Dictionary<string, object> s;
            if (EquipSeries.TryGetValue(series, out s))
            {
                object fv;
                if (s.TryGetValue("fairies", out fv) && fv != null)
                {
                    var en = fv as System.Collections.IEnumerable;
                    if (en != null && !(fv is string))
                    {
                        var parts = new List<string>();
                        foreach (var x in en) parts.Add(Convert.ToString(x));
                        fairy = string.Join("、", parts.ToArray());
                    }
                    else
                    {
                        fairy = Convert.ToString(fv);
                    }
                }
                if (s.ContainsKey("desc")) seriesDesc = Convert.ToString(s["desc"]);
            }

            string slotCn;
            if (!EquipSlots.TryGetValue(slot, out slotCn)) slotCn = slot;

            // 基础属性池（wiki 数值表，仅作参考——实际值需鉴定后由服务器下发）
            var pool = new List<string>();
            List<Dictionary<string, object>> plist;
            if (EquipBasePool.TryGetValue(slot, out plist))
            {
                foreach (var pit in plist)
                {
                    object nmv;
                    if (!pit.TryGetValue("name", out nmv)) continue;
                    string nm = Convert.ToString(nmv);
                    string rng = "";
                    var vals = pit.ContainsKey("values") ? pit["values"] as System.Collections.IEnumerable : null;
                    if (vals != null)
                    {
                        var vv = new List<string>();
                        foreach (var x in vals) vv.Add(Convert.ToString(x));
                        if (vv.Count > 0) rng = vv[0] + "~" + vv[vv.Count - 1];
                    }
                    pool.Add(rng.Length > 0 ? (nm + " " + rng) : nm);
                }
            }
            string basePool = string.Join(" / ", pool.ToArray());

            return new
            {
                series, seriesDesc, slot, slotCn, fairy,
                set = series,          // 兼容旧字段
                setName = "",          // 套装需鉴定后才知道，不硬编码
                setDesc = "",
                baseAttr = "",
                basePool,              // wiki 属性池参考
                needAppraise = true
            };
        }



        /// <summary>读静态 json：优先内嵌内存包，其次 %APPDATA% 磁盘（用户覆盖用）</summary>
        internal static string ReadStaticText(string fileName)
        {
            // v3.45：modules\data\<file> 优先于内嵌（补物品库不用重新打包）
            try
            {
                string ext = Program.ModulesFile("data/" + fileName);
                if (ext != null) return File.ReadAllText(ext, Encoding.UTF8);
            }
            catch { }
            byte[] b = Program.PackGet(fileName);
            if (b != null && b.Length > 0) return Encoding.UTF8.GetString(b);
            try
            {
                string p = Path.Combine(DataDir, fileName);
                if (File.Exists(p)) return File.ReadAllText(p, Encoding.UTF8);
            }
            catch { }
            return null;
        }

        public static void LoadMeta()
        {
            string metaTxt = ReadStaticText("items_meta.json");
            if (string.IsNullOrEmpty(metaTxt)) return;
            try
            {
                var d = Ser.Deserialize<Dictionary<string, ItemMeta>>(metaTxt);
                Meta = d ?? new Dictionary<string, ItemMeta>();
            }
            catch { Meta = new Dictionary<string, ItemMeta>(); }

            // 可选：手工补充映射（游戏出新物品时手填）。优先内存包，其次磁盘覆盖。
            string extraTxt = ReadStaticText("items_extra.json");
            if (!string.IsNullOrEmpty(extraTxt))
            {
                try
                {
                    var add = Ser.Deserialize<Dictionary<string, ItemMeta>>(extraTxt);
                    if (add != null)
                        foreach (var kv in add)
                            Meta[kv.Key] = kv.Value;
                }
                catch { }
            }

            // 在线物品库（v3.35）：data\items_online.json 优先级最高，覆盖内嵌数据。
            // 下载失败/断网时这个文件不存在，行为和以前完全一致。
            try
            {
                string onlinePath = Path.Combine(DataDir, "items_online.json");
                if (File.Exists(onlinePath))
                {
                    var add = Ser.Deserialize<Dictionary<string, ItemMeta>>(
                        File.ReadAllText(onlinePath, Encoding.UTF8));
                    if (add != null)
                        foreach (var kv in add)
                            Meta[kv.Key] = kv.Value;
                }
            }
            catch { }

            // v0.14.0：机译名（build\data\items_zh.json）。只补「名字还是英文/id」的条目，
            // 官方中文名一律不动；译名是词表拼的，不是官方译名。
            try
            {
                string zhTxt = ReadStaticText("items_zh.json");
                if (!string.IsNullOrEmpty(zhTxt))
                {
                    var zh = Ser.Deserialize<Dictionary<string, string>>(zhTxt);
                    if (zh != null)
                        foreach (var kv in zh)
                        {
                            ItemMeta m;
                            if (!Meta.TryGetValue(kv.Key, out m) || m == null) continue;
                            string cur = m.name ?? "";
                            bool ascii = true;
                            for (int i = 0; i < cur.Length; i++) if (cur[i] > 127) { ascii = false; break; }
                            if (!ascii || string.IsNullOrEmpty(kv.Value)) continue;
                            m.name = kv.Value;
                        }
                }
            }
            catch { }
        }

        /// <summary>按 item_id 查中文名与图标；未命中返回 null</summary>
        /// <summary>v3.79：修掉解析/导入产生的畸形 id（例如 default:fex:xxx）</summary>
        public static string NormalizeId(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return itemId;
            if (itemId.IndexOf(':') == itemId.LastIndexOf(':')) return itemId;   // 正常
            // 多冒号：用最后一个 ':' 之后的部分去匹配已知 id 的后缀
            string tail = itemId.Substring(itemId.LastIndexOf(':') + 1);
            if (tail.Length < 4) return itemId;
            string hit = null;
            foreach (var k in Meta.Keys)
            {
                if (k.EndsWith(":" + tail, StringComparison.OrdinalIgnoreCase))
                {
                    if (hit != null) return itemId;      // 命中多个就不乱改
                    hit = k;
                }
            }
            return hit ?? itemId;
        }

        public static ItemMeta Lookup(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            ItemMeta m;
            if (Meta.TryGetValue(itemId, out m)) return m;
            // 兜底：畸形 id（多冒号）按后缀找你一次
            string fixedId = NormalizeId(itemId);
            if (!string.Equals(fixedId, itemId, StringComparison.Ordinal) &&
                Meta.TryGetValue(fixedId, out m)) return m;
            return null;
        }

        /// <summary>取中文名，缺省退回原始 id</summary>
        /// <summary>
        /// v3.53：判断物品是否可堆叠。
        /// 装备/武器/工具/戒指/宝石/饰品：不可堆叠（每件独立实例，有耐久/附魔/宝石）。
        /// 判定用「id 关键字 + 是否有属性」双重保险。
        /// </summary>
        public static bool IsStackable(string itemId, int maxCount)
        {
            if (string.IsNullOrEmpty(itemId)) return false;
            string id = itemId.ToLowerInvariant();
            // v3.53：只按「装备/武器/工具/戒指/宝石」这些真正不可堆叠的关键字判定。
            // 注意别把 "equip_biology"（生物材料）、"enchant_mineral"（附魔矿）这类材料误杀。
            string[] noStack = {
                "weaponry:", "armory:", "tool_", "_tool", "ring", "necklace", "hairdress",
                "gemstone", "jewel", "trinket", "cloak", "belt",
                "_armor", "armor_", "_sword", "_bow", "_staff", "_axe", "_pickaxe", "_shovel"
            };
            for (int i = 0; i < noStack.Length; i++)
                if (id.Contains(noStack[i])) return false;
            if (maxCount <= 1) return false;      // 单件出现的多半是装备
            return true;
        }

        public static string NameOf(string itemId)
        {
            var m = Lookup(itemId);
            if (m != null && !string.IsNullOrEmpty(m.name)) return m.name;
            // v0.10.04：字典没收录时现场解析（读游戏 netcraft.mo，不扫内存）
            try
            {
                string r = ItemRefresh.ResolveName(itemId);
                if (!string.IsNullOrEmpty(r)) return r;
            }
            catch { }
            return itemId;
        }

        public static string IconOf(string itemId)
        {
            var m = Lookup(itemId);
            // v3.88：字典里的 icon 必须真的存在，否则前端会挂一张 404 空图
            if (m != null && !string.IsNullOrEmpty(m.icon) && IconExists(m.icon)) return m.icon;
            // v3.83：字典没写 icon 时，按惯例用「命名空间后的 id」当文件名（图标已打包）
            if (!string.IsNullOrEmpty(itemId))
            {
                string fixedId = NormalizeId(itemId);        // 先修畸形 id
                int c = fixedId.IndexOf(':');
                string name = (c >= 0 ? fixedId.Substring(c + 1) : fixedId) + ".png";
                if (IconExists(name)) return name;
            }
            return "no_icon.png";
        }

        /// <summary>图标是否存在于内嵌资源包/磁盘覆盖目录</summary>
        public static bool IconExists(string fileName)
        {
            byte[] b = Program.PackGet("icons/" + fileName);
            if (b != null && b.Length > 4) return true;
            try
            {
                string p = Path.Combine(Path.Combine(DataDir, "icons"), fileName);
                return File.Exists(p);
            }
            catch { return false; }
        }

        public static void LoadAccounts()
        {
            LoadAccountsFrom(Path.Combine(DataDir, "accounts.json"));
        }

        /// <summary>从指定文件加载账号（供多用户隔离使用）</summary>
        public static void LoadAccountsFrom(string p)
        {
            if (!File.Exists(p)) return;
            var d = Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
            object arr;
            if (d.TryGetValue("accounts", out arr))
                Accounts = Ser.ConvertToType<List<Account>>(arr) ?? new List<Account>();
            // 密码字段解密（兼容旧明文）
            foreach (var a in Accounts)
            {
                if (a != null && a.password != null && a.password.StartsWith("enc:"))
                    a.password = Dec(a.password);
                if (a != null && a.secondPwd != null && a.secondPwd.StartsWith("enc:"))
                    a.secondPwd = Dec(a.secondPwd);
            }
        }

        // ---- 账号增删改 ----
        static readonly object AccLock = new object();

        // ---- 账号密码落盘加密（防止直接打开 JSON 就能看到密码）----
        /// <summary>
        /// v0.13：旧版固定密钥 AES（密钥硬编码在源码里，等于没有保护）。
        /// 仅用于解密历史遗留的 enc: 数据，新数据一律走 DPAPI。
        /// </summary>
        static readonly byte[] AccKey = new byte[] {
            0x4E, 0x6B, 0x48, 0x75, 0x62, 0x32, 0x30, 0x32,
            0x36, 0x41, 0x63, 0x63, 0x53, 0x74, 0x6F, 0x72,
            0x65, 0x4B, 0x65, 0x79, 0x46, 0x6F, 0x72, 0x4E,
            0x6B, 0x48, 0x75, 0x62, 0x41, 0x45, 0x53, 0x32
        };

        /// <summary>
        /// v0.13：加密单个字段。使用 Windows DPAPI，密文绑定当前 Windows 账户——
        /// 把 accounts.json 拷到别的电脑或别的用户下都无法解密，不再依赖硬编码密钥。
        /// 新格式前缀 dpapi:；兼容旧 enc: 明文。
        /// </summary>
        public static string Enc(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            if (plain.StartsWith("enc:") || plain.StartsWith("dpapi:")) return plain;
            try
            {
                var raw = Encoding.UTF8.GetBytes(plain);
                var prot = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
                return "dpapi:" + Convert.ToBase64String(prot);
            }
            catch
            {
                // DPAPI 不可用时退回旧 AES，至少不落明文
                try
                {
                    using (var aes = new AesCryptoServiceProvider())
                    {
                        aes.Key = AccKey;
                        aes.GenerateIV();
                        var iv = aes.IV;
                        using (var ms = new MemoryStream())
                        {
                            ms.Write(iv, 0, iv.Length);
                            using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                            {
                                var b = Encoding.UTF8.GetBytes(plain);
                                cs.Write(b, 0, b.Length);
                            }
                            return "enc:" + Convert.ToBase64String(ms.ToArray());
                        }
                    }
                }
                catch { return plain; }
            }
        }

        /// <summary>
        /// 解密单个字段。支持 dpapi:（新）、enc:（旧 AES）与历史明文。
        /// </summary>
        public static string Dec(string cipher)
        {
            if (string.IsNullOrEmpty(cipher)) return "";
            try
            {
                if (cipher.StartsWith("dpapi:"))
                {
                    var prot = Convert.FromBase64String(cipher.Substring(6));
                    var raw = ProtectedData.Unprotect(prot, null, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(raw);
                }
            }
            catch { return ""; }

            if (!cipher.StartsWith("enc:")) return cipher;   // 历史明文，原样返回
            try
            {
                var data = Convert.FromBase64String(cipher.Substring(4));
                if (data.Length <= 16) return "";
                using (var aes = new AesCryptoServiceProvider())
                {
                    aes.Key = AccKey;
                    var iv = new byte[16];
                    Array.Copy(data, 0, iv, 0, 16);
                    aes.IV = iv;
                    using (var ms = new MemoryStream(data, 16, data.Length - 16))
                    using (var cs = new CryptoStream(
                        ms, aes.CreateDecryptor(), CryptoStreamMode.Read))
                    using (var sr = new StreamReader(cs, Encoding.UTF8))
                        return sr.ReadToEnd();
                }
            }
            catch { return ""; }
        }

        // ---- 反馈中心 ----
        static readonly object FbLock = new object();

        /// <summary>保存一条反馈到 %APPDATA%\NkHub\data\feedback.json</summary>
        public static object SaveFeedback(Dictionary<string, object> d)
        {
            try
            {
                string kind = GetStr(d, "kind");
                string text = GetStr(d, "text").Trim();
                string contact = GetStr(d, "contact").Trim();
                string ver = GetStr(d, "version").Trim();
                if (text.Length < 2) return new { ok = false, message = "请填写反馈内容" };
                if (text.Length > 2000) return new { ok = false, message = "内容太长（最多 2000 字）" };

                lock (FbLock)
                {
                    string fp = Path.Combine(DataDir, "feedback.json");
                    var list = new List<Dictionary<string, object>>();
                    if (File.Exists(fp))
                    {
                        try
                        {
                            var old = Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                            object arr;
                            if (old != null && old.TryGetValue("items", out arr))
                                list = Ser.ConvertToType<List<Dictionary<string, object>>>(arr) ?? new List<Dictionary<string, object>>();
                        }
                        catch { }
                    }
                    var item = new Dictionary<string, object>
                    {
                        { "time", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") },
                        { "kind", kind },
                        { "text", text },
                        { "contact", contact },
                        { "version", ver }
                    };
                    list.Add(item);
                    if (list.Count > 500) list.RemoveRange(0, list.Count - 500);
                    File.WriteAllText(fp, Ser.Serialize(new { items = list }), new UTF8Encoding(false));
                    // v3.35：同时入待上传队列（没配 feedbackUrl 时只会攒着，不会尝试联网）
                    Online.EnqueueFeedback(item);
                    // 配了接收地址就后台回传，失败留在队列里，不打断用户
                    if ((Capture.FeedbackUrl ?? "").Trim().Length > 0)
                    {
                        ThreadPool.QueueUserWorkItem(_ => { try { Online.PushFeedback(); } catch { } });
                    }
                    return new
                    {
                        ok = true,
                        message = "已保存到本地：data\\feedback.json",
                        count = list.Count,
                        pending = Online.PendingFeedback()
                    };
                }
            }
            catch (Exception ex) { return new { ok = false, message = "保存失败：" + ex.Message }; }
        }

        /// <summary>列出已保存的反馈</summary>
        public static object ListFeedback()
        {
            try
            {
                string fp = Path.Combine(DataDir, "feedback.json");
                if (!File.Exists(fp)) return new List<object>();
                var d = Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                object arr;
                if (d != null && d.TryGetValue("items", out arr))
                    return Ser.ConvertToType<List<Dictionary<string, object>>>(arr) ?? new List<Dictionary<string, object>>();
            }
            catch { }
            return new List<object>();
        }

        public static string SaveAccounts()
        {
            try
            {
                // v3.34：登录层已移除，账号直接存 data\accounts.json（单用户）
                string path = Path.Combine(DataDir, "accounts.json");
                // 保留原文件的 source 字段
                object src = "";
                if (File.Exists(path))
                {
                    try
                    {
                        var old = Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                        object s;
                        if (old != null && old.TryGetValue("source", out s)) src = s;
                    }
                    catch { }
                }
                string tmp = path + ".tmp";
                // 落盘前加密密码字段（内存中保持明文以便显示/复制）
                var toWrite = Accounts.Select(a => new Account {
                    group = a.group, name = a.name, account = a.account,
                    password = Enc(a.password), secondPwd = Enc(a.secondPwd),
                    roleName = a.roleName, job = a.job, level = a.level,
                    mount = a.mount, progress = a.progress, farmSpot = a.farmSpot,
                    focus = a.focus, daily = a.daily, t5 = a.t5, t6 = a.t6,
                    t7 = a.t7, t8 = a.t8, note = a.note
                }).ToList();
                File.WriteAllText(tmp,
                    Ser.Serialize(new { source = src, accounts = toWrite }),
                    new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                return "已保存";
            }
            catch (Exception ex) { return "保存失败: " + ex.Message; }
        }

        /// <summary>新增或更新账号（按 group+name 唯一）</summary>
        /// <summary>
        /// 批量导入账号。
        /// mode=append 追加（同 group+name 视为新条目，不覆盖）
        /// mode=replace 先清空再写入
        /// 返回各分类统计与被跳过的重复数。
        /// </summary>
        public static object ImportAccounts(List<Account> incoming, string mode)
        {
            lock (AccLock)
            {
                if (Accounts == null) Accounts = new List<Account>();
                int before = Accounts.Count;
                int added = 0, dup = 0;

                if (mode == "replace") { Accounts.Clear(); }

                foreach (var a in incoming)
                {
                    if (a == null) continue;
                    if (string.IsNullOrEmpty(a.group)) a.group = "未分类";
                    if (string.IsNullOrEmpty(a.name)) a.name = a.account;

                    if (mode != "replace")
                    {
                        // 同分类 + 同登录账号 视为重复
                        bool exists = Accounts.Any(x => x.group == a.group &&
                            ((!string.IsNullOrEmpty(a.account) && x.account == a.account) ||
                             (string.IsNullOrEmpty(a.account) && x.name == a.name)));
                        if (exists) { dup++; continue; }
                    }
                    Accounts.Add(a);
                    added++;
                }

                string msg = SaveAccounts();
                var groups = Accounts.GroupBy(x => x.group)
                    .Select(g => new { name = g.Key, count = g.Count() })
                    .OrderByDescending(x => x.count).ToList();

                return new
                {
                    ok = true,
                    message = string.Format("导入完成：新增 {0} 个，跳过重复 {1} 个，当前共 {2} 个 · {3}",
                                            added, dup, Accounts.Count, msg),
                    added, dup, total = Accounts.Count, before,
                    groups
                };
            }
        }

        /// <summary>新增或更新账号（按 group+name 唯一）</summary>
        public static string UpsertAccount(Dictionary<string, object> d)
        {
            string name = GetStr(d, "name").Trim();
            if (name.Length == 0) return "名称不能为空";
            lock (AccLock)
            {
                var acc = new Account
                {
                    group = GetStr(d, "group").Trim(),
                    name = name,
                    account = GetStr(d, "account").Trim(),
                    password = GetStr(d, "password"),
                    secondPwd = GetStr(d, "secondPwd"),
                    roleName = GetStr(d, "roleName").Trim(),
                    job = GetStr(d, "job").Trim(),
                    level = GetStr(d, "level").Trim(),
                    mount = GetStr(d, "mount").Trim(),
                    progress = GetStr(d, "progress").Trim(),
                    farmSpot = GetStr(d, "farmSpot").Trim(),
                    focus = GetStr(d, "focus").Trim(),
                    daily = GetStr(d, "daily").Trim(),
                    t5 = GetStr(d, "t5").Trim(),
                    t6 = GetStr(d, "t6").Trim(),
                    t7 = GetStr(d, "t7").Trim(),
                    t8 = GetStr(d, "t8").Trim(),
                    note = GetStr(d, "note").Trim()
                };
                if (acc.group.Length == 0) acc.group = "未分组";

                string origName = GetStr(d, "origName");
                int idx = -1;
                if (origName.Length > 0)
                    idx = Accounts.FindIndex(a => a.name == origName && a.group == GetStr(d, "origGroup"));
                if (idx < 0) idx = Accounts.FindIndex(a => a.name == name && a.group == acc.group);

                if (idx >= 0) Accounts[idx] = acc; else Accounts.Add(acc);
                string msg = SaveAccounts();
                return (idx >= 0 ? "已更新：" : "已添加：") + acc.name + "（" + msg + "）";
            }
        }

        public static string DeleteAccount(string name, string group)
        {
            lock (AccLock)
            {
                int n = Accounts.RemoveAll(a => a.name == name && (group.Length == 0 || a.group == group));
                if (n == 0) return "未找到该账号";
                return "已删除 " + n + " 个账号（" + SaveAccounts() + "）";
            }
        }

        /// <summary>重命名/新增分组（把旧分组下所有账号改到新分组）</summary>
        public static string RenameGroup(string from, string to)
        {
            to = (to ?? "").Trim();
            if (to.Length == 0) return "新分组名不能为空";
            lock (AccLock)
            {
                int n = 0;
                foreach (var a in Accounts)
                    if (a.group == from) { a.group = to; n++; }
                if (n == 0) return "该分组下没有账号";
                return "已将 " + n + " 个账号移到「" + to + "」（" + SaveAccounts() + "）";
            }
        }

        /// <summary>删除分组（组内账号一并删除需显式确认）</summary>
        public static string DeleteGroup(string group, bool withAccounts)
        {
            lock (AccLock)
            {
                int n;
                if (withAccounts)
                {
                    n = Accounts.RemoveAll(a => a.group == group);
                    return "已删除分组「" + group + "」及 " + n + " 个账号（" + SaveAccounts() + "）";
                }
                n = 0;
                foreach (var a in Accounts)
                    if (a.group == group) { a.group = "未分组"; n++; }
                if (n == 0) return "该分组下没有账号";
                return "已把 " + n + " 个账号移到「未分组」（" + SaveAccounts() + "）";
            }
        }

        /// <summary>所有分组（含空分组记录）</summary>
        public static List<string> Groups()
        {
            var set = new List<string>();
            lock (AccLock)
            {
                foreach (var a in Accounts)
                    if (!string.IsNullOrEmpty(a.group) && !set.Contains(a.group)) set.Add(a.group);
            }
            foreach (var g in KnownGroups)
                if (!set.Contains(g)) set.Add(g);
            return set;
        }

        public static readonly List<string> KnownGroups = new List<string> { "主号", "挂机号", "江团号" };

        static string GetStr(Dictionary<string, object> d, string k)
        {
            object o;
            return (d.TryGetValue(k, out o) && o != null) ? Convert.ToString(o) : "";
        }


        public static void LoadChests()
        {
            string p = Path.Combine(DataDir, "chests.json");
            if (!File.Exists(p)) return;
            var d = Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
            object arr;
            if (d.TryGetValue("chests", out arr))
                Chests = Ser.ConvertToType<List<Chest>>(arr) ?? new List<Chest>();
            if (d.TryGetValue("items", out arr))
                Items = Ser.ConvertToType<List<ChestItem>>(arr) ?? new List<ChestItem>();
            LearnDurability();
            CleanStaleGemDetails();
        }

        /// <summary>v0.15.6：这个物品有没有宝石孔位（能带宝石明细）。
        /// 只有装备（weaponry:/armory:）和宝石本体（gemstone_level_*）可以；
        /// 材料、矿石、陈旧/破损装备都不行。</summary>
        public static bool ItemCanCarryGems(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return false;
            string id = itemId.Trim().ToLowerInvariant();
            if (id.StartsWith("weaponry:", StringComparison.Ordinal) ||
                id.StartsWith("armory:", StringComparison.Ordinal)) return true;
            int colon = id.IndexOf(':');
            string shortId = colon >= 0 ? id.Substring(colon + 1) : id;
            return shortId.StartsWith("gemstone_level_", StringComparison.Ordinal);
        }

        /// <summary>v0.15.6：清理历史脏数据 —— 宝石明细是按「坐标 + 槽位」缓存的，
        /// 槽位里的装备被换成材料后旧明细会残留（材料于是显示宝石）。
        /// 启动时把「不可镶宝石却带宝石」的记录清掉，下一步由 ImportToStore 从源头阻断。</summary>
        public static int CleanStaleGemDetails()
        {
            int cleaned = 0;
            try
            {
                lock (ChestLock)
                {
                    foreach (var it in Items)
                    {
                        if (it.gems == null || it.gems.Count == 0) continue;
                        if (ItemCanCarryGems(it.itemId)) continue;
                        it.gems = null;
                        it.gemCount = 0;
                        cleaned++;
                    }
                }
                if (cleaned > 0) SaveChests();
            }
            catch { }
            return cleaned;
        }

        /// <summary>
        /// v3.40：打包诊断材料（抓包日志 + captured.json + chests.json + info.txt），
        /// 方便用户把「抓到的箱子不对」的现场发过来。不含账号/密码。
        /// </summary>
        public static object ExportDiagnose()
        {
            try
            {
                string dir = Path.Combine(DataDir, "diagnose");
                Directory.CreateDirectory(dir);
                string name = "nkhub-diag-" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip";
                string zipPath = Path.Combine(dir, name);
                using (var fs = new FileStream(zipPath, FileMode.Create))
                using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
                {
                    ZipAddFile(zip, "captured.json", Path.Combine(DataDir, "captured.json"));
                    ZipAddFile(zip, "chests.json", Path.Combine(DataDir, "chests.json"));
                    try
                    {
                        string dumpDir = Path.Combine(DataDir, "dump");
                        if (Directory.Exists(dumpDir))
                        {
                            var logs = Directory.GetFiles(dumpDir, "capture_*.log")
                                                .OrderByDescending(f => f).Take(2).ToList();
                            int i = 0;
                            foreach (var f in logs)
                            {
                                i++;
                                ZipAddFile(zip, "dump/" + i + "_" + Path.GetFileName(f), f);
                            }
                        }
                    }
                    catch { }
                    var sb = new StringBuilder();
                    sb.AppendLine("NkHub v" + Online.Version);
                    sb.AppendLine("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    sb.AppendLine("captureRunning: " + Capture.Running);
                    sb.AppendLine("packets: " + Capture.Packets + "  tcpFrames: " + Capture.TcpFrames + "  matched: " + Capture.Matched);
                    sb.AppendLine("filterIp: " + Capture.FilterIp + ":" + Capture.FilterPort);
                    sb.AppendLine("capturedChests: " + Capture.Chests.Count);
                    sb.AppendLine("storeChests: " + Chests.Count + "  storeItems: " + Items.Count);
                    sb.AppendLine("serverName(setting): " + (Capture.ServerName ?? ""));
                    try
                    {
                        var unknown = new Dictionary<string, int>();
                        foreach (var it in Items)
                        {
                            if (string.IsNullOrEmpty(it.itemId)) continue;
                            if (Store.Lookup(it.itemId) != null) continue;
                            int c;
                            unknown.TryGetValue(it.itemId, out c);
                            unknown[it.itemId] = c + 1;
                        }
                        var lines = new List<string>();
                        lines.Add("store items: " + Items.Count + ", unknown ids: " + unknown.Count);
                        foreach (var kv in unknown.OrderByDescending(k => k.Value).Take(200))
                            lines.Add(kv.Key + "  x" + kv.Value);
                        ZipAddText(zip, "unknown-items.txt", string.Join("\r\n", lines.ToArray()));
                    }
                    catch { }
                    try
                    {
                        var lines = new List<string>();
                        lines.Add("frames\tbytes\thits\tfirst\tlast\tremote\tkey");
                        List<Capture.FlowStat> snap;
                        lock (Capture.Flows) snap = Capture.Flows.Values.ToList();
                        foreach (var f in snap.OrderByDescending(x => x.frames))
                            lines.Add(f.frames + "\t" + f.bytes + "\t" + f.hits + "\t" +
                                      f.first.ToString("HH:mm:ss") + "\t" + f.last.ToString("HH:mm:ss") + "\t" +
                                      f.remote + "\t" + f.key);
                        ZipAddText(zip, "flows.txt", string.Join("\r\n", lines.ToArray()));
                    }
                    catch { }
                    ZipAddText(zip, "info.txt", sb.ToString());
                }
                try { Process.Start("explorer.exe", "/select,\"" + zipPath + "\""); } catch { }
                return new { ok = true, file = zipPath, message = "诊断包已生成，已为你打开所在文件夹" };
            }
            catch (Exception ex) { return new { ok = false, message = "生成诊断包失败：" + ex.Message }; }
        }

        static void ZipAddFile(System.IO.Compression.ZipArchive zip, string entry, string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                var e = zip.CreateEntry(entry, System.IO.Compression.CompressionLevel.Optimal);
                using (var es = e.Open())
                using (var src = File.OpenRead(path))
                    src.CopyTo(es);
            }
            catch { }
        }

        static void ZipAddText(System.IO.Compression.ZipArchive zip, string entry, string text)
        {
            try
            {
                var e = zip.CreateEntry(entry, System.IO.Compression.CompressionLevel.Optimal);
                using (var es = e.Open())
                {
                    var b = Encoding.UTF8.GetBytes(text ?? "");
                    es.Write(b, 0, b.Length);
                }
            }
            catch { }
        }

        /// <summary>
        /// 把 Store.Chests / Store.Items 写回 data\chests.json（v3.38）。
        /// 之前这个文件只有「读」，没有任何写入路径，所以抓包结果永远进不了「箱子内容」。
        /// </summary>
        static readonly object _saveLock = new object();

        /// <summary>
        /// v0.12.5：箱子的列表摘要。/api/chests 和 chest_import 增量事件共用这一份形状——
        /// 之前两处各写一遍，前端按事件数据合并时字段对不上就会掉数据。
        /// </summary>
        public static object ChestSummary(Chest c)
        {
            return new
            {
                coord = c.cx + "," + c.cy + "," + c.cz,
                cx = c.cx, cy = c.cy, cz = c.cz,
                label = c.label,
                color = c.color ?? "",
                slotCount = c.slotCount,
                capacity = c.capacity,
                shelf = c.capacity == 8,
                itemEntries = c.itemEntries,
                syncCount = c.syncCount,
                lastSeenMs = (long)(c.lastSeen * 1000),
                lastSeen = c.lastSeen > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)(c.lastSeen * 1000))
                      .ToLocalTime().ToString("MM-dd HH:mm")
                    : "",
                lastKind = c.lastKind ?? "",
                lastSlot = c.lastSlot,
                lastName = c.lastName ?? "",
                lastItemId = c.lastItemId ?? "",
                lastCount = c.lastCount,
                lastAtMs = (long)(c.lastAt * 1000)
            };
        }

        public static string SaveChests()
        {
            lock (_saveLock)
            try
            {
                string p = Path.Combine(DataDir, "chests.json");
                string json;
                lock (ChestLock)
                {
                    json = Ser.Serialize(new { chests = Chests, items = Items });
                }
                string tmp = p + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(p)) File.Delete(p);
                File.Move(tmp, p);
                return "已保存";
            }
            catch (Exception ex) { return "保存失败：" + ex.Message; }
        }

        static readonly Regex ChatRx = new Regex(
            @"^\[(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\]\s+「(\d+)」(.+?)\s+<([^>]+)>:\s?(.*)$",
            RegexOptions.Compiled);

        /// <summary>载入聊天日志，返回 (文件数, 成功行, 跳过行)</summary>
        public static string LoadChat(string dir)
        {
            if (!Directory.Exists(dir)) return "目录不存在";
            var list = new List<ChatEntry>();
            int files = 0, bad = 0;
            foreach (var f in Directory.GetFiles(dir, "*.txt", SearchOption.AllDirectories))
            {
                files++;
                string fn = Path.GetFileNameWithoutExtension(f);
                string ch = fn.Contains("公屏") ? "公屏" : fn.Contains("附近") ? "附近" : "其他";
                foreach (var line in File.ReadLines(f, Encoding.UTF8))
                {
                    if (line.Length == 0) continue;
                    var m = ChatRx.Match(line);
                    DateTime t;
                    if (!m.Success || !DateTime.TryParse(m.Groups[1].Value, out t)) { bad++; continue; }
                    list.Add(new ChatEntry
                    {
                        time = t,
                        channel = ch,
                        uid = m.Groups[2].Value,
                        nick = m.Groups[3].Value.Trim(),
                        server = m.Groups[4].Value,
                        content = m.Groups[5].Value
                    });
                }
            }
            Chats = list.OrderByDescending(c => c.time).ToList();
            ChatDir = dir;
            return string.Format("{0} 个文件 · {1} 条消息 · 跳过 {2} 行", files, Chats.Count, bad);
        }
    }

    // ==================== 数据总览 / 图鉴（v0.14.0）====================

    public class CatDef
    {
        public string key;
        public string name;
    }

    public class CatRule
    {
        public string cat;
        public string[] name;
        public string[] id;
    }

    public class CatRulesFile
    {
        public List<CatDef> categories;
        public List<CatRule> rules;
    }

    /// <summary>图鉴条目：只带浏览需要的字段，详情继续走已有的物品详情弹窗</summary>
    public class CatalogRow
    {
        public string itemId;
        public string name;
        public string icon;
        public string cat;
        public string catName;
        public bool noIcon;
        /// <summary>同名同图带序号的变体会并成一条，这里是变体数（1 = 没合并）</summary>
        public int variants = 1;
        public List<string> vids;
        public List<string> vnames;
    }

    /// <summary>
    /// v0.14.0：百宝箱「奶块数据总览」。
    /// 条目来自 items_meta.json（10522 条），分类来自 build\data\catalog_rules.json 的规则表，
    /// 规则按顺序首个命中生效。改分类不用重编译：
    ///   modules\data\catalog_rules.json  整体替换规则
    ///   modules\data\catalog_cats.json   单条纠正 { "default:xxx": "建材·方块" }
    /// </summary>
    public static class Catalog
    {
        public static readonly List<CatDef> Cats = new List<CatDef>();
        static readonly List<CatRule> Rules = new List<CatRule>();
        static readonly Dictionary<string, string> Fixups = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>用户拖拽改分类（itemId → 分类 key），与自定义分类一起存 %APPDATA%\NkHub\data\catalog_custom.json</summary>
        public static readonly Dictionary<string, string> Assigned = new Dictionary<string, string>(StringComparer.Ordinal);

        public class CatalogCustomFile
        {
            public List<CatDef> cats;
            public Dictionary<string, string> map;
        }
        static List<CatalogRow> _rows;
        static readonly object _gate = new object();

        public static void Reset()
        {
            lock (_gate) { _rows = null; _groups = null; }
        }

        static void EnsureRules()
        {
            if (Cats.Count > 0) return;
            try
            {
                string txt = Store.ReadStaticText("catalog_rules.json");
                if (!string.IsNullOrEmpty(txt))
                {
                    var f = Store.Ser.Deserialize<CatRulesFile>(txt);
                    if (f != null)
                    {
                        if (f.categories != null)
                            foreach (var c in f.categories)
                                if (c != null && !string.IsNullOrEmpty(c.key)) Cats.Add(c);
                        if (f.rules != null)
                            foreach (var r in f.rules)
                                if (r != null && !string.IsNullOrEmpty(r.cat)) Rules.Add(r);
                    }
                }
            }
            catch { }
            if (Cats.Count == 0) Cats.Add(new CatDef { key = "other", name = "其他" });
            if (!Cats.Exists(c => c.key == "other")) Cats.Add(new CatDef { key = "other", name = "其他" });

            try
            {
                string fx = Store.ReadStaticText("catalog_cats.json");
                if (!string.IsNullOrEmpty(fx))
                {
                    var d = Store.Ser.Deserialize<Dictionary<string, string>>(fx);
                    if (d != null)
                        foreach (var kv in d)
                            if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                                Fixups[kv.Key] = kv.Value;
                }
            }
            catch { }

            // 用户自定义分类与拖拽结果（改分类的编辑按钮用）
            try
            {
                string cp = Path.Combine(Store.DataDir, "catalog_custom.json");
                if (File.Exists(cp))
                {
                    var cf = Store.Ser.Deserialize<CatalogCustomFile>(File.ReadAllText(cp, Encoding.UTF8));
                    if (cf != null)
                    {
                        if (cf.cats != null)
                            foreach (var c in cf.cats)
                                if (c != null && !string.IsNullOrEmpty(c.key) && !Cats.Exists(x => x.key == c.key))
                                Cats.Add(c);
                        if (cf.map != null)
                            foreach (var kv in cf.map)
                                if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                                    Assigned[kv.Key] = kv.Value;
                    }
                }
            }
            catch { }
            if (!Cats.Exists(c => c.key == "noicon"))
                Cats.Add(new CatDef { key = "noicon", name = "无图标" });
        }

        static string CatKeyOf(string val)
        {
            if (string.IsNullOrEmpty(val)) return null;
            foreach (var c in Cats)
                if (string.Equals(c.key, val, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.name, val, StringComparison.Ordinal)) return c.key;
            return null;
        }

        static bool IsWordChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
        }

        /// <summary>
        /// 按「词边界」包含匹配。普通 Contains 会把 spring 里的 ring 当成戒指
        /// （实测：2019 生肖字卡全被分进饰品），所以英文模式必须卡边界。
        /// </summary>
        static bool Hit(string hay, string pat)
        {
            if (string.IsNullOrEmpty(hay) || string.IsNullOrEmpty(pat)) return false;
            int from = 0;
            while (from <= hay.Length)
            {
                int i = hay.IndexOf(pat, from, StringComparison.OrdinalIgnoreCase);
                if (i < 0) return false;
                bool leftOk = i == 0 || !IsWordChar(pat[0]) || !IsWordChar(hay[i - 1]);
                int end = i + pat.Length;
                bool rightOk = end >= hay.Length || !IsWordChar(pat[pat.Length - 1]) || !IsWordChar(hay[end]);
                if (leftOk && rightOk) return true;
                from = i + 1;
            }
            return false;
        }

        static string Classify(string itemId, string name)
        {
            string id = (itemId ?? "").ToLowerInvariant();
            string nm = (name ?? "").ToLowerInvariant();
            string asg;
            if (itemId != null && Assigned.TryGetValue(itemId, out asg) && !string.IsNullOrEmpty(asg)) return asg;
            string fix;
            if (itemId != null && Fixups.TryGetValue(itemId, out fix))
            {
                string k = CatKeyOf(fix);
                if (k != null) return k;
            }
            for (int i = 0; i < Rules.Count; i++)
            {
                var r = Rules[i];
                if (r.id != null)
                    for (int j = 0; j < r.id.Length; j++)
                    {
                        if (Hit(id, r.id[j])) return r.cat;
                    }
                if (r.name != null)
                    for (int j = 0; j < r.name.Length; j++)
                    {
                        if (Hit(nm, r.name[j])) return r.cat;
                    }
            }
            return "other";
        }

        static readonly Regex TailNum = new Regex(
            @"[\s·・\-_.#]*(?:\d+|[一二三四五六七八九十百千零〇两]+|[ⅠⅡⅢⅣⅤⅥⅦⅧⅨⅩ]+)\s*$",
            RegexOptions.Compiled);

        /// <summary>去掉名字末尾的序号：暗彩虹草地05 → 暗彩虹草地；"T8 农作植物 01 02 05" → "T8 农作植物"</summary>
        static string BaseName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t0 = s.Trim();
            string cur = t0, prev;
            do
            {
                prev = cur;
                cur = TailNum.Replace(prev, "").Trim();
            } while (cur.Length > 0 && cur != prev);
            return cur.Length > 0 ? cur : t0;
        }

        /// <summary>名字是否全是 ASCII（= 没有中文译名，排序时沉底）</summary>
        static bool AsciiOnly(string s)
        {
            if (string.IsNullOrEmpty(s)) return true;
            for (int i = 0; i < s.Length; i++) if (s[i] > 127) return false;
            return true;
        }

        /// <summary>全量条目（首次访问建索引后缓存）</summary>
        public static List<CatalogRow> All()
        {
            lock (_gate)
            {
                if (_rows != null) return _rows;
                EnsureRules();
                var list = new List<CatalogRow>(Store.Meta.Count);
                foreach (var kv in Store.Meta)
                {
                    string nm = (kv.Value != null && !string.IsNullOrEmpty(kv.Value.name)) ? kv.Value.name : kv.Key;
                    string icon = Store.IconOf(kv.Key);
                    string cat = Classify(kv.Key, nm);
                    if (icon == "no_icon.png" && !Assigned.ContainsKey(kv.Key)) cat = "noicon";
                    CatDef def = Cats.Find(c => c.key == cat);
                    if (def == null) def = Cats[Cats.Count - 1];
                    list.Add(new CatalogRow
                    {
                        itemId = kv.Key,
                        name = nm,
                        icon = icon,
                        cat = def.key,
                        catName = def.name,
                        noIcon = icon == "no_icon.png"
                    });
                }
                var order = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < Cats.Count; i++) order[Cats[i].key] = i;
                list.Sort((a, b) =>
                {
                    int ca = order.ContainsKey(a.cat) ? order[a.cat] : 9999;
                    int cb = order.ContainsKey(b.cat) ? order[b.cat] : 9999;
                    if (ca != cb) return ca.CompareTo(cb);
                    bool ua = AsciiOnly(a.name), ub = AsciiOnly(b.name);
                    if (ua != ub) return ua ? 1 : -1;          // 有中文名的排前面，未翻译的沉底
                    int n = string.Compare(a.name, b.name, StringComparison.CurrentCulture);
                    return n != 0 ? n : string.Compare(a.itemId, b.itemId, StringComparison.Ordinal);
                });
                _rows = list;
                return _rows;
            }
        }

        static List<CatalogRow> _groups;

        static List<CatalogRow> GroupRows(List<CatalogRow> src)
        {
            var groups = new List<CatalogRow>();
            var byKey = new Dictionary<string, CatalogRow>(StringComparer.Ordinal);
            for (int i = 0; i < src.Count; i++)
            {
                var e = src[i];
                string bn = BaseName(e.name);
                string gk = e.cat + "\u0001" + bn;   // 分类 + 去序号名字；换色变体图标不同也要并
                CatalogRow g;
                if (!byKey.TryGetValue(gk, out g))
                {
                    g = new CatalogRow
                    {
                        itemId = e.itemId, name = bn, icon = e.icon, cat = e.cat, catName = e.catName,
                        noIcon = e.noIcon, variants = 1
                    };
                    g.vids = new List<string> { e.itemId };
                    g.vnames = new List<string> { e.name };
                    byKey[gk] = g;
                    groups.Add(g);
                }
                else
                {
                    g.variants++;
                    if (g.vids.Count < 60) { g.vids.Add(e.itemId); g.vnames.Add(e.name); }
                }
            }
            return groups;
        }

        /// <summary>全量合并结果（分类计数用，避免筛选后别的分类变成 0）</summary>
        static List<CatalogRow> GroupAll()
        {
            lock (_gate)
            {
                if (_groups != null) return _groups;
                _groups = GroupRows(All());
                return _groups;
            }
        }

        public static object Query(string cat, string q, int page, int size)
        {
            var all = All();
            if (size <= 0) size = 120;
            if (size > 500) size = 500;
            if (page < 1) page = 1;
            string kw = (q ?? "").Trim();
            string sel = string.IsNullOrEmpty(cat) ? "all" : cat;
            var allGroups = GroupAll();
            List<CatalogRow> view;
            int rawCount;
            if (kw.Length == 0)
            {
                view = allGroups;
                rawCount = all.Count;
            }
            else
            {
                var hit = new List<CatalogRow>();
                for (int i = 0; i < all.Count; i++)
                {
                    var e = all[i];
                    if (e.name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0
                        && e.itemId.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hit.Add(e);
                }
                view = GroupRows(hit);
                rawCount = hit.Count;
            }

            var shown = new List<CatalogRow>();
            for (int i = 0; i < view.Count; i++)
                if (sel == "all" || string.Equals(view[i].cat, sel, StringComparison.Ordinal)) shown.Add(view[i]);

            int pages = (shown.Count + size - 1) / size;
            if (pages < 1) pages = 1;
            if (page > pages) page = pages;
            int skip = (page - 1) * size;
            var rows = new List<CatalogRow>();
            for (int i = skip; i < shown.Count && rows.Count < size; i++) rows.Add(shown[i]);

            int noIconCount = 0;
            for (int j = 0; j < all.Count; j++) if (all[j].noIcon) noIconCount++;
            var counts = new List<object>();
            for (int i = 0; i < Cats.Count; i++)
            {
                int n = 0;
                for (int j = 0; j < allGroups.Count; j++) if (allGroups[j].cat == Cats[i].key) n++;
                counts.Add(new { key = Cats[i].key, name = Cats[i].name, count = n });
            }
            return new
            {
                ok = true,
                total = shown.Count,
                items = rawCount,
                allCount = all.Count,
                noIconCount = noIconCount,
                page = page,
                size = size,
                pages = pages,
                cat = sel,
                q = kw,
                cats = counts,
                rows = rows
            };
        }
    }

    // ==================== 出站网络（白名单，只读为主）====================
    /// <summary>
    /// 程序唯一的出站网络入口。规则（v3.35）：
    ///   1. 只允许 https://，另外放行 http://127.0.0.1 与 localhost（本地联调/自建）
    ///   2. 每次请求都有超时和响应体大小上限，避免把界面卡死
    ///   3. 明文 TLS1.2：csc 编出来的 .NET 4.8 默认协议可能握手失败
    ///   4. 除反馈上传外不向任何地址 POST 数据；账号/箱子/聊天永不出站
    /// </summary>
    public static class Net
    {
        static bool _tls;
        public const int MaxJson = 512 * 1024;
        public const int MaxExe = 40 * 1024 * 1024;

        static void InitTls()
        {
            if (_tls) return;
            _tls = true;
            try
            {
                ServicePointManager.SecurityProtocol |=
                    SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11;
            }
            catch { }
        }

        public static bool Allowed(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme == "https") return true;
            if (u.Scheme == "http" && (u.Host == "127.0.0.1" || u.Host == "localhost")) return true;
            return false;
        }

        static HttpWebRequest Make(string url, string method, int timeoutMs)
        {
            InitTls();
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.UserAgent = "NkHub/" + Online.Version + " (Windows)";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return req;
        }

        /// <summary>读响应体，超过上限直接失败（防止被超大文件拖死）</summary>
        public static byte[] ReadCapped(WebResponse resp, int maxBytes)
        {
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[64 * 1024];
                long total = 0;
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (total > maxBytes) throw new Exception("响应过大（超过 " + (maxBytes / 1024) + " KB）");
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }

        public static byte[] GetBytes(string url, int maxBytes, int timeoutMs)
        {
            if (!Allowed(url)) throw new Exception("只允许 https 地址：" + url);
            var req = Make(url, "GET", timeoutMs);
            using (var resp = req.GetResponse())
                return ReadCapped(resp, maxBytes);
        }

        public static string GetText(string url, int maxBytes, int timeoutMs)
        {
            return Encoding.UTF8.GetString(GetBytes(url, maxBytes, timeoutMs));
        }

        /// <summary>
        /// 同一个文件的多个下载地址（v3.41）：
        ///   raw.githubusercontent.com 在国内经常连不上/超时，所以自动加镜像：
        ///   ghfast.top（代理，实测 6.7MB / 6 秒）、jsDelivr（只适合小文件，有缓存）
        /// </summary>
        public static List<string> Mirrors(string url)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(url)) return list;
            list.Add(url);
            if (url.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                list.Add("https://ghfast.top/" + url);
            var m = Regex.Match(url, @"^https://raw\.githubusercontent\.com/([^/]+)/([^/]+)/([^/]+)/(.*)$",
                                RegexOptions.IgnoreCase);
            if (m.Success)
                list.Add("https://cdn.jsdelivr.net/gh/" + m.Groups[1].Value + "/" + m.Groups[2].Value +
                         "@" + m.Groups[3].Value + "/" + m.Groups[4].Value);
            return list;
        }

        /// <summary>按镜像顺序取文本，全部失败才抛异常（异常里带每个地址的失败原因）</summary>
        public static string GetTextAny(string url, int maxBytes, int timeoutMs)
        {
            var urls = Mirrors(url);
            var errs = new List<string>();
            for (int i = 0; i < urls.Count; i++)
            {
                try { return GetText(urls[i], maxBytes, timeoutMs); }
                catch (Exception ex) { errs.Add(HostOf(urls[i]) + " " + ShortErr(ex)); }
            }
            throw new Exception("连接失败（已尝试 " + urls.Count + " 个地址）：" + string.Join("；", errs.ToArray()));
        }

        /// <summary>按镜像顺序取二进制（exe），全部失败才抛异常</summary>
        public static byte[] GetBytesAny(string url, int maxBytes, int timeoutMs)
        {
            var urls = Mirrors(url);
            var errs = new List<string>();
            for (int i = 0; i < urls.Count; i++)
            {
                try { return GetBytes(urls[i], maxBytes, timeoutMs); }
                catch (Exception ex) { errs.Add(HostOf(urls[i]) + " " + ShortErr(ex)); }
            }
            throw new Exception("下载失败（已尝试 " + urls.Count + " 个地址）：" + string.Join("；", errs.ToArray()));
        }

        /// <summary>按给定顺序尝试多个完整地址（每个地址再展开镜像链）</summary>
        public static byte[] GetBytesAnyList(List<string> urls, int maxBytes, int timeoutMs)
        {
            var errs = new List<string>();
            if (urls == null || urls.Count == 0) throw new Exception("没有可用的下载地址");
            for (int i = 0; i < urls.Count; i++)
            {
                try { return GetBytesAny(urls[i], maxBytes, timeoutMs); }
                catch (Exception ex) { errs.Add(HostOf(urls[i]) + " " + ShortErr(ex)); }
            }
            throw new Exception("下载失败（已尝试 " + urls.Count + " 个地址）：" + string.Join("；", errs.ToArray()));
        }

        static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return url; }
        }

        static string ShortErr(Exception ex)
        {
            string m = ex.Message ?? "";
            if (m.IndexOf("超时") >= 0 || m.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0) return "超时";
            if (m.IndexOf("403") >= 0) return "403";
            if (m.IndexOf("404") >= 0) return "404";
            if (m.IndexOf("SSL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.IndexOf("TLS", StringComparison.OrdinalIgnoreCase) >= 0) return "TLS 失败";
            return m.Length > 24 ? m.Substring(0, 24) : m;
        }

        /// <summary>POST JSON，返回响应文本（上限 64 KB）</summary>
        public static string PostJson(string url, string json, int timeoutMs)
        {
            if (!Allowed(url)) throw new Exception("只允许 https 地址：" + url);
            var req = Make(url, "POST", timeoutMs);
            req.ContentType = "application/json; charset=utf-8";
            var body = Encoding.UTF8.GetBytes(json ?? "{}");
            req.ContentLength = body.Length;
            using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            using (var resp = req.GetResponse())
                return Encoding.UTF8.GetString(ReadCapped(resp, 64 * 1024));
        }
    }

    // ==================== 在线功能：更新 / 物品库 / 反馈回传 ====================
    /// <summary>
    /// 三个能力共用一套「静态目录 + 一个 POST 接收端」的极简协议，任何能放文件的地方都能当服务端：
    ///   {updateBase}/latest.json  版本清单
    ///   {updateBase}/items.json   物品库增量
    ///   {updateBase}/icons/x.png  新物品图标
    ///   {feedbackUrl}             接收反馈的 POST 端点（可选，自带 Cloudflare Worker 模板）
    /// </summary>
    public static class Online
    {
        public const string Version = "0.17.0";

        public static string ExePath()
        {
            try { return Application.ExecutablePath; }
            catch { return ""; }
        }

        /// <summary>
        /// 把用户随手填的地址规范成 raw 目录（v3.39）：
        ///   https://github.com/你/仓库                     -> raw/你/仓库/main/docs
        ///   https://github.com/你/仓库/tree/main/docs      -> raw/你/仓库/main/docs
        ///   https://raw.githubusercontent.com/.../latest.json -> 去掉文件名
        /// </summary>
        public static string NormalizeBase(string raw)
        {
            raw = (raw ?? "").Trim().TrimEnd('/');
            if (raw.Length == 0) return "";
            var m = Regex.Match(raw, @"^https?://github\.com/([^/]+)/([^/]+?)(?:\.git)?(?:/tree/([^/]+)(/.*)?)?$",
                                RegexOptions.IgnoreCase);
            if (m.Success)
            {
                string owner = m.Groups[1].Value;
                string repo = m.Groups[2].Value;
                string branch = m.Groups[3].Success && m.Groups[3].Value.Length > 0 ? m.Groups[3].Value : "main";
                string path = m.Groups[4].Success ? m.Groups[4].Value.TrimEnd('/') : "";
                if (path.Length == 0) path = "/docs";
                return "https://raw.githubusercontent.com/" + owner + "/" + repo + "/" + branch + path;
            }
            if (raw.IndexOf("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) >= 0 &&
                raw.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return raw.Substring(0, raw.LastIndexOf('/'));

            // Gitee：网页地址 / 仓库根 -> raw 目录（v3.42）
            var g = Regex.Match(raw, @"^https?://gitee\.com/([^/]+)/([^/]+?)(?:\.git)?(?:/tree/([^/]+)(/.*)?)?$",
                                RegexOptions.IgnoreCase);
            if (g.Success)
            {
                string owner = g.Groups[1].Value, repo = g.Groups[2].Value;
                string branch = g.Groups[3].Success && g.Groups[3].Value.Length > 0 ? g.Groups[3].Value : "main";
                string path = g.Groups[4].Success ? g.Groups[4].Value.TrimEnd('/') : "";
                if (path.Length == 0) path = "/docs";
                return "https://gitee.com/" + owner + "/" + repo + "/raw/" + branch + path;
            }
            if (raw.IndexOf("gitee.com", StringComparison.OrdinalIgnoreCase) >= 0 &&
                raw.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return raw.Substring(0, raw.LastIndexOf('/'));
            return raw;
        }

        /// <summary>取文本并检查是不是被重定向到了网页（常见于填了 github.com 网页地址）</summary>
        static string FetchText(string url, int maxBytes, int timeoutMs)
        {
            string txt;
            try { txt = Net.GetTextAny(url, maxBytes, timeoutMs); }
            catch (Exception ex)
            {
                string msg = ex.Message ?? "";
                if (msg.IndexOf("404") >= 0)
                    throw new Exception("文件不存在（404）：" + url + " —— 检查仓库名/分支/目录是否正确");
                throw;
            }
            if (txt.TrimStart().StartsWith("<"))
                throw new Exception("这个地址返回的是网页而不是 JSON。填 raw 地址，或直接填仓库地址（程序会自动转换）");
            return txt;
        }

        static string _lastGoodBase = "";

        /// <summary>主更新源 + 备用更新源（都已规范化；去重）</summary>
        public static List<string> Bases()
        {
            var list = new List<string>();
            string a = NormalizeBase(Capture.UpdateBase).TrimEnd('/');
            if (a.Length > 0) list.Add(a);
            string b = NormalizeBase(Capture.UpdateBaseAlt).TrimEnd('/');
            if (b.Length > 0 && !list.Contains(b)) list.Add(b);
            return list;
        }

        static Dictionary<string, object> FetchLatest()
        {
            var bases = Bases();
            if (bases.Count == 0) throw new Exception("还没有配置更新源地址（设置 → 在线功能）");
            var errs = new List<string>();
            for (int i = 0; i < bases.Count; i++)
            {
                string baseUrl = bases[i];
                string url = baseUrl + "/latest.json";
                try
                {
                    string txt = FetchText(url, Net.MaxJson, 12000);
                    var d = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                    if (d == null) throw new Exception("latest.json 格式不对");
                    _lastGoodBase = baseUrl;
                    return d;
                }
                catch (Exception ex)
                {
                    errs.Add(new Uri(baseUrl).Host + "：" + ex.Message);
                }
            }
            throw new Exception("所有更新源都失败 —— " + string.Join("；", errs.ToArray()));
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        /// <summary>版本比较：按段逐位比数值（0.10.01 > 0.09.99）；缺的段按 0 处理</summary>
        public static int CompareVersion(string a, string b)
        {
            string[] x = (a ?? "").TrimStart('v', 'V').Split('.');
            string[] y = (b ?? "").TrimStart('v', 'V').Split('.');
            int n = Math.Max(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                int xi = 0, yi = 0;
                bool xok = i < x.Length && int.TryParse(x[i], out xi);
                bool yok = i < y.Length && int.TryParse(y[i], out yi);
                if (!xok && !yok) continue;
                if (xi != yi) return xi > yi ? 1 : -1;
            }
            return 0;
        }

        /// <summary>当前是 0.x 主线时，把 3.x/4.x 这类遗留号视为「不是新版」</summary>
        static bool IsLegacyVersion(string latest, string current)
        {
            try
            {
                string a = (latest ?? "").TrimStart('v', 'V');
                string b = (current ?? "").TrimStart('v', 'V');
                int da = a.IndexOf('.'), db = b.IndexOf('.');
                int ma = da > 0 ? int.Parse(a.Substring(0, da)) : 0;
                int mb = db > 0 ? int.Parse(b.Substring(0, db)) : 0;
                return mb == 0 && ma >= 3;      // 我们是 0.x，对方是 3.x/4.x… → 遗留
            }
            catch { return false; }
        }

        /// <summary>检查更新：只读 latest.json，不下载</summary>
        public static object Check()
        {
            try
            {
                var d = FetchLatest();
                string latest = Str(d, "version");
                if (latest.Length == 0) return new { ok = false, message = "latest.json 里没有 version 字段" };
                int cmp = CompareVersion(latest, Version);
                // v0.10.07：版本号从 4.x 切到 0.x 后，旧镜像还挂着 3.45，
                // 数值比较会把 3.45 判成「更新」。当前是 0.x 时忽略 3.x/4.x 等遗留号。
                bool legacy = IsLegacyVersion(latest, Version);
                if (legacy) cmp = 0;
                return new
                {
                    ok = true,
                    current = Version,
                    latest = latest,
                    hasUpdate = cmp > 0,
                    legacyIgnored = legacy,
                    notes = Str(d, "notes"),
                    size = Str(d, "size"),
                    publishedAt = Str(d, "publishedAt"),
                    message = cmp > 0 ? ("发现新版本 v" + latest) : "已是最新版本 v" + Version
                };
            }
            catch (Exception ex) { return new { ok = false, message = "检查失败：" + ex.Message }; }
        }

        /// <summary>下载新 exe 到 update\ 并生成替换脚本（不自动替换正在运行的 exe）</summary>
        public static object Download()
        {
            try
            {
                var d = FetchLatest();
                string latest = Str(d, "version");
                string url = Str(d, "url");
                if (url.Length == 0) return new { ok = false, message = "latest.json 里没有 url 字段" };
                if (CompareVersion(latest, Version) <= 0)
                    return new { ok = false, message = "当前已是最新版本，无需下载" };

                // 清单里的 url 可能指向 raw（Gitee 镜像上的清单也是），所以优先从「当前更新源」取同名文件
                var candidates = new List<string>();
                try
                {
                    string fname = url.Substring(url.LastIndexOf('/') + 1);
                    var bases = Bases();
                    var names = new List<string>();
                    if (fname.Length > 0) names.Add(fname);
                    if (fname != "nkhub.exe") names.Add("nkhub.exe");   // 清单里换了文件名时也能兜住
                    if (_lastGoodBase.Length > 0)
                        for (int n = 0; n < names.Count; n++) candidates.Add(_lastGoodBase + "/" + names[n]);
                    for (int i = 0; i < bases.Count; i++)
                        for (int n = 0; n < names.Count; n++)
                        {
                            string c = bases[i] + "/" + names[n];
                            if (!candidates.Contains(c)) candidates.Add(c);
                        }
                }
                catch { }
                if (!candidates.Contains(url)) candidates.Add(url);

                byte[] bytes = Net.GetBytesAnyList(candidates, Net.MaxExe, 120000);
                if (bytes.Length < 100 * 1024)
                    return new { ok = false, message = "下载到的文件太小，可能不是 exe" };
                if (bytes[0] != 0x4D || bytes[1] != 0x5A)
                    return new { ok = false, message = "下载内容不是 PE 可执行文件" };

                string want = Str(d, "sha256").Trim().ToLowerInvariant();
                string got = Sha256Hex(bytes);
                if (want.Length > 0 && want != got)
                    return new { ok = false, message = "校验失败：sha256 不一致，已丢弃" };

                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                          "NkHub", "update");
                Directory.CreateDirectory(dir);
                string exe = Path.Combine(dir, "nkhub_" + latest + ".exe");
                File.WriteAllBytes(exe, bytes);
                string bat = Path.Combine(dir, "apply-update.bat");
                File.WriteAllText(bat, ApplyBat(exe, ExePath()), new UTF8Encoding(false));

                return new
                {
                    ok = true,
                    file = exe,
                    script = bat,
                    size = bytes.Length,
                    sha256 = got,
                    message = "已下载 v" + latest + "。关掉程序后运行 " + bat + " 完成替换"
                };
            }
            catch (Exception ex) { return new { ok = false, message = "下载失败：" + ex.Message }; }
        }

        static string Sha256Hex(byte[] b)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var h = sha.ComputeHash(b);
                var sb = new StringBuilder();
                foreach (var x in h) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// 替换脚本：等一会儿 → 杀掉旧进程 → 重试覆盖 → 启动新版本 → 自删。
        /// 用 ping 等待而不是 timeout：timeout 在 stdin 被重定向时会直接失败，
        /// 等待就变成 0 秒，紧接着 copy 撞上仍被占用的 exe，替换必然失败（v3.36 实测踩到）。
        /// 内容是纯 ASCII，避免 CMD 编码问题。
        /// </summary>
        static string ApplyBat(string newExe, string oldExe)
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("set LOG=%TEMP%\\nkhub_update.log");
            sb.AppendLine("echo [%date% %time%] start >> \"%LOG%\"");
            sb.AppendLine("ping -n 3 127.0.0.1 >nul");
            sb.AppendLine("taskkill /f /im \"" + Path.GetFileName(oldExe) + "\" >> \"%LOG%\" 2>&1");
            sb.AppendLine("ping -n 3 127.0.0.1 >nul");
            sb.AppendLine("set /a tries=0");
            sb.AppendLine(":retry");
            sb.AppendLine("copy /y \"" + newExe + "\" \"" + oldExe + "\" >> \"%LOG%\" 2>&1");
            sb.AppendLine("if not errorlevel 1 goto ok");
            sb.AppendLine("set /a tries+=1");
            sb.AppendLine("echo retry %tries% >> \"%LOG%\"");
            sb.AppendLine("if %tries% geq 12 goto fail");
            sb.AppendLine("ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("goto retry");
            sb.AppendLine(":ok");
            sb.AppendLine("echo ok >> \"%LOG%\"");
            sb.AppendLine("start \"\" \"" + oldExe + "\"");
            sb.AppendLine("del \"%~f0\"");
            sb.AppendLine("exit /b 0");
            sb.AppendLine(":fail");
            sb.AppendLine("echo FAILED target busy >> \"%LOG%\"");
            sb.AppendLine("echo update failed, log: %LOG%");
            sb.AppendLine("echo new build: " + newExe);
            sb.AppendLine("pause");
            sb.AppendLine("exit /b 1");
            return sb.ToString();
        }

        /// <summary>
        /// v3.39：真正的「一键更新」——启动替换脚本，然后自己退出。
        /// 脚本会等 2 秒杀进程、重试覆盖、启动新版本。
        /// </summary>
        public static object ApplyDownloaded()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                          "NkHub", "update");
                string bat = Path.Combine(dir, "apply-update.bat");
                if (!File.Exists(bat))
                    return new { ok = false, message = "还没有下载好的更新包，先点「检查更新」" };

                var psi = new ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = dir;
                Process.Start(psi);

                // 留 1.5 秒把 HTTP 响应发回去，然后自己退出（脚本接管）
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Thread.Sleep(1500);
                    try { Capture.ExitApp(); } catch { try { Environment.Exit(0); } catch { } }
                });
                return new { ok = true, message = "正在重启并替换为新版本…" };
            }
            catch (Exception ex) { return new { ok = false, message = "启动替换失败：" + ex.Message }; }
        }

        /// <summary>在线图标：data\icons_online\<name></summary>
        public static string OnlineIconPath(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return null;
                string p = Path.Combine(Store.DataDir, "icons_online", name);
                return File.Exists(p) ? p : null;
            }
            catch { return null; }
        }

        // ---------- 反馈回传 ----------
        public static int PendingFeedback()
        {
            try
            {
                var list = LoadOutbox();
                return list.Count;
            }
            catch { return 0; }
        }

        static string OutboxPath()
        {
            return Path.Combine(Store.DataDir, "feedback_outbox.json");
        }

        static List<Dictionary<string, object>> LoadOutbox()
        {
            try
            {
                string p = OutboxPath();
                if (!File.Exists(p)) return new List<Dictionary<string, object>>();
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
                object arr;
                if (d != null && d.TryGetValue("items", out arr))
                    return Store.Ser.ConvertToType<List<Dictionary<string, object>>>(arr)
                           ?? new List<Dictionary<string, object>>();
            }
            catch { }
            return new List<Dictionary<string, object>>();
        }

        static void SaveOutbox(List<Dictionary<string, object>> list)
        {
            var d = new Dictionary<string, object> { { "items", list } };
            File.WriteAllText(OutboxPath(), Store.Ser.Serialize(d), new UTF8Encoding(false));
        }

        /// <summary>本地保存反馈时同时入队，等待回传</summary>
        public static void EnqueueFeedback(Dictionary<string, object> item)
        {
            try
            {
                lock (FbLock)
                {
                    var list = LoadOutbox();
                    list.Add(item);
                    if (list.Count > 200) list.RemoveRange(0, list.Count - 200);
                    SaveOutbox(list);
                }
            }
            catch { }
        }

        static readonly object FbLock = new object();

        /// <summary>把待发反馈推送出去；成功清空队列</summary>
        public static object PushFeedback()
        {
            try
            {
                string url = (Capture.FeedbackUrl ?? "").Trim();
                if (url.Length == 0) return new { ok = false, message = "还没有配置反馈接收地址" };
                List<Dictionary<string, object>> list;
                lock (FbLock) list = LoadOutbox();
                if (list.Count == 0) return new { ok = true, sent = 0, message = "没有待上传的反馈" };

                // 特例：https://ntfy.sh/<主题> —— 不用注册、不用服务器，管理员关注主题即可收推送。
                // ntfy 的发布接口是 POST 根路径 + JSON 里的 topic 字段，不能直接 POST 到 /<topic>。
                string ntfyTopic;
                if (IsNtfy(url, out ntfyTopic))
                {
                    string msg = BuildNtfyMessage(list);
                    var payload = new Dictionary<string, object>
                    {
                        { "topic", ntfyTopic },
                        { "title", "NkHub 反馈 · " + list.Count + " 条" },
                        { "message", msg },
                        { "tags", new[] { "inbox_tray" } },
                        { "priority", 3 }
                    };
                    Net.PostJson("https://ntfy.sh", Store.Ser.Serialize(payload), 15000);
                    lock (FbLock) SaveOutbox(new List<Dictionary<string, object>>());
                    return new { ok = true, sent = list.Count, message = "已推送 " + list.Count + " 条到 ntfy 主题 " + ntfyTopic };
                }

                var body = new Dictionary<string, object>
                {
                    { "version", Version },
                    { "client", ClientId() },
                    { "items", list }
                };
                string resp = Net.PostJson(url, Store.Ser.Serialize(body), 12000);
                bool ok = resp.IndexOf("\"ok\":true", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          resp.Trim().Length == 0;
                if (!ok && resp.IndexOf("\"id\":", StringComparison.Ordinal) >= 0) ok = true;   // ntfy 风格响应
                if (!ok) return new { ok = false, message = "服务器返回异常：" + Shrink(resp, 120) };

                lock (FbLock) SaveOutbox(new List<Dictionary<string, object>>());
                return new { ok = true, sent = list.Count, message = "已上传 " + list.Count + " 条反馈" };
            }
            catch (Exception ex) { return new { ok = false, message = "上传失败：" + ex.Message }; }
        }

        /// <summary>识别 https://ntfy.sh/&lt;topic&gt; 形式</summary>
        static bool IsNtfy(string url, out string topic)
        {
            topic = "";
            try
            {
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
                string host = (u.Host ?? "").ToLowerInvariant();
                if (host != "ntfy.sh" && !host.EndsWith(".ntfy.sh")) return false;
                string p = (u.AbsolutePath ?? "").Trim('/');
                if (p.Length == 0) return false;
                topic = p;
                return true;
            }
            catch { return false; }
        }

        static string BuildNtfyMessage(List<Dictionary<string, object>> list)
        {
            var sb = new StringBuilder();
            foreach (var it in list)
            {
                object v;
                string kind = it.TryGetValue("kind", out v) ? Convert.ToString(v) : "";
                string text = it.TryGetValue("text", out v) ? Convert.ToString(v) : "";
                string contact = it.TryGetValue("contact", out v) ? Convert.ToString(v) : "";
                string time = it.TryGetValue("time", out v) ? Convert.ToString(v) : "";
                string ver = it.TryGetValue("version", out v) ? Convert.ToString(v) : "";
                sb.Append("【").Append(kind).Append("】").Append(text);
                if (!string.IsNullOrEmpty(contact)) sb.Append("\n联系：").Append(contact);
                sb.Append("\n").Append(time).Append(" · ").Append(ver).Append("\n\n");
                if (sb.Length > 3300) break;      // ntfy 单条上限约 4 KB
            }
            return Shrink(sb.ToString(), 3500);
        }

        /// <summary>匿名客户端标识：随机生成一次，存 data\client_id.txt（不含任何用户信息）</summary>
        public static string ClientId()
        {
            try
            {
                string p = Path.Combine(Store.DataDir, "client_id.txt");
                if (File.Exists(p))
                {
                    string s = File.ReadAllText(p, Encoding.UTF8).Trim();
                    if (s.Length >= 8) return s;
                }
                string id = Guid.NewGuid().ToString("N").Substring(0, 16);
                File.WriteAllText(p, id, new UTF8Encoding(false));
                return id;
            }
            catch { return "unknown"; }
        }

        static string Shrink(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        public static object Status()
        {
            return new
            {
                ok = true,
                version = Version,
                updateBase = Capture.UpdateBase ?? "",
                feedbackUrl = Capture.FeedbackUrl ?? "",
                autoCheck = Capture.AutoCheckUpdate,
                pendingFeedback = PendingFeedback(),
                itemsOnline = CountOnlineItems(),
                exe = ExePath()
            };
        }

        static int CountOnlineItems()
        {
            try
            {
                string p = Path.Combine(Store.DataDir, "items_online.json");
                if (!File.Exists(p)) return 0;
                var d = Store.Ser.Deserialize<Dictionary<string, ItemMeta>>(File.ReadAllText(p, Encoding.UTF8));
                return d == null ? 0 : d.Count;
            }
            catch { return 0; }
        }
    }

    // ==================== 模块宿主（v3.46）====================
    /// <summary>
    /// 插件模块：每个模块是**独立进程**，主程序只负责启动/健康检查/反向代理/重启。
    /// 这样某个模块崩溃（甚至被杀）不会影响主程序和其它模块。
    ///
    /// 目录结构：
    ///   modules\<id>\module.json
    ///   modules\<id>\<entry>.exe        ← 模块自己监听 127.0.0.1:{port}
    ///   modules\<id>\panel.html         ← 可选，模块设置界面
    ///
    /// module.json:
    ///   { "id":"demo", "name":"示例模块", "version":"1.0.0",
    ///     "entry":"demo.exe", "panel":"panel.html", "health":"/health",
    ///     "autoStart":true, "permissions":["store.read"] }
    ///
    /// 主程序路由：
    ///   GET  /api/modules                      列表 + 状态
    ///   POST /api/modules/{id}/start|stop|restart
    ///   POST /api/modules/{id}/enable|disable
    ///   POST /api/modules/{id}/uninstall
    ///   ANY  /api/m/{id}/<path>                反向代理到模块
    /// </summary>
    public static class Modules
    {
        public class Mod
        {
            public string id, name, version, entry, panel, health, dir;
            public bool autoStart;
            public List<string> permissions = new List<string>();
            public int port;
            public string status = "stopped";   // stopped / running / error
            public string lastError = "";
            public Process proc;
            public DateTime startedAt;
            public int restarts;
        }

        static readonly object Lock = new object();
        public static readonly List<Mod> All = new List<Mod>();
        static bool _loaded;

        static string ModulesRoot()
        {
            string a = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "modules");
            if (Directory.Exists(a)) return a;
            string b = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                    "NkHub", "modules");
            return Directory.Exists(b) ? b : a;
        }

        static string StatePath()
        {
            return Path.Combine(Store.DataDir, "modules.json");
        }

        static Dictionary<string, bool> LoadEnabled()
        {
            var d = new Dictionary<string, bool>();
            try
            {
                string p = StatePath();
                if (!File.Exists(p)) return d;
                var o = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
                object arr;
                if (o != null && o.TryGetValue("enabled", out arr))
                {
                    var m = arr as Dictionary<string, object>;
                    if (m != null)
                        foreach (var kv in m) d[kv.Key] = Convert.ToBoolean(kv.Value);
                }
            }
            catch { }
            return d;
        }

        static void SaveEnabled()
        {
            try
            {
                var m = new Dictionary<string, object>();
                lock (Lock) foreach (var x in All) m[x.id] = x.autoStart;
                var o = new Dictionary<string, object> { { "enabled", m } };
                File.WriteAllText(StatePath(), Store.Ser.Serialize(o), new UTF8Encoding(false));
            }
            catch { }
        }

        public static void Init()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string root = ModulesRoot();
                if (!Directory.Exists(root)) return;
                var enabled = LoadEnabled();
                foreach (var dir in Directory.GetDirectories(root))
                {
                    string mf = Path.Combine(dir, "module.json");
                    if (!File.Exists(mf)) continue;
                    try
                    {
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(mf, Encoding.UTF8));
                        if (d == null) continue;
                        var mo = new Mod
                        {
                            id = S(d, "id"), name = S(d, "name"), version = S(d, "version"),
                            entry = S(d, "entry"), panel = S(d, "panel"), health = S(d, "health"),
                            dir = dir
                        };
                        if (mo.id.Length == 0) mo.id = Path.GetFileName(dir);
                        if (mo.name.Length == 0) mo.name = mo.id;
                        if (mo.health.Length == 0) mo.health = "/health";
                        object v;
                        if (d.TryGetValue("autoStart", out v)) mo.autoStart = Convert.ToBoolean(v);
                        object arr;
                        if (d.TryGetValue("permissions", out arr))
                        {
                            var list = arr as System.Collections.IEnumerable;
                            if (list != null)
                                foreach (var x in list) mo.permissions.Add(Convert.ToString(x));
                        }
                        bool en;
                        if (enabled.TryGetValue(mo.id, out en)) mo.autoStart = en;
                        lock (Lock) All.Add(mo);
                    }
                    catch { }
                }
                foreach (var m in All.ToArray())
                    if (m.autoStart) ThreadPool.QueueUserWorkItem(_ => { try { Start(m); } catch { } });
            }
            catch { }
        }

        static string S(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        static int NextPort()
        {
            lock (Lock)
            {
                int p = 19100;
                while (true)
                {
                    if (!All.Any(x => x.port == p)) return p;
                    p++;
                }
            }
        }

        public static string Start(Mod m)
        {
            lock (Lock)
            {
                if (m.proc != null && !m.proc.HasExited) return "已在运行";
                string exe = Path.Combine(m.dir, m.entry);
                if (!File.Exists(exe)) { m.status = "error"; m.lastError = "找不到入口：" + exe; return m.lastError; }
                int port = NextPort();
                try
                {
                    var psi = new ProcessStartInfo(exe, "--port " + port);
                    psi.WorkingDirectory = m.dir;
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    m.proc = Process.Start(psi);
                    m.port = port;
                    m.status = "running";
                    m.lastError = "";
                    m.startedAt = DateTime.Now;
                    m.proc.EnableRaisingEvents = true;
                    var captured = m;
                    m.proc.Exited += (s, e) => OnExit(captured);
                    // 健康检查（最多 6 秒）
                    ThreadPool.QueueUserWorkItem(_ => HealthCheck(m));
                    return "已启动 :" + port;
                }
                catch (Exception ex)
                {
                    m.status = "error";
                    m.lastError = ex.Message;
                    return "启动失败：" + ex.Message;
                }
            }
        }

        static void HealthCheck(Mod m)
        {
            for (int i = 0; i < 20; i++)
            {
                Thread.Sleep(300);
                try
                {
                    string txt = Net.GetText("http://127.0.0.1:" + m.port + m.health, 64 * 1024, 1500);
                    if (txt != null) { m.status = "running"; m.lastError = ""; return; }
                }
                catch { }
                lock (Lock) { if (m.proc == null || m.proc.HasExited) break; }
            }
        }

        static void OnExit(Mod m)
        {
            lock (Lock)
            {
                if (m.status == "stopped") return;      // 主动停止
                m.status = "error";
                m.lastError = "模块进程已退出（崩溃或被杀）";
            }
            // 自动重启（最多 3 次，避免死循环）
            if (m.autoStart && m.restarts < 3)
            {
                m.restarts++;
                Thread.Sleep(1500);
                Start(m);
            }
        }

        public static string Stop(Mod m)
        {
            lock (Lock)
            {
                m.status = "stopped";
                try { if (m.proc != null && !m.proc.HasExited) m.proc.Kill(); } catch { }
                m.proc = null;
                return "已停止";
            }
        }

        public static List<object> List()
        {
            lock (Lock)
            {
                return All.Select(m => (object)new
                {
                    id = m.id, name = m.name, version = m.version,
                    status = m.status,
                    running = m.proc != null && !m.proc.HasExited,
                    port = m.port,
                    autoStart = m.autoStart,
                    restarts = m.restarts,
                    lastError = m.lastError,
                    hasPanel = !string.IsNullOrEmpty(m.panel),   // 面板由模块自己提供，不要求文件落在模块目录
                    permissions = m.permissions
                }).ToList();
            }
        }

        public static Mod Find(string id)
        {
            lock (Lock) return All.FirstOrDefault(x => x.id == id);
        }

        /// <summary>反向代理：主程序不影响模块内部逻辑，只转发</summary>
        public static void Proxy(HttpListenerContext ctx, string id, string rest)
        {
            Mod m = Find(id);
            if (m == null) { Write(ctx, "module not found", "text/plain"); return; }
            if (m.status != "running" || m.port == 0) { Write(ctx, "module not running", "text/plain"); return; }
            string url = "http://127.0.0.1:" + m.port + "/" + (rest ?? "").TrimStart('/');
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = ctx.Request.HttpMethod;
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                if (ctx.Request.ContentLength64 > 0)
                {
                    using (var src = ctx.Request.InputStream)
                    using (var ms = new MemoryStream())
                    {
                        src.CopyTo(ms);
                        var body = ms.ToArray();
                        req.ContentType = ctx.Request.ContentType ?? "application/json";
                        req.ContentLength = body.Length;
                        using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                    }
                }
                using (var resp = req.GetResponse())
                    CopyResponse(ctx, resp);
            }
            catch (WebException wex)
            {
                if (wex.Response != null) CopyResponse(ctx, wex.Response);
                else Write(ctx, "module proxy error: " + wex.Message, "text/plain");
            }
            catch (Exception ex) { Write(ctx, "module proxy error: " + ex.Message, "text/plain"); }
        }

        static void CopyResponse(HttpListenerContext ctx, WebResponse resp)
        {
            try
            {
                ctx.Response.StatusCode = (int)((HttpWebResponse)resp).StatusCode;
                string ct = resp.ContentType;
                ctx.Response.ContentType = string.IsNullOrEmpty(ct) ? "application/json" : ct;
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    var b = ms.ToArray();
                    ctx.Response.ContentLength64 = b.Length;
                    ctx.Response.OutputStream.Write(b, 0, b.Length);
                }
                ctx.Response.OutputStream.Close();
            }
            catch { }
        }

        static void Write(HttpListenerContext ctx, string text, string ct)
        {
            var b = Encoding.UTF8.GetBytes(text);
            try { ctx.Response.ContentType = ct; ctx.Response.ContentLength64 = b.Length; ctx.Response.OutputStream.Write(b, 0, b.Length); ctx.Response.OutputStream.Close(); } catch { }
        }

        public static string SetEnabled(string id, bool on)
        {
            Mod m = Find(id);
            if (m == null) return "找不到模块";
            m.autoStart = on;
            SaveEnabled();
            if (on) Start(m); else Stop(m);
            return on ? "已启用并启动" : "已停用";
        }

        public static string Uninstall(string id)
        {
            Mod m = Find(id);
            if (m == null) return "找不到模块";
            Stop(m);
            try
            {
                lock (Lock) All.Remove(m);
                SaveEnabled();
                Directory.Delete(m.dir, true);
                return "已卸载（目录已删除）";
            }
            catch (Exception ex) { return "卸载失败：" + ex.Message; }
        }

    }

    // ==================== 抓包引擎 ====================
    public static class Capture
    {
        public const byte XorKey = 0xA5;

        public static volatile bool Running;
        public static Form MainWindow;
        public static volatile bool ExitRequested;
        public static bool CaptureChest = true;    // 箱子采集开关
        public static bool CaptureChat = false;    // 聊天抓包开关

        /// <summary>关窗行为：true = 最小化到托盘（默认），false = 直接退出</summary>
        public static bool MinimizeToTray = true;
        // v3.34：本地登录已移除，settings.json 里的 autoLogin / autoLoginUser 不再读写（老文件里的键会被忽略）
        // v3.35：在线功能配置（空 = 不联网）
        public static bool AutoImportChest = true;   // 抓包后自动写进箱子内容（v3.40）
        public static bool AutoCaptureChest = true;  // 开机自动抓箱子（v0.14.0：原 autoCapture 拆成两路）
        public static bool AutoCaptureChat = true;   // 开机自动抓聊天（v0.14.0：由「聊天分析」页开关控制）
        // v3.99：相对游戏窗口左上角的坐标，换窗口位置不用重新标定
        public static string ServerName = "";        // 当前区服名（聊天归属用，v3.40）
        // v4.37：GitHub 为主源（发版会同步推上去），Gitee 镜像作备用；用户清空则完全不联网
        // 之前 Gitee 为主，但镜像长期停在 3.45，导致更新检查永远看不到新版本
        public static string UpdateBase = "https://raw.githubusercontent.com/YanTian-happy/NKhub/main/docs";
        public static string UpdateBaseAlt = "https://gitee.com/YanT114514/nkhub/raw/main/docs";
        public static string FeedbackUrl = "";
        public static bool AutoCheckUpdate = true;
        static string _settingsPath = "";

        /// <summary>读取本地设置（%APPDATA%\NkHub\data\settings.json）</summary>
        public static void InitSettings(string dataDir)
        {
            try
            {
                _settingsPath = Path.Combine(dataDir, "settings.json");
                if (!File.Exists(_settingsPath)) return;
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(_settingsPath, Encoding.UTF8));
                object v;
                if (d != null && d.TryGetValue("minimizeToTray", out v))
                    MinimizeToTray = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("autoImportChest", out v))
                    AutoImportChest = Convert.ToBoolean(v);
                // v0.14.0：旧的单一 autoCapture 拆成箱子/聊天两路，老配置文件按原值迁移
                if (d != null && d.TryGetValue("autoCapture", out v))
                    AutoCaptureChest = AutoCaptureChat = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("autoCaptureChest", out v))
                    AutoCaptureChest = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("autoCaptureChat", out v))
                    AutoCaptureChat = Convert.ToBoolean(v);
                if (d != null && d.TryGetValue("serverName", out v))
                    ServerName = Convert.ToString(v) ?? "";
                if (d != null && d.TryGetValue("updateBase", out v))
                    UpdateBase = Convert.ToString(v) ?? "";
                if (d != null && d.TryGetValue("updateBaseAlt", out v))
                    UpdateBaseAlt = Convert.ToString(v) ?? "";
                if (d != null && d.TryGetValue("feedbackUrl", out v))
                    FeedbackUrl = Convert.ToString(v) ?? "";
                if (d != null && d.TryGetValue("autoCheckUpdate", out v))
                    AutoCheckUpdate = Convert.ToBoolean(v);
                AutoClick.Load(d);   // v0.17.0：连点配置（启动后是否自动开跑由 clickerAutoRun 决定）
            }
            catch { }
        }

        /// <summary>保存设置并回写到 settings.json</summary>
        public static object SaveSettings(Dictionary<string, object> d)
        {
            try
            {
                // 先算到局部变量：校验不过时不能把内存里的设置改脏（v3.35 踩过：
                // 填了个 http://evil.example.com 被拒绝保存，界面却显示成这个地址）
                bool minimize = MinimizeToTray;
                bool autoCheck = AutoCheckUpdate;
                string updateBase = UpdateBase ?? "";
                string updateBaseAlt = UpdateBaseAlt ?? "";
                string feedbackUrl = FeedbackUrl ?? "";

                if (d != null && d.ContainsKey("minimizeToTray"))
                    minimize = Convert.ToBoolean(d["minimizeToTray"]);
                bool autoImport = AutoImportChest;
                bool autoChest = AutoCaptureChest;
                bool autoChat = AutoCaptureChat;
                string serverName = ServerName ?? "";
                if (d != null && d.ContainsKey("autoImportChest"))
                    autoImport = Convert.ToBoolean(d["autoImportChest"]);
                // v0.14.0：兼容旧前端仍提交单一 autoCapture 的情况，两路一起改
                if (d != null && d.ContainsKey("autoCapture"))
                {
                    autoChest = autoChat = Convert.ToBoolean(d["autoCapture"]);
                }
                if (d != null && d.ContainsKey("autoCaptureChest"))
                    autoChest = Convert.ToBoolean(d["autoCaptureChest"]);
                if (d != null && d.ContainsKey("autoCaptureChat"))
                    autoChat = Convert.ToBoolean(d["autoCaptureChat"]);
                if (d != null && d.ContainsKey("serverName"))
                    serverName = (Convert.ToString(d["serverName"]) ?? "").Trim();
                if (d != null && d.ContainsKey("updateBase"))
                    updateBase = Online.NormalizeBase(Convert.ToString(d["updateBase"]));
                if (d != null && d.ContainsKey("updateBaseAlt"))
                    updateBaseAlt = Online.NormalizeBase(Convert.ToString(d["updateBaseAlt"]));
                if (d != null && d.ContainsKey("feedbackUrl"))
                    feedbackUrl = (Convert.ToString(d["feedbackUrl"]) ?? "").Trim();
                if (d != null && d.ContainsKey("autoCheckUpdate"))
                    autoCheck = Convert.ToBoolean(d["autoCheckUpdate"]);

                // 地址只接受 https（或本机 http），存之前就挡掉，别等到请求时才报错
                if (updateBase.Length > 0 && !Net.Allowed(updateBase))
                    return new { ok = false, message = "更新源必须是 https 地址（本机调试可用 http://127.0.0.1）" };
                if (updateBaseAlt.Length > 0 && !Net.Allowed(updateBaseAlt))
                    return new { ok = false, message = "备用更新源必须是 https 地址" };
                if (feedbackUrl.Length > 0 && !Net.Allowed(feedbackUrl))
                    return new { ok = false, message = "反馈地址必须是 https 地址（本机调试可用 http://127.0.0.1）" };

                MinimizeToTray = minimize;
                AutoImportChest = autoImport;
                AutoCaptureChest = autoChest;
                AutoCaptureChat = autoChat;
                ServerName = serverName;
                AutoCheckUpdate = autoCheck;
                UpdateBase = updateBase;
                UpdateBaseAlt = updateBaseAlt;
                FeedbackUrl = feedbackUrl;

                // v0.14.0：切开关立刻改变抓包范围（共用一个抓包，两个插件分开收数据），不用重启
                string captureMsg = "";
                try
                {
                    bool touched = d != null && (d.ContainsKey("autoCaptureChest") ||
                                                 d.ContainsKey("autoCaptureChat") ||
                                                 d.ContainsKey("autoCapture") ||
                                                 d.ContainsKey("autoImportChest"));
                    if (touched) captureMsg = Capture.ApplyModuleSwitches(AutoCaptureChest, AutoCaptureChat);
                }
                catch (Exception ex2) { captureMsg = "抓包切换失败：" + ex2.Message; }

                if (_settingsPath.Length == 0)
                    _settingsPath = Path.Combine(Store.DataDir, "settings.json");

                var o = new Dictionary<string, object>
                {
                    { "minimizeToTray", MinimizeToTray },
                    { "autoImportChest", AutoImportChest },
                    { "autoCaptureChest", AutoCaptureChest },
                    { "autoCaptureChat", AutoCaptureChat },
                    { "serverName", ServerName ?? "" },
                    { "updateBase", UpdateBase ?? "" },
                    { "updateBaseAlt", UpdateBaseAlt ?? "" },
                    { "feedbackUrl", FeedbackUrl ?? "" },
                    { "autoCheckUpdate", AutoCheckUpdate }
                };
                // v0.17.0：把连点配置一起写进去，否则这个接口一保存会把连点设置冲掉
                o["clickerKey"] = AutoClick.Key;
                o["clickerMode"] = AutoClick.Mode;
                o["clickerIntervalMs"] = AutoClick.Interval;
                o["clickerRandom"] = AutoClick.RandomOn;
                o["clickerRandomPercent"] = AutoClick.RandomPercent;
                o["clickerHoldMs"] = AutoClick.HoldMs;
                o["clickerFx"] = AutoClick.Fx;
                o["clickerFy"] = AutoClick.Fy;
                o["clickerPid"] = AutoClick.BindPid;
                o["clickerAutoRun"] = AutoClick.AutoRun;
                File.WriteAllText(_settingsPath, Store.Ser.Serialize(o), new UTF8Encoding(false));
                string msg;
                if (!MinimizeToTray) msg = "关窗将直接退出程序";
                else msg = "关窗将最小化到托盘";
                return new
                {
                    ok = true,
                    message = msg,
                    minimizeToTray = MinimizeToTray,
                    autoImportChest = AutoImportChest,
                    autoCaptureChest = AutoCaptureChest,
                    autoCaptureChat = AutoCaptureChat,
                    capture = captureMsg,
                    serverName = ServerName ?? "",
                    updateBase = UpdateBase ?? "",
                updateBaseAlt = UpdateBaseAlt ?? "",
                    feedbackUrl = FeedbackUrl ?? "",
                    autoCheckUpdate = AutoCheckUpdate
                };
            }
            catch (Exception ex) { return new { ok = false, message = "保存失败：" + ex.Message }; }
        }

        public static object SettingsJson()
        {
            return new
            {
                minimizeToTray = MinimizeToTray,
                autoImportChest = AutoImportChest,
                autoCaptureChest = AutoCaptureChest,
                autoCaptureChat = AutoCaptureChat,
                serverName = ServerName ?? "",
                updateBase = UpdateBase ?? "",
                updateBaseAlt = UpdateBaseAlt ?? "",
                feedbackUrl = FeedbackUrl ?? "",
                autoCheckUpdate = AutoCheckUpdate,
                chatDir = Store.ChatDir ?? ""      // 供前端回填，别在 HTML 里硬编码路径
            };
        }

        /// <summary>v4.02：原始聊天候选（诊断频道编号用，最多 300 条）</summary>
        public static readonly List<object> RawChatCandidates = new List<object>();

        public static void AddRawCandidate(int ch, string content, string headHex)
        {
            lock (RawChatCandidates)
            {
                if (RawChatCandidates.Count > 300) RawChatCandidates.RemoveAt(0);
                RawChatCandidates.Add(new
                {
                    t = DateTime.Now.ToString("HH:mm:ss"),
                    ch,
                    content = content ?? "",
                    head = headHex ?? ""
                });
                // v0.14.0 诊断：本次运行解析到的频道理（4=公屏 3=附近 …）
                RawChCounts[ch] = (RawChCounts.ContainsKey(ch) ? RawChCounts[ch] : 0) + 1;
            }
        }

        /// <summary>v0.14.0：本次运行各频道解析次数，聊天页「运行诊断」里显示</summary>
        public static readonly Dictionary<int, int> RawChCounts = new Dictionary<int, int>();

        public static readonly List<ChatEntry> LiveChats = new List<ChatEntry>();
        // v0.14.0：去重键加上频道 + 时间窗。原来是 uid|正文 永久去重，
        // 同一个人在公会/队伍发过一句，再发到附近就被当成重复丢掉（附近=0 的根因）。
        static readonly Dictionary<string, DateTime> _chatSeen = new Dictionary<string, DateTime>();
        static bool ChatDup(string uid, string channel, string content)
        {
            string key = (channel ?? "") + "|" + (uid ?? "") + "|" + (content ?? "").Trim();
            DateTime last;
            DateTime now = DateTime.Now;
            bool dup = _chatSeen.TryGetValue(key, out last) && (now - last).TotalSeconds < 3;
            _chatSeen[key] = now;
            if (_chatSeen.Count > 4000)
            {
                var stale = new List<string>();
                foreach (var kv in _chatSeen)
                    if ((now - kv.Value).TotalSeconds > 60) stale.Add(kv.Key);
                foreach (var k in stale) _chatSeen.Remove(k);
                if (_chatSeen.Count > 6000) _chatSeen.Clear();
            }
            return dup;
        }
        public static readonly object ChatLock = new object();
        public static string Status = "未启动";
        public static string LearnDir = "";
        public static long Packets, TcpFrames, Matched, Bytes;
        public static DateTime StartedAt;
        public static string FilterIp = "";
        public static int FilterPort = 0;
        public static bool AllTraffic;

        static Socket _sock;
        static Thread _th;
        static Thread _flushTh;
        static readonly object Lock = new object();
        static StreamWriter _dump;
        static readonly List<Candidate> Cand = new List<Candidate>();
        static int _candId;

        // ---- 流重组与箱子重建 ----
        public static readonly Dictionary<string, StreamBuf> Streams = new Dictionary<string, StreamBuf>();
        public static readonly Dictionary<string, CapturedChest> Chests = new Dictionary<string, CapturedChest>();
        public const int MaxStreamBytes = 4 * 1024 * 1024;

        /// <summary>v4.03：XMPP(5222) 单独缓冲，附近/队伍等频道走这里，XML 明文</summary>
        public class XmppBuf
        {
            public byte[] Buf = new byte[0];
            public int Scanned;
        }

        public static readonly Dictionary<string, XmppBuf> XmppStreams = new Dictionary<string, XmppBuf>();

        public class StreamBuf
        {
            public MemoryStream Buf = new MemoryStream();
            public int Scanned;                 // 容器扫描位置
            public int ChatScanned;             // 聊天扫描位置
            // 跨帧续接状态
            public int pcx, pcy, pcz;
            public bool HasPos;                 // 是否解析到过玩家位置（否则坐标未知）
            // v3.70 重构：流式累积器（不依赖任何外层包裹格式）
            public Dictionary<int, string[]> Items = new Dictionary<int, string[]>();
            public Dictionary<int, string> Elf = new Dictionary<int, string>();
            public int CurX, CurY, CurZ;
            public bool CurHasPos;
            public bool IsShelf;   // v4.30：这一段里出现了「价格物品」字段 → 杂货架
            public Dictionary<int, int> Dur = new Dictionary<int, int>();      // v0.10.12 槽位→已损耗耐久
            public Dictionary<int, string> Gems = new Dictionary<int, string>(); // v0.10.12 槽位→宝石载荷
            public Dictionary<int, string> Ench = new Dictionary<int, string>(); // v0.10.13 槽位→词条 id 列表（逗号分隔）
            public bool CurIsContainer;   // v4.32：坐标后面紧跟 0x12 长度域 = 容器报文（可能是空箱子）
            public DateTime LastItemAt = DateTime.MinValue;
            public int StreamScan;              // 已扫到的字节位置
        }

        public class CapturedChest
        {
            public string Sig = "";
            public string Name = "";   // 用户命名
            public int cx, cy, cz;     // 容器包自带的方块坐标（v3.37 起精确到箱子）
            public bool HasCoord;      // false = 没解析到坐标，界面显示「未知」而不是 0,0,0
            public bool Stall;         // v4.29：同一段字节里出现了摊位方块 id（default:stall*）
            public Dictionary<int, string[]> Slots = new Dictionary<int, string[]>(); // slot -> [itemId, count]
            public Dictionary<int, string> Elf = new Dictionary<int, string>();        // v3.91: slot -> code|suit|lvl|raw
            public Dictionary<int, int> Dur = new Dictionary<int, int>();              // v0.10.12: slot -> 已损耗耐久
            public Dictionary<int, string> Gems = new Dictionary<int, string>();       // v0.10.12: slot -> uid|id:lvl,...
            public Dictionary<int, string> Ench = new Dictionary<int, string>();       // v0.10.13: slot -> 词条id,词条id
            public DateTime First = DateTime.Now;
            public DateTime Last = DateTime.Now;
            public int CoordHits;
            public string Coord { get { return cx + "," + cy + "," + cz; } }
        }

        // 物品 id：命名空间:名称，如 default:alcohol / farming:tomato
        /// <summary>
        /// v0.11.4：玩家装备栏/资料面板会被伪装成容器抓进来。
        /// 判据（据游戏规则）：精灵装备 **等级 0 不绑定**（可以放进箱子），
        /// **等级 ≥ 1 就绑定到玩家**，不可能出现在箱子里。
        /// 所以只要发现「等级 ≥ 1 的精灵装备」，这个容器就是玩家面板，整段丢弃。
        /// 数据里精灵等级来自 field19 的 elf 解析（code|suit|lvl|raw）。
        /// </summary>
        static bool LooksLikePlayerPanel(Dictionary<int, string[]> slots, Dictionary<int, string> elf)
        {
            if (slots == null) return false;
            foreach (var kv in slots)
            {
                string id = (kv.Value != null && kv.Value.Length > 0) ? (kv.Value[0] ?? "") : "";
                if (id.IndexOf("fairy_equip_", StringComparison.Ordinal) < 0) continue;
                int lvl = 0;
                string ev;
                if (elf != null && elf.TryGetValue(kv.Key, out ev) && !string.IsNullOrEmpty(ev))
                {
                    var p = ev.Split('|');
                    if (p.Length >= 3) int.TryParse(p[2], out lvl);
                }
                if (lvl >= 1) return true;   // 已绑定 → 玩家面板
            }
            // v0.11.5：玩家装备栏只有 6 个部位（头/身/腿/脚/副手/戒指），
            // 且清一色是装备。真箱子最少 8 格、物品混杂。
            if (false && slots.Count > 0 && slots.Count <= 6)   // v0.11.6 停用：真箱子只有 3~5 件装备时会被误删
            {
                bool allEquip = true;
                foreach (var kv in slots)
                {
                    string id2 = (kv.Value != null && kv.Value.Length > 0) ? (kv.Value[0] ?? "") : "";
                    if (!(id2.StartsWith("weaponry:", StringComparison.Ordinal) ||
                          id2.StartsWith("armory:", StringComparison.Ordinal)))
                    { allEquip = false; break; }
                }
                if (allEquip) return true;
            }
            return false;
        }

        /// <summary>被丢弃的「玩家装备栏」次数</summary>
        public static long PlayerPanelSkipped = 0;
        /// <summary>最近一个容器的类型值（7/8=30格储物箱，28=150格海盗箱；0=未知）</summary>
        public static int ContainerType = 0;

        static readonly Regex ItemRx = new Regex(
            @"^[a-z][a-z0-9_]{1,15}:[a-z0-9_]+$", RegexOptions.Compiled);

        // ---- 持久化 ----
        static string _storePath = "";
        static volatile bool _dirty;

        public static void InitStorage(string baseDir)
        {
            string dir = Store.DataDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            _storePath = Path.Combine(dir, "captured.json");
            Load();
        }

        static void Load()
        {
            try
            {
                if (_storePath.Length == 0 || !File.Exists(_storePath)) return;
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(
                    File.ReadAllText(_storePath, Encoding.UTF8));
                object arr;
                if (!d.TryGetValue("containers", out arr)) return;
                var list = arr as System.Collections.IEnumerable;
                if (list == null) return;
                int n = 0;
                foreach (var o in list)
                {
                    var m = o as Dictionary<string, object>;
                    if (m == null) continue;
                    var cc = new CapturedChest
                    {
                        Sig = Str(m, "key"),
                        Name = Str(m, "name"),
                        cx = Int(m, "x"), cy = Int(m, "y"), cz = Int(m, "z"),
                        CoordHits = Int(m, "hits"),
                        HasCoord = Str(m, "hasCoord") == "True"
                    };
                    // 老数据没有 hasCoord 字段：坐标非 0 就当成有效，避免升级后全显示「未知」
                    if (!cc.HasCoord && (cc.cx != 0 || cc.cy != 0 || cc.cz != 0)) cc.HasCoord = true;
                    DateTime dt;
                    if (DateTime.TryParse(Str(m, "first"), out dt)) cc.First = dt;
                    if (DateTime.TryParse(Str(m, "last"), out dt)) cc.Last = dt;
                    object do2;
                    if (m.TryGetValue("dur", out do2) && do2 is System.Collections.IEnumerable)
                    {
                        foreach (var di in (System.Collections.IEnumerable)do2)
                        {
                            var dm = di as Dictionary<string, object>;
                            if (dm == null) continue;
                            int dv = Int(dm, "val");
                            if (dv > 0) cc.Dur[Int(dm, "slot")] = dv;
                        }
                    }
                    object eo2;
                    if (m.TryGetValue("ench", out eo2) && eo2 is System.Collections.IEnumerable)
                    {
                        foreach (var ei in (System.Collections.IEnumerable)eo2)
                        {
                            var em = ei as Dictionary<string, object>;
                            if (em == null) continue;
                            string ev = Str(em, "val");
                            if (!string.IsNullOrEmpty(ev)) cc.Ench[Int(em, "slot")] = ev;
                        }
                    }
                    object go2;
                    if (m.TryGetValue("gems", out go2) && go2 is System.Collections.IEnumerable)
                    {
                        foreach (var gi in (System.Collections.IEnumerable)go2)
                        {
                            var gm = gi as Dictionary<string, object>;
                            if (gm == null) continue;
                            string gv = Str(gm, "val");
                            if (!string.IsNullOrEmpty(gv)) cc.Gems[Int(gm, "slot")] = gv;
                        }
                    }
                    object eo;
                    if (m.TryGetValue("elf", out eo) && eo is System.Collections.IEnumerable)
                    {
                        foreach (var ei in (System.Collections.IEnumerable)eo)
                        {
                            var em = ei as Dictionary<string, object>;
                            if (em == null) continue;
                            string eval = Str(em, "val");
                            if (!string.IsNullOrEmpty(eval)) cc.Elf[Int(em, "slot")] = eval;
                        }
                    }
                    object so;
                    if (m.TryGetValue("slots", out so) && so is System.Collections.IEnumerable)
                    {
                        foreach (var si in (System.Collections.IEnumerable)so)
                        {
                            var sm = si as Dictionary<string, object>;
                            if (sm == null) continue;
                            int slot = Int(sm, "slot");
                            cc.Slots[slot] = new[] { Str(sm, "id"), Int(sm, "count").ToString() };
                        }
                    }
                    if (cc.Sig.Length > 0 && cc.Slots.Count > 0) { Chests[cc.Sig] = cc; n++; }
                }
                Status = n > 0 ? ("已载入 " + n + " 个历史箱子") : Status;
            }
            catch { /* 损坏则忽略 */ }
        }

        static string Str(Dictionary<string, object> m, string k)
        {
            object v; return (m.TryGetValue(k, out v) && v != null) ? Convert.ToString(v) : "";
        }
        static int Int(Dictionary<string, object> m, string k)
        {
            object v; if (!m.TryGetValue(k, out v) || v == null) return 0;
            int x; int.TryParse(Convert.ToString(v), out x); return x;
        }

        public static void Save(bool force = false)
        {
            if (_storePath.Length == 0) return;
            if (!_dirty && !force) return;
            try
            {
                List<object> list;
                lock (Lock)
                {
                    list = Chests.Values.Select(c => (object)new
                    {
                        key = c.Sig,
                        name = c.Name,
                        x = c.cx, y = c.cy, z = c.cz,
                        hasCoord = c.HasCoord,
                        first = c.First.ToString("o"),
                        last = c.Last.ToString("o"),
                        hits = c.CoordHits,
                        slots = c.Slots.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, id = k.Value[0], count = long.Parse(k.Value[1]) })
                                 .ToList(),
                        // v0.10.08：附魔/宝石信息也要落盘，否则重启后装备详情全空
                        elf = c.Elf.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, val = k.Value }).ToList(),
                        // v0.10.12：耐久（已损耗）与宝石载荷也要落盘
                        dur = c.Dur.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, val = k.Value }).ToList(),
                        gems = c.Gems.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, val = k.Value }).ToList(),
                        ench = c.Ench.OrderBy(k => k.Key)
                                 .Select(k => new { slot = k.Key, val = k.Value }).ToList()
                    }).ToList();
                }
                var json = Store.Ser.Serialize(new { version = 1, savedAt = DateTime.Now.ToString("o"), containers = list });
                string tmp = _storePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(_storePath)) File.Delete(_storePath);
                File.Move(tmp, _storePath);
                _dirty = false;
            }
            catch { }
        }

        public static string Rename(string key, string name)
        {
            lock (Lock)
            {
                CapturedChest c;
                if (!Chests.TryGetValue(key, out c)) return "未找到该箱子";
                c.Name = (name ?? "").Trim();
                _dirty = true;
            }
            Save();
            return "已命名";
        }

        public static string Delete(string key)
        {
            lock (Lock)
            {
                if (!Chests.Remove(key)) return "未找到该箱子";
                _dirty = true;
            }
            Save();
            return "已删除";
        }

        /// <summary>v3.54：按连接统计流量，用来判断「开箱数据走哪条连接」</summary>
        public class FlowStat
        {
            public string key;
            public string remote;      // 对端 ip:port（只保留服务器一侧）
            public long frames, bytes, hits;
            public DateTime first, last;
        }

        public static readonly Dictionary<string, FlowStat> Flows = new Dictionary<string, FlowStat>();

        public class Candidate
        {
            public int id;
            public string time;
            public string dir;
            public int length;
            public int itemHits;
            public string sample;      // 提取到的 default: 串
            public string hexHead;
        }

        /// <summary>
        /// v3.47：开机即抓包。新手不用理解 IP/端口/开关，直接全量抓，箱子聊天一起收。
        /// 失败（没管理员权限等）只记状态，不弹窗、不影响启动。
        /// </summary>
        public static string AutoStart()
        {
            try
            {
                if (!AutoCaptureChest && !AutoCaptureChat) return "已关闭开机抓包";
                if (Running) return "已在抓包";
                CaptureChest = AutoCaptureChest;
                CaptureChat = AutoCaptureChat;
                return Start("", 0, true);
            }
            catch (Exception ex) { return "自动抓包失败：" + ex.Message; }
        }

        /// <summary>
        /// v0.14.0：两个插件共用一个抓包，各自决定要不要收数据。
        /// 前端切开关时立刻生效——不再需要重启程序才是新范围。
        /// </summary>
        public static string ApplyModuleSwitches(bool chest, bool chat)
        {
            CaptureChest = chest;
            CaptureChat = chat;
            if (!chest && !chat)
            {
                if (Running) Stop();
                Status = "已停止（两个插件都关了）";
                return "两个插件都关闭，抓包已停止";
            }
            if (Running)
            {
                Status = "抓包中（" + (CaptureChest ? "箱子" : "") +
                         (CaptureChat ? (CaptureChest ? "＋聊天" : "聊天") : "") + "）";
                return "抓包范围已切换：" + Status;
            }
            return Start("", 0, true);
        }

        public static string Start(string serverIp, int port, bool all)
        {
            if (Running) return "已在运行";
            FilterIp = serverIp ?? "";
            FilterPort = port;
            AllTraffic = all;
            // 记录当前目标服务器名（聊天报文本身不含服务器字段，用连接目标归属）
            CurrentServerName = GuessServerByIp(FilterIp);

            try
            {
                string localIp = LocalIpFor(FilterIp.Length > 0 ? FilterIp : "223.5.5.5");
                _sock = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
                _sock.Bind(new IPEndPoint(IPAddress.Parse(localIp), 0));
                _sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.HeaderIncluded, true);
                // SIO_RCVALL
                _sock.IOControl(unchecked((int)0x98000001), new byte[] { 1, 0, 0, 0 }, null);
                _sock.ReceiveBufferSize = 8 * 1024 * 1024;
            }
            catch (Exception ex)
            {
                Status = "启动失败: " + ex.Message;
                return "启动失败（需要管理员权限）: " + ex.Message;
            }

            LearnDir = Path.Combine(Store.DataDir, "dump");
            Directory.CreateDirectory(LearnDir);
            string fp = Path.Combine(LearnDir,
                "capture_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
            _dump = new StreamWriter(fp, false, new UTF8Encoding(false)) { AutoFlush = true };
            _dump.WriteLine("# NkHub capture  " + DateTime.Now);
            _dump.WriteLine("# filterIp=" + FilterIp + " port=" + FilterPort + " all=" + AllTraffic);

            lock (Lock) { Cand.Clear(); _candId = 0; }
            lock (Flows) Flows.Clear();
            Packets = TcpFrames = Matched = Bytes = 0;
            StartedAt = DateTime.Now;
            Running = true;
            Status = "抓包中（" + (CaptureChest ? "箱子" : "") + (CaptureChat ? (CaptureChest ? "＋聊天" : "聊天") : "") + "）";

            // v3.70：空闲流冲刷（箱子只有最后一帧时也要落库）
            _flushTh = new Thread(() =>
            {
                while (Running)
                {
                    Thread.Sleep(120);   // v0.12.3：原来 700ms，大箱子（150格）落盘要等一整拍，体感明显延迟
                    try
                    {
                        List<StreamBuf> snapshot;
                        lock (Lock) snapshot = Streams.Values.ToList();
                        foreach (var sb in snapshot)
                        {
                            lock (sb) { FlushStreamIfIdle(sb, false); }
                        }
                    }
                    catch { }
                }
            }) { IsBackground = true, Name = "nk-flush" };
            _flushTh.Start();

            _th = new Thread(Loop) { IsBackground = true, Name = "nk-capture" };
            _th.Start();

            return "已开始 · 输出 " + fp;
        }

        public static string Stop()
        {
            if (!Running) return "未在运行";
            Running = false;
            try { if (_sock != null) _sock.Close(); } catch { }
            try { if (_dump != null) { _dump.WriteLine("# stop " + DateTime.Now); _dump.Flush(); _dump.Close(); } } catch { }
            Status = "已停止";
            return "已停止";
        }

        static string LocalIpFor(string dst)
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect(dst, 53);
                    return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                }
            }
            catch { return "0.0.0.0"; }
        }

        static void Loop()
        {
            var buf = new byte[65535];
            while (Running)
            {
                int n;
                try { n = _sock.Receive(buf); }
                catch { if (!Running) break; continue; }

                Packets++;
                Bytes += n;
                if (n < 20) continue;

                int ihl = (buf[0] & 0x0F) * 4;
                if (buf[9] != 6) continue;                    // 只处理 TCP
                string src = new IPAddress(buf.Skip(12).Take(4).ToArray()).ToString();
                string dst = new IPAddress(buf.Skip(16).Take(4).ToArray()).ToString();

                if (!AllTraffic)
                {
                    if (FilterIp.Length > 0 && src != FilterIp && dst != FilterIp) continue;
                }

                int tcp = ihl;
                if (n < tcp + 20) continue;
                int sport = (buf[tcp] << 8) | buf[tcp + 1];
                int dport = (buf[tcp + 2] << 8) | buf[tcp + 3];
                int off = ((buf[tcp + 12] >> 4) & 0x0F) * 4;
                int plen = n - tcp - off;
                if (plen <= 0) continue;

                if (FilterPort > 0 && sport != FilterPort && dport != FilterPort) continue;

                TcpFrames++;

                var payload = new byte[plen];
                Buffer.BlockCopy(buf, tcp + off, payload, 0, plen);
                var dec = new byte[plen];
                for (int k = 0; k < plen; k++) dec[k] = (byte)(payload[k] ^ XorKey);

                // v4.03：5222 是 XMPP（附近/队伍/私聊），明文 XML，单独喂
                if (sport == 5222 || dport == 5222)
                {
                    try { FeedXmpp(src + ":" + sport + "->" + dst + ":" + dport, payload); } catch { }
                }

                var hits = FindItemIds(dec);
                bool isCandidate = hits.Count > 0;
                if (isCandidate) Matched++;

                // 把帧喂给流重组（箱子 + 聊天都从这里进去）
                bool targetedNow = FilterIp.Length > 0 || FilterPort > 0;
                // v3.86：全量抓包时必须喂「所有」帧。
                // 之前判断写在里层，外层还要求 isCandidate（帧里得有物品 id），
                // 结果聊天帧永远进不来 → 聊天一条都抓不到。
                bool feedAll = FilterIp.Length == 0 && FilterPort == 0;
                if (isCandidate || targetedNow || feedAll)
                {
                    string skey = src + ":" + sport + "->" + dst + ":" + dport;
                    if (feedAll || src == FilterIp || dport == FilterPort || sport == FilterPort)
                        Feed(skey, dec);
                }

                string dirTag = (src == FilterIp) ? "S>C" : "C>S";
                _dump.WriteLine(string.Format("{0} {1} {2}:{3}->{4}:{5} len={6} hits={7}",
                    DateTime.Now.ToString("HH:mm:ss.fff"), dirTag, src, sport, dst, dport, plen, hits.Count));
                _dump.WriteLine("  HEX " + Hex(payload, 160));
                _dump.WriteLine("  XOR " + Hex(dec, 160));
                if (isCandidate)
                    _dump.WriteLine("  ITEM " + string.Join(" | ", hits.Take(12).ToArray()));

                // 定向模式（指定了 IP 或端口）时全帧写完整解密数据，保证流重组不断档
                bool targeted = FilterIp.Length > 0 || FilterPort > 0;
                if (isCandidate || targeted)
                    _dump.WriteLine("  FULL " + Hex(dec, dec.Length));

                // v3.54：累计每条连接的帧数/字节/命中数
                try
                {
                    string flowKey = src + ":" + sport + ">" + dst + ":" + dport;
                    string remote;
                    if (dport == 4001 || dport < sport) remote = dst + ":" + dport;
                    else remote = src + ":" + sport;
                    lock (Flows)
                    {
                        FlowStat fs;
                        if (!Flows.TryGetValue(flowKey, out fs))
                        {
                            fs = new FlowStat { key = flowKey, remote = remote, first = DateTime.Now };
                            Flows[flowKey] = fs;
                        }
                        fs.frames++;
                        fs.bytes += plen;
                        if (hits.Count > 0) fs.hits++;
                        fs.last = DateTime.Now;
                    }
                }
                catch { }

                if (isCandidate && Cand.Count < 3000)
                {
                    lock (Lock)
                    {
                        Cand.Add(new Candidate
                        {
                            id = ++_candId,
                            time = DateTime.Now.ToString("HH:mm:ss"),
                            dir = dirTag,
                            length = plen,
                            itemHits = hits.Count,
                            sample = string.Join(",", hits.Take(6).ToArray()),
                            hexHead = Hex(dec, 96)
                        });
                    }
                }
            }
        }

        /// <summary>在解密后的字节里找 命名空间:名称 形式的物品 id</summary>
        static List<string> FindItemIds(byte[] data)
        {
            var res = new List<string>();
            int i = 0, n = data.Length;
            while (i < n)
            {
                byte c = data[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '_' || c == ':';
                if (!ok) { i++; continue; }
                int s = i;
                while (i < n)
                {
                    byte d = data[i];
                    if ((d >= 'a' && d <= 'z') || (d >= 'A' && d <= 'Z') ||
                        (d >= '0' && d <= '9') || d == '_' || d == ':') i++;
                    else break;
                }
                if (i - s >= 8 && i - s <= 48)
                {
                    string cand = Encoding.ASCII.GetString(data, s, i - s);
                    if (ItemRx.IsMatch(cand) && !res.Contains(cand)) res.Add(cand);
                }
            }
            return res;
        }

        static string Hex(byte[] b, int max)
        {
            int n = Math.Min(b.Length, max);
            var sb = new StringBuilder(n * 2);
            for (int i = 0; i < n; i++) sb.Append(b[i].ToString("x2"));
            if (b.Length > max) sb.Append("…");
            return sb.ToString();
        }

        /// <summary>把解密后的下行数据追加到流缓冲，按长度块解析容器内容</summary>
        static void Feed(string key, byte[] dec)
        {
            StreamBuf sb;
            lock (Lock)
            {
                if (!Streams.TryGetValue(key, out sb))
                {
                    sb = new StreamBuf();
                    Streams[key] = sb;
                }
            }

            lock (sb)
            {
                int oldLen = (int)sb.Buf.Length;
                if (oldLen > MaxStreamBytes)
                {
                    byte[] all = sb.Buf.ToArray();
                    int keep = MaxStreamBytes / 2;
                    sb.Buf = new MemoryStream();
                    sb.Buf.Write(all, all.Length - keep, keep);
                    sb.Scanned = 0;
                    sb.StreamScan = Math.Max(0, sb.StreamScan - (all.Length - keep));
                    if (sb.StreamScan < 0) sb.StreamScan = 0;
                    // v3.85: trim must also rewind ChatScanned, otherwise it stays
                    // larger than total and ScanChat never scans anything again.
                    sb.ChatScanned = Math.Max(0, sb.ChatScanned - (all.Length - keep));
                }
                sb.Buf.Write(dec, 0, dec.Length);
                // v4.29：杂货架（摊位方块）的 id 若出现在这段字节里，就记下来，
                // 随后 EmitContainer 会把同段的容器标成货架 —— 不依赖容量/格子数
                if (HasStallBlockId(dec)) _stallSeenAt = DateTime.UtcNow;

                byte[] buf = sb.Buf.GetBuffer();
                int total = (int)sb.Buf.Length;

                // 2) 聊天抓包（v3.86：v3.70 重写箱子扫描时误删了这行，
                //    导致聊天一条都进不来——箱子能抓、聊天全丢）
                if (CaptureChat) ScanChat(sb, buf, total);

                // ===== v3.70 重构：流式物品扫描（不依赖包裹格式）=====
                // 旧实现要求「12 大块 + 0x0A 开头 + 长度>=200」，换个箱子格式就全丢。
                // 新实现直接在字节流里收集两类东西：
                //   1) 坐标头 08 x 10 y 18 z（裸的或包着的都能认）
                //   2) 物品记录 12 len [08 格 12 物品id 18 数量]
                // 收集到的东西按「最近一次坐标」归属，流空闲 1.2 秒就落库。
                if (CaptureChest)
                {
                    Server.FramesScanned++;
                    int from = Math.Max(0, sb.StreamScan - 64);
                    if (from < total)
                        ScanStreamItems(sb, buf, from, total);
                    sb.StreamScan = total;
                    // v3.76：不等空闲——这一帧解析到东西就立刻落库并推送，
                    // 同一箱子后续帧按坐标合并，界面能看到逐步填充。
                    if (sb.Items.Count > 0) FlushStreamIfIdle(sb, true);
                    else FlushStreamIfIdle(sb, false);
                }
                sb.Scanned = total;
            }
        }

        // v4.29：摊位方块 id（杂货架及其变种）；命中则把同段容器标成货架
        static DateTime _stallSeenAt = DateTime.MinValue;
        public static long StallSkipped = 0;    // v4.31：被丢弃的货架次数
        public static long CoordsSeen = 0;      // v4.34：扫到坐标的次数
        public static long ContainerFlags = 0;  // v4.34：坐标后紧跟 0x12 长度域（判定为容器报文）
        public static long EmptyEmitted = 0;    // v4.34：0 件容器也落库的次数
        public static System.Collections.Concurrent.ConcurrentQueue<string> CoordSamples =
            new System.Collections.Concurrent.ConcurrentQueue<string>();   // v4.35：坐标前后字节样本
        static readonly string[] StallIds = { "default:stall", "stall_active", "stall_buy" };

        /// <summary>v4.31：在一条物品记录 [from,to) 内部找价格字段</summary>
        static bool HasPriceField(byte[] b, int from, int to)
        {
            for (int k = from; k + 3 < to; k++)
                if (b[k] == 0x7A && LooksLikePriceItem(b, k, to)) return true;
            return false;
        }

        /// <summary>v4.30：0x7A <len> "<ns:name>" —— 杂货架商品的价格物品字段</summary>
        static bool LooksLikePriceItem(byte[] b, int i, int n)
        {
            if (i + 3 >= n) return false;
            int len = b[i + 1];
            if (len < 4 || len > 64 || i + 2 + len > n) return false;
            int colon = -1;
            for (int k = i + 2; k < i + 2 + len; k++)
            {
                byte c = b[k];
                if (c == (byte)':') { colon = k - (i + 2); continue; }
                bool ok = (c >= (byte)'a' && c <= (byte)'z') || (c >= (byte)'0' && c <= (byte)'9') || c == (byte)'_';
                if (!ok) return false;
            }
            return colon > 0 && colon < len - 1;   // 必须是 "命名空间:名称" 形状
        }

        static bool HasStallBlockId(byte[] buf)
        {
            if (buf == null || buf.Length < 16) return false;
            string t = Encoding.ASCII.GetString(buf, 0, Math.Min(buf.Length, 4096));
            for (int i = 0; i < StallIds.Length; i++)
                if (t.IndexOf(StallIds[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>登记一个容器观测：按内容签名去重</summary>
        static void EmitContainer(Dictionary<int, string[]> slots, int px, int py, int pz, bool hasCoord,
                                  Dictionary<int, string> elf = null, bool isShelf = false,
                                  Dictionary<int, int> dur = null, Dictionary<int, string> gems = null,
                                  Dictionary<int, string> ench = null)
        {
            // v0.10.09：解析诊断（默认关）
            try { LogParse(px, py, pz, slots ?? new Dictionary<int, string[]>(), isShelf); } catch { }

            // v0.12.2：收礼箱 / 发礼箱（30 格，容量白名单挡不住）—— 出现即整段丢弃
            try
            {
                foreach (var kv in slots)
                {
                    string iid = (kv.Value != null && kv.Value.Length > 0) ? (kv.Value[0] ?? "") : "";
                    if (iid == "default:receive_gift_box" || iid == "default:send_gift_box"
                        || iid.IndexOf("gift", StringComparison.OrdinalIgnoreCase) >= 0)
                    { PlayerPanelSkipped++; return; }
                }
            }
            catch { }

            // v0.12.1：容量白名单 —— 只接受 30 格储物箱(7/8) 与 150 格海盗箱(28)。
            // 玩家装备栏没有这个字段，因此自动被挡在外面（v2.5 也是这么过滤的）。
            if (ContainerType > 0 && ContainerType != 7 && ContainerType != 8 && ContainerType != 28)
            { PlayerPanelSkipped++; return; }

            // v0.11.4：等级 ≥1 的精灵装备是绑定的 → 说明这是玩家装备栏，整段丢弃
            if (LooksLikePlayerPanel(slots, elf)) { PlayerPanelSkipped++; return; }

            // v4.32：货架连 captured.json 都不写，否则下次启动又被导入回箱子列表
            if (isShelf) { StallSkipped++; return; }
            var keys = slots.Keys.OrderBy(k => k)
                .Select(k => k + ":" + slots[k][0] + ":" + slots[k][1]);
            // v4.32：空箱子内容为空，签名必须带坐标，否则所有空箱会算成同一个
            string raw = px + "," + py + "," + pz + "|" + string.Join("|", keys);
            string sig;
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                var h = md5.ComputeHash(Encoding.UTF8.GetBytes(raw));
                sig = BitConverter.ToString(h).Replace("-", "").Substring(0, 12).ToLowerInvariant();
            }

            lock (Lock)
            {
                CapturedChest cc = null;
                // v3.64：扁平格式一个箱子会分成好几帧（0-46 / 47-106…），
                // 按坐标合并成同一个箱子，否则会被当成好几个残缺箱子。
                if (hasCoord)
                    cc = Chests.Values.FirstOrDefault(x => x.HasCoord && x.cx == px && x.cy == py && x.cz == pz);
                if (cc == null && !Chests.TryGetValue(sig, out cc))
                {
                    cc = new CapturedChest { Sig = sig, cx = px, cy = py, cz = pz, First = DateTime.Now };
                    Chests[sig] = cc;
                }
                cc.Last = DateTime.Now;
                if (dur != null) foreach (var kv in dur) cc.Dur[kv.Key] = kv.Value;   // v0.10.12
                if (gems != null) foreach (var kv in gems) cc.Gems[kv.Key] = kv.Value;
                if (ench != null) foreach (var kv in ench) cc.Ench[kv.Key] = kv.Value;   // v0.10.13
                if (isShelf) cc.Stall = true;                                            // v4.30：价格字段
                if ((DateTime.UtcNow - _stallSeenAt).TotalSeconds < 2) cc.Stall = true;   // v4.29：方块 id 兜底
                if (hasCoord)
                {
                    cc.CoordHits++;
                    cc.cx = px; cc.cy = py; cc.cz = pz;
                    cc.HasCoord = true;
                }
                _dirty = true;
                try
                {
                    Server.BoxSyncCount++;
                    Server.LastBoxSync = DateTime.Now.ToString("HH:mm:ss.fff") + " (" + px + "," + py + "," + pz + ")";
                    Server.Broadcast("box_sync", new { cx = px, cy = py, cz = pz, slots = slots.Count });
                }
                catch { }
                // v3.64：按槽位并集合并（跨帧补齐），不再单纯「保留更多的那次」
                if (hasCoord)
                {
                    foreach (var kv in slots) cc.Slots[kv.Key] = kv.Value;
                    if (elf != null) foreach (var kv in elf) cc.Elf[kv.Key] = kv.Value;
                }
                else if (slots.Count > cc.Slots.Count)
                {
                    // 保留更完整的一次观测
                    cc.Slots = new Dictionary<int, string[]>();
                    foreach (var kv in slots) cc.Slots[kv.Key] = kv.Value;
                }
            }
            MaybeAutoImport();
        }

        static DateTime _lastAutoImport = DateTime.MinValue;
        static readonly object _autoLock = new object();

        /// <summary>v3.40：抓到容器后自动写进「箱子内容」（节流 3 秒，后台线程，失败静默）</summary>
        static void MaybeAutoImport()
        {
            if (!AutoImportChest) return;
            lock (_autoLock)
            {
                if ((DateTime.Now - _lastAutoImport).TotalMilliseconds < 60) return;   // v3.75：0.3s -> 0.12s
                _lastAutoImport = DateTime.Now;
            }
            ThreadPool.QueueUserWorkItem(_ => { try { ImportToStore(); } catch { } });
        }

        /// <summary>在 [start,end) 内找下一个坐标三元组</summary>
        static int FindCoord(byte[] b, int start, int end, out int cx, out int cy, out int cz, out int after)
        {
            cx = cy = cz = after = 0;
            for (int i = Math.Max(0, start - 24); i < end - 12; i++)
            {
                if (TryReadCoords(b, i, end, out cx, out cy, out cz, out after)) return i;
            }
            return -1;
        }

        static void MergeItems(int cx, int cy, int cz, Dictionary<int, string[]> slots)
        {
            if (slots == null || slots.Count == 0) return;
            lock (Lock)
            {
                string ck = cx + "," + cy + "," + cz;
                CapturedChest cc;
                if (!Chests.TryGetValue(ck, out cc))
                {
                    cc = new CapturedChest { cx = cx, cy = cy, cz = cz };
                    Chests[ck] = cc;
                }
                cc.Last = DateTime.Now;
                foreach (var kv in slots) cc.Slots[kv.Key] = kv.Value;
            }
        }

        /// <summary>读取 08 cx 10 cy 18 cz（cy 允许 int64 负数）</summary>
        /// <summary>
        /// 从容器块位置往前找「0a len 08 x 10 y 18 z」——容器包自带的方块坐标。
        /// v3.37 的关键修正：不再依赖「最后观测到的玩家位置」。
        /// </summary>
        /// <summary>
        /// v3.65：找裸的 08 x 10 y 18 z（扁平箱子格式，坐标前面没有 0a len 包裹）
        /// </summary>
        static bool TryFlatPos(byte[] b, int from, int n, out int cx, out int cy, out int cz)
        {
            cx = cy = cz = 0;
            int start = Math.Max(0, from);
            int end = Math.Min(n - 4, start + 8192);
            for (int i = start; i < end; i++)
            {
                if (b[i] != 0x08) continue;
                int p = i + 1; long x;
                if (!ReadVarint(b, ref p, n, out x)) continue;
                if (p >= n || b[p] != 0x10) continue;
                int q = p + 1; long y;
                if (!ReadVarint(b, ref q, n, out y)) continue;
                if (q >= n || b[q] != 0x18) continue;
                int r = q + 1; long z;
                if (!ReadVarint(b, ref r, n, out z)) continue;
                int tx = (int)x, ty = (int)y, tz = (int)z;
                if (Math.Abs(tx) < 200000 && Math.Abs(tz) < 200000 && Math.Abs(ty) < 8192)
                {
                    cx = tx; cy = ty; cz = tz;
                    return true;
                }
            }
            return false;
        }

        static bool TryPosBefore(byte[] b, int blockStart, out int cx, out int cy, out int cz)
        {
            cx = cy = cz = 0;
            int from = Math.Max(0, blockStart - 96);
            for (int i = from; i < blockStart; i++)
            {
                if (b[i] != 0x0A) continue;
                int p = i + 1;
                long L;
                if (!ReadVarint(b, ref p, blockStart, out L)) continue;
                if (L < 6 || L > 40) continue;
                int end = p + (int)L;
                if (end > blockStart) continue;
                if (p >= end || b[p] != 0x08) continue;
                int q = p + 1;
                long x;
                if (!ReadVarint(b, ref q, end, out x)) continue;
                if (q >= end || b[q] != 0x10) continue;
                q++;
                long rawY;
                if (!ReadVarint(b, ref q, end, out rawY)) continue;
                // ReadVarint 已经把 10 字节补码原样拼进 long，这里直接用；
                // 以前写的是 rawY - (1L << 64)，而 C# 里 1L << 64 == 1（移位掩码），
                // 结果负数 Y 全部少 1（-5 变成 -6），坐标一直是错的。
                long y = rawY;
                if (q >= end || b[q] != 0x18) continue;
                q++;
                long z;
                if (!ReadVarint(b, ref q, end, out z)) continue;
                if (!PlausibleCoord(x, y, z)) continue;
                cx = (int)x; cy = (int)y; cz = (int)z;
                return true;
            }
            return false;
        }

        /// <summary>坐标合理性校验：只排除明显不是坐标的值，不再按地图写死范围</summary>
        static bool PlausibleCoord(long x, long y, long z)
        {
            return x > -1000000 && x < 1000000
                && y > -4096 && y < 4096
                && z > -1000000 && z < 1000000;
        }

        static bool TryReadCoords(byte[] b, int i, int n, out int cx, out int cy, out int cz, out int after)
        {
            cx = cy = cz = after = 0;
            if (i + 12 > n || b[i] != 0x08) return false;
            int p = i + 1;
            long v;
            if (!ReadVarint(b, ref p, n, out v)) return false;
            cx = (int)v;
            if (p >= n || b[p] != 0x10) return false;
            p++;
            long rawY;
            if (!ReadVarint(b, ref p, n, out rawY)) return false;
            long y = rawY;   // 10 字节补码已由 ReadVarint 拼进 long，不要再减 2^64
            if (p >= n || b[p] != 0x18) return false;
            p++;
            long z;
            if (!ReadVarint(b, ref p, n, out z)) return false;
            if (!PlausibleCoord(v, y, z)) return false;
            cy = (int)y;
            cz = (int)z;
            after = p;
            return true;
        }

        /// <summary>解析 12 len 08 slot 12 len "id" 18 count 28 x 结构</summary>
        /// <summary>v3.70：解析一条物品记录 12 len [08 格 12 id 18 数量]</summary>
        static bool ParseOneItem(byte[] b, int i, int n, out int end, out int slot, out string id, out long cnt,
                                 out string elfCode, out int elfSuit, out int elfLevel, out string elfRaw)
        {
            end = i; slot = 0; id = null; cnt = 0;
            elfCode = null; elfSuit = 0; elfLevel = 0; elfRaw = null;
            LastDurable = 0; LastGems = ""; EnchIds.Clear(); GemPayloads.Clear();
            if (i + 4 >= n || b[i] != 0x12) return false;
            int p = i + 1; long L;
            if (!ReadVarint(b, ref p, n, out L) || L < 6 || p + L > n) return false;
            int e = p + (int)L;
            if (b[p] != 0x08) return false;
            int q = p + 1; long sl;
            if (!ReadVarint(b, ref q, e, out sl)) return false;
            if (q >= e || b[q] != 0x12) return false;
            q++; long L2;
            if (!ReadVarint(b, ref q, e, out L2) || q + L2 > e) return false;
            string sid = Encoding.ASCII.GetString(b, q, (int)L2);
            if (!ItemRx.IsMatch(sid)) return false;
            int r = q + (int)L2;
            long c = 0;
            if (r < e && b[r] == 0x18) { int rr = r + 1; ReadVarint(b, ref rr, e, out c); }
            end = e; slot = (int)sl; id = sid; cnt = c;
            // v0.10.13：正确扫字段（先用 ReadVarint 跳过 count 的值）
            //   field5(0x28)  = 耐久（已损耗，越大越破）
            //   field6(0x30)  = 词条 id，重复出现几个就有几条词条
            //   field19(9a01) = 宝石 {uid,[{效果id,等级}...]}
            try
            {
                EnchIds.Clear();
                int k2 = r + 1; long skipCnt;
                ReadVarint(b, ref k2, e, out skipCnt);
                while (k2 < e)
                {
                    long tag; int p3 = k2;
                    if (!ReadVarint(b, ref p3, e, out tag)) break;
                    int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                    if (wt == 0)
                    {
                        long v;
                        if (!ReadVarint(b, ref p3, e, out v)) break;
                        if (fld == 5) LastDurable = (int)v;
                        else if (fld == 6) EnchIds.Add((int)v);
                        k2 = p3;
                    }
                    else if (wt == 2)
                    {
                        long L3;
                        if (!ReadVarint(b, ref p3, e, out L3)) break;
                        int e3 = (int)Math.Min(p3 + L3, e);
                        if (fld == 19)
                        {
                            string gp = ParseGemPayload(b, p3, e3);
                            if (!string.IsNullOrEmpty(gp))
                            {
                                GemPayloads.Add(gp);
                                LastGems = string.Join(";", GemPayloads.ToArray());
                            }
                        }
                        k2 = e3;
                    }
                    else if (wt == 5) { k2 = p3 + 4; }
                    else if (wt == 1) { k2 = p3 + 8; }
                    else break;
                }
            }
            catch { }
            // v3.91：在记录剩余部分里找精灵词条 0a len <CODE> 10 <suit> [18 x] [20 lvl]
            int scanEnd = Math.Min(n, e + 64);
            for (int k = Math.Max(r + 1, q + (int)L2 + 1); k < scanEnd - 6; k++)
            {
                if (b[k] != 0x0A) continue;
                int p2 = k + 1; long len2;
                if (!ReadVarint(b, ref p2, scanEnd, out len2) || len2 < 2 || len2 > 12) continue;
                int e2 = p2 + (int)len2;
                if (e2 + 3 > scanEnd) continue;
                bool ascii = true;
                for (int t = p2; t < e2; t++)
                    if (b[t] < 0x20 || b[t] > 0x7E) { ascii = false; break; }
                if (!ascii || b[e2] != 0x10) continue;
                int q2 = e2 + 1; long suit;
                if (!ReadVarint(b, ref q2, scanEnd, out suit)) continue;
                int rr = q2; int lv = 0;
                if (rr < scanEnd && b[rr] == 0x18) { int t = rr + 1; long f3; ReadVarint(b, ref t, scanEnd, out f3); rr = t; }
                if (rr < scanEnd && b[rr] == 0x20) { int t = rr + 1; long l2; ReadVarint(b, ref t, scanEnd, out l2); lv = (int)l2; rr = t; }
                elfCode = Encoding.ASCII.GetString(b, p2, (int)len2);
                elfSuit = (int)suit;
                elfLevel = lv;
                { int take = Math.Min(rr - k, 32); var tmp = new byte[take]; Array.Copy(b, k, tmp, 0, take); elfRaw = Hex(tmp, take); }
                break;
            }
            return true;
        }

        /// <summary>field19 里的 durable / gems 暂存（每次 ParseOneItem 重置）</summary>
        static int LastDurable = 0;
        static string LastGems = "";
        static readonly List<string> GemPayloads = new List<string>();   // v0.10.18：field19 每出现一次 = 一颗宝石
        static readonly List<int> EnchIds = new List<int>();   // v0.10.13：field6 重复 = 词条 id

        /// <summary>v0.10.12：解析 field19 —— 08 uid 12 04 08 id 10 lvl [12 04 08 id 10 lvl]…
        /// 返回 "uid|id:lvl,id:lvl" 形式，供后续映射名字</summary>
        static string ParseGemPayload(byte[] b, int start, int end)
        {
            try
            {
                long uid = 0;
                var eff = new List<string>();
                int i = start;
                while (i < end)
                {
                    byte t = b[i];
                    if (t == 0x08)
                    {
                        int p = i + 1; long v;
                        if (!ReadVarint(b, ref p, end, out v)) break;
                        uid = v; i = p;
                    }
                    else if (t == 0x12)
                    {
                        int p = i + 1; long L;
                        if (!ReadVarint(b, ref p, end, out L)) break;
                        int e2 = Math.Min(p + (int)L, end);
                        long id = 0, lvl = 0;
                        int q = p;
                        while (q < e2)
                        {
                            if (b[q] == 0x08) { int q2 = q + 1; long v; if (!ReadVarint(b, ref q2, e2, out v)) break; id = v; q = q2; }
                            else if (b[q] == 0x10) { int q2 = q + 1; long v; if (!ReadVarint(b, ref q2, e2, out v)) break; lvl = v; q = q2; }
                            else break;
                        }
                        if (id > 0) eff.Add(id + ":" + lvl);
                        i = e2;
                    }
                    else break;
                }
                if (eff.Count == 0) return "";
                return uid + "|" + string.Join(",", eff.ToArray());
            }
            catch { return ""; }
        }

        /// <summary>v0.10.11：诊断用 —— 把物品记录的原始字节写进 parse.log</summary>
        static void LogItemRaw(byte[] b, int start, int end, string id, int slot, long count)
        {
            if (!ParseItemRawLog) return;
            try
            {
                var sb2 = new StringBuilder();
                sb2.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(" ITEM slot=").Append(slot)
                   .Append(" id=").Append(id).Append(" cnt=").Append(count).Append(" hex=");
                for (int k = start; k < end && k < start + 200; k++) sb2.Append(b[k].ToString("x2"));
                sb2.AppendLine();
                lock (_plLock)
                {
                    File.AppendAllText(Path.Combine(Store.DataDir, "parse.log"), sb2.ToString(), new UTF8Encoding(false));
                }
            }
            catch { }
        }

        /// <summary>v3.70：在流里收集坐标头与物品记录</summary>
        static void ScanStreamItems(StreamBuf sb, byte[] b, int from, int n)
        {
            int i = from;
            while (i < n - 6)
            {
                byte t = b[i];
                if (t == 0x08)
                {
                    int fx, fy, fz;
                    if (TryFlatPos(b, i, n, out fx, out fy, out fz))
                    {
                        // v0.11.2：诊断——记录容器头部的原始字节（用于区分真箱子和玩家背包）
                        if (ParseItemRawLog)
                        {
                            try
                            {
                                // v0.11.7：只记「像容器」的（坐标后紧跟的 field2 长度 > 64 字节），
                                // 否则日志会被地图地形数据淹没
                                int q2 = i;
                                long tv;
                                bool big = false;
                                for (int skip = 0; skip < 6; skip++)
                                {
                                    if (!ReadVarint(b, ref q2, n, out tv)) break;
                                    if (q2 >= n) break;
                                    byte tag = b[q2];
                                    q2++;
                                    if (tag == 0x12)
                                    {
                                        long L2;
                                        if (ReadVarint(b, ref q2, n, out L2) && L2 > 64) big = true;
                                        break;
                                    }
                                }
                                // v0.11.8：地图地形块的坐标都是三位数（538~546），直接跳过
                                // v0.12.0：解析容器类型 -> 08 x 10 y 18 z 12 len 0a len 08 type
                                int ctype = -1;
                                try
                                {
                                    int qq = i; long tv2;
                                    for (int sk = 0; sk < 3; sk++)
                                    {
                                        ReadVarint(b, ref qq, n, out tv2);   // tag
                                        ReadVarint(b, ref qq, n, out tv2);   // value (x/y/z)
                                    }
                                    ReadVarint(b, ref qq, n, out tv2);       // tag 0x12
                                    ReadVarint(b, ref qq, n, out tv2);       // container len
                                    ReadVarint(b, ref qq, n, out tv2);       // tag 0x0a
                                    ReadVarint(b, ref qq, n, out tv2);       // inner len
                                    ReadVarint(b, ref qq, n, out tv2);       // tag 0x08
                                    long v5; ReadVarint(b, ref qq, n, out v5);
                                    ctype = (int)v5;
                                    ContainerType = ctype;
                                }
                                catch { }
                                if (big && Math.Abs(fx) > 1000)
                                {
                                    int hl = Math.Min(96, n - i);
                                    var hb = new StringBuilder();
                                    for (int k = i; k < i + hl; k++) hb.Append(b[k].ToString("x2"));
                                    lock (_plLock)
                                    {
                                        File.AppendAllText(Path.Combine(Store.DataDir, "parse.log"),
                                            DateTime.Now.ToString("HH:mm:ss.fff") + " CTX " + fx + "," + fy + "," + fz + " type=" + ctype +
                                            " hex=" + hb.ToString() + Environment.NewLine, new UTF8Encoding(false));
                                    }
                                }
                            }
                            catch { }
                        }
                        if (sb.Items.Count >= 1 || sb.CurIsContainer) FlushStream(sb);   // 换箱子前先落上一个（v4.32：空箱也记）
                        CoordsSeen++;
                        try {
                            int z0 = i; // 记录坐标起点的后 16 字节，便于排查为什么不认容器
                            if (CoordSamples.Count < 30)
                                CoordSamples.Enqueue(fx + "," + fy + "," + fz + " => " + BitConverter.ToString(b, z0, Math.Min(16, n - z0)));
                        } catch { }
                        sb.CurX = fx; sb.CurY = fy; sb.CurZ = fz; sb.CurHasPos = true;
                        // v4.32：容器报文 = 坐标后面紧跟 field2(0x12) 长度域；有它才是箱子（可能是 0 件）
                        // v4.35：原来最后多了一个 q++，跳过 0x12 本身，导致容器判定永远不成立
                        int q = i + 1; long tmp;
                        ReadVarint(b, ref q, n, out tmp); q++;   // 跳过 0x10
                        ReadVarint(b, ref q, n, out tmp); q++;   // 跳过 0x18
                        ReadVarint(b, ref q, n, out tmp);        // 读完 z，q 正好指向 z 后面的字节
                        if (q < n && b[q] == 0x12 && q + 1 < n && Math.Abs(fy) <= 400 && fx > 0 && fx < 20000 && fz > 0 && fz < 20000)
                        {
                            long plen; int q2 = q + 1;
                            // v4.35：真实容器报文是 12 <len> 0a <blob>，payload 第一个字节必须是 0x0A，
                            // 否则聊天/方块更新里的数字串会被误当成容器（曾生成一批假空箱）
                            if (ReadVarint(b, ref q2, n, out plen) && plen >= 4 && plen <= 200000
                                && q2 < n && b[q2] == 0x0A)
                            { sb.CurIsContainer = true; ContainerFlags++; }
                        }
                        int p = i + 1; long v;
                        ReadVarint(b, ref p, n, out v); p++;
                        ReadVarint(b, ref p, n, out v); p++;
                        ReadVarint(b, ref p, n, out v);
                        i = Math.Min(n, p);
                        continue;
                    }
                }
                else if (t == 0x7A)
                {
                    // v4.30：杂货架的商品记录带 field15 价格物品（7a <len> "default:diamond"），普通箱子没有
                    if (LooksLikePriceItem(b, i, n)) sb.IsShelf = true;
                }
                else if (t == 0x12)
                {
                    int end, slot; string id; long cnt;
                    string ecode, eraw; int esuit, elvl;
                    if (ParseOneItem(b, i, n, out end, out slot, out id, out cnt,
                                     out ecode, out esuit, out elvl, out eraw))
                    {
                        // v4.31：价格字段在物品记录**内部**，外层循环看不到 0x7A，
                        // 所以要在 [i, end) 这段记录里找
                        if (!sb.IsShelf && HasPriceField(b, i, end)) sb.IsShelf = true;
                        sb.Items[slot] = new[] { id, cnt.ToString() };
                        if (LastDurable > 0) sb.Dur[slot] = LastDurable;
                        if (!string.IsNullOrEmpty(LastGems)) sb.Gems[slot] = LastGems;
                        if (EnchIds.Count > 0) sb.Ench[slot] = string.Join(",", EnchIds.Select(x => x.ToString()).ToArray());
                        try { LogItemRaw(b, i, end, id, slot, cnt); } catch { }
                        if (ecode != null) sb.Elf[slot] = ecode + "|" + esuit + "|" + elvl + "|" + eraw;
                        sb.LastItemAt = DateTime.Now;
                        i = end;
                        continue;
                    }
                }
                i++;
            }
        }

        /// <summary>v3.70：流空闲就把累积的物品落成一个箱子</summary>
        static void FlushStreamIfIdle(StreamBuf sb, bool force)
        {
            if (sb.Items.Count < 1 && !sb.CurIsContainer) return;   // v4.32：空箱子（0 件）也要记
            if (!force && (DateTime.Now - sb.LastItemAt).TotalMilliseconds < 120) return;
            FlushStream(sb);
        }

        static void FlushStream(StreamBuf sb)
        {
            if (sb.Items.Count < 1 && !sb.CurIsContainer) { sb.Items.Clear(); return; }   // v4.32
            var snapshot = new Dictionary<int, string[]>();
            foreach (var kv in sb.Items) snapshot[kv.Key] = kv.Value;
            int px = sb.CurX, py = sb.CurY, pz = sb.CurZ;
            bool hp = sb.CurHasPos;
            var elfSnap = new Dictionary<int, string>(sb.Elf);
            var durSnap = new Dictionary<int, int>(sb.Dur);          // v0.10.12
            var gemSnap = new Dictionary<int, string>(sb.Gems);
            var enchSnap = new Dictionary<int, string>(sb.Ench);      // v0.10.13
            sb.Dur.Clear(); sb.Gems.Clear(); sb.Ench.Clear();
            bool isShelf = sb.IsShelf;              // v4.30
            sb.IsShelf = false;
            sb.CurIsContainer = false;              // v4.32
            sb.Items.Clear();
            sb.Elf.Clear();
            // v4.31：货架直接丢弃，不进箱子列表（用户要求：删掉不记录）
            if (isShelf) { StallSkipped++; return; }
            sb.Elf.Clear();
            if (!hp) return;                       // 没坐标的观测没法归属，丢弃
            if (snapshot.Count == 0) EmptyEmitted++;   // v4.34
            try { EmitContainer(snapshot, px, py, pz, true, elfSnap, isShelf, durSnap, gemSnap, enchSnap); } catch { }
        }

        static Dictionary<int, string[]> ParseItems(byte[] b, int start, int n)
        {
            var res = new Dictionary<int, string[]>();
            int i = start;
            while (i < n - 8)
            {
                if (b[i] != 0x12) { i++; continue; }
                int p = i + 1;
                long L;
                if (!ReadVarint(b, ref p, n, out L) || L < 8 || p + L > n) { i++; continue; }
                int end = p + (int)L;
                if (b[p] != 0x08) { i++; continue; }
                int q = p + 1;
                long slot;
                if (!ReadVarint(b, ref q, end, out slot)) { i++; continue; }
                if (q >= end || b[q] != 0x12) { i++; continue; }
                q++;
                long L2;
                if (!ReadVarint(b, ref q, end, out L2) || q + L2 > end) { i++; continue; }
                string sid = Encoding.ASCII.GetString(b, q, (int)L2);
                if (!ItemRx.IsMatch(sid)) { i++; continue; }
                int r = q + (int)L2;
                if (r >= end || b[r] != 0x18) { i++; continue; }
                int rr = r + 1;
                long cnt;
                if (!ReadVarint(b, ref rr, end, out cnt)) { i++; continue; }
                res[(int)slot] = new[] { sid, cnt.ToString() };
                i = end;
            }
            return res;
        }

        static bool ReadVarint(byte[] b, ref int i, int n, out long val)
        {
            val = 0;
            int shift = 0;
            while (i < n)
            {
                byte c = b[i++];
                val |= (long)(c & 0x7F) << shift;
                if ((c & 0x80) == 0) return true;
                shift += 7;
                if (shift > 63) return false;
            }
            return false;
        }

        public static object ChestsJson()
        {
            List<object> list;
            lock (Lock)
            {
                list = Chests.Values
                    .OrderByDescending(c => c.Last)
                    .Select(c =>
                    {
                        var m = MatchChest(c);
                        string dispName = c.Name.Length > 0 ? c.Name : (m.Item2.Length > 0 ? m.Item2 : "");
                        return (object)new
                        {
                            key = c.Sig,
                            name = dispName,
                            customName = c.Name,
                            first = c.First.ToString("MM-dd HH:mm"),
                            coord = c.HasCoord ? c.Coord : "",   // 没坐标就留空，前端显示「未知」
                            hasCoord = c.HasCoord,
                            cx = c.cx, cy = c.cy, cz = c.cz,
                            slots = c.Slots.Count,
                            total = c.Slots.Values.Sum(v => { long x; long.TryParse(v[1], out x); return x; }),
                            hits = c.CoordHits,
                            last = c.Last.ToString("HH:mm:ss"),
                            matchCoord = m.Item1,
                            matchLabel = m.Item2,
                            matchScore = m.Item3
                        };
                    }).ToList();
            }
            return new { count = list.Count, library = Store.Items.Count, chests = list };
        }

        /// <summary>
        /// v3.38：把抓到的容器导入「箱子内容」（Store.Chests / Store.Items）并落盘 chests.json。
        /// 只导入解析到坐标的容器；同名坐标重复导入时整箱替换，避免物品叠加。
        /// </summary>
        /// <summary>
        /// v3.56：直接读「仓库管理中枢」的 warehouse.db（SQLite），导入箱子与物品。
        /// 用自研 MiniSqlite 只读解析，不依赖它是否在运行、也不受它 1000 条接口限制。
        /// </summary>
        public static object ImportFromWarehouse(string dbPath)
        {
            try
            {
                if (string.IsNullOrEmpty(dbPath)) dbPath = DefaultWarehousePath();
                if (!File.Exists(dbPath))
                    return new { ok = false, message = "找不到 warehouse.db：" + dbPath };

                var db = new MiniSqlite(dbPath);
                var tables = db.ReadMaster();
                int newChests = 0, items = 0, ench = 0, gem = 0;
                double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                var tChests = tables.Find(t => t.Name == "chests");
                var tItems = tables.Find(t => t.Name == "chest_items");
                if (tChests == null || tItems == null)
                    return new { ok = false, message = "这个库里没有 chests / chest_items 表" };

                var chestRows = db.WalkTable((int)tChests.RootPage);
                var itemRows = db.WalkTable((int)tItems.RootPage);

                lock (Store.ChestLock)
                {
                    foreach (var r in chestRows)
                    {
                        int cx = r.Int(0), cy = r.Int(1), cz = r.Int(2);
                        var ch = Store.Chests.FirstOrDefault(x => x.cx == cx && x.cy == cy && x.cz == cz);
                        if (ch == null)
                        {
                            ch = new Chest { cx = cx, cy = cy, cz = cz };
                            Store.Chests.Add(ch);
                            newChests++;
                        }
                        ch.label = r.Str(3);
                        ch.slotCount = r.Int(4);
                        ch.capacity = r.Int(4);   // v4.27：库里的 slot_count 其实是容量
                        ch.itemEntries = r.Int(5);
                        ch.firstSeen = r.Dbl(6);
                        ch.lastSeen = r.Dbl(7);
                        ch.syncCount = r.Int(8);
                        if (ch.firstSeen <= 0) ch.firstSeen = now;
                        if (ch.lastSeen <= 0) ch.lastSeen = now;
                    }

                    foreach (var r in itemRows)
                    {
                        int cx = r.Int(0), cy = r.Int(1), cz = r.Int(2), slot = r.Int(3);
                        string iid = r.Str(4);
                        if (iid.Length == 0) continue;
                        string nm = r.Str(5);
                        int count = r.Int(6), durable = r.Int(7);
                        string attrs = r.Str(8), gems = r.Str(9);
                        int gemCount = r.Int(10);

                        var it = Store.Items.FirstOrDefault(x =>
                            x.cx == cx && x.cy == cy && x.cz == cz && x.slot == slot);
                        if (it == null)
                        {
                            it = new ChestItem { cx = cx, cy = cy, cz = cz, slot = slot };
                            Store.Items.Add(it);
                        }
                        it.itemId = Store.NormalizeId(iid);
                        it.count = count;
                        it.durable = durable;
                        it.name = nm.Length > 0 ? nm : (Store.Lookup(iid) != null ? Store.Lookup(iid).name : "");
                        it.gemCount = gemCount;
                        if (gemCount > 0) gem++;
                        if (!string.IsNullOrEmpty(attrs) && attrs != "[]" && attrs != "null") ench++;
                        if (durable > 0)
                        {
                            string key = iid.ToLowerInvariant();
                            long cur;
                            if (!Store.DurabilityMax.TryGetValue(key, out cur) || durable > cur)
                                Store.DurabilityMax[key] = durable;
                        }
                        items++;
                    }
                }
                string save = Store.SaveChests();
                try { Server.Broadcast("chest_import", new { added = newChests, updated = 0, items = items }); } catch { }
                return new
                {
                    ok = true, chests = newChests, items, ench, gem, save,
                    message = "已从 warehouse.db 导入：" + items + " 条物品 / 新增箱子 " + newChests +
                              " 个（宝石 " + gem + " 条，附魔 " + ench + " 条）"
                };
            }
            catch (Exception ex) { return new { ok = false, message = "导入失败：" + ex.Message }; }
        }

        /// <summary>默认 warehouse.db 路径（仓库管理中枢的默认数据目录）</summary>
        public static string DefaultWarehousePath()
        {
            try
            {
                string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                string p1 = Path.Combine(dl, "data", "warehouse.db");
                if (File.Exists(p1)) return p1;
            }
            catch { }
            return "";
        }

        /// <summary>v3.91：把 code|suit|lvl|raw 写进物品</summary>
        /// <summary>v0.10.13：词条 id 列表 → 名字（名字取自 enchant_map.json）</summary>
        static void ApplyEnchants(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            try
            {
                var list = new List<EnchantInfo>();
                foreach (var seg in val.Split(','))
                {
                    int eid;
                    if (!int.TryParse(seg, out eid)) continue;
                    string nm;
                    if (!Store.EnchantMap.TryGetValue(eid.ToString(), out nm) || string.IsNullOrEmpty(nm))
                        nm = "#" + eid;
                    list.Add(new EnchantInfo { id = eid, name = nm });
                }
                if (list.Count > 0) it.enchants = list;
            }
            catch { }
        }

        /// <summary>v0.10.12：把 "uid|id:lvl,id:lvl" 解析成宝石列表（名字待映射）</summary>
        static void ApplyGems(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            try
            {
                // v0.10.18：多颗宝石用 ";" 分隔
                var all = new List<GemInfo>();
                foreach (var one in val.Split(';'))
                {
                    var gi = ApplyOneGem(one);
                    if (gi != null) all.Add(gi);
                }
                if (all.Count > 0)
                {
                    it.gems = all;
                    it.gemCount = all.Count;
                }
            }
            catch { }
        }

        /// <summary>v0.10.18：单颗宝石 "uid|id:lvl,id:lvl" → GemInfo</summary>
        static GemInfo ApplyOneGem(string val)
        {
            if (string.IsNullOrEmpty(val)) return null;
            try
            {
                var parts = val.Split('|');
                if (parts.Length < 2) return null;
                long uid;
                long.TryParse(parts[0], out uid);
                var list = new List<GemInfo>();
                foreach (var seg in parts[1].Split(','))
                {
                    if (string.IsNullOrEmpty(seg)) continue;
                    var kv2 = seg.Split(':');
                    if (kv2.Length != 2) continue;
                    int eid, elvl;
                    if (!int.TryParse(kv2[0], out eid)) continue;
                    int.TryParse(kv2[1], out elvl);
                    string gname, ename;
                    Store.GemNames.TryGetValue(uid.ToString(), out gname);
                    Store.GemEffectNames.TryGetValue(eid.ToString(), out ename);
                    if (list.Count == 0)
                    {
                        list.Add(new GemInfo
                        {
                            gem_id = (int)uid,
                            name = gname ?? "",
                            effects = new List<GemEffect> { new GemEffect { id = eid, level = elvl, name = ename ?? "" } }
                        });
                    }
                    else
                    {
                        list[0].effects.Add(new GemEffect { id = eid, level = elvl, name = ename ?? "" });
                    }
                }
                return list.Count > 0 ? list[0] : null;
            }
            catch { return null; }
        }

        static void ApplyElf(ChestItem it, string val)
        {
            if (string.IsNullOrEmpty(val)) return;
            var p = val.Split('|');
            if (p.Length < 3) return;
            it.elfCode = p[0];
            int suit, lvl;
            int.TryParse(p[1], out suit);
            int.TryParse(p[2], out lvl);
            it.elfSuit = suit;
            it.elfLevel = lvl;
            it.elfRaw = p.Length > 3 ? p[3] : "";
        }

        public static object ImportToStore()
        {
            List<CapturedChest> snapshot;
            lock (Lock) snapshot = Chests.Values.ToList();
            if (snapshot.Count == 0)
                return new { ok = false, message = "还没抓到箱子，先开一次箱子", importable = 0, skipped = 0 };

            int added = 0, updated = 0, items = 0, skipped = 0;
            double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            // v0.12.5：把「这次真的变了哪些箱子」算出来一起推给界面。
            // 之前事件只有 3 个数字，前端只能整表重拉 /api/chests + 明细，150 件的箱子要等两轮 400ms。
            var changedChests = new List<object>();
            var seenChests = new List<object>();

            lock (Store.ChestLock)
            {
                foreach (var c in snapshot)
                {
                    if (!c.HasCoord) { skipped++; continue; }
                    string label = c.Name;
                    if (string.IsNullOrEmpty(label)) label = MatchChest(c).Item2;

                    var chest = Store.Chests.FirstOrDefault(x => x.cx == c.cx && x.cy == c.cy && x.cz == c.cz);
                    bool isNewChest = false;
                    string oldLabel = null;
                    int oldCapacity = 0;
                    if (chest == null)
                    {
                        chest = new Chest { cx = c.cx, cy = c.cy, cz = c.cz, firstSeen = now };
                        Store.Chests.Add(chest);
                        added++;
                        isNewChest = true;
                    }
                    else
                    {
                        updated++;
                        oldLabel = chest.label;
                        oldCapacity = chest.capacity;
                    }

                    if (!string.IsNullOrEmpty(label)) chest.label = label;
                    // v3.71：先比对新旧内容，只有真的变了才刷新时间，
                    // 否则每次导入把所有箱子时间刷成同一个 → 排序永远是乱的。
                    bool changed = chest.itemEntries != c.Slots.Count;
                    if (!changed && chest.itemEntries > 0)
                    {
                        int same = 0;
                        foreach (var kv in c.Slots)
                        {
                            long cc2; long.TryParse(kv.Value[1], out cc2);
                            var old = Store.Items.FirstOrDefault(x =>
                                x.cx == c.cx && x.cy == c.cy && x.cz == c.cz && x.slot == kv.Key);
                            if (old != null && old.itemId == kv.Value[0] && old.count == (int)cc2) same++;
                            else { changed = true; break; }
                        }
                    }
                    // v4.35：0 件的空观测不许把已有物品的箱子清空（只用于登记新空箱）
                    if (c.Slots.Count == 0 && chest.itemEntries > 0) { skipped++; continue; }
                    chest.slotCount = c.Slots.Count;      // 占用格数
                    chest.itemEntries = c.Slots.Count;
                    // v4.29：认出摊位方块 → 直接记成 8 格货架（capacity=8 时列表默认隐藏）
                    if (c.Stall && chest.capacity != 150 && chest.capacity != 30) chest.capacity = 8;
                    // v4.27：容量只在库导入时已知，实时抓包不覆盖
                    // v3.72：只要本次观测到它，就用「抓到它的时刻」刷新，
                    // 不要求内容变化——否则同一个箱子反复开也不会排到前面。
                    // 每个箱子用各自的 c.Last，所以时间不会全变成一样。
                    chest.lastSeen = c.Last > new DateTime(2000, 1, 1)
                        ? new DateTimeOffset(c.Last).ToUnixTimeSeconds() : now;
                    if (changed) chest.syncCount++;
                    if (chest.firstSeen <= 0)
                        chest.firstSeen = c.First > new DateTime(2000, 1, 1)
                            ? new DateTimeOffset(c.First).ToUnixTimeSeconds() : now;

                    // v0.12.5：变了 / 新出现的箱子才带上完整摘要（通常就 1 个），
                    // 只是「又开了一次」的箱子只带坐标+时间，够界面重排就够了。
                    // 注意：上面只比了 itemId/count，宝石、附魔、耐久变了它是看不出来的，
                    // 所以「刚抓到的箱子」（c.Last 就是这一刻）也一律算变——重新开同一个箱子时
                    // 明细必须重拉，否则界面会留着上一次的宝石/耐久。
                    bool fresh = c.Last > DateTime.Now.AddSeconds(-3);
                    if (isNewChest || changed || fresh || !string.Equals(oldLabel, chest.label) || oldCapacity != chest.capacity)
                        changedChests.Add(Store.ChestSummary(chest));
                    seenChests.Add(new { coord = chest.cx + "," + chest.cy + "," + chest.cz, t = (long)(chest.lastSeen * 1000) });

                    // v3.55 增量合并（借鉴仓库管理中枢）：
                    //   按 (坐标,槽位) 就地更新，而不是整箱删除重建；
                    //   本次观测里消失的槽位才移除，避免来回开箱丢数据。
                    var existing = Store.Items
                        .Where(i => i.cx == c.cx && i.cy == c.cy && i.cz == c.cz)
                        .GroupBy(i => i.slot)
                        .ToDictionary(g => g.Key, g => g.First());

                    // v3.90: snapshot before merge, used to compute "last change"
                    var oldSnap = existing.ToDictionary(
                        kv => kv.Key, kv => kv.Value.itemId + "|" + kv.Value.count);

                    foreach (var kv in c.Slots)
                    {
                        long cnt;
                        long.TryParse(kv.Value[1], out cnt);
                        var meta = Store.Lookup(kv.Value[0]);
                        ChestItem it;
                        string elfVal;
                        c.Elf.TryGetValue(kv.Key, out elfVal);
                        int durVal = 0;
                        c.Dur.TryGetValue(kv.Key, out durVal);
                        string gemVal;
                        c.Gems.TryGetValue(kv.Key, out gemVal);
                        string enchVal;
                        c.Ench.TryGetValue(kv.Key, out enchVal);
                        // v0.15.6：宝石明细按槽位缓存，槽位里的物品换掉后旧明细必须作废，
                        // 否则会把上一件装备的宝石套到现在的材料上（历史脏数据就是这么来的）。
                        // 另外不能镶宝石的物品（材料/矿石/破損装备）一律不套宝石明细。
                        bool gemOk = Store.ItemCanCarryGems(kv.Value[0]);
                        if (existing.TryGetValue(kv.Key, out it))
                        {
                            if (!string.Equals(it.itemId, kv.Value[0], StringComparison.Ordinal))
                            {
                                c.Gems.Remove(kv.Key);   // 丢弃上一件物品残留的宝石明细
                                it.gems = null;
                                it.gemCount = 0;
                                gemVal = null;
                            }
                            it.itemId = kv.Value[0];
                            it.count = (int)cnt;
                            it.name = meta != null ? (meta.name ?? "") : "";
                            // v0.10.08：新数据没有附魔/宝石时，保留已有的（否则每次重启都会被清空）
                            if (!string.IsNullOrEmpty(elfVal)) ApplyElf(it, elfVal);
                            if (durVal > 0) it.durable = durVal;                       // v0.10.12
                            if (gemOk) ApplyGems(it, gemVal);
                            else { it.gems = null; it.gemCount = 0; }                  // v0.15.6
                            ApplyEnchants(it, enchVal);                                // v0.10.13
                            existing.Remove(kv.Key);
                        }
                        else
                        {
                            var ni = new ChestItem
                            {
                                cx = c.cx, cy = c.cy, cz = c.cz,
                                slot = kv.Key,
                                itemId = kv.Value[0],
                                count = (int)cnt,
                                name = meta != null ? (meta.name ?? "") : ""
                            };
                            ApplyElf(ni, elfVal);
                            if (durVal > 0) ni.durable = durVal;
                            if (gemOk) ApplyGems(ni, gemVal);                          // v0.15.6
                            ApplyEnchants(ni, enchVal);
                            Store.Items.Add(ni);
                        }
                        items++;
                    }

                    // v3.90: compute latest change (largest delta) before removing stale slots
                    try
                    {
                        string bestKind = null, bestItem = null;
                        int bestSlot = 0, bestCount = 0, bestMag = 0;
                        foreach (var kv in c.Slots)
                        {
                            long cnt; long.TryParse(kv.Value[1], out cnt);
                            string nv = kv.Value[0] + "|" + cnt;
                            string ov;
                            if (!oldSnap.TryGetValue(kv.Key, out ov))
                            {
                                if (Math.Abs((int)cnt) > bestMag)
                                {
                                    bestMag = Math.Abs((int)cnt);
                                    bestKind = "added"; bestSlot = kv.Key;
                                    bestItem = kv.Value[0]; bestCount = (int)cnt;
                                }
                            }
                            else if (ov != nv)
                            {
                                int oldCnt = 0;
                                int.TryParse(ov.Substring(ov.LastIndexOf('|') + 1), out oldCnt);
                                int delta = (int)cnt - oldCnt;
                                if (Math.Abs(delta) > bestMag)
                                {
                                    bestMag = Math.Abs(delta);
                                    bestKind = "changed"; bestSlot = kv.Key;
                                    bestItem = kv.Value[0]; bestCount = delta;
                                }
                            }
                        }
                        // v3.90：观测可能是「部分帧」（只发了一部分槽位），
                        // 这种情况下消失的槽位不算被拿走，否则会刷出一堆假 removed。
                        bool fullObs = c.Slots.Count >= oldSnap.Count;
                        foreach (var kv in oldSnap)
                        {
                            if (!fullObs) break;
                            if (c.Slots.ContainsKey(kv.Key)) continue;
                            int oldCnt = 0;
                            int.TryParse(kv.Value.Substring(kv.Value.LastIndexOf('|') + 1), out oldCnt);
                            if (Math.Abs(oldCnt) > bestMag)
                            {
                                bestMag = Math.Abs(oldCnt);
                                bestKind = "removed"; bestSlot = kv.Key;
                                bestItem = kv.Value.Substring(0, kv.Value.LastIndexOf('|'));
                                bestCount = oldCnt;
                            }
                        }
                        if (bestKind != null)
                        {
                            var bm = Store.Lookup(bestItem);
                            chest.lastKind = bestKind;
                            chest.lastSlot = bestSlot;
                            chest.lastItemId = bestItem;
                            chest.lastName = bm != null ? (bm.name ?? "") : bestItem;
                            chest.lastCount = bestCount;
                            chest.lastAt = c.Last > new DateTime(2000, 1, 1)
                                ? new DateTimeOffset(c.Last).ToUnixTimeSeconds() : now;
                        }
                    }
                    catch { }
                    // 剩下的就是本次没见到的槽位（箱子被清空/移动）
                    foreach (var gone in existing.Values) Store.Items.Remove(gone);
                }
            }

            if (added + updated == 0)
                return new { ok = false, message = "所有箱子都没有坐标，无法放进箱子内容", importable = 0, skipped };

            // v3.75：先让界面拿到数据，磁盘写盘放到后台（1MB JSON 同步写要 300-400ms）
            string save = "后台保存";
            ThreadPool.QueueUserWorkItem(_ => { try { Store.SaveChests(); } catch { } });
            try
            {
                Server.ImportCount++;
                Server.LastImport = DateTime.Now.ToString("HH:mm:ss.fff") + " (+" + added + "/~" + updated + " " + items + "件)";
                Server.Broadcast("chest_import", new { added = added, updated = updated, items = items, changed = changedChests, seen = seenChests });
            }
            catch { }
            return new
            {
                ok = true,
                added,
                updated,
                items,
                skipped,
                chests = Store.Chests.Count,
                save,
                message = "已导入箱子内容：新增 " + added + " 个、更新 " + updated + " 个，物品 " + items + " 条" +
                          (skipped > 0 ? "（" + skipped + " 个没坐标已跳过）" : "")
            };
        }

        /// <summary>用内容指纹在 warehouse.db 快照里反查这是哪个箱子</summary>
        static Tuple<string, string, int> MatchChest(CapturedChest cap)
        {
            if (cap.Slots.Count == 0 || Store.Items.Count == 0) return Tuple.Create("", "", 0);

            // 按坐标聚合快照
            var byChest = Store.Items
                .GroupBy(i => i.cx + "," + i.cy + "," + i.cz)
                .ToDictionary(g => g.Key, g => g.ToDictionary(i => i.slot, i => i.itemId));

            string bestCoord = "";
            string bestLabel = "";
            double bestScore = 0;

            foreach (var kv in byChest)
            {
                var dbSlots = kv.Value;
                if (dbSlots.Count == 0) continue;
                int hit = 0;
                foreach (var s in cap.Slots)
                {
                    string id;
                    if (dbSlots.TryGetValue(s.Key, out id) && id == s.Value[0]) hit++;
                }
                double score = (double)hit / cap.Slots.Count;
                if (score > bestScore) { bestScore = score; bestCoord = kv.Key; }
            }

            if (bestScore < 0.5) return Tuple.Create("", "", (int)(bestScore * 100));

            var chest = Store.Chests.FirstOrDefault(c => c.cx + "," + c.cy + "," + c.cz == bestCoord);
            if (chest != null) bestLabel = chest.label;
            return Tuple.Create(bestCoord, bestLabel ?? "", (int)(bestScore * 100));
        }

        public static object ChestItemsJson(string key)
        {
            lock (Lock)
            {
                CapturedChest c;
                if (!Chests.TryGetValue(key, out c))
                {
                    c = Chests.Values.FirstOrDefault(x => x.Coord == key);
                    if (c == null) return new List<object>();
                }
                return c.Slots.OrderBy(kv => kv.Key).Select(kv => (object)new
                {
                    slot = kv.Key,
                    itemId = kv.Value[0],
                    name = Store.NameOf(kv.Value[0]),
                    icon = Store.IconOf(kv.Value[0]),
                    count = long.Parse(kv.Value[1])
                }).ToList();
            }
        }

        public static void ClearChests()
        {
            lock (Lock) { Chests.Clear(); Streams.Clear(); _dirty = true; }
            Save(true);
        }

        /// <summary>v0.10.09：按坐标忘掉抓包容器 —— 删除箱子时必须调用，
        /// 否则 captured.json 里还留着，下次 ImportToStore 会把箱子「复活」</summary>
        public static int ForgetCoord(int cx, int cy, int cz)
        {
            int n = 0;
            lock (Lock)
            {
                var keys = Chests.Where(kv => kv.Value.cx == cx && kv.Value.cy == cy && kv.Value.cz == cz)
                                 .Select(kv => kv.Key).ToList();
                foreach (var k in keys) { Chests.Remove(k); n++; }
                if (n > 0) _dirty = true;
            }
            if (n > 0) Save(true);
            return n;
        }

        /// <summary>v0.10.09：解析诊断 —— 打开后把每次解析出的槽位写 parse.log</summary>
        public static bool ParseLog = false;
        /// <summary>v0.10.11：单独开关——记录每条物品记录的原始字节</summary>
        public static bool ParseItemRawLog = false;
        static readonly object _plLock = new object();

        static void LogParse(int px, int py, int pz, Dictionary<int, string[]> slots, bool shelf)
        {
            if (!ParseLog) return;
            try
            {
                var sb2 = new StringBuilder();
                sb2.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ')
                   .Append(px).Append(',').Append(py).Append(',').Append(pz)
                   .Append(shelf ? " SHELF" : "")
                   .Append(" slots=").Append(slots.Count);
                foreach (var kv in slots.OrderBy(k => k.Key))
                    sb2.Append(" [").Append(kv.Key).Append('=').Append(kv.Value[0]).Append('x').Append(kv.Value[1]).Append(']');
                sb2.AppendLine();
                lock (_plLock)
                {
                    File.AppendAllText(Path.Combine(Store.DataDir, "parse.log"), sb2.ToString(), new UTF8Encoding(false));
                }
            }
            catch { }
        }

        // ---- 聊天抓包 ----
        static readonly Regex CtServer = new Regex(@"^<([^<>]{2,20})>$", RegexOptions.Compiled);

        /// <summary>扫描下行流里的聊天消息（消息头 A5 xx xx xx 08 07）</summary>
        /// <summary>已记录的服务器 IP → 名称映射（可在数据采集页手动补充）</summary>
        public static readonly Dictionary<string, string> ServerIpMap = new Dictionary<string, string>
        {
            { "118.196.12.190", "应许之地" }
        };

        static string GuessServerByIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return "";
            string nm;
            return ServerIpMap.TryGetValue(ip, out nm) ? nm : "";
        }
        /// <summary>当前连接的目标服务器名（用于聊天消息的服务器归属）</summary>
        public static string CurrentServerName = "";

        // v4.59：区服自动识别。聊天报文内层 f10 就是官方 zone_id（捕获器同款做法：
        // 它的诊断串是「[区服诊断] f10=%d → %s」，并自带 MapServerName / MapPlayerServer 两张表）。
        // 以前的注释「f1~f10 无 server」看错：f10=8 就是无尽之海，只是一直没拿来用。
        static readonly Dictionary<int, string> ZoneNames = new Dictionary<int, string>
        {
            { 1, "应许之地" }, { 2, "魔女小樱" }, { 3, "拉普达" },   { 4, "怨灵武士" },
            { 5, "阿努比斯" }, { 6, "生命之树" }, { 7, "遗忘之境" }, { 8, "无尽之海" },
            { 9, "缥缈之峰" }, { 10, "绽放之花" }, { 11, "铭心之界" }, { 12, "旷野之原" },
            { 13, "参天之林" }, { 14, "暗涌之泉" }, { 17, "轻云之月" }, { 18, "流风之雪" }
        };
        static readonly object _zoneLock = new object();

        /// <summary>v4.59：zone_id → 区服名；0 或未知返回空串</summary>
        public static string ZoneNameById(long id)
        {
            if (id <= 0 || id > 9999) return "";
            string nm;
            lock (_zoneLock) { return ZoneNames.TryGetValue((int)id, out nm) ? nm : ""; }
        }

        /// <summary>v4.59：serverlist_all 拉到内置表里没有的区服时补进来</summary>
        static void LearnZoneName(int id, string name)
        {
            if (id <= 0 || string.IsNullOrEmpty(name)) return;
            lock (_zoneLock) { if (!ZoneNames.ContainsKey(id)) ZoneNames[id] = name; }
        }

        /// <summary>v4.59：玩家 UID → 最近一次识别到的区服（f10 缺失时兜底）</summary>
        static readonly Dictionary<string, string> PlayerServer = new Dictionary<string, string>();

        static void RememberPlayerServer(string uid, string server)
        {
            if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(server)) return;
            lock (PlayerServer)
            {
                PlayerServer[uid] = server;
                if (PlayerServer.Count > 5000) PlayerServer.Clear();   // 有界，防止无限涨
            }
        }

        static string CachedPlayerServer(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return "";
            lock (PlayerServer)
            {
                string s;
                return PlayerServer.TryGetValue(uid, out s) ? s : "";
            }
        }

        /// <summary>v4.59：区服归属 = 报文 f10 → 该玩家上次识别 → 正文区服名 → 设置值 → 连接目标</summary>
        static string ResolveServer(string uid, long zoneId, string content)
        {
            string server = ZoneNameById(zoneId);
            if (server.Length > 0) { RememberPlayerServer(uid, server); return server; }
            server = CachedPlayerServer(uid);
            if (server.Length > 0) return server;
            if (!string.IsNullOrEmpty(content))
            {
                foreach (var s in ServerNames())
                    if (content.Contains(s)) return s;
            }
            server = (Capture.ServerName ?? "").Trim();
            if (server.Length > 0) return server;
            // v4.59：不再用连接 IP 兜底——IP 映射表把「无尽之海」判成「应许之地」过，
            // 宁可显示「未知」也不要给错区服。
            return "";
        }

        /// <summary>
        /// 频道编号 → 名称。
        /// 已逆向确认：f1=4 → 公屏。
        /// 其他值保留为「频道N」而不是猜成「附近」，方便后续识别私聊/队伍/公会。
        /// 抓到新值后可在 ChannelMap 里补上。
        /// </summary>
        static readonly Dictionary<int, string> ChannelMap = new Dictionary<int, string>
        {
            { 4, "公屏" },
            { 3, "附近" },
            { 5, "私聊" },
            { 6, "队伍" },
            { 7, "公会" }
        };

        static string ChannelName(int ch)
        {
            string nm;
            if (ChannelMap.TryGetValue(ch, out nm)) return nm;
            if (ch < 0) return "公屏";
            // 未知频道：记录原始编号，不猜测
            return "频道" + ch;
        }
        /// <summary>
        /// v4.03：XMPP 抓包。游戏用的是 Openfire（yworld.openfire.com），
        /// 聊天 stanza 是明文 &lt;message&gt;，附近/队伍等频道都从这里走。
        /// </summary>
        static void FeedXmpp(string key, byte[] payload)
        {
            XmppBuf xb;
            lock (XmppStreams)
            {
                if (!XmppStreams.TryGetValue(key, out xb)) { xb = new XmppBuf(); XmppStreams[key] = xb; }
            }
            lock (xb)
            {
                int old = xb.Buf.Length;
                if (old > 512 * 1024) xb.Buf = new byte[0];
                var nb = new byte[xb.Buf.Length + payload.Length];
                Buffer.BlockCopy(xb.Buf, 0, nb, 0, xb.Buf.Length);
                Buffer.BlockCopy(payload, 0, nb, xb.Buf.Length, payload.Length);
                xb.Buf = nb;

                string txt = Encoding.UTF8.GetString(xb.Buf);
                int scan = Math.Max(0, txt.Length - 200000);
                while (true)
                {
                    int a = txt.IndexOf("<message", scan, StringComparison.Ordinal);
                    if (a < 0) break;
                    int b = txt.IndexOf("</message>", a, StringComparison.Ordinal);
                    if (b < 0) break;
                    string stanza = txt.Substring(a, b - a + 10);
                    ParseXmppMessage(stanza);
                    scan = b + 10;
                }
                // 只保留尾部，防止无限增长
                if (xb.Buf.Length > 256 * 1024)
                {
                    var keep = new byte[64 * 1024];
                    Buffer.BlockCopy(xb.Buf, xb.Buf.Length - keep.Length, keep, 0, keep.Length);
                    xb.Buf = keep;
                }
            }
        }

        /// <summary>解析一条 XMPP message stanza</summary>
        static void ParseXmppMessage(string stanza)
        {
            try
            {
                string from = Attr(stanza, "from");
                string type = Attr(stanza, "type");
                var bm = System.Text.RegularExpressions.Regex.Match(stanza, "<body[^>]*>(.*?)</body>",
                    System.Text.RegularExpressions.RegexOptions.Singleline);
                if (!bm.Success) return;
                string body = bm.Groups[1].Value;
                body = body.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&")
                           .Replace("&quot;", "\"").Replace("&apos;", "'");
                string nick = from.Contains("/") ? from.Substring(from.IndexOf('/') + 1) : from;
                string uid = from.Contains("@") ? from.Substring(0, from.IndexOf('@')) : from;

                // 频道：先记录原始 type，等样本确认后再映射
                string channel = type == "chat" ? "私聊" : type == "groupchat" ? "队伍" : "附近";
                lock (ChatLock)
                {
                    if (ChatDup(uid, channel, body)) return;
                    if (LiveChats.Count > 20000) LiveChats.RemoveAt(0);
                    LiveChats.Add(new ChatEntry
                    {
                        time = DateTime.Now,
                        channel = channel,
                        uid = uid,
                        nick = nick,
                        // v4.59：XMPP 附近没有 f10，用该玩家上次识别到的区服兜底
                        server = ResolveServer(uid, 0, body),
                        content = body.Trim()
                    });
                }
                AddRawCandidate(-100, body, stanza.Length > 40 ? stanza.Substring(0, Math.Min(160, stanza.Length)) : stanza);
            }
            catch { }
        }

        static string Attr(string s, string name)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s, name + "=['\"]([^'\"]*)['\"]");
            return m.Success ? m.Groups[1].Value : "";
        }

        static void ScanChat(StreamBuf sb, byte[] buf, int total)
        {
            int i = Math.Max(0, sb.ChatScanned - 4);
            while (i < total - 10)
            {
                // v4.04：聊天头是 A5 ?? 8B A7 + 顶层 protobuf。
                // 以前写死「08 07」（公屏的消息类型），附近是 08 01 → 全部被跳过。
                if (buf[i] != 0xA5 || buf[i + 2] != 0x8B || buf[i + 3] != 0xA7) { i++; continue; }

                // 消息体从 4 字节头之后开始
                int bodyStart = i + 4;
                int next = FindChatHeader(buf, bodyStart, total);
                int bodyEnd = (next > bodyStart) ? next : total;
                if (bodyEnd - bodyStart >= 4) ParseChatPayload(buf, bodyStart, bodyEnd);
                i = (next > bodyStart) ? next : total;
            }
            sb.ChatScanned = total;
        }

        static int FindChatHeader(byte[] b, int from, int end)
        {
            for (int i = Math.Max(0, from); i < end - 6; i++)
                if (b[i] == 0xA5 && b[i + 2] == 0x8B && b[i + 3] == 0xA7) return i;
            return -1;
        }

        /// <summary>从聊天 payload 精确解析：f2{f1=频道, f2{f2=正文}, f3=UID, f4=昵称}</summary>
        static void ParseChatPayload(byte[] b, int start, int end)
        {
            var top = ParseFields(b, start, end);
            byte[] inner = GetBytes(top, 2);
            if (inner == null)
            {
                try { AddRawCandidate(-2, "", Hex(b, Math.Min(end - start, 48))); } catch { }
                return;
            }

            var ip = ParseFields(inner, 0, inner.Length);
            int ch = (int)GetInt(ip, 1, -1);
            // v4.02：把原始频道理出来，便于确认「附近」到底是哪个编号
            try
            {
                byte[] probe = GetBytes(ip, 2);
                string preview = "";
                if (probe != null)
                {
                    var sp0 = ParseFields(probe, 0, probe.Length);
                    var body0 = GetBytes(sp0, 2);
                    preview = body0 != null ? Utf8(body0) : "";
                }
                AddRawCandidate(ch, preview, Hex(b, Math.Min(end - start, 48)));
            }
            catch { }
            byte[] sub = GetBytes(ip, 2);
            byte[] uidB = GetBytes(ip, 3);
            byte[] nickB = GetBytes(ip, 4);

            string content = "";
            if (sub != null)
            {
                var sp = ParseFields(sub, 0, sub.Length);
                byte[] body = GetBytes(sp, 2);
                if (body != null) content = Utf8(body);
                if (content.Length == 0)
                {
                    byte[] t0 = GetBytes(sp, 1);
                    if (t0 != null) content = Utf8(t0);
                }
            }

            // v4.05：只有正文为空时才退回启发式。
            // 以前「纯数字/纯英文」也会触发，结果 "1" 被替换成昵称。
            if (content.Trim().Length == 0)
            {
                var strs = new List<string>();
                CollectStrings(b, start, end, 0, strs);
                string best = "";
                foreach (var s in strs) if (HasChinese(s) && s.Length > best.Length) best = s;
                if (best.Length == 0) return;
                content = best;
            }

            string uid = uidB != null ? Utf8(uidB) : "";
            string nick = nickB != null ? Utf8(nickB) : "";
            // v4.59：区服就在报文里——内层 f10 = 官方 zone_id（见 ZoneNames）。
            // 公屏 f10 等于所在区服；附近是跨服频道，f10 是每个发言玩家各自的区服。
            long zoneId = GetInt(ip, 10, 0);
            string server = ResolveServer(uid, zoneId, content);

            // 频道：报文 f1 字段。已确认 ch=4 为公屏；
            // 其他值不再一律当成「附近」，保留真实编号便于后续识别私聊/队伍。
            string channel = ChannelName(ch);

            lock (ChatLock)
            {
                if (ChatDup(uid, channel, content)) return;
                if (LiveChats.Count > 20000) LiveChats.RemoveAt(0);
                LiveChats.Add(new ChatEntry
                {
                    time = DateTime.Now,
                    channel = channel,
                    uid = uid,
                    nick = nick,
                    server = server,
                    content = content.Trim()
                });
            }
        }

        /// <summary>v4.11：全服实时状态（官方 serverlist_all）</summary>
        public class SrvStat
        {
            public string name, zone, ip;
            public int port, online, status, zoneId;   // v4.25：zoneId 对应 nkg{N}.huya.com
        }

        public static List<SrvStat> ServerStats = new List<SrvStat>();
        public static string ServerStatsAt = "";
        static readonly object _srvStatLock = new object();

        public static void RefreshServerStats()
        {
            try
            {
                using (var wc = new System.Net.WebClient())
                {
                    wc.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                    wc.Encoding = Encoding.UTF8;
                    string json = wc.DownloadString("https://next.huya.com/serverlist_all");
                    var list = Store.Ser.Deserialize<List<Dictionary<string, object>>>(json);
                    var rows = new List<SrvStat>();
                    if (list != null)
                    {
                        foreach (var d in list)
                        {
                            var st = new SrvStat();
                            object v;
                            if (d.TryGetValue("name", out v)) st.name = Convert.ToString(v);
                            if (d.TryGetValue("zone", out v)) st.zone = Convert.ToString(v);
                            if (d.TryGetValue("game_server_ip", out v)) st.ip = Convert.ToString(v);
                            if (d.TryGetValue("game_server_port", out v)) st.port = Convert.ToInt32(v);
                            if (d.TryGetValue("online_num", out v)) st.online = Convert.ToInt32(v);
                            if (d.TryGetValue("status", out v)) st.status = Convert.ToInt32(v);
                            if (d.TryGetValue("zone_id", out v)) st.zoneId = Convert.ToInt32(v);
                            if (!string.IsNullOrEmpty(st.name) && st.name != "区服0") rows.Add(st);
                            LearnZoneName(st.zoneId, st.name);   // v4.59：官方表兜底补全区服名
                        }
                    }
                    rows.Sort((a, b) => b.online.CompareTo(a.online));
                    lock (_srvStatLock)
                    {
                        ServerStats = rows;
                        ServerStatsAt = DateTime.Now.ToString("HH:mm:ss");
                    }
                }
            }
            catch { }
        }

        /// <summary>v4.11：给 Server 用的全服状态视图</summary>
        public static object ServerStatsView()
        {
            RefreshServerStats();
            List<SrvStat> rows;
            lock (_srvStatLock) rows = ServerStats.ToList();
            var known = new HashSet<string>(ServerNames());   // v4.11：只保留 12 个正式区服
            return new
            {
                ok = true,
                updated = ServerStatsAt,
                rows = rows.Where(x => known.Contains(x.name)).Select(x => new
                {
                    name = x.name,
                    zone = x.zone,
                    zoneId = x.zoneId,
                    online = x.online,
                    ip = x.ip,
                    port = x.port,
                    onlineFlag = x.online > 0
                }).ToList()
            };
        }

        /// <summary>v4.10：已采集的聊天（含历史），供「历史记录搜索」</summary>
        public static List<ChatEntry> ChatsSince()
        {
            var list = new List<ChatEntry>();
            try { list.AddRange(Store.Chats); } catch { }
            try { lock (ChatLock) list.AddRange(LiveChats); } catch { }
            return list.OrderByDescending(c => c.time).ToList();
        }

        /// <summary>v4.10：区服列表（供区服状态面板）</summary>
        public static List<string> ServerNamesList()
        {
            var l = ServerNames().ToList();
            l.Sort(StringComparer.Ordinal);
            return l;
        }

        static HashSet<string> _srvNames;
        static HashSet<string> ServerNames()
        {
            if (_srvNames != null) return _srvNames;
            // v4.59：补全官方 16 个正式区服（与 ZoneNames 的 zone_id 表一致）
            var set = new HashSet<string> {
                "应许之地","魔女小樱","拉普达","怨灵武士","阿努比斯","生命之树","遗忘之境","无尽之海",
                "缥缈之峰","绽放之花","铭心之界","旷野之原","参天之林","暗涌之泉","轻云之月","流风之雪"
            };
            // v4.11：不再把占位名「区服0」当成真实区服
            try
            {
                foreach (var c in Store.Chats)
                    if (!string.IsNullOrEmpty(c.server) && c.server != "区服0") set.Add(c.server);
            }
            catch { }
            _srvNames = set;
            return set;
        }
        static Dictionary<int, List<object>> ParseFields(byte[] b, int start, int end)
        {
            var res = new Dictionary<int, List<object>>();
            int i = start;
            // v4.59：原来写 i < end-2，末尾只剩 2 字节的字段（比如区服 f10）永远读不到。
            // protobuf 最小字段是 tag+1 字节，所以允许 i = end-2。
            while (i < end - 1)
            {
                byte tag = b[i];
                int f = tag >> 3, wt = tag & 7;
                if (f == 0 || f > 200) { i++; continue; }
                if (wt == 0)
                {
                    long v; int p = i + 1;
                    if (!ReadVarint(b, ref p, end, out v)) break;
                    Add(res, f, v); i = p;
                }
                else if (wt == 2)
                {
                    long L; int p = i + 1;
                    if (!ReadVarint(b, ref p, end, out L) || L < 0 || p + L > end) break;
                    var seg = new byte[(int)L];
                    Buffer.BlockCopy(b, p, seg, 0, (int)L);
                    Add(res, f, seg);
                    i = p + (int)L;
                }
                else if (wt == 5) i += 5;
                else if (wt == 1) i += 9;
                else break;
            }
            return res;
        }

        static void Add(Dictionary<int, List<object>> d, int f, object v)
        {
            List<object> list;
            if (!d.TryGetValue(f, out list)) { list = new List<object>(); d[f] = list; }
            list.Add(v);
        }

        static byte[] GetBytes(Dictionary<int, List<object>> d, int f)
        {
            List<object> l;
            if (!d.TryGetValue(f, out l) || l.Count == 0) return null;
            return l[0] as byte[];
        }

        static long GetInt(Dictionary<int, List<object>> d, int f, long def)
        {
            List<object> l;
            if (!d.TryGetValue(f, out l) || l.Count == 0) return def;
            var v = l[0];
            return (v is long) ? (long)v : def;
        }

        static string Utf8(byte[] b)
        {
            try { return new UTF8Encoding(false, true).GetString(b).Trim(); }
            catch { return ""; }
        }

        static void CollectStrings(byte[] b, int start, int end, int depth, List<string> outp)
        {
            if (depth > 3) return;
            int i = start;
            while (i < end - 2)
            {
                byte tag = b[i];
                int f = tag >> 3, wt = tag & 7;
                if (f == 0 || f > 60) { i++; continue; }
                if (wt == 0)
                {
                    long v; int p = i + 1;
                    if (!ReadVarint(b, ref p, end, out v)) return;
                    i = p;
                }
                else if (wt == 2)
                {
                    long L; int p = i + 1;
                    if (!ReadVarint(b, ref p, end, out L) || L < 0) return;
                    if (p + L > end) return;
                    int segEnd = p + (int)L;
                    string s = TryUtf8(b, p, (int)L);
                    if (s != null) { outp.Add(s); i = segEnd; continue; }
                    CollectStrings(b, p, segEnd, depth + 1, outp);
                    i = segEnd;
                }
                else if (wt == 5) { i += 5; }
                else if (wt == 1) { i += 9; }
                else return;
            }
        }

        static string TryUtf8(byte[] b, int off, int len)
        {
            if (len <= 0 || len > 400) return null;
            try
            {
                string s = new UTF8Encoding(false, true).GetString(b, off, len);
                if (s.Length == 0) return null;
                int printable = s.Count(c => !char.IsControl(c));
                if (printable != s.Length) return null;
                if (!HasChinese(s) && !(s.Length >= 4 && s.All(char.IsDigit))) return null;
                return s;
            }
            catch { return null; }
        }

        static bool HasChinese(string s)
        {
            foreach (char c in s) if (c >= 0x4E00 && c <= 0x9FFF) return true;
            return false;
        }

        public static object LiveChatsJson(string q, int limit, string channel, string server)
        {
            List<ChatEntry> snap;
            lock (ChatLock) snap = LiveChats.ToList();
            var qy = snap.AsEnumerable();
            if (!string.IsNullOrEmpty(q))
                qy = qy.Where(c => c.content.Contains(q) || c.nick.Contains(q) || c.uid.Contains(q));
            // v0.14.0：应用内采集原来不支持频道/区服筛选，选了「附近」还是全量
            if (!string.IsNullOrEmpty(channel) && channel != "all")
                qy = qy.Where(c => c.channel == channel);
            if (!string.IsNullOrEmpty(server) && server != "all")
                qy = qy.Where(c => c.server == server);
            var list = qy.Reverse().Take(limit).ToList();
            return new
            {
                total = snap.Count,
                filtered = qy.Count(),
                uniq = qy.Select(c => c.uid).Where(x => x.Length > 0).Distinct().Count(),
                servers = qy.Select(c => c.server).Where(x => x.Length > 0).Distinct().Count(),
                counts = new
                {
                    pub = snap.Count(c => c.channel == "公屏"),
                    near = snap.Count(c => c.channel == "附近")
                },
                rows = list.Select(c => new
                {
                    t = c.time.ToString("MM-dd HH:mm:ss"),
                    ch = c.channel,
                    nick = c.nick,
                    uid = c.uid,
                    server = (c.server == "区服0" ? "" : c.server),
                    content = c.content
                }).ToList()
            };
        }

        /// <summary>取实时抓包聊天的快照（供 ChatTail 合并用）</summary>
        public static List<ChatEntry> LiveChatsSnapshot()
        {
            lock (ChatLock) return LiveChats.ToList();
        }
        public static void ClearLiveChats()
        {
            lock (ChatLock) { LiveChats.Clear(); _chatSeen.Clear(); }
        }

        // ---- 桌面交互（供设置面板调用）----
        public static string OpenUi(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); return "ok"; }
            catch (Exception) { return "fail"; }
        }

        public static void ExitApp()
        {
            ExitRequested = true;
            try { Save(true); Stop(); } catch { }
            try
            {
                var w = MainWindow;
                if (w != null && !w.IsDisposed)
                {
                    w.BeginInvoke((Action)(() => { try { w.Close(); } catch { } Application.Exit(); }));
                    return;
                }
            }
            catch { }
            try { Environment.Exit(0); } catch { Application.Exit(); }
        }

        /// <summary>统计时间戳晚于 after 的聊天条数（v3.48 供「N 条后刷新」用）</summary>
        public static int ChatCountAfter(long afterMs)
        {
            int n = 0;
            try
            {
                foreach (var c in Store.Chats)
                    if (new DateTimeOffset(c.time).ToUnixTimeMilliseconds() > afterMs) n++;
            }
            catch { }
            try
            {
                lock (ChatLock)
                {
                    foreach (var c in LiveChats)
                        if (new DateTimeOffset(c.time).ToUnixTimeMilliseconds() > afterMs) n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>最近一条聊天的时间戳（毫秒），供长轮询判断是否有新消息</summary>
        public static long ChatLatestMs()
        {
            long max = 0;
            try
            {
                foreach (var c in Store.Chats)
                {
                    long t = new DateTimeOffset(c.time).ToUnixTimeMilliseconds();
                    if (t > max) max = t;
                }
            }
            catch { }
            try
            {
                lock (ChatLock)
                {
                    foreach (var c in LiveChats)
                    {
                        long t = new DateTimeOffset(c.time).ToUnixTimeMilliseconds();
                        if (t > max) max = t;
                    }
                }
            }
            catch { }
            return max;
        }

        public static object StatusJson()
        {
            List<Candidate> snapshot;
            lock (Lock) snapshot = Cand.Skip(Math.Max(0, Cand.Count - 200)).ToList();
            return new
            {
                running = Running,
                chatOn = CaptureChat,
                chestOn = CaptureChest,
                liveChats = LiveChats.Count,
                status = Status,
                packets = Packets,
                tcpFrames = TcpFrames,
                matched = Matched,
                bytes = Bytes,
                elapsed = Running ? (int)(DateTime.Now - StartedAt).TotalSeconds : 0,
                filterIp = FilterIp,
                filterPort = FilterPort,
                allTraffic = AllTraffic,
                dumpDir = LearnDir,
                // v4.34：箱子解析诊断
                coordsSeen = CoordsSeen,
                containerFlags = ContainerFlags,
                emptyEmitted = EmptyEmitted,
                stallSkipped = StallSkipped,
                            playerPanelSkipped = PlayerPanelSkipped,
                coordSamples = CoordSamples.ToArray(),   // v4.35
                candidates = snapshot.Select(c => new
                {
                    id = c.id, time = c.time, dir = c.dir,
                    length = c.length, itemHits = c.itemHits,
                    sample = c.sample, hexHead = c.hexHead
                }).ToList()
            };
        }
    }

    // ==================== 聊天日志实时跟踪 ====================
    /// <summary>增量跟踪「奶块消息捕获器」输出的 txt，实时解析成消息流</summary>
    public static class ChatTail
    {
        static readonly object Lock = new object();
        static readonly Dictionary<string, long> Offsets = new Dictionary<string, long>();
        static readonly HashSet<string> Seen = new HashSet<string>();
        public static readonly List<ChatEntry> Entries = new List<ChatEntry>();
        static readonly Regex LineRx = new Regex(
            @"^\[(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\]\s+「(\d+)」(.+?)\s+<([^>]+)>:\s?(.*)$",
            RegexOptions.Compiled);

        public static string Poll(string dir, out int added)
        {
            added = 0;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return "目录不存在";
            int files = 0;
            lock (Lock)
            {
                foreach (var f in Directory.GetFiles(dir, "*.txt", SearchOption.AllDirectories))
                {
                    files++;
                    string ch = Path.GetFileNameWithoutExtension(f).Contains("公屏") ? "公屏"
                              : Path.GetFileNameWithoutExtension(f).Contains("附近") ? "附近" : "其他";
                    long off;
                    if (!Offsets.TryGetValue(f, out off)) off = 0;
                    try
                    {
                        using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            if (fs.Length <= off) { Offsets[f] = fs.Length; continue; }
                            fs.Seek(off, SeekOrigin.Begin);
                            using (var sr = new StreamReader(fs, Encoding.UTF8))
                            {
                                string line;
                                while ((line = sr.ReadLine()) != null)
                                {
                                    if (line.Length == 0) continue;
                                    var m = LineRx.Match(line);
                                    DateTime t;
                                    if (!m.Success || !DateTime.TryParse(m.Groups[1].Value, out t)) continue;
                                    string uid = m.Groups[2].Value;
                                    string content = m.Groups[5].Value;
                                    string key = uid + "|" + content + "|" + m.Groups[1].Value;
                                    if (!Seen.Add(key)) continue;
                                    Entries.Add(new ChatEntry
                                    {
                                        time = t,
                                        channel = ch,
                                        uid = uid,
                                        nick = m.Groups[3].Value.Trim(),
                                        server = m.Groups[4].Value,
                                        content = content
                                    });
                                    added++;
                                }
                                Offsets[f] = fs.Position;
                            }
                        }
                    }
                    catch { /* 文件被占用等情况跳过 */ }
                }
                if (Entries.Count > 60000) Entries.RemoveRange(0, Entries.Count - 60000);
            }
            return string.Format("{0} 个文件 · 新增 {1} 条 · 累计 {2} 条", files, added, Entries.Count);
        }

        public static object Json(string q, string channel, int limit)
        {
            return Json(q, channel, null, limit);
        }

        public static object Json(string q, string channel, string server, int limit)
        {
            List<ChatEntry> snap;
            lock (Lock) snap = Entries.ToList();

            // 合并实时抓包的聊天：抓到的消息不该因为数据源不同而看不到
            try
            {
                var live = Capture.LiveChatsSnapshot();
                if (live != null && live.Count > 0)
                {
                    var seen = new HashSet<string>();
                    foreach (var c in snap)
                        seen.Add(c.time.ToString("MMddHHmmss") + "|" + c.uid + "|" + c.content);
                    bool merged = false;
                    foreach (var c in live)
                    {
                        string k = c.time.ToString("MMddHHmmss") + "|" + c.uid + "|" + c.content;
                        if (seen.Add(k)) { snap.Add(c); merged = true; }
                    }
                    if (merged) snap.Sort((a, b) => a.time.CompareTo(b.time));
                }
            }
            catch { }

            var qy = snap.AsEnumerable();
            if (!string.IsNullOrEmpty(channel) && channel != "all")
            {
                if (channel == "私聊")
                    qy = qy.Where(c => c.channel == "私聊" || c.channel == "队伍" || c.channel == "公会");
                else
                    qy = qy.Where(c => c.channel == channel);
            }
            if (!string.IsNullOrEmpty(server) && server != "all")
                qy = qy.Where(c => c.server == server);
            if (!string.IsNullOrEmpty(q))
                qy = qy.Where(c => c.content.Contains(q) || c.nick.Contains(q) || c.uid.Contains(q));

            var list = qy.Reverse().Take(limit).ToList();

            // 服务器分布（全量，不受当前筛选影响，供下拉框使用）
            var serverList = snap
                .Where(c => !string.IsNullOrEmpty(c.server) && c.server != "区服0")
                .GroupBy(c => c.server)
                .Select(g => new { name = g.Key, count = g.Count() })
                .OrderByDescending(x => x.count)
                .ToList();

            // 频道分布
            var chAns = new Dictionary<string, int>();
            foreach (var c in snap)
            {
                int n;
                chAns.TryGetValue(c.channel, out n);
                chAns[c.channel] = n + 1;
            }

            return new
            {
                total = snap.Count,
                filtered = qy.Count(),
                uniq = qy.Select(c => c.uid).Distinct().Count(),
                servers = serverList.Count,
                serverList = serverList,
                channels = chAns,
                counts = new
                {
                    pub = snap.Count(c => c.channel == "公屏"),
                    near = snap.Count(c => c.channel == "附近"),
                    priv = snap.Count(c => c.channel == "私聊" || c.channel == "队伍" || c.channel == "公会")
                },
                rows = list.Select(c => new
                {
                    t = c.time.ToString("MM-dd HH:mm:ss"),
                    ch = c.channel,
                    nick = c.nick,
                    uid = c.uid,
                    server = c.server,
                    content = c.content
                }).ToList()
            };
        }

        public static void Reset()
        {
            lock (Lock) { Offsets.Clear(); Seen.Clear(); Entries.Clear(); }
        }
    }

    // ==================== HTTP 服务 ====================
    public class Server
    {
        // ===== v3.58：SSE 实时推送（借鉴仓库管理中枢的 /api/events）=====
        // v3.62：诊断计数（开箱 → 导入 → 推送 各环节是否走到）
        public static long BoxSyncCount, ImportCount;
        public static long FramesScanned;      // v3.77：只保留一个有用计数
        public static string LastFlatPos = "";
        public static string LastBoxSync = "", LastImport = "", LastBroadcast = "";
        public static int SseClients { get { lock (SseSubs) return SseSubs.Count; } }

        static readonly List<System.Collections.Concurrent.BlockingCollection<string>> SseSubs =
            new List<System.Collections.Concurrent.BlockingCollection<string>>();

        /// <summary>向所有已连接的界面推送事件</summary>
        public static void Broadcast(string evt, object data)
        {
            string msg;
            try { msg = "event: " + evt + "\ndata: " + Store.Ser.Serialize(data) + "\n\n"; }
            catch { return; }
            List<System.Collections.Concurrent.BlockingCollection<string>> list;
            lock (SseSubs)
            {
                list = SseSubs.ToList();
                LastBroadcast = DateTime.Now.ToString("HH:mm:ss.fff");
            }
            foreach (var q in list)
            {
                try { if (!q.IsAddingCompleted) q.Add(msg); } catch { }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

        /// <summary>截取窗口画面（游戏是 DirectX/CEF，PrintWindow 需要 PW_RENDERFULLCONTENT）</summary>
        internal static System.Drawing.Bitmap GrabWindow(IntPtr hWnd, out RECT rect)
        {
            rect = new RECT();
            if (!GetWindowRect(hWnd, out rect)) return null;
            int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
            if (w <= 0 || h <= 0) return null;
            var bmp = new System.Drawing.Bitmap(w, h);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                // D3D 窗口的 PrintWindow 常常返回 false 但画面有效，所以不看返回值
                try { PrintWindow(hWnd, hdc, 2); } catch { }
                g.ReleaseHdc(hdc);
            }
            // 抓出空白帧（全黑/全白）时，回退成直接从屏幕拷贝（窗口被遮挡或最小化时会失效）
            if (IsNearlyUniform(bmp))
            {
                try
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                        g.CopyFromScreen(rect.Left, rect.Top, 0, 0, new System.Drawing.Size(w, h));
                }
                catch { }
            }
            return bmp;
        }

        /// <summary>画面是否几乎纯色（说明 PrintWindow 抓空了）</summary>
        static bool IsNearlyUniform(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return true;
            int minL = 255, maxL = 0;
            int stepX = Math.Max(1, bmp.Width / 40), stepY = Math.Max(1, bmp.Height / 24);
            for (int y = 0; y < bmp.Height; y += stepY)
            {
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    var c = bmp.GetPixel(x, y);
                    int l = (c.R * 30 + c.G * 59 + c.B * 11) / 100;
                    if (l < minL) minL = l;
                    if (l > maxL) maxL = l;
                }
            }
            return (maxL - minL) < 12;
        }

        class Blob { public int X1, Y1, X2, Y2; public long Area; public int Cx { get { return (X1 + X2) / 2; } } public int Cy { get { return (Y1 + Y2) / 2; } } }

        /// <summary>找指定颜色的连通块（粗筛：按行扫描合并）</summary>
        static List<Blob> FindBlobs(System.Drawing.Bitmap bmp, Func<int, int, int, bool> match)
        {
            var res = new List<Blob>();
            int w = bmp.Width, h = bmp.Height;
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
                System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var buf = new byte[data.Stride * h];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                var rows = new List<Blob>[h];
                for (int y = 0; y < h; y++)
                {
                    rows[y] = new List<Blob>();
                    int runX1 = -1;
                    for (int x = 0; x <= w; x++)
                    {
                        bool hit = false;
                        if (x < w)
                        {
                            int off = y * data.Stride + x * 4;
                            hit = match(buf[off + 2], buf[off + 1], buf[off]);   // RGB
                        }
                        if (hit && runX1 < 0) runX1 = x;
                        else if (!hit && runX1 >= 0)
                        {
                            rows[y].Add(new Blob { X1 = runX1, X2 = x - 1, Y1 = y, Y2 = y, Area = x - runX1 });
                            runX1 = -1;
                        }
                    }
                }
                // 简单纵向合并
                for (int y = 1; y < h; y++)
                {
                    foreach (var cur in rows[y])
                    {
                        foreach (var prev in rows[y - 1])
                        {
                            if (prev.X1 <= cur.X2 + 2 && prev.X2 >= cur.X1 - 2)
                            {
                                cur.X1 = Math.Min(cur.X1, prev.X1);
                                cur.X2 = Math.Max(cur.X2, prev.X2);
                                cur.Y1 = Math.Min(cur.Y1, prev.Y1);
                                cur.Area += prev.Area;
                                prev.Area = 0;
                            }
                        }
                    }
                }
                foreach (var r in rows) foreach (var b in r) if (b.Area > 200) res.Add(b);
                return res;
            }
            finally { bmp.UnlockBits(data); }
        }

        // ===== v4.55：4399 上号三步（实测 2026-11-13）=====
        // ① 打开奶块后第一页是「游戏公告」，画在游戏窗口 CIrrDeviceWin32 里（不是独立窗口），右上角红色 ×；
        // ② 关掉公告后是引导页（底部「点击开始游戏」），点一下页面才弹出登录框；
        // ③ 登录框是 netcraft 拥有的独立 #32770（650×494），内部 wkeWebWindow 是 MiniBlink 渲染的网页表单。
        // 三者都用 PostMessage 投递消息：不动真实光标、不抢键盘焦点、不需要前台。
        // 坐标全部按窗口比例，换分辨率/窗口位置都不影响。
        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassNameW(IntPtr hWnd, StringBuilder sb, int nMax);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern bool IsWindowVisible(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern bool ScreenToClient(IntPtr hWnd, ref POINT pt);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
        const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102;
        const int VK_BACK_SPACE = 0x08;

        // 公告页「×」中心（1872×1080 下实测 1581,229）
        const double ANNOUNCE_CX = 0.8446, ANNOUNCE_CY = 0.2120;
        // 引导页「点击开始游戏」区域中心（1872×1080 下实测 936,901）
        const double START_CX = 0.5000, START_CY = 0.8350;
        // 650×494 登录框实测比例（与 nb_login.py 的 DEFAULT_POINTS 一致）
        const double LOGIN_ACC_RX = 307.0 / 650.0, LOGIN_ACC_RY = 126.0 / 494.0;
        const double LOGIN_PWD_RX = 307.0 / 650.0, LOGIN_PWD_RY = 173.0 / 494.0;
        const double LOGIN_BTN_RX = 274.0 / 650.0, LOGIN_BTN_RY = 226.0 / 494.0;

        static string ClassNameOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            try { GetClassNameW(h, sb, 256); } catch { }
            return sb.ToString();
        }

        internal static HashSet<int> NetcraftPids()
        {
            var set = new HashSet<int>();
            try { foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft")) set.Add(pr.Id); }
            catch { }
            return set;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        /// <summary>自己启动的奶块进程 id（多开时用它精确定位，0 = 没有）</summary>
        static int LastLaunchedPid = 0;

        /// <summary>前台窗口如果属于奶块，返回它的进程 id；否则 0</summary>
        static int ForegroundNetcraftPid()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return 0;
                uint pid;
                GetWindowThreadProcessId(fg, out pid);
                return NetcraftPids().Contains((int)pid) ? (int)pid : 0;
            }
            catch { return 0; }
        }

        static bool NetcraftPidAlive(int pid)
        {
            if (pid <= 0) return false;
            try { return NetcraftPids().Contains(pid); } catch { return false; }
        }

        /// <summary>找奶块游戏窗口（可见的 CIrrDeviceWin32）；preferPid&gt;0 时优先该进程</summary>
        internal static IntPtr FindGameWindow(int preferPid)
        {
            var pids = NetcraftPids();
            if (pids.Count == 0) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero, preferred = IntPtr.Zero;
            long bestArea = 0;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    if (ClassNameOf(h) != "CIrrDeviceWin32") return true;
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (!pids.Contains((int)pid)) return true;
                    RECT wr;
                    if (!GetWindowRect(h, out wr)) return true;
                    long area = (long)(wr.Right - wr.Left) * (wr.Bottom - wr.Top);
                    if (preferPid > 0 && (int)pid == preferPid) preferred = h;
                    if (area > bestArea) { bestArea = area; best = h; }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return preferred != IntPtr.Zero ? preferred : best;
        }

        /// <summary>找 4399 登录框：netcraft 拥有的可见 #32770，500-900 × 350-700 内取最大</summary>
        static int LoginDialogCount = 0;
        static IntPtr FindLoginDialog(int preferPid, out RECT found)
        {
            found = new RECT();
            LoginDialogCount = 0;
            var pids = NetcraftPids();
            if (pids.Count == 0) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero, preferred = IntPtr.Zero;
            RECT bestRect = new RECT(), prefRect = new RECT();
            long bestArea = 0;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    if (ClassNameOf(h) != "#32770") return true;
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (!pids.Contains((int)pid)) return true;
                    RECT wr;
                    if (!GetWindowRect(h, out wr)) return true;
                    int w = wr.Right - wr.Left, hh = wr.Bottom - wr.Top;
                    if (w < 500 || w > 900 || hh < 350 || hh > 700) return true;
                    LoginDialogCount++;
                    long area = (long)w * hh;
                    if (preferPid > 0 && (int)pid == preferPid) { preferred = h; prefRect = wr; }
                    if (area > bestArea) { bestArea = area; best = h; bestRect = wr; }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            if (preferred != IntPtr.Zero) { found = prefRect; return preferred; }
            if (best != IntPtr.Zero) found = bestRect;
            return best;
        }

        /// <summary>
        /// 找登录框：优先目标实例；找不到且全局只有一个登录框时也接受
        /// （4399 启动器会把登录框交给别的 netcraft 子进程，PID 未必等于游戏窗口的 PID）
        /// </summary>
        static IntPtr FindLoginDialogSmart(int targetPid, out RECT found)
        {
            IntPtr dlg = FindLoginDialog(targetPid, out found);
            if (dlg == IntPtr.Zero && targetPid > 0)
            {
                RECT r2;
                IntPtr any = FindLoginDialog(0, out r2);
                if (any != IntPtr.Zero && LoginDialogCount == 1) { found = r2; return any; }
            }
            return dlg;
        }

        /// <summary>登录框内部的 MiniBlink 渲染窗口</summary>
        static IntPtr FindWkeChild(IntPtr dlg)
        {
            IntPtr found = IntPtr.Zero;
            try
            {
                EnumChildWindows(dlg, (c, l) =>
                {
                    if (found == IntPtr.Zero && ClassNameOf(c) == "wkeWebWindow") found = c;
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        internal static IntPtr PtLParam(int x, int y) { return (IntPtr)((y << 16) | (x & 0xFFFF)); }

        /// <summary>取窗口内某比例位置的颜色（5×5 平均），用于判断当前是哪一页</summary>
        static bool SampleColor(System.Drawing.Bitmap bmp, double fx, double fy, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (bmp == null) return false;
            int cx = (int)(bmp.Width * fx), cy = (int)(bmp.Height * fy);
            int rs = 0, gs = 0, bs = 0, n = 0;
            for (int y = cy - 2; y <= cy + 2; y++)
            {
                if (y < 0 || y >= bmp.Height) continue;
                for (int x = cx - 2; x <= cx + 2; x++)
                {
                    if (x < 0 || x >= bmp.Width) continue;
                    var c = bmp.GetPixel(x, y);
                    rs += c.R; gs += c.G; bs += c.B; n++;
                }
            }
            if (n == 0) return false;
            r = rs / n; g = gs / n; b = bs / n;
            return true;
        }

        /// <summary>公告页：右上角那颗红色 ×（红块 30-120px、近似正方形）。找不到返回 false。</summary>
        static bool FindAnnouncementClose(System.Drawing.Bitmap bmp, out int cx, out int cy)
        {
            cx = cy = 0;
            if (bmp == null) return false;
            var reds = FindBlobs(bmp, (rr, gg, bb) => rr > 150 && gg < 95 && bb < 95);
            Blob best = null;
            foreach (var b in reds)
            {
                int w = b.X2 - b.X1, h = b.Y2 - b.Y1;
                if (w < 30 || w > 120 || h < 30 || h > 120) continue;
                if (Math.Abs(w - h) > 22) continue;                 // 近似正方形
                if (b.Cx < bmp.Width * 0.60 || b.Cx > bmp.Width * 0.98) continue;   // 靠右
                if (b.Cy < bmp.Height * 0.05 || b.Cy > bmp.Height * 0.40) continue;  // 靠上
                if (best == null || b.Area > best.Area) best = b;
            }
            if (best == null) return false;
            cx = best.Cx; cy = best.Cy;
            return true;
        }

        /// <summary>米黄像素占比：公告面板约 0.37，资源更新框约 0.14，小提示条约 0.02，引导页约 0.04</summary>
        static double CreamRatio(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return 0;
            int step = Math.Max(4, Math.Min(bmp.Width, bmp.Height) / 90);
            int cream = 0, total = 0;
            for (int y = 0; y < bmp.Height; y += step)
            {
                for (int x = 0; x < bmp.Width; x += step)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.R >= 235 && c.G >= 205 && c.B >= 155 && c.B <= 230 && (c.R - c.B) >= 20 && (c.R - c.B) <= 110) cream++;
                    total++;
                }
            }
            return total == 0 ? 0 : (double)cream / total;
        }

        /// <summary>居中是米黄提示框（“正在连接服务器”“游戏资源更新”“正在获取更新公告”“正在登录游戏”都算加载中）</summary>
        static bool IsLoadingOverlay(System.Drawing.Bitmap bmp)
        {
            // 提示框高度不固定，纵向取三个点，命中一个就判定为加载中
            double[] ys = new double[] { 0.47, 0.50, 0.54 };
            foreach (double fy in ys)
            {
                int r, g, b;
                if (!SampleColor(bmp, 0.5, fy, out r, out g, out b)) continue;
                if (r >= 235 && g >= 205 && b >= 155 && b <= 230 && (r - b) >= 20 && (r - b) <= 110)
                    return true;
            }
            return false;
        }

        /// <summary>启动页（公告页或引导页）才有右下角 CADPA 蓝标（实测 22,151,217）；游戏内没有</summary>
        static bool IsStartupPage(System.Drawing.Bitmap bmp)
        {
            int r, g, b;
            if (!SampleColor(bmp, 0.951, 0.786, out r, out g, out b)) return false;
            return b >= 130 && (b - r) >= 55 && g >= 90 && g <= 210;
        }

        /// <summary>取窗口某块区域的像素指纹（用来判断内容有没有被改）</summary>
        static byte[] BitmapSignature(System.Drawing.Bitmap bmp, double x0f, double x1f, double y0f, double y1f)
        {
            if (bmp == null) return null;
            int x0 = (int)(bmp.Width * x0f), x1 = (int)(bmp.Width * x1f);
            int y0 = (int)(bmp.Height * y0f), y1 = (int)(bmp.Height * y1f);
            var list = new List<byte>();
            for (int y = y0; y < y1 && y < bmp.Height; y += 2)
            {
                for (int x = x0; x < x1 && x < bmp.Width; x += 2)
                {
                    var c = bmp.GetPixel(x, y);
                    list.Add(c.R); list.Add(c.G); list.Add(c.B);
                }
            }
            return list.ToArray();
        }

        static byte[] FieldSignature(IntPtr hwnd, double x0f, double x1f, double y0f, double y1f)
        {
            RECT r;
            using (var bmp = GrabWindow(hwnd, out r))
            {
                return BitmapSignature(bmp, x0f, x1f, y0f, y1f);
            }
        }

        static bool SameSignature(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > 24) diff++;
            return (diff * 100) <= (a.Length * 2);      // 变化像素 ≤2% 视为没变
        }

        /// <summary>登录成功后 4399 启动器会切到“开始游戏”面板：找它那颗绿色按钮</summary>
        static bool FindStartButton(System.Drawing.Bitmap bmp, out int cx, out int cy)
        {
            cx = cy = 0;
            if (bmp == null) return false;
            var greens = FindBlobs(bmp, (rr, gg, bb) => gg > 130 && rr < 110 && bb < 110);
            Blob best = null;
            foreach (var bl in greens)
            {
                int w = bl.X2 - bl.X1, h = bl.Y2 - bl.Y1;
                if (w < 110 || w > 300 || h < 26 || h > 70) continue;
                if (w < h * 2) continue;
                if (bl.Cy < bmp.Height * 0.70 || bl.Cy > bmp.Height * 0.96) continue;   // 在下半部分
                if (bl.Cx < bmp.Width * 0.25 || bl.Cx > bmp.Width * 0.75) continue;     // 居中
                if (best == null || bl.Area > best.Area) best = bl;
            }
            if (best == null) return false;
            cx = best.Cx; cy = best.Cy;
            return true;
        }

        /// <summary>手机号页（蓝色“获取验证码”按钮）</summary>
        static bool IsPhonePage(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return false;
            int x0 = (int)(bmp.Width * 0.42), x1 = (int)(bmp.Width * 0.63);
            int y0 = (int)(bmp.Height * 0.36), y1 = (int)(bmp.Height * 0.45);
            int blue = 0;
            for (int y = y0; y < y1 && y < bmp.Height; y++)
            {
                for (int x = x0; x < x1 && x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.B > 170 && c.R < 130 && c.G > 60 && c.G < 200) blue++;
                }
            }
            return blue > 400;
        }

        /// <summary>登录页那颗绿色「登录」按钮（在页面中上部，约 0.45~0.50；启动器面板的绿按钮在 0.84）</summary>
        static bool HasLoginButton(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return false;
            var greens = FindBlobs(bmp, (rr, gg, bb) => gg > 130 && rr < 110 && bb < 110);
            foreach (var bl in greens)
            {
                int w = bl.X2 - bl.X1, h = bl.Y2 - bl.Y1;
                if (w < 100 || w > 320 || h < 26 || h > 70) continue;
                if (w < h * 2) continue;
                if (bl.Cy < bmp.Height * 0.35 || bl.Cy > bmp.Height * 0.62) continue;
                return true;
            }
            return false;
        }

        /// <summary>当前是不是「登录/注册」手机号页：右侧有蓝色“获取验证码”按钮（实测 bbox 293..398 × 182..218）</summary>
        static bool OnPhoneTab(IntPtr dlg)
        {
            RECT r;
            using (var bmp = GrabWindow(dlg, out r))
            {
                return IsPhonePage(bmp);
            }
        }

        /// <summary>给排错用：描述游戏窗口当前是哪一页</summary>
        static string DescribeGamePage(IntPtr game)
        {
            RECT r;
            using (var bmp = GrabWindow(game, out r))
            {
                if (bmp == null) return "截不到画面";
                double cream = CreamRatio(bmp);
                int cx, cy;
                if (FindAnnouncementClose(bmp, out cx, out cy)) return "公告页（认出红×）";
                if (cream >= 0.25) return "公告页（米黄面板 " + cream.ToString("0.00") + "）";
                if (cream >= 0.10) return "加载/提示框（米黄 " + cream.ToString("0.00") + "）";
                if (IsStartupPage(bmp) && !IsLoadingOverlay(bmp)) return "引导页（点击开始游戏）";
                return "其他页面（米黄 " + cream.ToString("0.00") + "，可能已进游戏）";
            }
        }

        /// <summary>按对话框类窗口的比例位置，向 web 子窗口投递一次点击</summary>
        static void PostClickDialogRatio(IntPtr web, RECT dlgRect, double fx, double fy)
        {
            int sx = dlgRect.Left + (int)((dlgRect.Right - dlgRect.Left) * fx);
            int sy = dlgRect.Top + (int)((dlgRect.Bottom - dlgRect.Top) * fy);
            var p = new POINT { X = sx, Y = sy };
            ScreenToClient(web, ref p);
            PostClick(web, p.X, p.Y);
        }

        /// <summary>页面里有没有绿色大按钮（登录页渲染完成的标志）</summary>
        static bool HasGreenButton(System.Drawing.Bitmap bmp)
        {
            if (bmp == null) return false;
            var greens = FindBlobs(bmp, (rr, gg, bb) => gg > 130 && rr < 110 && bb < 110);
            foreach (var bl in greens)
            {
                int w = bl.X2 - bl.X1, h = bl.Y2 - bl.Y1;
                if (w >= 100 && w <= 320 && h >= 26 && h <= 70 && w >= h * 2) return true;
            }
            return false;
        }

        /// <summary>等登录页真正加载完：表单已渲染（账号密码页或手机号页）+ 连续两帧画面稳定</summary>
        static bool WaitLoginPageReady(IntPtr dlg, int timeoutSec)
        {
            DateTime end = DateTime.Now.AddSeconds(timeoutSec);
            byte[] prev = null;
            while (DateTime.Now < end)
            {
                Thread.Sleep(400);
                RECT r;
                byte[] sig = null;
                bool formReady = false;
                using (var bmp = GrabWindow(dlg, out r))
                {
                    if (bmp == null) continue;
                    formReady = HasLoginButton(bmp) || IsPhonePage(bmp);
                    sig = BitmapSignature(bmp, 0.05, 0.95, 0.05, 0.95);
                }
                if (formReady && prev != null && SameSignature(prev, sig)) return true;
                prev = sig;
            }
            return false;
        }

        /// <summary>看密码框里有没有内容（页面记住的密码显示为 ●●●）</summary>
        static bool PasswordBoxHasText(IntPtr dlg)
        {
            RECT r;
            using (var bmp = GrabWindow(dlg, out r))
            {
                if (bmp == null) return false;
                int x0 = (int)(bmp.Width * 0.29), x1 = (int)(bmp.Width * 0.66);
                int y0 = (int)(bmp.Height * 0.328), y1 = (int)(bmp.Height * 0.372);
                int dark = 0;
                for (int y = y0; y < y1 && y < bmp.Height; y++)
                {
                    for (int x = x0; x < x1 && x < bmp.Width; x++)
                    {
                        var c = bmp.GetPixel(x, y);
                        if (c.R < 110 && c.G < 110 && c.B < 110) dark++;
                    }
                }
                return dark > 8;
            }
        }

        /// <summary>向游戏窗口投递一次左键点击（比例为窗口内的相对位置）</summary>
        static bool PostClickWindow(IntPtr hwnd, double fx, double fy)
        {
            RECT wr;
            if (!GetWindowRect(hwnd, out wr)) return false;
            int sx = wr.Left + (int)((wr.Right - wr.Left) * fx);
            int sy = wr.Top + (int)((wr.Bottom - wr.Top) * fy);
            var p = new POINT { X = sx, Y = sy };
            if (!ScreenToClient(hwnd, ref p)) return false;
            PostMessageW(hwnd, WM_MOUSEMOVE, IntPtr.Zero, PtLParam(p.X, p.Y));
            Thread.Sleep(70);
            PostMessageW(hwnd, WM_LBUTTONDOWN, (IntPtr)1, PtLParam(p.X, p.Y));
            Thread.Sleep(55);
            PostMessageW(hwnd, WM_LBUTTONUP, IntPtr.Zero, PtLParam(p.X, p.Y));
            Thread.Sleep(160);
            return true;
        }

        /// <summary>按窗口内像素坐标投递一次左键点击（用在红块中心）</summary>
        static bool PostClickWindowPx(IntPtr hwnd, int px, int py)
        {
            RECT wr;
            if (!GetWindowRect(hwnd, out wr)) return false;
            var p = new POINT { X = wr.Left + px, Y = wr.Top + py };
            if (!ScreenToClient(hwnd, ref p)) return false;
            PostMessageW(hwnd, WM_MOUSEMOVE, IntPtr.Zero, PtLParam(p.X, p.Y));
            Thread.Sleep(70);
            PostMessageW(hwnd, WM_LBUTTONDOWN, (IntPtr)1, PtLParam(p.X, p.Y));
            Thread.Sleep(55);
            PostMessageW(hwnd, WM_LBUTTONUP, IntPtr.Zero, PtLParam(p.X, p.Y));
            Thread.Sleep(160);
            return true;
        }

        /// <summary>MiniBlink 必须先收到 WM_MOUSEMOVE 建立点击坐标，否则点击被忽略</summary>
        static void PostClick(IntPtr web, int cx, int cy)
        {
            PostMessageW(web, WM_MOUSEMOVE, IntPtr.Zero, PtLParam(cx, cy));
            Thread.Sleep(60);
            PostMessageW(web, WM_LBUTTONDOWN, (IntPtr)1, PtLParam(cx, cy));
            Thread.Sleep(55);
            PostMessageW(web, WM_LBUTTONUP, IntPtr.Zero, PtLParam(cx, cy));
            Thread.Sleep(150);
        }

        static void PostClear(IntPtr web, int cx, int cy, int count)
        {
            PostClick(web, cx, cy);
            for (int i = 0; i < count; i++)
            {
                PostMessageW(web, WM_KEYDOWN, (IntPtr)VK_BACK_SPACE, IntPtr.Zero);
                PostMessageW(web, WM_KEYUP, (IntPtr)VK_BACK_SPACE, IntPtr.Zero);
                Thread.Sleep(6);
            }
            Thread.Sleep(80);
        }

        static void PostText(IntPtr web, string text)
        {
            if (text == null) return;
            foreach (char ch in text)
            {
                if (ch == '\r' || ch == '\n') continue;
                PostMessageW(web, WM_CHAR, (IntPtr)ch, IntPtr.Zero);
                Thread.Sleep(12);
            }
            Thread.Sleep(80);
        }

        static bool LoginDialogAlive(IntPtr dlg)
        {
            try { return IsWindow(dlg) && IsWindowVisible(dlg); } catch { return false; }
        }

        /// <summary>上号调试日志（%TEMP%\nkhub-login.log），排错用</summary>
        static readonly object LoginLogLock = new object();
        static void LoginLog(string msg)
        {
            try
            {
                lock (LoginLogLock)
                    File.AppendAllText(Path.Combine(Path.GetTempPath(), "nkhub-login.log"),
                        DateTime.Now.ToString("MM-dd HH:mm:ss.fff") + "  " + msg + "\r\n");
            }
            catch { }
        }

        /// <summary>找 netcraft.exe：优先用正在运行的进程路径，其次设置里的游戏目录</summary>
        static string GameExePath()
        {
            try
            {
                foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft"))
                {
                    try
                    {
                        string fn = pr.MainModule.FileName;
                        if (!string.IsNullOrEmpty(fn) && File.Exists(fn) && fn.EndsWith("netcraft.exe", StringComparison.OrdinalIgnoreCase))
                            return fn;
                    }
                    catch { }
                }
            }
            catch { }
            var cands = new List<string>();
            try { cands.Add(Path.Combine(ItemRefresh.GameDir, Path.Combine("bin", "netcraft.exe"))); } catch { }
            cands.Add(@"D:\4399奶块\bin\netcraft.exe");
            cands.Add(@"C:\4399奶块\bin\netcraft.exe");
            cands.Add(@"D:\4399奶块\bin\updater.exe");
            foreach (var c in cands) { try { if (File.Exists(c)) return c; } catch { } }
            return "";
        }

        /// <summary>自动启动奶块，返回新实例的进程 id（启动后第一页是公告）</summary>
        static bool LaunchGame(out int pid, out string how)
        {
            pid = 0;
            how = "";
            string exe = GameExePath();
            if (string.IsNullOrEmpty(exe)) { how = "奶块没开，也找不到 netcraft.exe（去设置里填「游戏目录」）"; return false; }
            var before = NetcraftPids();
            try
            {
                var psi = new ProcessStartInfo(exe, "updater=1");
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                Process.Start(psi);
            }
            catch (Exception ex) { how = "启动奶块失败：" + ex.Message; return false; }

            DateTime end = DateTime.Now.AddSeconds(90);
            while (DateTime.Now < end)
            {
                Thread.Sleep(700);
                try
                {
                    foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft"))
                    {
                        if (before.Contains(pr.Id)) continue;
                        RECT tmp;
                        bool hasDlg = FindLoginDialog(pr.Id, out tmp) != IntPtr.Zero;
                        bool hasWin = FindGameWindow(pr.Id) != IntPtr.Zero;
                        if (hasDlg || hasWin)
                        {
                            pid = pr.Id;
                            LastLaunchedPid = pid;
                            how = "已自动启动奶块;";
                            return true;
                        }
                    }
                }
                catch { }
            }
            how = "已启动奶块，但 90 秒内没出现游戏窗口（可能卡在更新）";
            return false;
        }

        /// <summary>
        /// v4.55 自动上号：公告页 → 关公告 → 点开始游戏 → 等登录框 → 填账号密码 → 登录。
        /// 全部用 PostMessage 投递，不动真实光标、不抢焦点；截不到游戏画面或判断不出页面时宁可不点。
        /// v4.56：支持多账号并行——每个账号绑定一个实例；需要时自动启动新实例。
        /// dryRun=true 时只走到“填好账号密码”，不点登录。
        /// </summary>
        static readonly Dictionary<string, int> AccountInstance = new Dictionary<string, int>();
        static readonly object AccountInstanceLock = new object();
        static readonly object LaunchLock = new object();

        static void BindAccountInstance(string acc, int pid)
        {
            if (string.IsNullOrEmpty(acc) || pid <= 0) return;
            lock (AccountInstanceLock) { AccountInstance[acc] = pid; }
        }

        static bool AutoLoginSequence(string acc, string pwd, bool dryRun, bool forceNew, out string how)
        {
            how = "";
            LoginLog("=== start acc=" + acc + " forceNew=" + forceNew + " pids=" + NetcraftPids().Count);

            // 1) 这个账号之前绑定过实例且进程还活着 → 复用它
            int targetPid = 0;
            if (!forceNew)
            {
                lock (AccountInstanceLock)
                {
                    int bound;
                    if (AccountInstance.TryGetValue(acc == null ? "" : acc, out bound)) targetPid = bound;
                }
                if (!NetcraftPidAlive(targetPid)) targetPid = 0;
            }
            // 2) 没绑定、且只有一个实例、且这个实例还没被别的账号占用 → 就用它（可能是公告页/登录框）
            if (targetPid == 0)
            {
                var pids = NetcraftPids();
                if (pids.Count == 1)
                {
                    int only = 0;
                    foreach (var id in pids) only = id;
                    bool taken = false;
                    lock (AccountInstanceLock)
                    {
                        foreach (var kv in AccountInstance)
                            if (kv.Value == only && kv.Key != (acc == null ? "" : acc)) taken = true;
                    }
                    if (!taken) targetPid = only;
                }
            }
            // 3) 没有可用实例，或唯一的实例已经在游戏里（不能拿它登录）→ 启动一个新实例
            if (targetPid != 0)
            {
                RECT tmpRect;
                bool hasDlg = FindLoginDialogSmart(targetPid, out tmpRect) != IntPtr.Zero;
                bool usable = hasDlg;
                if (!usable)
                {
                    IntPtr g = FindGameWindow(targetPid);
                    if (g != IntPtr.Zero)
                    {
                        RECT gr;
                        int cx, cy;
                        using (var bmp = GrabWindow(g, out gr))
                        {
                            if (bmp != null)
                                usable = FindAnnouncementClose(bmp, out cx, out cy)
                                      || (IsStartupPage(bmp) && !IsLoadingOverlay(bmp));
                        }
                    }
                }
                if (!usable) targetPid = 0;
            }
            if (targetPid == 0)
            {
                // 同时点上号时串行启动，避免两个请求抢同一个新实例
                lock (LaunchLock)
                {
                    if (!LaunchGame(out targetPid, out how)) return false;
                }
            }

            RECT dlgRect;
            IntPtr dlg = FindLoginDialogSmart(targetPid, out dlgRect);
            LoginLog("targetPid=" + targetPid + " dlg=" + dlg + " dialogs=" + LoginDialogCount);
            if (dlg == IntPtr.Zero)
            {
                IntPtr game = FindGameWindow(targetPid);
                if (game == IntPtr.Zero) { how += "找不到奶块游戏窗口"; return false; }

                RECT gr;
                bool announcementOpen = false, startupPage = false;
                int closeX = 0, closeY = 0;
                // 刚启动的奶块要过好几个加载页（空白 → 连接服务器 → 资源更新），最后才是公告页；
                // 这些加载页也有 CADPA 蓝标，所以必须排除“居中米黄提示框”才算真的到了公告/引导页
                DateTime loadEnd = DateTime.Now.AddSeconds(180);
                DateTime lastPoke = DateTime.MinValue;
                string lastTag = "";
                while (true)
                {
                    double creamNow = 0;
                    using (var bmp = GrabWindow(game, out gr))
                    {
                        if (bmp != null)
                        {
                            announcementOpen = FindAnnouncementClose(bmp, out closeX, out closeY);
                            creamNow = CreamRatio(bmp);
                            if (!announcementOpen && creamNow >= 0.25) announcementOpen = true;   // 公告面板（红块没认出时兜底）
                            startupPage = IsStartupPage(bmp) && !IsLoadingOverlay(bmp) && !announcementOpen;
                        }
                    }
                    string tag = announcementOpen ? "公告" : (startupPage ? "引导页" : "加载/未知");
                    if (tag != lastTag)
                    {
                        LoginLog("load page=" + tag + " cream=" + creamNow.ToString("0.000") + " game=" + game);
                        lastTag = tag;
                    }
                    if (announcementOpen || startupPage) break;
                    if (DateTime.Now >= loadEnd)
                    {
                        how = "奶块还在加载/更新（180 秒内没看到公告页/引导页），已停止（当前画面：" + DescribeGamePage(game) + "）";
                        return false;
                    }
                    // 页面长时间认不出来时，兜底点一下公告 × 的位置（加载页/引导页那里都是空天，点到也无害）
                    if ((DateTime.Now - lastPoke).TotalSeconds >= 8)
                    {
                        PostClickWindow(game, ANNOUNCE_CX, ANNOUNCE_CY);
                        lastPoke = DateTime.Now;
                    }
                    Thread.Sleep(800);
                }

                if (announcementOpen)
                {
                    // 红块认出来就点它的中心；没认出来（兜底判定）就点默认的 × 位置
                    if (closeX > 0 || closeY > 0) PostClickWindowPx(game, closeX, closeY);
                    else PostClickWindow(game, ANNOUNCE_CX, ANNOUNCE_CY);

                    // 必须确认公告面板真的消失，否则后面点“开始游戏”会点在面板上（等于白点）
                    bool closed = false;
                    DateTime closeEnd = DateTime.Now.AddSeconds(4);
                    while (DateTime.Now < closeEnd)
                    {
                        Thread.Sleep(250);
                        RECT gr2;
                        using (var bmp = GrabWindow(game, out gr2))
                        {
                            if (bmp == null) break;
                            if (CreamRatio(bmp) < 0.10) { closed = true; break; }
                        }
                    }
                    if (!closed)
                    {
                        PostClickWindow(game, ANNOUNCE_CX, ANNOUNCE_CY);
                        DateTime retryEnd = DateTime.Now.AddSeconds(3);
                        while (DateTime.Now < retryEnd)
                        {
                            Thread.Sleep(250);
                            RECT gr2;
                            using (var bmp = GrabWindow(game, out gr2))
                            {
                                if (bmp == null) break;
                                if (CreamRatio(bmp) < 0.10) { closed = true; break; }
                            }
                        }
                    }
                    if (!closed)
                    {
                        how += "公告没能关掉（米黄面板还在），已停止，未继续点击";
                        return false;
                    }
                    how += "关闭公告;";
                }

                // 点“开始游戏”后每 300ms 盯一次：一看到公告立刻关掉并再点一次（不再等整拍的 3 秒）；
                // 总体最多等 15 秒登录框。
                PostClickWindow(game, START_CX, START_CY);
                LoginLog("start click #1");
                DateTime dlgDeadline = DateTime.Now.AddSeconds(15);
                DateTime nextLog = DateTime.Now.AddSeconds(3);
                while (dlg == IntPtr.Zero && DateTime.Now < dlgDeadline)
                {
                    Thread.Sleep(300);
                    dlg = FindLoginDialogSmart(targetPid, out dlgRect);
                    if (dlg != IntPtr.Zero) break;

                    RECT gchk;
                    double creamNow = -1;
                    using (var bmp = GrabWindow(game, out gchk))
                    {
                        if (bmp != null) creamNow = CreamRatio(bmp);
                    }
                    if (creamNow >= 0.25)
                    {
                        // 公告弹出来了：立刻关掉，再点一次开始游戏
                        int px2, py2;
                        using (var bmp = GrabWindow(game, out gchk))
                        {
                            if (bmp != null && FindAnnouncementClose(bmp, out px2, out py2)) PostClickWindowPx(game, px2, py2);
                            else PostClickWindow(game, ANNOUNCE_CX, ANNOUNCE_CY);
                        }
                        DateTime closeEnd2 = DateTime.Now.AddSeconds(2.5);
                        while (DateTime.Now < closeEnd2)
                        {
                            Thread.Sleep(250);
                            RECT g2;
                            using (var bmp = GrabWindow(game, out g2))
                            {
                                if (bmp == null) break;
                                if (CreamRatio(bmp) < 0.10) break;
                            }
                        }
                        how += "重关公告;";
                        PostClickWindow(game, START_CX, START_CY);
                        LoginLog("公告弹出 → 已关，重新点开始游戏（cream=" + creamNow.ToString("0.000") + "）");
                    }
                    else if (DateTime.Now >= nextLog)
                    {
                        LoginLog("waiting dialog cream=" + creamNow.ToString("0.000"));
                        nextLog = DateTime.Now.AddSeconds(3);
                    }
                }
                if (dlg == IntPtr.Zero)
                {
                    how = "已关公告并点击开始游戏，但 15 秒内没出现 4399 登录框（当前画面：" + DescribeGamePage(game) + "）";
                    LoginLog("FAIL no dialog, page=" + DescribeGamePage(game));
                    return false;
                }
                LoginLog("dlg found hwnd=" + dlg + " rect=" + dlgRect.Left + "," + dlgRect.Top + "," + (dlgRect.Right - dlgRect.Left) + "x" + (dlgRect.Bottom - dlgRect.Top));
            }

            IntPtr web = FindWkeChild(dlg);
            if (web == IntPtr.Zero)
            {
                how = "登录框里没找到 wkeWebWindow（4399 可能改版），已停止，未输入任何内容";
                return false;
            }
            if (targetPid == 0 && LoginDialogCount > 1)
            {
                how = "检测到 " + LoginDialogCount + " 个奶块登录框（多开），无法确定该填哪一个，已停止"
                    + "（先点一下要登的那个奶块窗口，或让「上号」自己启动一个）";
                return false;
            }

            int w = dlgRect.Right - dlgRect.Left, h = dlgRect.Bottom - dlgRect.Top;
            int ax = dlgRect.Left + (int)(LOGIN_ACC_RX * w), ay = dlgRect.Top + (int)(LOGIN_ACC_RY * h);
            int px = dlgRect.Left + (int)(LOGIN_PWD_RX * w), py = dlgRect.Top + (int)(LOGIN_PWD_RY * h);
            int bx = dlgRect.Left + (int)(LOGIN_BTN_RX * w), by = dlgRect.Top + (int)(LOGIN_BTN_RY * h);
            var p = new POINT { X = ax, Y = ay }; ScreenToClient(web, ref p); ax = p.X; ay = p.Y;
            p = new POINT { X = px, Y = py }; ScreenToClient(web, ref p); px = p.X; py = p.Y;
            p = new POINT { X = bx, Y = by }; ScreenToClient(web, ref p); bx = p.X; by = p.Y;

            // 登录页还在加载时输入会被吞掉，先等它渲染完（绿色按钮出现 + 连续两帧稳定）
            if (!WaitLoginPageReady(dlg, 30))
            {
                // 这个实例可能早就登录过（现在停在启动器「开始游戏」面板），顺手点掉并说明
                RECT sr;
                int sx, sy;
                bool alreadyLoggedIn = false;
                using (var bmp = GrabWindow(dlg, out sr)) alreadyLoggedIn = FindStartButton(bmp, out sx, out sy);
                if (alreadyLoggedIn)
                {
                    var sp = new POINT { X = dlgRect.Left + sx, Y = dlgRect.Top + sy };
                    ScreenToClient(web, ref sp);
                    PostClick(web, sp.X, sp.Y);
                    how += "这个实例已经登录过（停在启动器面板），已点开始游戏";
                    return false;
                }
                how += "登录页一直没加载完（表单没渲染出来或画面还在变），已停止，未输入任何内容";
                return false;
            }
            how += "登录页已就绪;";

            // 4399 登录框默认停在「登录/注册」（手机号+验证码）页，必须先切到「账号密码登录」，
            // 否则按账号密码页的坐标去填会点到手机号/验证码框里。
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!OnPhoneTab(dlg)) break;
                PostClickDialogRatio(web, dlgRect, 0.348, 0.051);   // 「账号密码登录」标签
                Thread.Sleep(450);
            }
            if (OnPhoneTab(dlg))
            {
                how += "没能切到「账号密码登录」标签页（还停在手机号页），已停止，未输入任何内容";
                return false;
            }
            how += "切到账号密码登录;";

            // 登录框刚弹出时，页面会用“上次账号”回填一次；先等它写完，再把【账号放到最后写】，
            // 否则会被回填盖掉，只剩密码是我们的（现象：账号还是上一个，密码却填上了）。
            // 等待从 1.2s 缩到 0.2s：后面还有“写入后 0.5s 比对账号框、被回填就重写”的兜底，够用。
            Thread.Sleep(200);
            if (!string.IsNullOrEmpty(pwd))
            {
                PostClear(web, px, py, 48);
                PostText(web, pwd);
                Thread.Sleep(200);
            }
            PostClear(web, ax, ay, 48);
            PostText(web, acc);
            Thread.Sleep(250);

            // 写完再比对一次账号框：如果这 500ms 内被页面改回旧账号，就再写一遍
            byte[] accSig1 = FieldSignature(dlg, 0.29, 0.66, 0.225, 0.287);
            Thread.Sleep(500);
            byte[] accSig2 = FieldSignature(dlg, 0.29, 0.66, 0.225, 0.287);
            if (accSig1 != null && accSig2 != null && !SameSignature(accSig1, accSig2))
            {
                PostClear(web, ax, ay, 48);
                PostText(web, acc);
                Thread.Sleep(400);
                how += "账号被页面回填过，已重写;";
            }

            bool submit = true;
            if (string.IsNullOrEmpty(pwd))
            {
                Thread.Sleep(300);
                submit = PasswordBoxHasText(dlg);
                how += submit
                    ? "账号已填入（密码用页面记住的）;"
                    : "账号已填入，光标已放进密码框：直接输密码然后回车;";
                if (!submit)
                {
                    // 把焦点放到密码框，用户直接敲密码回车即可（NkHub 不存密码）
                    PostClick(web, px, py);
                    if (dryRun) return true;
                    return false;
                }
            }

            if (dryRun)
            {
                how += "已填入账号密码，未点击登录（诊断模式）";
                return true;
            }

            PostClick(web, bx, by);
            // 登录成功后同一个对话框会切成 4399 启动器的「开始游戏」面板（绿色按钮在下半部分），顺手点掉
            bool clickedStart = false;
            DateTime end = DateTime.Now.AddSeconds(60);
            while (DateTime.Now < end)
            {
                Thread.Sleep(700);
                if (!LoginDialogAlive(dlg)) { how += "已提交，登录框已关闭（登录成功）"; BindAccountInstance(acc, targetPid); return true; }

                if (!clickedStart)
                {
                    RECT dr2;
                    int scx, scy;
                    bool hasStart = false;
                    using (var bmp = GrabWindow(dlg, out dr2))
                    {
                        hasStart = FindStartButton(bmp, out scx, out scy);
                    }
                    if (hasStart)
                    {
                        var sp = new POINT { X = dlgRect.Left + scx, Y = dlgRect.Top + scy };
                        ScreenToClient(web, ref sp);
                        PostClick(web, sp.X, sp.Y);
                        clickedStart = true;
                        how += "已点开始游戏;";
                    }
                }
            }
            how += clickedStart
                ? "已点击登录和开始游戏，但 60 秒内启动器面板没关，请手动看一眼"
                : "已点击登录，60 秒内登录框没关闭：可能密码错、需要验证码或被限流";
            return false;
        }


        /// <summary>v3.91：环境检测（对应 v2.5 的「环境检测」）</summary>
        static object EnvStatus()
        {
            var nics = new List<string>();
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                            nics.Add(ua.Address.ToString());
                }
            }
            catch { }

            bool admin = false;
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                admin = new System.Security.Principal.WindowsPrincipal(id)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { }

            return new
            {
                ok = true,
                running = Capture.Running,
                admin = admin,
                nics = nics,
                sseClients = Server.SseClients,
                captured = Capture.Chests.Count,
                storeChests = Store.Chests.Count,
                storeItems = Store.Items.Count,
                packets = Capture.Packets,
                liveChats = Capture.LiveChats.Count,
                lastBoxSync = Server.LastBoxSync ?? "",
                lastImport = Server.LastImport ?? "",
                status = Capture.Status ?? "",
                tips = new List<string>()
            };
        }

        /// <summary>v3.91：尝试修复——重启抓包并重新初始化</summary>
        static object EnvRepair()
        {
            var log = new List<string>();
            try
            {
                log.Add("停止当前抓包");
                Capture.Stop();
                Thread.Sleep(400);
                log.Add("重新开始抓包");
                string r = Capture.AutoStart();
                log.Add(r);
                Thread.Sleep(200);
                return new
                {
                    ok = Capture.Running,
                    message = Capture.Running ? "已重新开始抓包：" + r : "重启失败：" + r,
                    log,
                    status = EnvStatus()
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = "修复失败：" + ex.Message, log };
            }
        }

        static void HandleSse(HttpListenerContext ctx)
        {
            var res = ctx.Response;
            var q = new System.Collections.Concurrent.BlockingCollection<string>(512);
            try
            {
                res.StatusCode = 200;
                res.ContentType = "text/event-stream; charset=utf-8";
                res.Headers["Cache-Control"] = "no-cache, no-transform";
                res.Headers["X-Accel-Buffering"] = "no";
                res.SendChunked = true;
                res.KeepAlive = true;
                lock (SseSubs) SseSubs.Add(q);

                var os = res.OutputStream;
                var head = Encoding.UTF8.GetBytes(": connected\n\n");
                os.Write(head, 0, head.Length);
                os.Flush();

                while (true)
                {
                    string msg;
                    bool got = false;
                    try { got = q.TryTake(out msg, 15000); } catch { break; }
                    if (got && msg != null)
                    {
                        var b = Encoding.UTF8.GetBytes(msg);
                        os.Write(b, 0, b.Length);
                    }
                    else
                    {
                        var b = Encoding.UTF8.GetBytes(": ping\n\n");
                        os.Write(b, 0, b.Length);
                    }
                    os.Flush();
                }
            }
            catch { }
            finally
            {
                try { q.CompleteAdding(); } catch { }
                lock (SseSubs) SseSubs.Remove(q);
                try { res.OutputStream.Close(); } catch { }
            }
        }

        readonly HttpListener _listener = new HttpListener();
        public int Port { get; private set; }
        readonly string _baseDir;

        public Server(string baseDir, int port)
        {
            _baseDir = baseDir;
            Port = port;
            // v0.13：只监听本机回环。手机为独立离线版，不再需要局域网访问，
            // 去掉 http://+:port/ 后外部设备无法连接，accounts.json 不再暴露到局域网。
            _listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        }

        public void Start()
        {
            _listener.Start();
            var th = new Thread(AcceptLoop) { IsBackground = true, Name = "nk-http" };
            th.Start();
        }

        void AcceptLoop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = _listener.GetContext(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Handle(ctx); }
                    catch
                    {
                        try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
                    }
                });
            }
        }

        // ==================== 路由表（v0.18.0）====================
        // 为什么改：原来 90 个接口全挤在 Handle() 的 else-if 长链里（1246 行），
        // 每加一个接口都要动同一个方法，几个功能一起改就互相踩。
        // 现在新接口只要在 BuildRoutes() 里 Map 一行。
        // 迁移是渐进式的（strangler）：已登记的走表，未登记的仍旧由 Handle 里的旧链兜底，
        // 所以可以分批搬、每批都能独立构建验证，不会一次性推翻全部路由。
        public delegate object RouteFn(HttpListenerContext ctx);

        /// <summary>handler 已自行写完响应（含错误页），调度器不要再写</summary>
        internal static readonly object RouteHandled = new object();

        static readonly Dictionary<string, RouteFn> _routes =
            new Dictionary<string, RouteFn>(StringComparer.OrdinalIgnoreCase);

        static bool _routesBuilt;

        /// <summary>登记一个接口。method 用 "*" 表示不限制请求方法</summary>
        static void Map(string method, string path, RouteFn fn)
        {
            _routes[method + " " + path] = fn;
        }

        static void BuildRoutes()
        {
            if (_routesBuilt) return;
            _routesBuilt = true;

            // ---- 设置 ----
            Map("GET", "/api/settings", ctx => Capture.SettingsJson());
            Map("POST", "/api/settings/save", ctx => Capture.SaveSettings(ReadJson(ctx)));

            // ---- 反馈 ----
            Map("POST", "/api/feedback/save", ctx => Store.SaveFeedback(ReadJson(ctx)));
            Map("*", "/api/feedback/list", ctx => Store.ListFeedback());

            // ---- 在线：更新 / 反馈回传 ----
            Map("*", "/api/online/status", ctx => Online.Status());
            Map("POST", "/api/online/check", ctx => Online.Check());
            Map("POST", "/api/online/download", ctx => Online.Download());
            Map("POST", "/api/update/apply", ctx => Online.ApplyDownloaded());
            Map("POST", "/api/online/feedback", ctx => Online.PushFeedback());

            // ---- 环境检查 ----
            Map("*", "/api/env/status", ctx => EnvStatus());
            Map("POST", "/api/env/repair", ctx => EnvRepair());

            // ---- 全服状态 ----
            Map("*", "/api/servers/status", ctx => Capture.ServerStatsView());

            // ---- 静态数据：职业数值 / 魔灵 / 传说装备 ----
            Map("*", "/api/jobbase", ctx => new
            {
                source = Store.JobBase.source,
                jobs = Store.JobBase.jobs
            });
            Map("*", "/api/summon", ctx => new
            {
                source = Store.Summon.source,
                infusion = Store.Summon.infusion,
                speed = Store.Summon.speed,
                families = Store.Summon.families,
                legends = Store.Summon.legends
            });
            Map("*", "/api/legendary", ctx => new
            {
                source = Store.Legend.source,
                fetchedAt = Store.Legend.fetchedAt,
                ringSkills = Store.Legend.ringSkills,
                stages = Store.Legend.stages,
                skills = Store.Legend.skills
            });

            // ---- 宝石：效果词条 / 模拟 / 镶嵌 ----
            Map("*", "/api/gem/effects", ctx =>
            {
                // 合并：wiki 全量定义（70 条）+ 箱子数据里出现的词条（兜底）
                var list = new List<object>();
                var seen = new HashSet<string>();
                foreach (var g in Store.GemDefs)
                {
                    seen.Add(g.name);
                    list.Add(new
                    {
                        name = g.name,
                        label = g.label,
                        tier = g.tier,
                        kind = g.kind,             // job / common
                        job = g.job,
                        category = g.category,
                        desc = g.desc
                    });
                }
                foreach (var it in Store.Items)
                {
                    if (it.gems == null) continue;
                    foreach (var gem in it.gems)
                    {
                        if (gem.effects == null) continue;
                        foreach (var e in gem.effects)
                        {
                            if (string.IsNullOrEmpty(e.name) || !seen.Add(e.name)) continue;
                            list.Add(new
                            {
                                name = e.name, label = e.name, tier = 0,
                                kind = "common", job = "", category = "未收录", desc = ""
                            });
                        }
                    }
                }
                return list;
            });
            Map("*", "/api/gem/inlay", ctx => GemInlay.Load());
            Map("POST", "/api/gem/inlay/calc", ctx =>
            {
                var cfg = ReadJson(ctx);
                object pv, mv;
                var c = GemInlay.Load();
                if (cfg.TryGetValue("product", out pv) && pv != null)
                    c.product = Store.Ser.ConvertToType<List<GemInlay.Gem>>(pv) ?? c.product;
                if (cfg.TryGetValue("mats", out mv) && mv != null)
                    c.mats = Store.Ser.ConvertToType<List<GemInlay.Gem>>(mv) ?? c.mats;
                return new { verdicts = GemInlay.Calc(c), stats = GemInlay.Stats(c) };
            });
            Map("POST", "/api/gem/inlay/save", ctx =>
                new { ok = true, message = GemInlay.Save(ReadJson(ctx)) });
            Map("*", "/api/gem/inlay/meta", ctx =>
            {
                string metaTxt2 = Store.ReadStaticText("gem_inlay.json");
                if (!string.IsNullOrEmpty(metaTxt2))
                {
                    try { return Store.Ser.Deserialize<Dictionary<string, object>>(metaTxt2); }
                    catch { return new { error = "读取失败" }; }
                }
                return new { error = "gem_inlay.json 不存在" };
            });
            Map("*", "/api/gem/calc", ctx => GemCalc.Load());
            Map("POST", "/api/gem/calc/save", ctx =>
                new { ok = true, message = GemCalc.Save(ReadJson(ctx)) });
            Map("*", "/api/gem/calc/csv", ctx =>
            {
                Write(ctx, GemCalc.ToCsv(), "text/csv; charset=utf-8");
                return RouteHandled;
            });
            Map("*", "/api/gem/meta", ctx =>
                new { source = Store.GemDefSource, count = Store.GemDefs.Count });

            // ---- 界面背景图 ----
            Map("POST", "/api/bg/save", ctx =>
            {
                var d = ReadJson(ctx);
                string dataUrl = d != null && d.ContainsKey("dataUrl") ? Convert.ToString(d["dataUrl"]) : "";
                try
                {
                    int comma = dataUrl.IndexOf(',');
                    if (comma < 0) throw new Exception("图片数据无效");
                    var imgBytes = Convert.FromBase64String(dataUrl.Substring(comma + 1));
                    string dst = Path.Combine(Store.DataDir, "bg.jpg");
                    using (var ms = new MemoryStream(imgBytes))
                    using (var img = System.Drawing.Image.FromStream(ms))
                    using (var bmp = new System.Drawing.Bitmap(img.Width, img.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp))
                            g.DrawImage(img, 0, 0, img.Width, img.Height);
                        bmp.Save(dst, System.Drawing.Imaging.ImageFormat.Jpeg);
                    }
                    return new { ok = true, message = "背景已保存" };
                }
                catch (Exception ex) { return new { ok = false, message = "保存失败：" + ex.Message }; }
            });
            Map("POST", "/api/bg/reset", ctx =>
            {
                try
                {
                    string p = Path.Combine(Store.DataDir, "bg.jpg");
                    if (File.Exists(p)) File.Delete(p);
                    return new { ok = true, message = "已恢复默认背景" };
                }
                catch (Exception ex) { return new { ok = false, message = ex.Message }; }
            });

            // ---- 屏蔽词 / 快捷短语（都是 DataDir 下的小 JSON）----
            Map("GET", "/api/chat/blockwords", ctx =>
            {
                string bf = Path.Combine(Store.DataDir, "blockwords.json");
                return File.Exists(bf)
                    ? (object)Store.Ser.Deserialize<List<string>>(File.ReadAllText(bf, Encoding.UTF8))
                    : new List<string>();
            });
            Map("POST", "/api/chat/blockwords/save", ctx =>
            {
                var d = ReadJson(ctx);
                var list = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("list", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) list.Add(Convert.ToString(o));
                }
                File.WriteAllText(Path.Combine(Store.DataDir, "blockwords.json"),
                    Store.Ser.Serialize(list), new UTF8Encoding(false));
                return new { ok = true, count = list.Count };
            });
            Map("GET", "/api/phrases", ctx =>
            {
                string pf = Path.Combine(Store.DataDir, "phrases.json");
                return File.Exists(pf)
                    ? (object)Store.Ser.Deserialize<List<string>>(File.ReadAllText(pf, Encoding.UTF8))
                    : new List<string>();
            });
            Map("POST", "/api/phrases/save", ctx =>
            {
                var d = ReadJson(ctx);
                var list = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("list", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) list.Add(Convert.ToString(o));
                }
                File.WriteAllText(Path.Combine(Store.DataDir, "phrases.json"),
                    Store.Ser.Serialize(list), new UTF8Encoding(false));
                return new { ok = true, count = list.Count };
            });

            // ---- 账号 ----
            Map("POST", "/api/accounts/save", ctx =>
                new { ok = true, message = Store.UpsertAccount(ReadJson(ctx)) });
            Map("POST", "/api/accounts/delete", ctx =>
            {
                var d = ReadJson(ctx);
                return new
                {
                    ok = true,
                    message = Store.DeleteAccount(
                        d.ContainsKey("name") ? Convert.ToString(d["name"]) : "",
                        d.ContainsKey("group") ? Convert.ToString(d["group"]) : "")
                };
            });
            Map("*", "/api/accounts/groups", ctx => Store.Groups());
            Map("POST", "/api/accounts/group/rename", ctx =>
            {
                var d = ReadJson(ctx);
                return new
                {
                    ok = true,
                    message = Store.RenameGroup(
                        d.ContainsKey("from") ? Convert.ToString(d["from"]) : "",
                        d.ContainsKey("to") ? Convert.ToString(d["to"]) : "")
                };
            });
            Map("POST", "/api/accounts/group/delete", ctx =>
            {
                var d = ReadJson(ctx);
                bool withAcc = d.ContainsKey("withAccounts") && Convert.ToBoolean(d["withAccounts"]);
                return new
                {
                    ok = true,
                    message = Store.DeleteGroup(
                        d.ContainsKey("group") ? Convert.ToString(d["group"]) : "", withAcc)
                };
            });
            Map("*", "/api/accounts/export.xlsx", ctx =>
            {
                var bytes = XlsxWriter.Accounts(Store.Accounts);
                string fn = "奶块账号数据_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx";
                ctx.Response.Headers["Content-Disposition"] =
                    "attachment; filename=\"" + fn + "\"; filename*=UTF-8''" + Uri.EscapeDataString(fn);
                ctx.Response.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
                return RouteHandled;
            });
            Map("POST", "/api/accounts/import.preview", ctx =>
            {
                var d = ReadJson(ctx);
                string b64 = d.ContainsKey("data") ? Convert.ToString(d["data"]) : "";
                if (b64.Length < 100) return new { ok = false, message = "没有收到文件内容" };
                try
                {
                    int comma = b64.IndexOf(",");
                    if (comma > 0) b64 = b64.Substring(comma + 1);
                    byte[] xraw = Convert.FromBase64String(b64);
                    var rows = XlsxReader.Read(xraw, 3000);
                    string diag;
                    var parsed = XlsxReader.ParseAccounts(rows, out diag);
                    return new
                    {
                        ok = true,
                        message = diag,
                        rows = rows.Count,
                        count = parsed.Count,
                        groups = parsed.GroupBy(a => a.group).Select(g => new
                        {
                            name = g.Key,
                            count = g.Count()
                        }).OrderByDescending(x => x.count).ToList(),
                        samples = parsed.Take(8).Select(a => new
                        {
                            group = a.group,
                            name = a.name,
                            account = a.account
                        }).ToList(),
                        accounts = parsed
                    };
                }
                catch (Exception ex) { return new { ok = false, message = "解析失败：" + ex.Message }; }
            });
            Map("POST", "/api/accounts/import.commit", ctx =>
            {
                var d = ReadJson(ctx);
                string mode = d.ContainsKey("mode") ? Convert.ToString(d["mode"]) : "append";
                var incoming = new List<Account>();
                object arr;
                if (d.TryGetValue("accounts", out arr))
                    incoming = Store.Ser.ConvertToType<List<Account>>(arr) ?? new List<Account>();
                if (incoming.Count == 0) return new { ok = false, message = "没有可导入的账号" };
                return Store.ImportAccounts(incoming, mode);
            });
            Map("*", "/api/accounts", ctx =>
            {
                string g = Q(ctx, "group", "all");
                string kw = Q(ctx, "q");
                var q = Store.Accounts.AsEnumerable();
                if (g != "all") q = q.Where(a => a.group == g);
                if (kw.Length > 0)
                    q = q.Where(a => S(a.name).Contains(kw) || S(a.account).Contains(kw)
                                  || S(a.roleName).Contains(kw) || S(a.job).Contains(kw));
                // v0.10.02：不再把明文密码放进列表返回（任何能访问本机端口的人都能读到）
                // 需要真密码时用 /api/accounts/secret 按单条取，或直接走 /api/login/prep
                return q.Select(a => new
                {
                    group = a.group, name = a.name, account = a.account,
                    password = string.IsNullOrEmpty(a.password) ? "" : (a.password.Length <= 2 ? "••" : "••••••"),
                    hasPwd = !string.IsNullOrEmpty(a.password),
                    secondPwd = string.IsNullOrEmpty(a.secondPwd) ? "" : "••••",
                    hasSecondPwd = !string.IsNullOrEmpty(a.secondPwd),
                    roleName = a.roleName, job = a.job, level = a.level, mount = a.mount,
                    progress = a.progress, farmSpot = a.farmSpot, focus = a.focus,
                    daily = a.daily, t5 = a.t5, t6 = a.t6, t7 = a.t7, t8 = a.t8, note = a.note
                }).ToList();
            });
            Map("*", "/api/accounts/secret", ctx =>
            {
                // v0.10.02：按登录账号单条取密码（供「复制密码」用，不批量暴露）
                // v0.13：磁盘与内存中均为密文（dpapi:），这里就地解密后返回明文
                string acc = Q(ctx, "account");
                var sec = Store.Accounts.FirstOrDefault(a => a.account == acc)
                       ?? Store.Accounts.FirstOrDefault(a => a.name == acc);
                return sec == null
                    ? (object)new { ok = false, message = "找不到这个账号" }
                    : (object)new { ok = true, account = sec.account, password = Store.Dec(sec.password), secondPwd = Store.Dec(sec.secondPwd) };
            });

            // ---- 抓包控制 ----
            Map("*", "/api/capture/parselog", ctx =>
            {
                // v0.10.09：?on=1 打开解析诊断，写 %APPDATA%\NkHub\data\parse.log
                string on = Q(ctx, "on", "");
                string rawOn = Q(ctx, "raw", "");
                if (on == "1") { Capture.ParseLog = true; }
                else if (on == "0") { Capture.ParseLog = false; }
                if (rawOn == "1") { Capture.ParseItemRawLog = true; }
                else if (rawOn == "0") { Capture.ParseItemRawLog = false; }
                return new
                {
                    ok = true,
                    on = Capture.ParseLog,
                    raw = Capture.ParseItemRawLog,
                    file = Path.Combine(Store.DataDir, "parse.log")
                };
            });
            Map("POST", "/api/capture/start", ctx =>
            {
                var d = ReadJson(ctx);
                string ip = d.ContainsKey("ip") ? Convert.ToString(d["ip"]) : "";
                int port = d.ContainsKey("port") ? Convert.ToInt32(d["port"]) : 0;
                bool all = d.ContainsKey("all") && Convert.ToBoolean(d["all"]);
                Capture.CaptureChest = !d.ContainsKey("chest") || Convert.ToBoolean(d["chest"]);
                Capture.CaptureChat = d.ContainsKey("chat") && Convert.ToBoolean(d["chat"]);
                return new { ok = true, message = Capture.Start(ip, port, all) };
            });
            Map("POST", "/api/capture/stop", ctx =>
                new { ok = true, message = Capture.Stop() });
            Map("*", "/api/capture/status", ctx => Capture.StatusJson());
            Map("*", "/api/capture/chests", ctx => Capture.ChestsJson());
            Map("*", "/api/capture/chest/items", ctx => Capture.ChestItemsJson(Q(ctx, "coord")));
            Map("POST", "/api/capture/rename", ctx =>
            {
                var d = ReadJson(ctx);
                string k = d.ContainsKey("key") ? Convert.ToString(d["key"]) : "";
                string nm = d.ContainsKey("name") ? Convert.ToString(d["name"]) : "";
                return new { ok = true, message = Capture.Rename(k, nm) };
            });
            Map("POST", "/api/capture/delete", ctx =>
            {
                var d = ReadJson(ctx);
                string k = d.ContainsKey("key") ? Convert.ToString(d["key"]) : "";
                return new { ok = true, message = Capture.Delete(k) };
            });
            Map("POST", "/api/capture/save", ctx =>
            {
                Capture.Save(true);
                return new { ok = true, message = "已保存到 data\\captured.json" };
            });
            Map("POST", "/api/capture/import", ctx => Capture.ImportToStore());
            Map("POST", "/api/capture/clear", ctx =>
            {
                Capture.ClearChests();
                return new { ok = true, message = "已清空重建缓存" };
            });

            // ---- 聊天：诊断 / 历史 / 原始候选 ----
            Map("*", "/api/chat/diag", ctx =>
            {
                var servers = new List<object>();
                try
                {
                    var names = Capture.ServerNamesList();
                    var cur = (Capture.ServerName ?? "").Trim();
                    foreach (var n in names)
                        servers.Add(new { name = n, online = n == cur });
                }
                catch { }
                return new
                {
                    ok = true,
                    running = Capture.Running,
                    remote = Capture.FilterIp ?? "",
                    packets = Capture.Packets,
                    frames = Capture.TcpFrames,
                    chats = Capture.LiveChats.Count,
                    servers,
                    currentServer = Capture.ServerName ?? "",
                    dataDir = Store.DataDir,
                    chCounts = Capture.RawChCounts.Select(kv => new { ch = kv.Key, count = kv.Value }).ToList(),
                    status = Capture.Status ?? ""
                };
            });
            Map("*", "/api/chat/history", ctx =>
            {
                string q = Q(ctx, "q");
                int limit = 500; int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0 || limit > 5000) limit = 500;
                var all = Capture.ChatsSince();
                var filtered = string.IsNullOrEmpty(q)
                    ? all
                    : all.Where(c => (c.nick ?? "").Contains(q) || (c.content ?? "").Contains(q) ||
                                     (c.uid ?? "").Contains(q)).ToList();
                return new { ok = true, total = all.Count, matched = filtered.Count, rows = filtered.Take(limit).ToList() };
            });
            Map("*", "/api/chat/raw", ctx =>
            {
                lock (Capture.RawChatCandidates)
                    return Capture.RawChatCandidates.ToList();
            });

            // ---- 聊天：消息流 / 载入 / 轮询 / 日志跟踪 / 实时 ----
            Map("*", "/api/chat", ctx =>
            {
                string ch = Q(ctx, "channel", "all");
                string kw = Q(ctx, "q");
                int limit = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 2000;
                var q = Store.Chats.AsEnumerable();
                if (ch != "all") q = q.Where(c => c.channel == ch);
                if (kw.Length > 0)
                    q = q.Where(c => c.content.Contains(kw) || c.nick.Contains(kw) || c.uid.Contains(kw));
                var list = q.ToList();
                return new
                {
                    total = Store.Chats.Count,
                    filtered = list.Count,
                    uniq = list.Select(c => c.uid).Distinct().Count(),
                    servers = list.Select(c => c.server).Distinct().Count(),
                    rows = list.Take(limit).Select(c => new
                    {
                        t = c.time.ToString("MM-dd HH:mm:ss"),
                        ch = c.channel, nick = c.nick, uid = c.uid,
                        server = c.server, content = c.content
                    }).ToList()
                };
            });
            Map("POST", "/api/chat/load", ctx =>
            {
                var d = ReadJson(ctx);
                string dir = d.ContainsKey("dir") ? Convert.ToString(d["dir"]) : Store.ChatDir;
                if (string.IsNullOrWhiteSpace(dir)) dir = Store.ChatDir;
                return new { ok = true, message = Store.LoadChat(dir), dir = dir };
            });
            Map("*", "/api/chat/poll", ctx =>
            {
                // v3.48：按「新消息条数」等待。after = 上次刷新时间，need = 阈值（20/10/5/1）
                long after = 0; long.TryParse(Q(ctx, "after"), out after);
                int need = 1; int.TryParse(Q(ctx, "need"), out need);
                if (need < 1) need = 1; if (need > 200) need = 200;
                int wait = 20; int.TryParse(Q(ctx, "timeout"), out wait);
                if (wait < 1) wait = 1; if (wait > 55) wait = 55;
                DateTime deadline = DateTime.Now.AddSeconds(wait);
                long latest = Capture.ChatLatestMs();
                int cnt = Capture.ChatCountAfter(after);
                while (cnt < need && DateTime.Now < deadline)
                {
                    Thread.Sleep(300);
                    latest = Capture.ChatLatestMs();
                    cnt = Capture.ChatCountAfter(after);
                }
                return new { ok = true, changed = cnt > 0, latest = latest, newCount = cnt };
            });
            Map("*", "/api/chat/tail", ctx =>
            {
                int lim = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out lim);
                if (lim <= 0) lim = 2000;
                string dir = Q(ctx, "dir", "");
                if (string.IsNullOrWhiteSpace(dir)) dir = Store.ChatDir;
                int added;
                string msg = ChatTail.Poll(dir, out added);
                return new
                {
                    ok = true,
                    message = msg,
                    added = added,
                    total = ChatTail.Json(Q(ctx, "q", ""), Q(ctx, "channel", "all"), Q(ctx, "server", "all"), lim)
                };
            });
            Map("POST", "/api/chat/tail/reset", ctx =>
            {
                ChatTail.Reset();
                return new { ok = true, message = "已重置跟踪位置" };
            });
            Map("*", "/api/chat/live", ctx =>
            {
                int lim = 2000;
                int.TryParse(Q(ctx, "limit", "0"), out lim);
                if (lim <= 0) lim = 2000;
                return Capture.LiveChatsJson(Q(ctx, "q"), lim, Q(ctx, "channel", "all"), Q(ctx, "server", "all"));
            });
            Map("POST", "/api/chat/live/clear", ctx =>
            {
                Capture.ClearLiveChats();
                return new { ok = true, message = "已清空实时抓包消息" };
            });

            // ---- 箱子：列表 / 批量删 / 仓库导入 ----
            Map("*", "/api/chests", ctx =>
            {
                string kw = Q(ctx, "q");
                var q = Store.Chests.AsEnumerable();
                if (kw.Length > 0) q = q.Where(c => S(c.label).Contains(kw));
                // v3.57：最近开过的箱子排最前面（原来按 cz/cx 固定排序）
                // v0.12.5：字段定义统一到 Store.ChestSummary，事件增量与这个接口必须同形
                return q.OrderByDescending(c => c.lastSeen)
                         .Select(c => Store.ChestSummary(c)).ToList();
            });
            Map("POST", "/api/chest/delete-batch", ctx =>
            {
                var d = ReadJson(ctx);
                var coords = new List<string>();
                object arr;
                if (d != null && d.TryGetValue("coords", out arr))
                {
                    var l = Store.Ser.ConvertToType<List<object>>(arr);
                    if (l != null) foreach (var o in l) if (o != null) coords.Add(Convert.ToString(o));
                }
                int removed = 0;
                lock (Store.ChestLock)
                {
                    foreach (var c in coords)
                    {
                        var p = c.Split(',');
                        int cx, cy, cz;
                        if (p.Length != 3 || !int.TryParse(p[0], out cx) ||
                            !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz)) continue;
                        Store.Items.RemoveAll(i => i.cx == cx && i.cy == cy && i.cz == cz);
                        removed += Store.Chests.RemoveAll(x => x.cx == cx && x.cy == cy && x.cz == cz);
                        // v0.10.09：同步清掉抓包缓存，否则下次导入又「复活」
                        try { Capture.ForgetCoord(cx, cy, cz); } catch { }
                    }
                }
                string sv = Store.SaveChests();
                try { Server.Broadcast("chest_import", new { added = 0, updated = 0, items = 0 }); } catch { }
                return new { ok = true, removed, message = "已删除 " + removed + " 个箱子" };
            });
            Map("POST", "/api/chest/import-warehouse", ctx =>
            {
                var d = ReadJson(ctx);
                // v3.56：参数改成数据库路径；不传则用默认路径
                string dbp = d.ContainsKey("path") ? Convert.ToString(d["path"]) : "";
                return Capture.ImportFromWarehouse(dbp);
            });

            // ---- 箱子：改名/颜色/容量、清抓包缓存、删除、明细 ----
            Map("POST", "/api/chest/update", ctx =>
            {
                var d = ReadJson(ctx);
                string coord = d.ContainsKey("coord") ? Convert.ToString(d["coord"]) : "";
                var p = coord.Split(',');
                int cx, cy, cz;
                if (p.Length != 3 || !int.TryParse(p[0], out cx) || !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz))
                    return new { ok = false, message = "坐标格式不对" };
                Chest chest;
                lock (Store.ChestLock)
                    chest = Store.Chests.FirstOrDefault(x => x.cx == cx && x.cy == cy && x.cz == cz);
                if (chest == null) return new { ok = false, message = "找不到这个箱子" };
                if (d.ContainsKey("label")) chest.label = (Convert.ToString(d["label"]) ?? "").Trim();
                if (d.ContainsKey("color")) chest.color = (Convert.ToString(d["color"]) ?? "").Trim();
                if (d.ContainsKey("capacity")) chest.capacity = Convert.ToInt32(d["capacity"]);   // v4.27
                return new { ok = true, save = Store.SaveChests(), message = "已保存" };
            });
            Map("POST", "/api/chest/forget", ctx =>
            {
                // v0.10.09：调试用 —— 只清 captured.json（会再导入）
                var body0 = ReadJson(ctx);
                int fcx = 0, fcy = 0, fcz = 0;
                string fcoord = body0.ContainsKey("coord") ? Convert.ToString(body0["coord"]) : "";
                var fp = fcoord.Split(',');
                if (fp.Length == 3) { int.TryParse(fp[0], out fcx); int.TryParse(fp[1], out fcy); int.TryParse(fp[2], out fcz); }
                int fn = Capture.ForgetCoord(fcx, fcy, fcz);
                return new { ok = true, removed = fn, message = "已清除抓包缓存 " + fn + " 条" };
            });
            Map("POST", "/api/chest/delete", ctx =>
            {
                var d = ReadJson(ctx);
                string coord = d.ContainsKey("coord") ? Convert.ToString(d["coord"]) : "";
                var p = coord.Split(',');
                int cx, cy, cz;
                if (p.Length != 3 || !int.TryParse(p[0], out cx) || !int.TryParse(p[1], out cy) || !int.TryParse(p[2], out cz))
                    return new { ok = false, message = "坐标格式不对" };
                int removed = 0, items = 0;
                lock (Store.ChestLock)
                {
                    removed = Store.Chests.RemoveAll(x => x.cx == cx && x.cy == cy && x.cz == cz);
                    items = Store.Items.RemoveAll(i => i.cx == cx && i.cy == cy && i.cz == cz);
                }
                string save = removed > 0 ? Store.SaveChests() : "";
                return new
                {
                    ok = removed > 0,
                    message = removed > 0
                        ? ("已删除该箱子（含 " + items + " 条物品），" + save)
                        : "找不到这个箱子"
                };
            });
            Map("*", "/api/chest/items", ctx =>
            {
                string coord = Q(ctx, "coord");
                var p = coord.Split(',');
                int cx, cy, cz;
                if (!(p.Length == 3 && int.TryParse(p[0], out cx)
                      && int.TryParse(p[1], out cy) && int.TryParse(p[2], out cz)))
                    return new List<object>();
                return Store.Items.Where(i => i.cx == cx && i.cy == cy && i.cz == cz)
                    .OrderBy(i => i.slot).Select(i => new
                    {
                        slot = i.slot,
                        name = string.IsNullOrEmpty(i.name) ? Store.NameOf(i.itemId) : i.name,
                        count = i.count,
                        // v0.15.6：不可镶宝石的物品（材料/矿石/破損装备）不输出宝石，
                        // 防止历史残留明细在界面上显示成「材料带宝石」
                        gems = Store.ItemCanCarryGems(i.itemId) ? i.gemCount : 0,
                        // v0.10.16：存量数据的宝石名可能是空的，输出时按映射补上
                        gemList = Store.ItemCanCarryGems(i.itemId)
                            ? Store.EnrichGems(i.gems) : new List<GemInfo>(),
                        enchants = (i.enchants ?? new List<EnchantInfo>()).Select(e => new
                        {
                            id = e.id,
                            name = e.name,
                            text = Store.EnchantText(e.name, i.itemId)
                        }).ToList(),
                        // v0.10.13：field5 原值输出（与 仓库管理中枢 v2.2 一致：数字越大越破）
                        durable = i.durable,
                        durableWorn = i.durable,
                        // v3.44：只有「磨损过」或「这个 id 学过上限」才算有耐久，
                        // 否则材料也会显示 65,535/65,535 100%（旧行为）
                        hasDurability = i.durable > 0 || Store.DurabilityMax.ContainsKey((i.itemId ?? "").ToLowerInvariant()),
                        durableMax = Store.MaxDurability(i.itemId),
                        isChest = i.isChest,
                        elfCode = i.elfCode ?? "",
                        elfSuit = i.elfSuit,
                        elfLevel = i.elfLevel,
                        elfName = i.elfSuit > 0 ? Store.ElfSuitName(i.elfSuit) : "",
                        elfRaw = i.elfRaw ?? "",
                        itemId = i.itemId,
                        icon = Store.IconOf(i.itemId)
                    }).ToList();
            });

            // ---- 退出程序 ----
            Map("POST", "/api/app/exit", ctx =>
            {
                var r = new { ok = true, message = "正在退出" };
                Write(ctx, Store.Ser.Serialize(r), "application/json; charset=utf-8");
                Thread.Sleep(200);
                Capture.ExitApp();
                return RouteHandled;
            });

            // ---- 连点（v0.17.0）----
            Map("*", "/api/clicker/status", ctx => AutoClick.Status());
            Map("POST", "/api/clicker/config", ctx =>
            {
                string err = AutoClick.Configure(ReadJson(ctx));
                return new { ok = err.Length == 0, message = err.Length == 0 ? "已保存" : err };
            });
            Map("POST", "/api/clicker/start", ctx =>
            {
                string err = AutoClick.Configure(ReadJson(ctx));
                if (err.Length > 0) return new { ok = false, message = err };
                string msg;
                bool ok = AutoClick.Start(out msg);
                return new { ok = ok, message = msg };
            });
            Map("POST", "/api/clicker/stop", ctx =>
            {
                AutoClick.Stop("手动停止");
                return new { ok = true, message = "已停止" };
            });
            Map("POST", "/api/clicker/shot", ctx =>
            {
                string p = AutoClick.CaptureShot();
                if (p.Length == 0) return new { ok = false, message = "截不到游戏窗口：先把奶块打开（或先绑定一个实例）" };
                return new { ok = true, path = p };
            });
            Map("*", "/api/clicker/shot.jpg", ctx =>
            {
                string img = AutoClick.ShotPath();
                if (!File.Exists(img)) { ctx.Response.StatusCode = 404; ctx.Response.Close(); return RouteHandled; }
                var ib = File.ReadAllBytes(img);
                ctx.Response.ContentType = "image/jpeg";
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.ContentLength64 = ib.Length;
                ctx.Response.OutputStream.Write(ib, 0, ib.Length);
                ctx.Response.OutputStream.Close();
                return RouteHandled;
            });

            // ---- v0.18.0 收尾：旧 else-if 链里最后 16 条接口搬进路由表 ----
            // 到这里旧链已经清空，Handle() 里只剩静态页 / 图标 / 模块代理 / 模块管理，
            // 其余一律走表；表里没有的就是真 404。
            Map("*", "/api/overview", ctx => new
            {
                version = Online.Version,
                accounts = Store.Accounts.Count,
                groups = Store.Groups().Count,
                chests = Store.Chests.Count,
                items = Store.Items.Count,
                itemTypes = Store.Items.Select(i => i.itemId).Distinct().Count(),
                totalCount = Store.Items.Sum(i => (long)i.count),
                chats = Store.Chats.Count,
                lastSync = Store.Chests.Count > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(
                        (long)(Store.Chests.Max(c => c.lastSeen) * 1000)).ToLocalTime()
                      .ToString("yyyy-MM-dd HH:mm")
                    : "-"
            });

            Map("*", "/api/items/name", ctx =>
            {
                // v0.10.04：诊断用——看某个 id 最终解析成什么名字（字典 or 运行时 .mo）
                string iid = Q(ctx, "id");
                string nm;
                try { nm = Store.NameOf(iid); } catch { nm = iid; }
                return new { ok = true, id = iid, name = nm, fromDict = Store.Lookup(iid) != null, moPath = ItemRefresh.MoPath() };
            });

            Map("POST", "/api/items/refresh", ctx =>
            {
                // v0.10.05：body.full=true 才扫内存；默认只刷新名字
                var body = ReadJson(ctx);
                bool full = false;
                object fv;
                if (body != null && body.TryGetValue("full", out fv) && fv != null)
                    bool.TryParse(Convert.ToString(fv), out full);
                string summary;
                try { summary = ItemRefresh.Run(full, null); }
                catch (Exception ex) { summary = "失败：" + ex.Message; }
                return new { ok = !summary.StartsWith("失败") && !summary.Contains("找不到"), message = summary, full = full };
            });

            Map("POST", "/api/diagnose", ctx => Store.ExportDiagnose());

            Map("*", "/api/diag/live", ctx => new
            {
                sseClients = Server.SseClients,
                boxSyncCount = Server.BoxSyncCount,
                importCount = Server.ImportCount,
                lastBoxSync = Server.LastBoxSync,
                framesScanned = Server.FramesScanned,
                lastFlatPos = Server.LastFlatPos,
                lastImport = Server.LastImport,
                lastBroadcast = Server.LastBroadcast,
                captureRunning = Capture.Running,
                captured = Capture.Chests.Count,
                storeChests = Store.Chests.Count,
                storeItems = Store.Items.Count
            });

            Map("POST", "/api/bg/pick", ctx =>
            {
                string picked = null;
                var th = new Thread(() =>
                {
                    try
                    {
                        using (var dlg = new System.Windows.Forms.OpenFileDialog())
                        {
                            dlg.Title = "选择背景图片";
                            dlg.Filter = "图片|*.jpg;*.jpeg;*.png;*.bmp";
                            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                                picked = dlg.FileName;
                        }
                    }
                    catch { }
                });
                th.SetApartmentState(ApartmentState.STA);
                th.Start();
                th.Join(120000);
                if (string.IsNullOrEmpty(picked))
                    return new { ok = false, message = "没有选择图片" };
                try
                {
                    var bytes = File.ReadAllBytes(picked);
                    string mime = picked.ToLowerInvariant().EndsWith(".png") ? "image/png" : "image/jpeg";
                    return new
                    {
                        ok = true,
                        name = Path.GetFileName(picked),
                        dataUrl = "data:" + mime + ";base64," + Convert.ToBase64String(bytes)
                    };
                }
                catch (Exception ex) { return new { ok = false, message = "读取失败：" + ex.Message }; }
            });

            Map("POST", "/api/login/prep", ctx =>
            {
                var d = ReadJson(ctx);
                string acc = d.ContainsKey("account") ? Convert.ToString(d["account"]) : "";
                string pwd = d.ContainsKey("password") ? Convert.ToString(d["password"]) : "";
                bool auto = d.ContainsKey("auto") && Convert.ToBoolean(d["auto"]);
                bool dryRun = d.ContainsKey("dryRun") && Convert.ToBoolean(d["dryRun"]);
                // v4.56：instance=new 强制开新实例（多账号并行）；默认复用该账号已绑定的实例
                bool forceNew = d.ContainsKey("instance") && Convert.ToString(d["instance"]).ToLower() == "new";
                if (string.IsNullOrEmpty(acc))
                    return new { ok = false, message = "这个账号还没填登录账号" };
                if (auto)
                {
                    // v4.55：自动上号走窗口消息投递（公告 → 点开始游戏 → 登录框），不复制剪贴板、不抢焦点
                    bool typed = false;
                    string how = "";
                    try { typed = AutoLoginSequence(acc, pwd, dryRun, forceNew, out how); }
                    catch (Exception ex) { how = "自动上号异常：" + ex.Message; }
                    return new
                    {
                        ok = typed,
                        typed, dryRun,
                        message = string.IsNullOrEmpty(how) ? "自动上号没有结果" : how
                    };
                }

                string text = string.IsNullOrEmpty(pwd) ? acc : (acc + "\t" + pwd);
                bool copied = false, focused = false;
                try
                {
                    // 剪贴板必须在 STA 线程里操作，而且要在同一个线程里判断是否成功
                    var th = new Thread(() =>
                    {
                        try { System.Windows.Forms.Clipboard.SetText(text); copied = true; }
                        catch { copied = false; }
                    });
                    th.SetApartmentState(ApartmentState.STA);
                    th.Start(); th.Join(2000);
                }
                catch { }
                try
                {
                    foreach (var pr in System.Diagnostics.Process.GetProcessesByName("netcraft"))
                    {
                        IntPtr h = pr.MainWindowHandle;
                        if (h != IntPtr.Zero) { SetForegroundWindow(h); focused = true; break; }
                    }
                }
                catch { }
                return new
                {
                    ok = true,
                    copied, focused,
                    message = copied
                        ? ("已复制 " + (string.IsNullOrEmpty(pwd) ? "账号" : "账号+密码") +
                           (focused ? "，并切到游戏窗口，粘贴即可登录" : "（游戏没开，先启动奶块）"))
                        : "复制失败，请手动复制"
                };
            });

            Map("*", "/api/events", ctx =>
            {
                // SSE 要自己写响应头并保持连接，不能再让调度器补 JSON
                HandleSse(ctx);
                return RouteHandled;
            });

            // v0.11.01：从 仓库管理中枢 内存抽取奶块原始数据表
            Map("POST", "/api/tables/dump", ctx => TableDump.Run());

            Map("POST", "/api/learn/warehouse", ctx =>
            {
                // v0.10.20：从 仓库管理中枢 的 warehouse.db 收割名字对照表
                var bd = ReadJson(ctx);
                string dbp = bd.ContainsKey("path") ? Convert.ToString(bd["path"]) : "";
                return Learn.Harvest(dbp);
            });

            Map("*", "/api/learn/relearn", ctx =>
            {
                Learn.Load();
                return new
                {
                    ok = true,
                    gem = Store.GemNames.Count,
                    eff = Store.GemEffectNames.Count,
                    item = Learn.Data.items.Count
                };
            });

            Map("*", "/api/village", ctx =>
            {
                // v4.25：玩家村庄查询（搬自 naikuai_chat_monitor 的 QueryVillage）
                // POST https://nkg{zone}.huya.com/village_contribute  form: uid=<玩家UID>
                string uid = (Q(ctx, "uid") ?? "").Trim();
                int zone = 0;
                int.TryParse(Q(ctx, "zone", "0"), out zone);
                if (!System.Text.RegularExpressions.Regex.IsMatch(uid, @"^\d{1,15}$"))
                    return new { ok = false, message = "UID 只接受纯数字" };
                if (zone < 1 || zone > 40)
                    return new { ok = false, message = "区服编号必须在 1~40 之间" };
                try
                {
                    string url = "https://nkg" + zone + ".huya.com/village_contribute";
                    using (var wc = new System.Net.WebClient())
                    {
                        wc.Encoding = Encoding.UTF8;
                        wc.Headers[System.Net.HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
                        wc.Headers[System.Net.HttpRequestHeader.UserAgent] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
                        string resp = wc.UploadString(url, "uid=" + uid);
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(resp);
                        object arr;
                        if (d != null && d.TryGetValue("contributes", out arr))
                            return new { ok = true, uid = uid, zone = zone, rows = arr };
                        return new { ok = false, message = "接口没有返回村庄数据", raw = (resp ?? "").Length > 200 ? resp.Substring(0, 200) : resp };
                    }
                }
                catch (Exception ex)
                {
                    return new { ok = false, message = "查询失败：" + ex.Message };
                }
            });

            Map("*", "/api/catalog", ctx =>
            {
                // v0.14.0：百宝箱「奶块数据总览」——全物品图鉴（分类 + 搜索 + 分页）
                int page = 1, size = 120;
                int.TryParse(Q(ctx, "page", "1"), out page);
                int.TryParse(Q(ctx, "size", "120"), out size);
                return Catalog.Query(Q(ctx, "cat", "all"), Q(ctx, "q", ""), page, size);
            });

            Map("*", "/api/item/search", ctx =>
            {
                // v4.23：跨全部箱子搜索 —— 物品名 / 宝石名 / 宝石词条 / 附魔名
                string kw = (Q(ctx, "q") ?? "").Trim();
                int limit = 200;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 200;
                var rows = new List<object>();
                if (kw.Length > 0)
                {
                    var chestLabel = new Dictionary<string, string>();
                    foreach (var c in Store.Chests)
                    {
                        string cc = c.cx + "," + c.cy + "," + c.cz;
                        if (!chestLabel.ContainsKey(cc)) chestLabel[cc] = c.label ?? "";
                    }
                    foreach (var it in Store.Items)
                    {
                        string nm = string.IsNullOrEmpty(it.name) ? Store.NameOf(it.itemId) : it.name;
                        if (nm == null) nm = "";
                        bool nameHit = nm.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                                    || (it.itemId ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
                        var gemHits = new List<string>();
                        if (it.gems != null)
                        {
                            foreach (var g in it.gems)
                            {
                                if (g == null) continue;
                                bool gh = (g.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
                                var effs = new List<string>();
                                if (g.effects != null)
                                {
                                    foreach (var e in g.effects)
                                    {
                                        if (e == null) continue;
                                        string etext = (e.name ?? "") + e.level;
                                        if ((e.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                                            || etext.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) gh = true;
                                        effs.Add(etext);
                                    }
                                }
                                if (gh)
                                    gemHits.Add((g.name ?? "宝石") +
                                        (effs.Count > 0 ? "（" + string.Join("、", effs.ToArray()) + "）" : ""));
                            }
                        }
                        var enchHits = new List<string>();
                        if (it.enchants != null)
                            foreach (var e in it.enchants)
                                if (e != null && (e.name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                                    enchHits.Add(e.name);
                        if (!nameHit && gemHits.Count == 0 && enchHits.Count == 0) continue;

                        string coord = it.cx + "," + it.cy + "," + it.cz;
                        string label;
                        chestLabel.TryGetValue(coord, out label);
                        rows.Add(new
                        {
                            itemId = it.itemId,
                            name = nm,
                            icon = Store.IconOf(it.itemId),
                            coord = coord,
                            chestLabel = label ?? "",
                            slot = it.slot,
                            count = it.count,
                            match = nameHit ? "name" : (gemHits.Count > 0 ? "gem" : "enchant"),
                            gemText = string.Join(" / ", gemHits.ToArray()),
                            enchText = string.Join("、", enchHits.ToArray())
                        });
                    }
                }
                return rows.Take(limit).ToList();
            });

            Map("*", "/api/rank", ctx =>
            {
                // v3.53：装备/武器/工具/戒指/宝石一律不可堆叠，前端据此不显示组数
                string kw = Q(ctx, "q");
                int limit = 300;
                int.TryParse(Q(ctx, "limit", "0"), out limit);
                if (limit <= 0) limit = 300;
                var q = Store.Items.GroupBy(i => i.itemId).Select(g => new
                {
                    itemId = g.Key,
                    name = string.IsNullOrEmpty(g.First().name)
                        ? (Store.Lookup(g.Key) != null ? Store.Lookup(g.Key).name : "")
                        : g.First().name,
                    icon = Store.IconOf(g.Key),
                    total = g.Sum(x => (long)x.count),
                    slots = g.Count(),
                    chests = g.Select(x => x.cx + "," + x.cy + "," + x.cz).Distinct().Count(),
                    gems = g.Count(x => x.gemCount > 0),
                    // 供前端「箱子类物品」分类过滤用
                    isChest = g.Any(x => x.isChest > 0),
                    gemCount = g.Sum(x => (long)x.gemCount),
                    enchantCount = g.Sum(x => x.enchants != null ? x.enchants.Count : 0),
                    stackable = Store.IsStackable(g.Key, g.Max(x => x.count))
                });
                if (kw.Length > 0) q = q.Where(x => x.name.Contains(kw) || x.itemId.Contains(kw));
                return q.OrderByDescending(x => x.total).Take(limit).ToList();
            });
        }

        /// <summary>把 handler 的返回值序列化成 JSON 写回去</summary>
        static void WriteJsonResult(HttpListenerContext ctx, object result)
        {
            Write(ctx, Store.Ser.Serialize(result), "application/json; charset=utf-8");
        }

        void Handle(HttpListenerContext ctx)
        {
            try
            {
                // v0.13：本机回环以外一律拒绝。手机访问功能已移除（独立离线版），
                // 只监听 127.0.0.1；这里再兜一层，防止非回环请求读到账号数据。
                try
                {
                    var ep = ctx.Request.RemoteEndPoint;
                    bool loopback = ep != null && System.Net.IPAddress.IsLoopback(ep.Address);
                    if (!loopback)
                    {
                        string html = "<!doctype html><meta charset=utf-8>" +
                            "<title>403</title>" +
                            "<body style='font:15px/1.8 system-ui;background:#20242c;color:#e8e8ea;padding:40px'>" +
                            "<h2 style='color:#e9c97c'>仅限本机访问</h2>" +
                            "<p>奶块中枢只接受本机（127.0.0.1）访问。手机请使用独立的离线版。</p>" +
                            "</body>";
                        var buf = Encoding.UTF8.GetBytes(html);
                        ctx.Response.StatusCode = 403;
                        ctx.Response.ContentType = "text/html; charset=utf-8";
                        ctx.Response.ContentLength64 = buf.Length;
                        ctx.Response.OutputStream.Write(buf, 0, buf.Length);
                        ctx.Response.OutputStream.Close();
                        return;
                    }
                }
                catch { }

                // HEAD 只回响应头，不写 body（否则响应会挂起）
                if (string.Equals(ctx.Request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "text/html; charset=utf-8";
                        ctx.Response.ContentLength64 = 0;
                        ctx.Response.Close();
                    }
                    catch { }
                    return;
                }

                string path = ctx.Request.Url.AbsolutePath;

                // 应用背景图：GET /bg
                if (path.Equals("/bg", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string p = Path.Combine(Store.DataDir, "bg.jpg");
                        if (File.Exists(p))
                        {
                            var bytes = File.ReadAllBytes(p);
                            ctx.Response.ContentType = "image/jpeg";
                            ctx.Response.ContentLength64 = bytes.Length;
                            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                            ctx.Response.OutputStream.Close();
                            return;
                        }
                    }
                    catch { }
                    ServeResource(ctx, "NkHub.bg.jpg", "image/jpeg");
                    return;
                }
                // 图标：GET /icon/<file>.png
                if (path.StartsWith("/icon/", StringComparison.OrdinalIgnoreCase))
                {
                    ServeIcon(ctx, path.Substring(6));
                    return;
                }
                object result = null;
                string raw = null;

                // v0.18.0：先查路由表。命中就直接处理完返回；没命中再走下面的旧链。
                BuildRoutes();
                RouteFn routeFn;
                if (_routes.TryGetValue(ctx.Request.HttpMethod + " " + path, out routeFn) ||
                    _routes.TryGetValue("* " + path, out routeFn))
                {
                    object hit = routeFn(ctx);
                    if (!ReferenceEquals(hit, RouteHandled)) WriteJsonResult(ctx, hit);
                    return;
                }

                if (path == "/" || path == "/index.html")
                {
                    raw = LoadUi();
                    Write(ctx, raw, "text/html; charset=utf-8");
                    return;
                }
                // 模块反向代理：/api/m/<id>/<path>
                if (path.StartsWith("/api/m/", StringComparison.OrdinalIgnoreCase))
                {
                    string rest = path.Substring("/api/m/".Length);
                    int slash = rest.IndexOf('/');
                    string mid = slash < 0 ? rest : rest.Substring(0, slash);
                    string sub = slash < 0 ? "" : rest.Substring(slash + 1);
                    Modules.Proxy(ctx, mid, sub);
                    return;
                }
                if (path == "/api/modules")
                {
                    result = Modules.List();
                }
                else if (path.StartsWith("/api/modules/", StringComparison.OrdinalIgnoreCase) &&
                         ctx.Request.HttpMethod == "POST")
                {
                    string tail = path.Substring("/api/modules/".Length);
                    int slash = tail.LastIndexOf('/');
                    string mid = slash < 0 ? tail : tail.Substring(0, slash);
                    string act = slash < 0 ? "" : tail.Substring(slash + 1);
                    Modules.Mod mod = Modules.Find(mid);
                    if (mod == null) result = new { ok = false, message = "找不到模块：" + mid };
                    else
                    {
                        string msg;
                        switch (act)
                        {
                            case "start": msg = Modules.Start(mod); break;
                            case "stop": msg = Modules.Stop(mod); break;
                            case "restart": Modules.Stop(mod); Thread.Sleep(300); msg = Modules.Start(mod); break;
                            case "enable": msg = Modules.SetEnabled(mid, true); break;
                            case "disable": msg = Modules.SetEnabled(mid, false); break;
                            case "uninstall": msg = Modules.Uninstall(mid); break;
                            default: msg = "未知操作：" + act; break;
                        }
                        result = new { ok = !(msg.StartsWith("找不到") || msg.StartsWith("未知") || msg.StartsWith("卸载失败")), message = msg };
                    }
                }
                // 模块管理接口自己写响应并 return，否则会落到下面的 404 兜底
                if (path == "/api/modules" ||
                    path.StartsWith("/api/modules/", StringComparison.OrdinalIgnoreCase))
                {
                    Write(ctx, Store.Ser.Serialize(result), "application/json; charset=utf-8");
                    return;
                }

                // v3.60：补个空图标，避免控制台一直报 404
                if (path == "/favicon.ico")
                {
                    ctx.Response.StatusCode = 204;
                    ctx.Response.Close();
                    return;
                }

                // v0.18.0：接口全部登记进 BuildRoutes()，走到这里就是真 404。
                // （以前只写了个 "404" 字符串、状态码仍是 200，客户端没法据此判断接口不存在）
                ctx.Response.StatusCode = 404;
                Write(ctx, "404", "text/plain; charset=utf-8");
                return;
            }
            catch (Exception ex)
            {
                try
                {
                    var msg = Store.Ser.Serialize(new { ok = false, error = ex.Message });
                    Write(ctx, msg, "application/json; charset=utf-8");
                }
                catch { }
            }
        }

        /// <summary>从 data\icons\ 读取并返回 PNG（文件名已做安全校验）</summary>
        /// <summary>返回内嵌资源（图片等）</summary>
        void ServeResource(HttpListenerContext ctx, string resName, string contentType)
        {
            try
            {
                // 内嵌资源加密：app_bg.jpg 为 AES 密文，读出后先解密
                byte[] bytes = PackCrypto.ReadResource(resName);
                if (bytes == null || bytes.Length == 0)
                {
                    Write(ctx, "missing", "text/plain; charset=utf-8");
                    return;
                }
                try { ctx.Response.Headers["Cache-Control"] = "public, max-age=86400"; } catch { }
                ctx.Response.ContentType = contentType;
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
            }
            catch
            {
                try { Write(ctx, "err", "text/plain; charset=utf-8"); } catch { }
            }
        }

        void ServeIcon(HttpListenerContext ctx, string file)
        {
            try
            {
                // 仅允许文件名（禁止路径穿越）
                // Uri.AbsolutePath 会把 '^' 这类非法字符保留成 %5E，不还原的话
                // 复合图标名（items_a.png^items_b.png）永远查不到，只能回退占位图。
                string safe = Path.GetFileName(Uri.UnescapeDataString(file));
                if (string.IsNullOrEmpty(safe) || safe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    Write(ctx, "bad", "text/plain; charset=utf-8");
                    return;
                }
                // 优先从内嵌内存包取（exe 旁边没有 icons 目录）
                byte[] bytes = Program.PackGet("icons/" + safe);
                if (bytes == null || bytes.Length == 0)
                {
                    string full = Path.Combine(Store.DataDir, "icons", safe);
                    if (File.Exists(full)) bytes = File.ReadAllBytes(full);
                }
                // 模块目录里的图标（v3.45）
                if (bytes == null || bytes.Length == 0)
                {
                    try
                    {
                        string ext = Program.ModulesFile("data/icons/" + safe);
                        if (ext != null) bytes = File.ReadAllBytes(ext);
                    }
                    catch { }
                }
                // 在线物品库补的图标（v3.35）
                if (bytes == null || bytes.Length == 0)
                {
                    string online = Online.OnlineIconPath(safe);
                    if (online != null) bytes = File.ReadAllBytes(online);
                }
                bool placeholder = false;
                if (bytes == null || bytes.Length == 0)
                {
                    bytes = Program.PackGet("icons/no_icon.png");
                    if (bytes == null || bytes.Length == 0)
                    {
                        Write(ctx, "missing", "text/plain; charset=utf-8");
                        return;
                    }
                    placeholder = true;
                }
                // 占位图不能缓存：否则图标补上后浏览器仍拿旧的空槽（max-age=86400）
                try
                {
                    ctx.Response.Headers["Cache-Control"] = placeholder
                        ? "no-store, no-cache, must-revalidate, max-age=0"
                        : "public, max-age=86400";
                }
                catch { }
                ctx.Response.ContentType = "image/png";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
            }
            catch
            {
                try { Write(ctx, "err", "text/plain; charset=utf-8"); } catch { }
            }
        }

        static string S(string v) { return v ?? ""; }

        /// <summary>宽松读取 JSON 请求体：空体、BOM、非法内容都不抛异常</summary>
        static Dictionary<string, object> ReadJson(HttpListenerContext ctx)
        {
            try
            {
                if (ctx.Request.ContentLength64 <= 0) return new Dictionary<string, object>();
                string body;
                using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                    body = sr.ReadToEnd();
                body = body.Trim('\uFEFF', ' ', '\r', '\n', '\t');
                if (body.Length == 0 || body[0] != '{') return new Dictionary<string, object>();
                return Store.Ser.Deserialize<Dictionary<string, object>>(body)
                       ?? new Dictionary<string, object>();
            }
            catch { return new Dictionary<string, object>(); }
        }

        /// <summary>从原始 Query 读参数并按 UTF-8 解码（HttpListener 默认解码会破坏中文）</summary>
        static string Q(HttpListenerContext ctx, string name, string def = "")
        {
            string raw = ctx.Request.Url.Query;
            if (string.IsNullOrEmpty(raw)) return def;
            foreach (var kv in raw.TrimStart('?').Split('&'))
            {
                if (kv.Length == 0) continue;
                int i = kv.IndexOf('=');
                string k = i < 0 ? kv : kv.Substring(0, i);
                if (!string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) continue;
                string v = i < 0 ? "" : kv.Substring(i + 1);
                try { return DecodeQuery(v); }
                catch { return v; }
            }
            return def;
        }

        /// <summary>
        /// 按 UTF-8 解一个 query 值。原来用 HttpUtility.UrlDecode(v, Encoding.UTF8)，
        /// .NET 8 没有 System.Web；WebUtility.UrlDecode 不把 '+' 当空格，这里补齐，行为保持一致。
        /// </summary>
        static string DecodeQuery(string v)
        {
            if (string.IsNullOrEmpty(v)) return v;
            return System.Net.WebUtility.UrlDecode(v.Replace("+", " "));
        }

        static void Write(HttpListenerContext ctx, string text, string contentType)
        {
            var buf = Encoding.UTF8.GetBytes(text);
            try
            {
                ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
                ctx.Response.Headers["Pragma"] = "no-cache";
                ctx.Response.Headers["Expires"] = "0";
            }
            catch { }
            ctx.Response.ContentType = contentType;
            ctx.Response.ContentLength64 = buf.Length;
            ctx.Response.OutputStream.Write(buf, 0, buf.Length);
            ctx.Response.OutputStream.Close();
        }

        static string _uiCache;
        static string LoadUi()
        {
            if (_uiCache != null) return _uiCache;
            // 模块覆盖：modules\ui\index.html（改界面不用重编译）
            try
            {
                string ext = Program.ModulesFile("ui/index.html");
                if (ext != null)
                {
                    _uiCache = File.ReadAllText(ext, Encoding.UTF8);
                    return _uiCache;
                }
            }
            catch { }
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            string name = asm.GetManifestResourceNames()
                             .FirstOrDefault(n => n.EndsWith("ui.index.html", StringComparison.OrdinalIgnoreCase))
                          ?? asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("index.html", StringComparison.OrdinalIgnoreCase));
            if (name == null)
                return "<h1>UI 资源缺失</h1><p>编译时需带 /resource:ui\\index.html</p>";
            // 内嵌资源加密：UI 为 AES 密文，先解密再当 UTF8 文本用（旧明文包原样返回）
            byte[] raw = PackCrypto.ReadResource(name);
            if (raw == null || raw.Length == 0)
                return "<h1>UI 资源解密失败</h1><p>密钥与密文不匹配，请重新构建</p>";
            _uiCache = Encoding.UTF8.GetString(raw);
            return _uiCache;
        }
    }

    // ==================== 自检 ====================
    static class SelfTest
    {
        public static void Run()
        {
            var sb = new StringBuilder();
            string log = Path.Combine(Store.DataDir, "selftest.txt");
            try
            {
                Store.Init(AppDomain.CurrentDomain.BaseDirectory);
                sb.AppendLine("dataDir : " + Store.DataDir);
                sb.AppendLine("accounts: " + Store.Accounts.Count);
                foreach (var g in Store.Accounts.GroupBy(a => a.group))
                    sb.AppendLine("    " + g.Key + " " + g.Count());
                sb.AppendLine("chests  : " + Store.Chests.Count);
                sb.AppendLine("items   : " + Store.Items.Count +
                              "  总件数 " + Store.Items.Sum(i => (long)i.count).ToString("N0"));
                string msg = Store.LoadChat(Store.ChatDir);
                sb.AppendLine("chat    : " + msg);

                // 抓包引擎离线自检：XOR + 物品串识别
                var fake = new List<byte>();
                fake.AddRange(new byte[] { 0x12, 0x1B });                       // protobuf tag+len
                fake.AddRange(Encoding.ASCII.GetBytes("default:t8_enchant_mineral_02"));
                fake.AddRange(new byte[] { 0x1A, 0x02, 0x39, 0x30 });           // 尾部字段
                var enc = fake.Select(b => (byte)(b ^ Capture.XorKey)).ToArray();
                var back = enc.Select(b => (byte)(b ^ Capture.XorKey)).ToArray();
                var ids = typeof(Capture)
                    .GetMethod("FindItemIds", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                    .Invoke(null, new object[] { back }) as List<string>;
                sb.AppendLine("xor-decrypt: " + (Encoding.ASCII.GetString(back).Contains("default:") ? "OK" : "FAIL"));
                sb.AppendLine("item-detect: " + (ids != null && ids.Count > 0
                                ? "OK → " + string.Join(",", ids.ToArray()) : "FAIL"));

                sb.AppendLine();
                sb.AppendLine("RESULT: OK");
            }
            catch (Exception ex)
            {
                sb.AppendLine("RESULT: FAIL");
                sb.AppendLine(ex.ToString());
            }
            File.WriteAllText(log, sb.ToString(), Encoding.UTF8);
        }
    }

        // ==================== 宝石点数计算 ====================
        /// <summary>宝石点数配置：目标值 + 部位孔位 + 每孔宝石</summary>
        public static class GemCalc
        {
            public static string Path_ = "";
            static readonly object Lock = new object();

            public class Slot { public string part; public int idx; public string gem; public int points; }
            public class Part { public string name; public int sockets; public int minSockets; public int maxSockets; }
            public class Cfg
            {
                public Dictionary<string, int> targets;
                public List<string> cols;      // 可编辑的宝石列名
                public List<Part> parts;
                public List<Slot> slots;
            }

            /// <summary>各部位孔位规则：主手/副手/指环 1~3，胸/裤 固定 3，头/鞋 固定 2</summary>
            public static void ApplyRule(Part p)
            {
                int fix = -1;
                switch (p.name)
                {
                    case "胸": case "裤": fix = 3; break;
                    case "头": case "鞋": fix = 2; break;
                }
                if (fix > 0)
                {
                    p.sockets = fix; p.minSockets = fix; p.maxSockets = fix;
                }
                else
                {
                    p.minSockets = 1; p.maxSockets = 3;
                    if (p.sockets < 1) p.sockets = 1;
                    if (p.sockets > 3) p.sockets = 3;
                }
            }

            public static readonly string[] GemKinds =
                { "穿刺", "扩散", "突刺", "瞄准", "灼热", "会心", "触须" };

            public static void Init(string dataDir)
            {
                Path_ = System.IO.Path.Combine(dataDir, "gem_calc.json");
            }

            public static Cfg Default()
            {
                var c = new Cfg
                {
                    targets = new Dictionary<string, int>(),
                    parts = new List<Part>(),
                    slots = new List<Slot>()
                };
                foreach (var k in GemKinds) c.targets[k] = 30;
                c.cols = new List<string>(GemKinds);
                c.parts.Add(new Part { name = "副手", sockets = 2 });
                c.parts.Add(new Part { name = "主手", sockets = 3 });
                c.parts.Add(new Part { name = "头",   sockets = 2 });
                c.parts.Add(new Part { name = "胸",   sockets = 3 });
                c.parts.Add(new Part { name = "裤",   sockets = 3 });
                c.parts.Add(new Part { name = "鞋",   sockets = 2 });
                c.parts.Add(new Part { name = "指环", sockets = 3 });
                foreach (var p in c.parts) ApplyRule(p);
                return c;
            }

            public static Cfg Load()
            {
                lock (Lock)
                {
                    if (string.IsNullOrEmpty(Path_) || !File.Exists(Path_)) return Default();
                    try
                    {
                        var c = Store.Ser.Deserialize<Cfg>(File.ReadAllText(Path_, Encoding.UTF8));
                        if (c == null) return Default();
                        if (c.targets == null || c.targets.Count == 0)
                        {
                            c.targets = new Dictionary<string, int>();
                            foreach (var k in GemKinds) c.targets[k] = 30;
                        }
                        if (c.cols == null || c.cols.Count == 0) c.cols = new List<string>(GemKinds);
                        if (c.parts == null || c.parts.Count == 0) c.parts = Default().parts;
                        foreach (var p in c.parts) ApplyRule(p);
                        if (c.slots == null) c.slots = new List<Slot>();

                        // 目标表里缺的列补默认 30
                        foreach (var col in c.cols)
                            if (!c.targets.ContainsKey(col)) c.targets[col] = 30;
                        return c;
                    }
                    catch { return Default(); }
                }
            }

            public static string Save(Dictionary<string, object> d)
            {
                lock (Lock)
                {
                    try
                    {
                        var c = new Cfg
                        {
                            targets = new Dictionary<string, int>(),
                            cols = new List<string>(),
                            parts = new List<Part>(),
                            slots = new List<Slot>()
                        };

                        object tv;
                        if (d.TryGetValue("targets", out tv) && tv != null)
                        {
                            var td = Store.Ser.ConvertToType<Dictionary<string, int>>(tv);
                            if (td != null)
                                foreach (var kv in td)
                                    c.targets[kv.Key] = Math.Max(0, Math.Min(9999, kv.Value));
                        }
                        if (c.targets.Count == 0) foreach (var k in GemKinds) c.targets[k] = 30;

                        object pv;
                        if (d.TryGetValue("parts", out pv) && pv != null)
                        {
                            var pl = Store.Ser.ConvertToType<List<Part>>(pv);
                            if (pl != null)
                                foreach (var p in pl)
                                    if (!string.IsNullOrEmpty(p.name))
                                        c.parts.Add(new Part { name = p.name.Trim(), sockets = Math.Max(0, Math.Min(12, p.sockets)) });
                        }
                        object cv;
                        if (d.TryGetValue("cols", out cv) && cv != null)
                        {
                            var cl = Store.Ser.ConvertToType<List<string>>(cv);
                            if (cl != null)
                                foreach (var s in cl)
                                {
                                    string nm = (s ?? "").Trim();
                                    if (nm.Length == 0 || nm.Length > 12) continue;
                                    if (c.cols.Contains(nm)) continue;      // 去重
                                    c.cols.Add(nm);
                                    if (c.cols.Count >= 12) break;
                                }
                        }
                        if (c.cols.Count == 0) c.cols = new List<string>(GemKinds);

                        if (c.parts.Count == 0) c.parts = Default().parts;
                        foreach (var p in c.parts) ApplyRule(p);

                        object sv;
                        if (d.TryGetValue("slots", out sv) && sv != null)
                        {
                            var sl = Store.Ser.ConvertToType<List<Slot>>(sv);
                            if (sl != null)
                                foreach (var s in sl)
                                {
                                    if (string.IsNullOrEmpty(s.part)) continue;
                                    if (Array.IndexOf(GemKinds, s.gem) < 0) continue;   // 只接受合法宝石
                                    c.slots.Add(new Slot
                                    {
                                        part = s.part,
                                        idx = s.idx,
                                        gem = s.gem,
                                        points = Math.Max(0, Math.Min(999, s.points))
                                    });
                                }
                        }

                        string json = Store.Ser.Serialize(c);
                        string tmp = Path_ + ".tmp";
                        File.WriteAllText(tmp, json, new UTF8Encoding(false));
                        if (File.Exists(Path_)) File.Delete(Path_);
                        File.Move(tmp, Path_);
                        return "已保存 " + c.slots.Count + " 个孔位配置";
                    }
                    catch (Exception ex) { return "保存失败: " + ex.Message; }
                }
            }

            /// <summary>导出为 CSV 供对照 Excel</summary>
            public static string ToCsv()
            {
                var c = Load();
                var sb = new StringBuilder();
                sb.AppendLine("部位,孔位,宝石,点数");
                foreach (var p in c.parts)
                {
                    for (int i = 0; i < p.sockets; i++)
                    {
                        var s = c.slots.Find(x => x.part == p.name && x.idx == i);
                        sb.AppendLine(string.Format("{0},{1},{2},{3}",
                            p.name, i + 1, s != null ? s.gem : "", s != null ? s.points.ToString() : ""));
                    }
                }
                sb.AppendLine();
                sb.AppendLine("宝石,目标,实际,差值");
                foreach (var k in GemKinds)
                {
                    int tgt;
                    c.targets.TryGetValue(k, out tgt);
                    int actual = 0;
                    foreach (var s in c.slots) if (s.gem == k) actual += s.points;
                    sb.AppendLine(string.Format("{0},{1},{2},{3}", k, tgt, actual, Math.Max(0, tgt - actual)));
                }
                return sb.ToString();
            }
        }


        // ==================== 装备镶嵌数据表 ====================
        /// <summary>
        /// 来源：https://nkwiki.cc/tools/gemCalculator
        /// 规则：成品(待镶嵌)3 属性位；垫子(已镶嵌)3 孔 × 3 属性位；每颗宝石最多 10 点。
        /// 判定：垫子的每个属性必须被成品包含，且垫子总点数 &lt; 成品总点数。
        /// </summary>
        public static class GemInlay
        {
            public static string Path_ = "";
            static readonly object Lock = new object();

            public class Attr { public string name; public int points; }
            public class Gem { public List<Attr> attributes; }
            public class Cfg
            {
                public List<Gem> product;    // 成品（待镶嵌）
                public List<Gem> mats;       // 垫子（已镶嵌）
            }
            public class Verdict
            {
                public bool available;
                public string reason;
                public int totalPoints;
                public List<string> gemNames;
            }

            public static void Init(string dataDir)
            {
                Path_ = System.IO.Path.Combine(dataDir, "gem_inlay_state.json");
            }

            public static Cfg Default()
            {
                var c = new Cfg { product = new List<Gem>(), mats = new List<Gem>() };
                for (int i = 0; i < 3; i++)
                    c.product.Add(new Gem { attributes = EmptyAttrs() });
                for (int i = 0; i < 3; i++)
                    c.mats.Add(new Gem { attributes = EmptyAttrs() });
                return c;
            }

            static List<Attr> EmptyAttrs()
            {
                var l = new List<Attr>();
                for (int i = 0; i < 3; i++) l.Add(new Attr { name = "", points = 0 });
                return l;
            }

            public static Cfg Load()
            {
                lock (Lock)
                {
                    if (string.IsNullOrEmpty(Path_) || !File.Exists(Path_)) return Default();
                    try
                    {
                        var c = Store.Ser.Deserialize<Cfg>(File.ReadAllText(Path_, Encoding.UTF8));
                        if (c == null) return Default();
                        if (c.product == null || c.product.Count == 0) c.product = Default().product;
                        if (c.product.Count > 1) c.product.RemoveRange(1, c.product.Count - 1);
                        if (c.mats == null || c.mats.Count == 0) c.mats = Default().mats;
                        if (c.mats.Count > 3) c.mats.RemoveRange(3, c.mats.Count - 3);
                        Normalize(c.product);
                        Normalize(c.mats);
                        return c;
                    }
                    catch { return Default(); }
                }
            }

            static void Normalize(List<Gem> list)
            {
                foreach (var g in list)
                {
                    if (g.attributes == null) g.attributes = EmptyAttrs();
                    while (g.attributes.Count < 3) g.attributes.Add(new Attr { name = "", points = 0 });
                    if (g.attributes.Count > 3) g.attributes.RemoveRange(3, g.attributes.Count - 3);
                    foreach (var a in g.attributes)
                    {
                        if (a.name == null) a.name = "";
                        if (a.points < 0) a.points = 0;
                        if (a.points > 12) a.points = 12;
                    }
                }
            }

            public static string Save(Dictionary<string, object> d)
            {
                lock (Lock)
                {
                    try
                    {
                        var c = new Cfg { product = new List<Gem>(), mats = new List<Gem>() };
                        object pv, mv;
                        if (d.TryGetValue("product", out pv) && pv != null)
                        {
                            var pl = Store.Ser.ConvertToType<List<Gem>>(pv);
                            if (pl != null) c.product = pl;
                        }
                        if (d.TryGetValue("mats", out mv) && mv != null)
                        {
                            var ml = Store.Ser.ConvertToType<List<Gem>>(mv);
                            if (ml != null) c.mats = ml;
                        }
                        if (c.product.Count == 0) c.product = Default().product;
                        if (c.product.Count > 1) c.product.RemoveRange(1, c.product.Count - 1);
                        if (c.mats.Count == 0) c.mats = Default().mats;
                        if (c.mats.Count > 3) c.mats.RemoveRange(3, c.mats.Count - 3);   // 垫子最多 3 个
                        Normalize(c.product);
                        Normalize(c.mats);

                        string json = Store.Ser.Serialize(c);
                        string tmp = Path_ + ".tmp";
                        File.WriteAllText(tmp, json, new UTF8Encoding(false));
                        if (File.Exists(Path_)) File.Delete(Path_);
                        File.Move(tmp, Path_);
                        return "已保存";
                    }
                    catch (Exception ex) { return "保存失败: " + ex.Message; }
                }
            }

            /// <summary>核心计算：对每个垫子判定可用性</summary>
            public static List<Verdict> Calc(Cfg c)
            {
                var result = new List<Verdict>();
                var prodNames = c.product
                    .SelectMany(g => g.attributes)
                    .Where(a => !string.IsNullOrEmpty(a.name))
                    .Select(a => a.name)
                    .ToList();
                int prodTotal = c.product
                    .SelectMany(g => g.attributes)
                    .Where(a => !string.IsNullOrEmpty(a.name))
                    .Sum(a => Math.Max(0, a.points));

                foreach (var mat in c.mats)
                {
                    var used = mat.attributes.Where(a => !string.IsNullOrEmpty(a.name)).ToList();
                    var v = new Verdict
                    {
                        totalPoints = used.Sum(a => Math.Max(0, a.points)),
                        gemNames = used.Select(a => a.name).ToList()
                    };

                    if (used.Count == 0)
                    {
                        v.available = false;
                        v.reason = "垫子未设置属性";
                    }
                    else
                    {
                        string bad = null;
                        foreach (var a in used)
                            if (!prodNames.Contains(a.name)) { bad = a.name; break; }

                        if (bad != null)
                        {
                            v.available = false;
                            v.reason = "属性「" + bad + "」不被成品包含";
                        }
                        else if (v.totalPoints >= prodTotal)
                        {
                            v.available = false;
                            v.reason = "垫子总点数(" + v.totalPoints + ") ≥ 成品总点数(" + prodTotal + ")";
                        }
                        else
                        {
                            v.available = true;
                            v.reason = "符合所有镶嵌规则";
                        }
                    }
                    result.Add(v);
                }
                return result;
            }

            /// <summary>统计：成品总点数、各宝石点数分布</summary>
            public static object Stats(Cfg c)
            {
                var prodTotal = c.product.SelectMany(g => g.attributes)
                    .Where(a => !string.IsNullOrEmpty(a.name)).Sum(a => Math.Max(0, a.points));
                int filledProd = c.product.SelectMany(g => g.attributes).Count(a => !string.IsNullOrEmpty(a.name));
                int filledMats = c.mats.SelectMany(g => g.attributes).Count(a => !string.IsNullOrEmpty(a.name));

                var byGem = new Dictionary<string, int>();
                foreach (var a in c.product.Concat(c.mats).SelectMany(g => g.attributes))
                {
                    if (string.IsNullOrEmpty(a.name)) continue;
                    int x;
                    byGem.TryGetValue(a.name, out x);
                    byGem[a.name] = x + Math.Max(0, a.points);
                }

                var verdicts = Calc(c);
                return new
                {
                    prodTotal = prodTotal,
                    filledProd = filledProd,
                    filledMats = filledMats,
                    availableCount = verdicts.Count(v => v.available),
                    matCount = c.mats.Count,
                    byGem = byGem.OrderByDescending(kv => kv.Value)
                                 .Select(kv => new { name = kv.Key, points = kv.Value })
                                 .ToList()
                };
            }
        }


    // ==================== v0.17.0：后台连点 ====================
    /// <summary>
    /// 往游戏窗口投递点击 / 按键的后台连点器。全程 PostMessageW：
    /// 不移动真实光标、不抢键盘焦点、不需要游戏在前台，可以一边连点一边用别的软件。
    /// 安全：游戏进程退出 / 窗口消失 / 窗口最小化 时自动停，绝不往桌面或别的窗口乱点。
    /// 配置存 %APPDATA%\NkHub\data\settings.json 的 clicker 键；有配置但没有 autoRun 时不自动开跑。
    /// </summary>
    public static class AutoClick
    {
        public const string DefaultKey = "lbutton";
        public const int MinInterval = 10, MaxInterval = 5000, DefaultInterval = 100;
        public const int MinHold = 10, MaxHold = 1000;

        // 鼠标消息（本类要用到右键/中键，和抓包引擎里的宏分开声明）
        const uint WM_MOUSEMOVE_ = 0x0200;
        const uint WM_LBUTTONDOWN_ = 0x0201, WM_LBUTTONUP_ = 0x0202;
        const uint WM_RBUTTONDOWN_ = 0x0204, WM_RBUTTONUP_ = 0x0205;
        const uint WM_MBUTTONDOWN_ = 0x0207, WM_MBUTTONUP_ = 0x0208;
        const uint WM_KEYDOWN_ = 0x0100, WM_KEYUP_ = 0x0101;

        // 允许的按键：鼠标三键 + 键盘虚拟键码 1..254（排除 7/8/9/10/13/255 这类特殊码）
        static bool KeyAllowed(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (key == "lbutton" || key == "rbutton" || key == "mbutton") return true;
            int vk;
            if (!int.TryParse(key, out vk)) return false;
            if (vk < 1 || vk > 254) return false;
            return vk != 7 && vk != 8 && vk != 9 && vk != 10 && vk != 13;
        }

        static bool KeyIsMouse(string key) { return key == "lbutton" || key == "rbutton" || key == "mbutton"; }

        /// <summary>键盘按键 → 虚拟键码；鼠标键返回 0</summary>
        static int VkOf(string key)
        {
            if (KeyIsMouse(key)) return 0;
            int vk;
            return int.TryParse(key, out vk) ? vk : 0;
        }

        /// <summary>按键在界面上的名字（后端也认，前端显示用的是自己那张表）</summary>
        public static string KeyName(string key)
        {
            if (key == "lbutton") return "mouse-left";
            if (key == "rbutton") return "mouse-right";
            if (key == "mbutton") return "mouse-middle";
            int vk = VkOf(key);
            if (vk == 0) return "（未选）";
            try { return ((Keys)vk).ToString(); } catch { return "VK " + vk; }
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
        static int Clamp(int v) { return Clamp(v, MinInterval, MaxInterval); }   // 单参版本给「间隔」用

        // 给自检/测试用的只读状态（Status() 返回匿名对象，无法强类型读取）
        public static long ClicksNow { get { return _clicks; } }
        public static bool IsRunning { get { return _run; } }
        public static string StopReason { get { return _stopReason; } }

        // ---------------- 配置 ----------------
        public static string Key = DefaultKey;
        public static string Mode = "click";     // click = 每次点一下；hold = 一直按住；toggle = 点一次按住、再点一次松开
        public static int Interval = DefaultInterval;
        public static bool RandomOn = false;
        public static int RandomPercent = 30;
        public static int HoldMs = 50;
        // 位置：按窗口比例存，换分辨率 / 挪窗口都不用重新标定；-1 表示没设坐标（取鼠标当前位置）
        public static double Fx = -1, Fy = -1;
        public static int BindPid = 0;
        public static bool AutoRun = false;      // 只有它为 true 时才在启动后自动开跑（默认手动）

        // ---------------- 运行状态 ----------------
        static readonly object Lock = new object();
        static Thread _th;
        static volatile bool _run;
        static volatile int _pid;
        static volatile bool _pressed;           // toggle 模式当前是否处在按住状态
        static long _clicks, _startedAt;
        static string _stopReason = "";
        // 记录按下时的坐标，保证按下/松开落在同一个点上（中途窗口被拖动也不会错位）
        static int _pressX = -1, _pressY = -1;

        internal static void Load(Dictionary<string, object> d)
        {
            if (d == null) return;
            object v;
            if (d.TryGetValue("clickerKey", out v)) { string k = Convert.ToString(v) ?? ""; if (KeyAllowed(k)) Key = k; }
            if (d.TryGetValue("clickerMode", out v))
            {
                string m = Convert.ToString(v) ?? "";
                if (m == "click" || m == "hold" || m == "toggle") Mode = m;
            }
            if (d.TryGetValue("clickerIntervalMs", out v)) Interval = Clamp(Convert.ToInt32(v), MinInterval, MaxInterval);
            if (d.TryGetValue("clickerRandom", out v)) RandomOn = Convert.ToBoolean(v);
            if (d.TryGetValue("clickerRandomPercent", out v)) RandomPercent = Clamp(Convert.ToInt32(v), 1, 100);
            if (d.TryGetValue("clickerHoldMs", out v)) HoldMs = Clamp(Convert.ToInt32(v), MinHold, MaxHold);
            if (d.TryGetValue("clickerFx", out v)) Fx = Convert.ToDouble(v);
            if (d.TryGetValue("clickerFy", out v)) Fy = Convert.ToDouble(v);
            if (d.TryGetValue("clickerPid", out v)) BindPid = Convert.ToInt32(v);
            if (d.TryGetValue("clickerAutoRun", out v)) AutoRun = Convert.ToBoolean(v);
            if (Fx < 0 || Fx > 1) Fx = -1;
            if (Fy < 0 || Fy > 1) Fy = -1;
        }

        static void SaveToFile()
        {
            try
            {
                string p = Path.Combine(Store.DataDir, "settings.json");
                var o = new Dictionary<string, object>();
                if (File.Exists(p))
                {
                    var old = Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
                    if (old != null) o = old;
                }
                o["clickerKey"] = Key;
                o["clickerMode"] = Mode;
                o["clickerIntervalMs"] = Interval;
                o["clickerRandom"] = RandomOn;
                o["clickerRandomPercent"] = RandomPercent;
                o["clickerHoldMs"] = HoldMs;
                o["clickerFx"] = Fx;
                o["clickerFy"] = Fy;
                o["clickerPid"] = BindPid;
                o["clickerAutoRun"] = AutoRun;
                File.WriteAllText(p, Store.Ser.Serialize(o), new UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>启动时读配置并恢复状态（默认不自动开跑，除非开启了「启动后自动连点」）</summary>
        public static void Init(string dataDir)
        {
            try
            {
                string p = Path.Combine(dataDir, "settings.json");
                if (!File.Exists(p)) return;
                Load(Store.Ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8)));
            }
            catch { }
            if (AutoRun) { string msg; Start(msg: out msg); }
        }

        /// <summary>改配置：可在运行中改，下一拍生效。返回错误信息，空串 = 成功</summary>
        public static string Configure(Dictionary<string, object> d)
        {
            if (d == null) return "";
            object v;
            if (d.ContainsKey("key"))
            {
                string k = Convert.ToString(d["key"]) ?? "";
                if (!KeyAllowed(k)) return "按键值不合法：" + k;
                Key = k;
            }
            if (d.TryGetValue("mode", out v))
            {
                string m = Convert.ToString(v) ?? "";
                if (m != "click" && m != "hold" && m != "toggle") return "模式不合法：" + m;
                Mode = m;
            }
            if (d.TryGetValue("intervalMs", out v)) Interval = Clamp(Convert.ToInt32(v), MinInterval, MaxInterval);
            if (d.TryGetValue("random", out v)) RandomOn = Convert.ToBoolean(v);
            if (d.TryGetValue("randomPercent", out v)) RandomPercent = Clamp(Convert.ToInt32(v), 1, 100);
            if (d.TryGetValue("holdMs", out v)) HoldMs = Clamp(Convert.ToInt32(v), MinHold, MaxHold);
            if (d.TryGetValue("fx", out v)) Fx = Convert.ToDouble(v);
            if (d.TryGetValue("fy", out v)) Fy = Convert.ToDouble(v);
            if (d.TryGetValue("pid", out v)) BindPid = Convert.ToInt32(v);
            if (d.TryGetValue("autoRun", out v)) AutoRun = Convert.ToBoolean(v);
            if (Fx < 0 || Fx > 1) Fx = -1;
            if (Fy < 0 || Fy > 1) Fy = -1;
            // key 用 "clickerKey" 区分：SaveSettings 里同名短键 "key" 不当连点配置
            // 改窗口或改回「跟随鼠标」时，别把上一轮遗留的按住状态带到新目标上
            if (_run && (d.ContainsKey("pid") || d.ContainsKey("fx") || d.ContainsKey("fy")))
                lock (Lock) { ReleaseQuiet(); }
            SaveToFile();
            return "";
        }

        /// <summary>开跑。失败返回 false 并把原因写进 msg</summary>
        public static bool Start(out string msg)
        {
            msg = "";
            lock (Lock)
            {
                if (_run) { msg = "连点已经在跑了"; return true; }
                if (!KeyAllowed(Key)) { msg = "请先选一个要连点的按键"; return false; }
                // 没指定实例就把唯一开着的奶块定下来；一个都没有就直接报错，不要「启动了又立刻停」
                if (BindPid <= 0)
                {
                    bool any = false;
                    foreach (var p in Server.NetcraftPids())
                    {
                        if (Server.FindGameWindow(p) == IntPtr.Zero) continue;
                        BindPid = p; any = true; break;
                    }
                    if (!any) { msg = "没找到开着的奶块窗口，先把游戏打开再点开始"; return false; }
                }
                if (Fx >= 0 && BindPid > 0 && Server.FindGameWindow(BindPid) == IntPtr.Zero)
                {
                    msg = "绑定的游戏窗口不在了（游戏关掉或换实例了），请重新绑定";
                    return false;
                }
                _run = true;
                _pid = BindPid;
                _pressed = false;
                _clicks = 0;
                _startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _stopReason = "";
                _th = new Thread(Loop) { IsBackground = true, Name = "nk-autoclick" };
                _th.Start();
                msg = "已开始：" + DescribeTarget();
                return true;
            }
        }

        public static void Stop(string reason = "手动停止")
        {
            lock (Lock)
            {
                if (!_run) return;
                _run = false;
                _stopReason = reason;
                ReleaseQuiet();
            }
        }

        /// <summary>松开当前按住的键（不检查窗口）。只在持锁时调用。</summary>
        static void ReleaseQuiet()
        {
            try
            {
                if (!_pressed) return;
                _pressed = false;
                IntPtr h = TargetWindow();
                if (h == IntPtr.Zero) return;
                string key = Key;
                if (KeyIsMouse(key)) Server.PostMessageW(h, UpMsgFor(key), IntPtr.Zero, Server.PtLParam(0, 0));
                else
                {
                    int vk = VkOf(key);
                    Server.PostMessageW(h, WM_KEYUP_, (IntPtr)vk, (IntPtr)((1 << 16) | (1 << 30)));
                }
            }
            catch { }
        }

        static uint DownMsgFor(string key)
        {
            if (key == "rbutton") return WM_RBUTTONDOWN_;
            if (key == "mbutton") return WM_MBUTTONDOWN_;
            return WM_LBUTTONDOWN_;
        }

        static uint UpMsgFor(string key)
        {
            if (key == "rbutton") return WM_RBUTTONUP_;
            if (key == "mbutton") return WM_MBUTTONUP_;
            return WM_LBUTTONUP_;
        }

        static IntPtr TargetWindow()
        {
            int pid = _pid;
            if (pid <= 0) pid = BindPid;
            if (pid <= 0) return IntPtr.Zero;
            return Server.FindGameWindow(pid);
        }

        /// <summary>客户端坐标：优先用窗口比例换算；没设比例就用真实光标位置</summary>
        static bool ClientPoint(IntPtr h, out int cx, out int cy)
        {
            cx = cy = 0;
            Server.RECT wr;
            if (!Server.GetWindowRect(h, out wr)) return false;
            int sx, sy;
            if (Fx >= 0 && Fy >= 0)
            {
                sx = wr.Left + (int)((wr.Right - wr.Left) * Fx);
                sy = wr.Top + (int)((wr.Bottom - wr.Top) * Fy);
            }
            else
            {
                Server.POINT cur;
                if (!GetCursorPos(out cur)) return false;
                sx = cur.X; sy = cur.Y;
                if (sx < wr.Left || sx >= wr.Right || sy < wr.Top || sy >= wr.Bottom) return false;
            }
            // 不给前台游戏喂负坐标/越界坐标：直接回退到窗口中心
            if (sx < wr.Left || sx >= wr.Right || sy < wr.Top || sy >= wr.Bottom)
            {
                sx = (wr.Left + wr.Right) / 2;
                sy = (wr.Top + wr.Bottom) / 2;
            }
            var p = new Server.POINT { X = sx, Y = sy };
            if (!Server.ScreenToClient(h, ref p)) return false;
            cx = p.X; cy = p.Y;
            return true;
        }

        static void SendMouse(IntPtr h, uint msg, int cx, int cy, int wparam)
        {
            Server.PostMessageW(h, msg, (IntPtr)wparam, Server.PtLParam(cx, cy));
        }

        static void SendKey(IntPtr h, bool down)
        {
            int vk = VkOf(Key);
            if (vk == 0) return;
            // KEYUP 的 lParam 要带「之前按下」和「状态改变」两个标记，很多窗口会校验
            IntPtr lp = down ? (IntPtr)1 : (IntPtr)((1 << 16) | (1 << 30));
            Server.PostMessageW(h, down ? WM_KEYDOWN_ : WM_KEYUP_, (IntPtr)vk, lp);
        }

        /// <summary>一次完整的「按下 → 松开」，up 由调用方按 HoldMs 延迟</summary>
        static void PressDown(IntPtr h)
        {
            if (KeyIsMouse(Key))
            {
                int cx, cy;
                if (!ClientPoint(h, out cx, out cy)) return;
                // 先来一次移动：不少窗口（含 Irrlicht 这类自渲染的）只认「光标就在这儿」上的点击
                SendMouse(h, WM_MOUSEMOVE_, cx, cy, 0);
                Thread.Sleep(2);
                SendMouse(h, DownMsgFor(Key), cx, cy, 1);
                _pressX = cx; _pressY = cy;
            }
            else SendKey(h, true);
            _pressed = true;
        }

        static void PressUp(IntPtr h)
        {
            if (!_pressed) return;
            _pressed = false;
            if (KeyIsMouse(Key))
            {
                int cx = _pressX, cy = _pressY;
                if (cx < 0 || cy < 0) ClientPoint(h, out cx, out cy);
                SendMouse(h, UpMsgFor(Key), cx, cy, 0);
            }
            else SendKey(h, false);
        }

        static int NextDelay()
        {
            int baseMs = Interval;
            if (!RandomOn) return baseMs;
            // 在 base × (1 ± p%) 之间随机，最少 1ms
            double p = RandomPercent / 100.0;
            double lo = baseMs * (1 - p), hi = baseMs * (1 + p);
            if (lo < 1) lo = 1;
            if (hi < lo) hi = lo;
            return (int)Math.Round(lo + (_rnd.NextDouble() * (hi - lo)));
        }

        static readonly Random _rnd = new Random(unchecked(Environment.TickCount * 31));

        static void Loop()
        {
            IntPtr last = IntPtr.Zero;
            try
            {
                while (_run)
                {
                    IntPtr h = TargetWindow();
                    if (h == IntPtr.Zero)
                    {
                        Stop(_pid > 0 ? "游戏窗口不在了" : "没有绑定游戏窗口");
                        break;
                    }
                    if (!Server.IsWindowVisible(h) || IsIconic(h))
                    {
                        Stop("游戏窗口最小化了");
                        break;
                    }
                    if (h != last)
                    {
                        ReleaseQuiet();
                        last = h;
                    }

                    string mode = Mode;
                    DateTime cycleStart = DateTime.Now;
                    if (mode == "hold")
                    {
                        if (!_pressed)
                        {
                            PressDown(h);
                            _clicks++;
                        }
                    }
                    else if (mode == "toggle")
                    {
                        if (!_pressed)
                        {
                            PressDown(h);
                            _clicks++;
                        }
                    }
                    else
                    {
                        PressDown(h);
                        if (HoldMs > 0) Thread.Sleep(HoldMs);
                        PressUp(h);
                        _clicks++;
                    }

                    int delay = NextDelay();
                    if (mode == "hold" || mode == "toggle") delay = Math.Max(delay, 20);
                    else
                    {
                        // 「间隔」是完整周期：按下+按住+松开都算在里面。
                        // 否则设 100ms 实际会变成 100+HoldMs，速度永远比设定慢。
                        int spent = (int)(DateTime.Now - cycleStart).TotalMilliseconds;
                        delay = Math.Max(1, delay - spent);
                    }
                    // 分片睡，停下时不用等一整拍
                    DateTime until = DateTime.Now.AddMilliseconds(delay);
                    while (_run && DateTime.Now < until) Thread.Sleep(Math.Min(10, Math.Max(1, (int)(until - DateTime.Now).TotalMilliseconds)));
                }
            }
            catch (Exception ex) { Stop("异常：" + ex.Message); }
            finally { try { if (_pressed) { IntPtr h2 = TargetWindow(); if (h2 != IntPtr.Zero) PressUp(h2); } } catch { } }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetCursorPos(out Server.POINT pt);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr hWnd);

        /// <summary>当前配置 + 运行状态（前端每次 poll 这个接口）</summary>
        public static object Status()
        {
            long started = _startedAt;
            double cps = 0;
            if (_run && started > 0)
            {
                double secs = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started) / 1000.0;
                if (secs > 0.05) cps = Math.Round(_clicks / secs, 1);
            }
            int hwndExists = 0;
            try { hwndExists = TargetWindow() != IntPtr.Zero ? 1 : 0; } catch { }
            return new
            {
                ok = true,
                running = _run,
                key = Key,
                keyName = KeyName(Key),
                mode = Mode,
                intervalMs = Interval,
                random = RandomOn,
                randomPercent = RandomPercent,
                holdMs = HoldMs,
                fx = Fx,
                fy = Fy,
                pid = BindPid,
                autoRun = AutoRun,
                clicks = _clicks,
                valid = KeyAllowed(Key) && Fx >= 0 && Fy >= 0,
                windowAlive = hwndExists,
                pressed = _pressed,
                cps = cps,
                stopReason = _stopReason,
                // 可用的奶块实例，前端拿来绑定/切换
                instances = GameInstances()
            };
        }

        /// <summary>正在运行的奶块实例（多开时给用户选）</summary>
        public static List<object> GameInstances()
        {
            var list = new List<object>();
            var pids = Server.NetcraftPids();
            foreach (var pr in System.Diagnostics.Process.GetProcesses())
            {
                if (!pids.Contains(pr.Id)) continue;
                IntPtr w = Server.FindGameWindow(pr.Id);
                if (w == IntPtr.Zero) continue;
                Server.RECT wr;
                int ww = 0, wh = 0;
                if (Server.GetWindowRect(w, out wr)) { ww = wr.Right - wr.Left; wh = wr.Bottom - wr.Top; }
                string title = "";
                try { title = pr.MainWindowTitle ?? ""; } catch { }
                list.Add(new { pid = pr.Id, title = title, width = ww, height = wh, isTarget = pr.Id == (_pid > 0 ? _pid : BindPid) });
            }
            return list;
        }

        /// <summary>从游戏窗口取点：把窗口截图存成临时文件，前端在图上点一下取比例</summary>
        public static string CaptureShot()
        {
            IntPtr h = TargetWindow();
            if (h == IntPtr.Zero)
            {
                var pids = Server.NetcraftPids();
                if (pids.Count == 0) return "";
                foreach (var pid in pids)
                {
                    h = Server.FindGameWindow(pid);
                    if (h != IntPtr.Zero) break;
                }
            }
            if (h == IntPtr.Zero) return "";
            Server.RECT wr;
            using (var bmp = Server.GrabWindow(h, out wr))
            {
                if (bmp == null) return "";
                string dir = Path.Combine(Store.DataDir, "clicker");
                Directory.CreateDirectory(dir);
                string p = Path.Combine(dir, "shot.jpg");
                bmp.Save(p, System.Drawing.Imaging.ImageFormat.Jpeg);
                return p;
            }
        }

        public static string ShotPath()
        {
            return Path.Combine(Store.DataDir, "clicker", "shot.jpg");
        }

        static string DescribeTarget()
        {
            string keyName = KeyName(Key);
            string where = (Fx >= 0 && Fy >= 0) ? ("窗口 " + (Fx * 100).ToString("0.0") + "% , " + (Fy * 100).ToString("0.0") + "%") : "跟随鼠标位置";
            string speed = "每 " + Interval + "ms 一次" + (RandomOn ? "（±" + RandomPercent + "% 随机）" : "");
            return keyName + " · " + where + " · " + speed;
        }
    }


    // ==================== 桌面窗口（WebView2 官方封装）====================
    /// <summary>原生窗口承载界面；关窗最小化到托盘，双击托盘恢复</summary>
    public class NkWindow : Form
    {
        public string Url;
        Microsoft.Web.WebView2.WinForms.WebView2 _wv;

        public NkWindow(string url)
        {
            Url = url;
            Text = "奶块中枢";
            Size = new Size(1360, 880);
            MinimumSize = new Size(960, 620);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(32, 36, 44);
            try { Icon = Program.AppIcon(0); } catch { }

            _wv = new Microsoft.Web.WebView2.WinForms.WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(32, 36, 44)
            };
            Controls.Add(_wv);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            await InitWebView();
        }

        async System.Threading.Tasks.Task InitWebView()
        {
            try
            {
                string userData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NkHub", "WebView2");
                Directory.CreateDirectory(userData);

                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, userData);
                await _wv.EnsureCoreWebView2Async(env);

                // 隐藏浏览器痕迹，看起来像原生应用
                var s = _wv.CoreWebView2.Settings;
                s.AreDefaultContextMenusEnabled = false;
                s.IsStatusBarEnabled = false;
                s.IsZoomControlEnabled = false;
                s.AreDevToolsEnabled = false;

                _wv.CoreWebView2.Navigate(Url);
            }
            catch (Exception ex)
            {
                ShowFallback(ex.Message);
            }
        }

        void ShowFallback(string msg)
        {
            Controls.Clear();
            var lbl = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.FromArgb(230, 200, 140),
                Font = new Font("微软雅黑", 11f),
                Text = "界面组件加载失败：" + msg + "\n\n已回退到系统浏览器打开。"
            };
            Controls.Add(lbl);
            try { Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true }); } catch { }
        }

        public void EnsureVisible()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
            BringToFront();
        }
    }

// ==================== 物品字典刷新（v0.10.03）====================
// 数据来源：游戏本地化文件 netcraft.mo（英文名→中文名）+ 游戏进程内存里的物品 id
// 输出：<exe目录>\modules\data\items_meta.json（优先级高于 exe 内嵌字典，无需重编译）
public static class ItemRefresh
{
    /// <summary>游戏安装目录（可在 settings 里改）</summary>
    public static string GameDir = @"D:\4399奶块";

    // ---------- gettext .mo 解析 ----------
    public static Dictionary<string, string> LoadMo(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return map;
        byte[] d = File.ReadAllBytes(path);
        if (d.Length < 28 || BitConverter.ToUInt32(d, 0) != 0x950412deu) return map;
        uint nstr = BitConverter.ToUInt32(d, 8);
        uint origOff = BitConverter.ToUInt32(d, 12);
        uint transOff = BitConverter.ToUInt32(d, 16);
        for (uint i = 0; i < nstr; i++)
        {
            int oi = (int)(origOff + i * 8), ti = (int)(transOff + i * 8);
            if (oi + 8 > d.Length || ti + 8 > d.Length) break;
            uint oLen = BitConverter.ToUInt32(d, oi), oOff = BitConverter.ToUInt32(d, oi + 4);
            uint tLen = BitConverter.ToUInt32(d, ti), tOff = BitConverter.ToUInt32(d, ti + 4);
            if (oOff + oLen > d.Length || tOff + tLen > d.Length) continue;
            string k = Encoding.UTF8.GetString(d, (int)oOff, (int)oLen);
            string v = Encoding.UTF8.GetString(d, (int)tOff, (int)tLen);
            if (k.Length > 0 && v.Length > 0 && !map.ContainsKey(k)) map[k] = v;
        }
        return map;
    }

    /// <summary>把 ore_zoisite 变成 "Ore Zoisite"（无中文名时的兜底显示）</summary>
    public static string PrettyName(string shortName)
    {
        if (string.IsNullOrEmpty(shortName)) return "";
        var sb = new StringBuilder();
        bool up = true;
        foreach (char c in shortName)
        {
            if (c == '_')
            {
                if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
                up = true;
                continue;
            }
            if (up && c >= 'a' && c <= 'z') { sb.Append((char)(c - 32)); up = false; }
            else { sb.Append(c); up = false; }
        }
        return sb.ToString().Trim();
    }

    /// <summary>归一化：只留字母数字并转小写，用于匹配 id 与英文名</summary>
    static string Norm(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.ToLowerInvariant())
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
        return sb.ToString();
    }

    // ---------- 进程内存扫描 ----------
    const uint PROCESS_VM_READ = 0x0010, PROCESS_QUERY_INFORMATION = 0x0400;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI mbi, IntPtr len);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    struct MBI
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    /// <summary>扫描游戏进程内存，收集所有物品 id</summary>
    public static HashSet<string> ScanIds(Action<string> log)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var rx = new Regex(@"(?:default|weaponry|farming|stairs|doors):[a-z0-9_]{2,48}", RegexOptions.Compiled);
        string[] names = { "netcraft", "netcraft2", "netcraft3", "netcraft_win", "NetCraft" };
        int procs = 0, regions = 0;
        foreach (string nm in names)
        {
            Process[] ps;
            try { ps = Process.GetProcessesByName(nm); } catch { continue; }
            foreach (Process p in ps)
            {
                IntPtr h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, (uint)p.Id);
                if (h == IntPtr.Zero) continue;
                procs++;
                try
                {
                    long addr = 0;
                    int mbiSize = Marshal.SizeOf(typeof(MBI));
                    byte[] buf = new byte[1024 * 1024];
                    while (addr < 0x7FFFFFFF0000L)
                    {
                        MBI mbi;
                        if (VirtualQueryEx(h, (IntPtr)addr, out mbi, (IntPtr)mbiSize) == IntPtr.Zero) break;
                        long size = (long)mbi.RegionSize;
                        if (size <= 0) break;
                        uint prot = mbi.Protect & 0xFF;
                        // 可读页：READONLY(02) / READWRITE(04) / WRITECOPY(08) / EXEC_READ(20) / EXEC_RW(40) / EXEC_WC(80)
                        bool readable = mbi.State == 0x1000 &&
                                        (mbi.Protect & 0x100) == 0 &&
                                        (prot == 0x02 || prot == 0x04 || prot == 0x08 ||
                                         prot == 0x20 || prot == 0x40 || prot == 0x80);
                        if (readable)
                        {
                            int chunk = (int)Math.Min(size, buf.Length);
                            IntPtr read;
                            if (ReadProcessMemory(h, mbi.BaseAddress, buf, (IntPtr)chunk, out read) && (long)read > 0)
                            {
                                string s = Encoding.UTF8.GetString(buf, 0, (int)read);
                                foreach (Match m in rx.Matches(s)) ids.Add(m.Value);
                            }
                        }
                        regions++;
                        addr = (long)mbi.BaseAddress + size;
                    }
                }
                catch { }
                finally { CloseHandle(h); }
            }
        }
        if (log != null) log("已扫描游戏进程 " + procs + " 个，区域 " + regions + "，id " + ids.Count);
        return ids;
    }

    // ---------- 运行时就地解析（不扫内存）----------
    static Dictionary<string, string> _moIdx;
    static readonly object _moLock = new object();
    static readonly Dictionary<string, string> _resolveCache =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>自动找游戏目录下的 netcraft.mo</summary>
    public static string MoPath()
    {
        var cands = new List<string>();
        cands.Add(GameDir);
        try
        {
            // 从运行中的游戏进程反推安装目录
            foreach (string nm in new[] { "netcraft", "netcraft2", "netcraft3" })
            {
                Process[] ps;
                try { ps = Process.GetProcessesByName(nm); } catch { continue; }
                foreach (Process p in ps)
                {
                    try
                    {
                        string f = p.MainModule.FileName;
                        if (!string.IsNullOrEmpty(f)) cands.Add(Path.GetDirectoryName(f));
                    }
                    catch { }
                }
            }
        }
        catch { }
        foreach (string d0 in cands)
        {
            if (string.IsNullOrEmpty(d0)) continue;
            // 游戏 exe 在 bin\ 下，mo 在上一级的 tmp\locale\zh_CN\ ；两处都试
            foreach (string d in new[] { d0, Path.GetDirectoryName(d0) })
            {
                if (string.IsNullOrEmpty(d)) continue;
                try
                {
                    string p = Path.Combine(d, Path.Combine("tmp", Path.Combine("locale", Path.Combine("zh_CN", "netcraft.mo"))));
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
        }
        return Path.Combine(GameDir, Path.Combine("tmp", Path.Combine("locale", Path.Combine("zh_CN", "netcraft.mo"))));
    }

    static Dictionary<string, string> MoIndex()
    {
        lock (_moLock)
        {
            if (_moIdx != null) return _moIdx;
            var idx = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var mo = LoadMo(MoPath());
                foreach (var kv in mo)
                {
                    string n = Norm(kv.Key);
                    if (n.Length > 0 && !idx.ContainsKey(n)) idx[n] = kv.Value;
                }
            }
            catch { }
            _moIdx = idx;
            return idx;
        }
    }

    /// <summary>按 id 现场解析中文名；解析不到返回 null。零内存扫描。</summary>
    public static string ResolveName(string itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return null;
        string cached;
        if (_resolveCache.TryGetValue(itemId, out cached)) return cached.Length == 0 ? null : cached;
        string result = null;
        try
        {
            int c = itemId.LastIndexOf(':');
            string shortName = c >= 0 && c < itemId.Length - 1 ? itemId.Substring(c + 1) : itemId;
            string v;
            if (MoIndex().TryGetValue(Norm(shortName), out v) && !string.IsNullOrEmpty(v)) result = v;
        }
        catch { }
        _resolveCache[itemId] = result ?? "";
        return result;
    }

    /// <summary>清空缓存（刷新字典或改游戏目录后调用）</summary>
    public static void ResetRuntimeCache()
    {
        lock (_moLock)
        {
            _moIdx = null;
            _resolveCache.Clear();
        }
    }

    // ---------- 主流程 ----------
    /// <summary>重建字典，返回可读的结果摘要</summary>
    /// <param name="full">true=扫游戏内存枚举全部 id（慢，需游戏运行）；false=只按现有 id 重读 .mo 刷新名字（快，不扫内存）</param>
    public static string Run(bool full, Action<string> log)
    {
        var sb = new StringBuilder();
        if (log == null) log = delegate { };

        string mo = Path.Combine(GameDir, Path.Combine("tmp", Path.Combine("locale", Path.Combine("zh_CN", "netcraft.mo"))));
        var moMap = LoadMo(mo);
        if (moMap.Count == 0)
        {
            return "找不到或解析失败：\n" + mo + "\n\n请确认游戏装在 " + GameDir + "，或在设置里改「游戏目录」。";
        }
        log("本地化条目 " + moMap.Count);
        sb.AppendLine("本地化条目：" + moMap.Count);

        var moIdx = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in moMap)
        {
            string n = Norm(kv.Key);
            if (n.Length > 0 && !moIdx.ContainsKey(n)) moIdx[n] = kv.Value;
        }

        HashSet<string> ids;
        if (full)
        {
            ids = ScanIds(log);
            sb.AppendLine("游戏内存物品 id：" + ids.Count);
            if (ids.Count == 0)
            {
                sb.AppendLine("（游戏没运行？只能刷新已有条目的名字，无法发现新物品）");
            }
        }
        else
        {
            ids = new HashSet<string>(StringComparer.Ordinal);
            sb.AppendLine("模式：只刷新名字（不扫内存）");
        }

        // 读现有字典
        var meta = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        string cur = Store.ReadStaticText("items_meta.json");
        if (!string.IsNullOrEmpty(cur))
        {
            try
            {
                var d = Store.Ser.Deserialize<Dictionary<string, Dictionary<string, string>>>(cur);
                if (d != null) meta = d;
            }
            catch { }
        }
        sb.AppendLine("现有字典：" + meta.Count);
        int before = meta.Count;

        // 合并
        int added = 0, corrected = 0;
        var work = ids.Count > 0 ? ids : new HashSet<string>(meta.Keys);
        foreach (string iid in work)
        {
            int ci = iid.LastIndexOf(':');
            if (ci <= 0 || ci >= iid.Length - 1) continue;
            string shortName = iid.Substring(ci + 1);
            string name;
            bool zh = moIdx.TryGetValue(Norm(shortName), out name);
            if (!zh) name = PrettyName(shortName);   // 没中文名就用英文派生名
            bool hasIcon = false;
            try { hasIcon = Program.PackGet("icons/" + shortName + ".png") != null; } catch { }
            if (meta.ContainsKey(iid))
            {
                if (!zh) continue;                    // 没中文名就不要覆盖已有名字
                string old;
                if (meta[iid].TryGetValue("name", out old) && old != name) { meta[iid]["name"] = name; corrected++; }
                if (!meta[iid].ContainsKey("icon")) meta[iid]["icon"] = shortName + ".png";
            }
            else
            {
                if (!zh && !hasIcon) continue;        // 既没中文名也没图标 → 不进字典
                var v = new Dictionary<string, string>();
                v["name"] = name;
                v["icon"] = shortName + ".png";
                meta[iid] = v;
                added++;
            }
        }

        // 手工映射（少数 id 与图标/名字不对应的物品）
        int manual = 0;
        try
        {
            string mtxt = Store.ReadStaticText("items_manual.json");
            if (!string.IsNullOrEmpty(mtxt))
            {
                var mm = Store.Ser.Deserialize<Dictionary<string, Dictionary<string, string>>>(mtxt);
                if (mm != null)
                {
                    foreach (var kv in mm)
                    {
                        if (kv.Value == null) continue;
                        Dictionary<string, string> cur2;
                        if (meta.TryGetValue(kv.Key, out cur2))
                        {
                            string nv; if (kv.Value.TryGetValue("name", out nv)) cur2["name"] = nv;
                            string iv; if (kv.Value.TryGetValue("icon", out iv)) cur2["icon"] = iv;
                        }
                        else meta[kv.Key] = kv.Value;
                        manual++;
                    }
                }
            }
        }
        catch { }
        if (manual > 0) sb.AppendLine("手工映射：" + manual + " 条");

        sb.AppendLine("新增：" + added + "  纠正：" + corrected);
        sb.AppendLine("合计：" + meta.Count + "（原 " + before + "）");

        // 写 modules\data\items_meta.json
        string dir = Program.ModulesDir();
        if (string.IsNullOrEmpty(dir))
        {
            sb.AppendLine("失败：拿不到模块目录");
            return sb.ToString();
        }
        string outDir = Path.Combine(dir, "data");
        try
        {
            Directory.CreateDirectory(outDir);
            string json = Store.Ser.Serialize(meta);
            string outPath = Path.Combine(outDir, "items_meta.json");
            File.WriteAllText(outPath, json, new UTF8Encoding(false));
            sb.AppendLine("已写入：" + outPath);
        }
        catch (Exception ex)
        {
            sb.AppendLine("写入失败：" + ex.Message);
        }

        // 重载
        ResetRuntimeCache();
        try { Store.LoadMeta(); sb.AppendLine("已重新载入"); } catch { }

        return sb.ToString();
    }
}

    /// <summary>
    /// v0.10.20：从 仓库管理中枢(v2.2/v2.5) 的 warehouse.db 自动收割名字对照表。
    /// 每次在那边开箱，它就把「宝石 id→名字 / 宝石词条 id→名字 / 物品 id→名字」写进库，
    /// 我们启动时扫一遍合并，覆盖面会随着使用自然涨到 100%。
    /// 只读它的库，不修改。
    /// </summary>
    public static class Learn
    {
        static string MapFile()
        {
            return System.IO.Path.Combine(Store.DataDir, "learned_maps.json");
        }

        public class Pack
        {
            public Dictionary<string, string> gemNames = new Dictionary<string, string>();
            public Dictionary<string, string> gemEffects = new Dictionary<string, string>();
            public Dictionary<string, string> items = new Dictionary<string, string>();
            public string updatedAt = "";
            public int harvests = 0;
        }

        public static Pack Data = new Pack();

        public static void Load()
        {
            try
            {
                string f = MapFile();
                if (!File.Exists(f)) { Data = new Pack(); }
                else
                {
                    var d = Store.Ser.Deserialize<Pack>(File.ReadAllText(f, Encoding.UTF8));
                    Data = d ?? new Pack();
                }
            }
            catch { Data = new Pack(); }
            if (Data.gemNames == null) Data.gemNames = new Dictionary<string, string>();
            if (Data.gemEffects == null) Data.gemEffects = new Dictionary<string, string>();
            if (Data.items == null) Data.items = new Dictionary<string, string>();

            // 叠加到运行期表（学习到的优先）
            Store.LearnedGemNames = Data.gemNames;
            Store.LearnedGemEffectNames = Data.gemEffects;
            foreach (var kv in Data.gemNames) Store.GemNames[kv.Key] = kv.Value;
            foreach (var kv in Data.gemEffects) Store.GemEffectNames[kv.Key] = kv.Value;
        }

        public static string Save()
        {
            try
            {
                Data.updatedAt = DateTime.Now.ToString("o");
                string f = MapFile();
                string tmp = f + ".tmp";
                File.WriteAllText(tmp, Store.Ser.Serialize(Data), new UTF8Encoding(false));
                if (File.Exists(f)) File.Delete(f);
                File.Move(tmp, f);
                return "已保存";
            }
            catch (Exception ex) { return "保存失败：" + ex.Message; }
        }

        /// <summary>找 warehouse.db：设置目录 → 常见位置</summary>
        public static string FindWarehouse()
        {
            try
            {
                var cands = new List<string>();
                string dl = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (Directory.Exists(dl))
                {
                    foreach (var d in Directory.GetDirectories(dl))
                    {
                        string nm = System.IO.Path.GetFileName(d);
                        if (nm.IndexOf("仓库", StringComparison.Ordinal) >= 0 ||
                            nm.IndexOf("box", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string p = System.IO.Path.Combine(d, "data", "warehouse.db");
                            if (File.Exists(p)) cands.Add(p);
                        }
                    }
                }
                string own = System.IO.Path.Combine(Store.DataDir, "warehouse.db");
                if (File.Exists(own)) cands.Add(own);

                if (cands.Count == 0) return "";
                cands.Sort((a, b) => File.GetLastWriteTime(b).CompareTo(File.GetLastWriteTime(a)));
                return cands[0];
            }
            catch { return ""; }
        }

        /// <summary>收割一次；返回新增条数</summary>
        public static object Harvest(string dbPath)
        {
            try
            {
                if (string.IsNullOrEmpty(dbPath)) dbPath = FindWarehouse();
                if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
                    return new { ok = false, message = "没找到 warehouse.db（在 仓库管理中枢 目录下 data\\warehouse.db）" };

                var db = new MiniSqlite(dbPath);
                var tables = db.ReadMaster();
                var tItems = tables.Find(t => t.Name == "chest_items");
                if (tItems == null) return new { ok = false, message = "库里没有 chest_items 表" };

                int newGemId = 0, newEff = 0, newItem = 0;
                int scanned = 0;
                var rows = db.WalkTable((int)tItems.RootPage);
                foreach (var r in rows)
                {
                    scanned++;
                    // 列：0 cx 1 cy 2 cz 3 slot 4 item_id 5 name 6 count 7 durable 8 attrs 9 gems ...
                    string iid = r.Str(4);
                    string iname = r.Str(5);
                    if (!string.IsNullOrEmpty(iid) && !string.IsNullOrEmpty(iname))
                    {
                        string norm = Store.NormalizeId(iid);
                        if (!Data.items.ContainsKey(norm)) { Data.items[norm] = iname; newItem++; }
                    }

                    string gj = r.Str(9);
                    if (string.IsNullOrEmpty(gj) || gj == "[]" || gj == "null") continue;
                    List<Dictionary<string, object>> arr = null;
                    try { arr = Store.Ser.Deserialize<List<Dictionary<string, object>>>(gj); }
                    catch { }
                    if (arr == null) continue;
                    foreach (var g in arr)
                    {
                        object gidO, gnO;
                        if (g.TryGetValue("gem_id", out gidO) && g.TryGetValue("name", out gnO))
                        {
                            string gid = Convert.ToString(gidO), gn = Convert.ToString(gnO);
                            if (!string.IsNullOrEmpty(gid) && !string.IsNullOrEmpty(gn) && !Data.gemNames.ContainsKey(gid))
                            { Data.gemNames[gid] = gn; newGemId++; }
                        }
                        object effO;
                        if (!g.TryGetValue("effects", out effO)) continue;
                        var effs = Store.Ser.ConvertToType<List<Dictionary<string, object>>>(effO);
                        if (effs == null) continue;
                        foreach (var e in effs)
                        {
                            object eidO, enO;
                            if (!e.TryGetValue("id", out eidO) || !e.TryGetValue("name", out enO)) continue;
                            string eid = Convert.ToString(eidO), en = Convert.ToString(enO);
                            if (!string.IsNullOrEmpty(eid) && !string.IsNullOrEmpty(en) && !Data.gemEffects.ContainsKey(eid))
                            { Data.gemEffects[eid] = en; newEff++; }
                        }
                    }
                }

                Data.harvests++;
                string sv = Save();
                Load();   // 立即生效

                return new
                {
                    ok = true,
                    db = dbPath,
                    scanned,
                    newGemId, newEff, newItem,
                    totalGemId = Data.gemNames.Count,
                    totalEff = Data.gemEffects.Count,
                    totalItem = Data.items.Count,
                    message = string.Format("收割完成：新增 宝石{0} / 词条{1} / 物品{2}；累计 宝石{3} 词条{4} 物品{5}（{6}）",
                        newGemId, newEff, newItem, Data.gemNames.Count, Data.gemEffects.Count, Data.items.Count, sv)
                };
            }
            catch (Exception ex) { return new { ok = false, message = "收割失败：" + ex.Message }; }
        }
    }

    /// <summary>
    /// v0.11.01：从 仓库管理中枢(v2.2/v2.5) 的运行内存里抽取奶块原始数据表。
    /// 原理：v2.2 用标准 UPX 加壳，运行时会解压到内存，里面有三张制表符数据表：
    ///   ① 物品表  #道具英文名 道具中文称 …
    ///   ② 词条表  id szName szDesc …
    ///   ③ 数字表  #id 名字   （66445 -> default:gemstone_level_3_2）
    /// 三表 join 得到「数字 id -> 中文名」的完整链路。
    /// 抽完写到 modules\data\，重启后生效，之后完全不需要 v2.2。
    /// </summary>
    public static class TableDump
    {
        const uint PROC_VM_READ = 0x0010, PROC_QUERY = 0x0400;

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "OpenProcess")]
        static extern IntPtr OpenProcess2(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "ReadProcessMemory")]
        static extern bool ReadProcessMemory2(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "VirtualQueryEx")]
        static extern IntPtr VirtualQueryEx2(IntPtr h, IntPtr addr, out MBI2 mbi, IntPtr len);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CloseHandle")]
        static extern bool CloseHandle2(IntPtr h);

        [StructLayout(LayoutKind.Sequential)]
        struct MBI2
        {
            public IntPtr BaseAddress, AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State, Protect, Type;
        }

        static List<KeyValuePair<int, string>> FindAll()
        {
            var list = new List<KeyValuePair<int, string>>();
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    string n = "";
                    try { n = p.ProcessName; } catch { continue; }
                    if (n.IndexOf("box_viewer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("仓库管理", StringComparison.Ordinal) >= 0)
                        list.Add(new KeyValuePair<int, string>(p.Id, n));
                }
            }
            catch { }
            // v2.2 优先：它带完整的原始数据表
            list.Sort((a, b) =>
            {
                bool a22 = a.Value.IndexOf("2.2", StringComparison.Ordinal) >= 0;
                bool b22 = b.Value.IndexOf("2.2", StringComparison.Ordinal) >= 0;
                if (a22 != b22) return a22 ? -1 : 1;
                return 0;
            });
            return list;
        }

        static int FindPid(out string pname)
        {
            pname = "";
            var names = new[] { "box_viewer_v2.5", "box_viewer_v2.2", "box_viewer_v2",
                                "仓库管理中枢 v2.2", "仓库管理中枢 v2.5" };
            foreach (var nm in names)
            {
                Process[] ps;
                try { ps = Process.GetProcessesByName(nm); } catch { continue; }
                if (ps.Length > 0) { pname = nm; return ps[0].Id; }
            }
            // 兜底：模糊匹配
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    string n = "";
                    try { n = p.ProcessName; } catch { continue; }
                    if (n.IndexOf("box_viewer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("仓库管理", StringComparison.Ordinal) >= 0)
                    { pname = n; return p.Id; }
                }
            }
            catch { }
            return 0;
        }

        static byte[] ReadProcess(int pid, out long totalBytes)
        {
            totalBytes = 0;
            IntPtr h = OpenProcess2(PROC_VM_READ | PROC_QUERY, false, (uint)pid);
            if (h == IntPtr.Zero) return null;
            var ms = new MemoryStream();
            try
            {
                long addr = 0;
                int mbiSize = Marshal.SizeOf(typeof(MBI2));
                byte[] buf = new byte[4 * 1024 * 1024];
                while (addr < 0x7FFFFFFF0000L)
                {
                    MBI2 mbi;
                    if (VirtualQueryEx2(h, (IntPtr)addr, out mbi, (IntPtr)mbiSize) == IntPtr.Zero) break;
                    long size = (long)mbi.RegionSize;
                    if (size <= 0) break;
                    uint prot = mbi.Protect & 0xFF;
                    // v0.11.1：只要有读权限就读（PAGE_NOACCESS=0x01 / 0x00 才跳过）
                    bool readable = mbi.State == 0x1000 && (mbi.Protect & 0x100) == 0 &&
                                    prot != 0x00 && prot != 0x01;
                    if (readable && size < 512L * 1024 * 1024 && ms.Length < 512L * 1024 * 1024)
                    {
                        // v0.11.1：大区域要分段读完，否则只读到开头 4MB（物品表常在大块内存里）
                        long done = 0;
                        bool any = false;
                        while (done < size)
                        {
                            int chunk = (int)Math.Min(size - done, buf.Length);
                            IntPtr read;
                            if (!ReadProcessMemory2(h, (IntPtr)((long)mbi.BaseAddress + done), buf, (IntPtr)chunk, out read)
                                || (long)read <= 0) break;
                            ms.Write(buf, 0, (int)read);
                            any = true;
                            done += (long)read;
                            if (ms.Length > 600L * 1024 * 1024) break;
                        }
                        if (any) ms.WriteByte(0);   // 区域分隔，避免跨区拼串
                    }
                    addr = (long)mbi.BaseAddress + size;
                }
            }
            catch { }
            finally { CloseHandle2(h); }
            totalBytes = ms.Length;
            return ms.ToArray();
        }

        static int IndexOf(byte[] hay, byte[] needle, int from)
        {
            if (needle.Length == 0) return -1;
            int last = hay.Length - needle.Length;
            for (int i = Math.Max(0, from); i <= last; i++)
            {
                if (hay[i] != needle[0]) continue;
                bool ok = true;
                for (int j = 1; j < needle.Length; j++)
                    if (hay[i + j] != needle[j]) { ok = false; break; }
                if (ok) return i;
            }
            return -1;
        }

        /// <summary>从 marker 开始解析一个制表符表，返回 表头 + 行</summary>
        static List<string[]> ParseTable(byte[] data, int start, int minCols, out string[] header, int maxRows = 60000)
        {
            header = null;
            var rows = new List<string[]>();
            int nl = Array.IndexOf(data, (byte)0x0A, start);
            if (nl < 0) return rows;
            header = Encoding.UTF8.GetString(data, start, nl - start).Split('\t');
            if (header.Length < minCols) return rows;
            int pos = nl + 1;
            int badStreak = 0;
            for (int k = 0; k < maxRows; k++)
            {
                int e = Array.IndexOf(data, (byte)0x0A, pos);
                if (e < 0) break;
                string line = Encoding.UTF8.GetString(data, pos, e - pos);
                pos = e + 1;
                if (line.Length == 0) { if (++badStreak > 8) break; continue; }
                var cols = line.Split('\t');
                if (cols.Length < header.Length)
                {
                    if (++badStreak > 8) break;     // 连续 8 行都不对才算表结束
                    continue;
                }
                badStreak = 0;
                rows.Add(cols);
            }
            return rows;
        }

        /// <summary>执行一次抽取并写盘</summary>
        public static object Run()
        {
            try
            {
                var cands = FindAll();
                if (cands.Count == 0)
                    return new { ok = false, message = "没有找到 仓库管理中枢(v2.2/v2.5) 在运行。先打开它（会加载游戏数据表），再来点这个按钮。" };

                string pname = "";
                long total = 0;
                byte[] blob = null;
                var tried = new List<string>();
                foreach (var c in cands)
                {
                    long t2;
                    byte[] b2 = ReadProcess(c.Key, out t2);
                    tried.Add(c.Value + "(" + (t2 / 1048576) + "MB)");
                    if (b2 == null || b2.Length == 0) continue;
                    // 快速判断：有没有物品表头
                    var probe = new byte[] { 0x23, 0xE9, 0x81, 0x93, 0xE5, 0x85, 0xB7 };
                    if (IndexOf(b2, probe, 0) >= 0) { pname = c.Value; total = t2; blob = b2; break; }
                    if (blob == null) { blob = b2; total = t2; pname = c.Value; }
                }
                if (blob == null || blob.Length == 0)
                    return new { ok = false, message = "读不到进程内存（试试用管理员身份运行奶块中枢）。已尝试：" + string.Join(", ", tried.ToArray()) };

                // ① 物品表
                var itemHdr = new byte[] { 0x23, 0xE9, 0x81, 0x93, 0xE5, 0x85, 0xB7, 0xE8, 0x8B, 0xB1, 0xE6, 0x96, 0x87, 0xE5, 0x90, 0x8D }; // "#道具英文名"
                int iItem = IndexOf(blob, itemHdr, 0);
                string[] itemHeader = null;
                var itemRows = new List<string[]>();
                if (iItem >= 0) itemRows = ParseTable(blob, iItem, 3, out itemHeader);

                // ② 词条表
                var buffHdr = Encoding.UTF8.GetBytes("id\tszName\tszDesc");
                int iBuff = IndexOf(blob, buffHdr, 0);
                string[] buffHeader = null;
                var buffRows = new List<string[]>();
                if (iBuff >= 0) buffRows = ParseTable(blob, iBuff, 3, out buffHeader, 2000);

                // ③ 数字表
                var numHdr = Encoding.UTF8.GetBytes("#id\t");
                int iNum = IndexOf(blob, numHdr, 0);
                string[] numHeader = null;
                var numRows = new List<string[]>();
                if (iNum >= 0) numRows = ParseTable(blob, iNum, 2, out numHeader, 100000);

                if (itemRows.Count == 0 && buffRows.Count == 0 && numRows.Count == 0)
                    return new { ok = false, message = "没找到数据表（v2.2 界面出来、能显示箱子后再试）。已尝试：" + string.Join(", ", tried.ToArray()) };

                // 物品表：英文 id -> 中文名
                var itemCn = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = 1; i < itemRows.Count; i++)   // 第0行是表头本身（marker 之前已解析）
                    if (itemRows[i].Length >= 2 && itemRows[i][0].Length > 0)
                        itemCn[itemRows[i][0]] = itemRows[i][1];

                // 词条表：
                var eff = new Dictionary<string, string>(StringComparer.Ordinal);
                if (buffHeader != null)
                {
                    int ni = Array.IndexOf(buffHeader, "id"), nn = Array.IndexOf(buffHeader, "szName");
                    if (ni >= 0 && nn >= 0)
                        foreach (var r in buffRows)
                            if (r.Length > Math.Max(ni, nn) && r[ni].Length > 0 && r[ni][0] >= '0' && r[ni][0] <= '9')
                                eff[r[ni]] = r[nn];
                }

                // 数字表 -> 中文名
                var numCn = new Dictionary<string, string>(StringComparer.Ordinal);
                var gems = new Dictionary<string, string>(StringComparer.Ordinal);
                if (numHeader != null)
                {
                    foreach (var r in numRows)
                    {
                        if (r.Length < 2) continue;
                        string num = r[0].Trim(), iid = r[1].Trim();
                        if (num.Length == 0 || !char.IsDigit(num[0])) continue;
                        string cn;
                        if (!itemCn.TryGetValue(iid, out cn) || string.IsNullOrEmpty(cn)) continue;
                        numCn[num] = cn;
                        if (iid.IndexOf("gemstone", StringComparison.OrdinalIgnoreCase) >= 0) gems[num] = cn;
                    }
                }

                // 写盘：modules\data（优先于内嵌，不用重新打包）
                string modDir = Program.ModulesDir();
                if (string.IsNullOrEmpty(modDir))
                {
                    modDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                          "NkHub", "modules");
                }
                string dd = Path.Combine(modDir, "data");
                Directory.CreateDirectory(dd);
                var utf = new UTF8Encoding(false);
                File.WriteAllText(Path.Combine(dd, "gem_effect_names.json"), Store.Ser.Serialize(eff), utf);
                File.WriteAllText(Path.Combine(dd, "gem_names.json"), Store.Ser.Serialize(gems), utf);
                File.WriteAllText(Path.Combine(dd, "num_names.json"), Store.Ser.Serialize(numCn), utf);

                // 物品字典补充
                int added = 0;
                try
                {
                    var meta = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                    string cur = Store.ReadStaticText("items_meta.json");
                    if (!string.IsNullOrEmpty(cur))
                    {
                        var d0 = Store.Ser.Deserialize<Dictionary<string, Dictionary<string, string>>>(cur);
                        if (d0 != null) meta = d0;
                    }
                    foreach (var kv in itemCn)
                    {
                        if (kv.Key.IndexOf(':') < 0 || string.IsNullOrEmpty(kv.Value)) continue;
                        if (!meta.ContainsKey(kv.Key))
                        {
                            string shortName = kv.Key.Substring(kv.Key.IndexOf(':') + 1);
                            meta[kv.Key] = new Dictionary<string, string> { { "name", kv.Value }, { "icon", shortName + ".png" } };
                            added++;
                        }
                    }
                    if (added > 0)
                        File.WriteAllText(Path.Combine(dd, "items_meta.json"), Store.Ser.Serialize(meta), utf);
                }
                catch { }

                // 立即生效
                try { Store.LoadGemNameMaps(); Store.LoadMeta(); } catch { }

                return new
                {
                    ok = true,
                    process = pname,
                    memMB = (int)(total / 1048576),
                    items = itemCn.Count,
                    effects = eff.Count,
                    gems = gems.Count,
                    numbers = numCn.Count,
                    addedItems = added,
                    dir = dd,
                    message = string.Format(
                        "抽取完成：物品 {0} / 词条 {1} / 宝石 {2} / 数字映射 {3}（新增物品 {4}）。已写入 modules\\data，重启后长期生效。",
                        itemCn.Count, eff.Count, gems.Count, numCn.Count, added)
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = "抽取失败：" + ex.Message };
            }
        }
    }

    static class Program
    {
        /// <summary>v3.45：可选「模块目录」。放在 exe 旁边（或指定位置），可覆盖内嵌资源，改界面/物品库不用重新打包。</summary>
        internal static string ModulesDir()
        {
            try
            {
                // 1) exe 同级的 modules\  2) %APPDATA%\NkHub\modules\
                string a = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "modules");
                if (Directory.Exists(a)) return a;
                string b = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                        "NkHub", "modules");
                if (Directory.Exists(b)) return b;
            }
            catch { }
            return "";
        }

        internal static string ModulesFile(string rel)
        {
            string dir = ModulesDir();
            if (dir.Length == 0) return null;
            try
            {
                string p = Path.Combine(dir, rel.Replace('/', '\\'));
                return File.Exists(p) ? p : null;
            }
            catch { return null; }
        }

        // ===== 单文件支持：内嵌程序集按需加载 =====
        static Assembly ResolveEmbeddedAsm(object sender, ResolveEventArgs e)
        {
            try
            {
                string want = new AssemblyName(e.Name).Name;
                var asm = Assembly.GetExecutingAssembly();
                foreach (var rn in asm.GetManifestResourceNames())
                {
                    if (!rn.EndsWith("." + want + ".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var st = asm.GetManifestResourceStream(rn))
                    {
                        if (st == null) continue;
                        var buf = new byte[st.Length];
                        st.Read(buf, 0, buf.Length);
                        return Assembly.Load(buf);
                    }
                }
            }
            catch { }
            return null;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string path);

        /// <summary>
        /// 把内嵌的 WebView2Loader.dll 释放到 %LOCALAPPDATA%\NkHub\runtime 并预加载。
        /// 预加载后进程内已有该模块，WebView2 的 P/Invoke 会直接复用它，
        /// 所以 exe 目录旁边不需要任何 DLL。
        /// </summary>
        static void ExtractNativeLoader()
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "NkHub", "runtime");
                Directory.CreateDirectory(dir);
                string target = Path.Combine(dir, "WebView2Loader.dll");
                var asm = Assembly.GetExecutingAssembly();
                string resName = null;
                foreach (var rn in asm.GetManifestResourceNames())
                    if (rn.EndsWith(".WebView2Loader.dll", StringComparison.OrdinalIgnoreCase)) { resName = rn; break; }
                if (resName == null) return;

                if (!File.Exists(target))
                {
                    using (var st = asm.GetManifestResourceStream(resName))
                    {
                        if (st == null) return;
                        var buf = new byte[st.Length];
                        st.Read(buf, 0, buf.Length);
                        File.WriteAllBytes(target, buf);
                    }
                }

                // 关键：先按完整路径加载，之后 WebView2 的 P/Invoke("WebView2Loader.dll") 会命中已加载模块
                try { LoadLibraryW(target); } catch { }
            }
            catch { }
        }
        // ===== 静态资源内存包（图标 + 元数据 json）=====
        /// <summary>文件名 -> 字节。全部在内存，不落盘。</summary>
        internal static readonly Dictionary<string, byte[]> PackFiles =
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 把内嵌的资源包全部读进内存。
        /// icons\*.png 供 /api/icon 直接从内存返回；
        /// 根级 *.json（items_meta 等静态元数据）供 Store 从内存解析。
        /// 用户数据（accounts/chests/users）不在这里，走 %APPDATA%。
        /// </summary>
        /// <summary>
        /// 把内嵌资源包里的「静态资源」读进内存，不落盘：
        ///   icons/*.png        -> PackFiles["icons/xxx.png"]，供 /api/icon 直接返回
        ///   items_meta.json 等 -> PackFiles["items_meta.json"]，供 Store 解析
        /// 用户数据（chests/captured/users）只缓存到 PendingUserFiles，
        /// 等 Store.Init 设好 %APPDATA% 路径后再落盘。
        /// </summary>
        static void LoadStaticPack()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string resName = null;
                foreach (var rn in asm.GetManifestResourceNames())
                    if (rn.EndsWith(".data.zip", StringComparison.OrdinalIgnoreCase)) { resName = rn; break; }
                if (resName == null) return;

                // 内嵌资源加密：NkHub.data.zip 为 AES 密文，先解密成内存流再交给 ZipArchive
                byte[] zipBytes = PackCrypto.ReadResource(resName);
                if (zipBytes == null || zipBytes.Length == 0) return;

                using (var ms0 = new MemoryStream(zipBytes))
                using (var zf = new System.IO.Compression.ZipArchive(ms0, System.IO.Compression.ZipArchiveMode.Read))
                {
                        foreach (var ze in zf.Entries)
                        {
                            if (string.IsNullOrEmpty(ze.Name)) continue;
                            string rel = ze.FullName.Replace('\\', '/');
                            if (rel.StartsWith("data/")) rel = rel.Substring(5);
                            string key = Path.GetFileName(rel);

                            bool isIcon = rel.StartsWith("icons/");
                            bool isStaticMeta = (rel.IndexOf('/') < 0) &&
                                (key == "items_meta.json" || key == "items_manual.json" || key == "gem_effects.json" ||
                                 key == "enchant_map.json" || key == "gem_names.json" || key == "gem_effect_names.json" || key == "equip_meta.json" ||
                                 key == "items_extra.json" || key == "items_seen.json" || key == "elf_suits.json" || key == "enchant_desc.json" || key == "gem_inlay.json" ||
                                 key == "enchant_num.json" || key == "legendary.json" || key == "summon.json" || key == "jobbase.json" ||
                                 key == "catalog_rules.json" || key == "items_zh.json");
                            bool isUserData = (rel.IndexOf('/') < 0) && !isStaticMeta &&
                                              key.EndsWith(".json") && key != "accounts.json";
                            bool isUsersDir = rel.StartsWith("users/");

                            if (isIcon || isStaticMeta)
                            {
                                try
                                {
                                    using (var es = ze.Open())
                                    using (var ms = new MemoryStream())
                                    {
                                        es.CopyTo(ms);
                                        PackFiles[isIcon ? ("icons/" + key) : key] = ms.ToArray();
                                    }
                                }
                                catch { }
                            }
                            else if (isUserData || isUsersDir)
                            {
                                try
                                {
                                    using (var es = ze.Open())
                                    using (var ms = new MemoryStream())
                                    {
                                        es.CopyTo(ms);
                                        PendingUserFiles[rel] = ms.ToArray();
                                    }
                                }
                                catch { }
                            }
                        }
                }
            }
            catch { }
        }

        /// <summary>
        /// v3.34 一次性迁移：把「本地登录」时期的 users\&lt;id&gt;\accounts.json 搬到 data\accounts.json。
        /// 只在根文件不存在时执行，挑账号最多的那个用户目录；旧目录原样保留（可回退）。
        /// </summary>
        internal static string MigrateLegacyAccounts()
        {
            try
            {
                string root = Path.Combine(Store.DataDir, "accounts.json");
                if (File.Exists(root)) return "";
                string usersDir = Path.Combine(Store.DataDir, "users");
                if (!Directory.Exists(usersDir)) return "";

                string best = null;
                int bestCount = -1;
                foreach (string dir in Directory.GetDirectories(usersDir))
                {
                    if (Path.GetFileName(dir).StartsWith("_")) continue;   // users\_trash 是注销备份
                    string f = Path.Combine(dir, "accounts.json");
                    if (!File.Exists(f)) continue;
                    int n = 0;
                    try
                    {
                        var d = Store.Ser.Deserialize<Dictionary<string, object>>(
                            File.ReadAllText(f, Encoding.UTF8));
                        object arr;
                        if (d != null && d.TryGetValue("accounts", out arr))
                        {
                            var list = Store.Ser.ConvertToType<List<Account>>(arr);
                            if (list != null) n = list.Count;
                        }
                    }
                    catch { }
                    if (n > bestCount) { bestCount = n; best = f; }
                }
                if (best == null) return "";

                File.Copy(best, root, false);
                try
                {
                    File.AppendAllText(Path.Combine(Store.DataDir, "startup.log"),
                        "[" + DateTime.Now.ToString("HH:mm:ss") + "] 账号迁移: " +
                        best + " -> accounts.json（" + bestCount + " 个）\n");
                }
                catch { }
                return best;
            }
            catch { return ""; }
        }

        /// <summary>待落盘的用户数据（rel -> 字节），Store.Init 之后统一写出</summary>
        internal static readonly Dictionary<string, byte[]> PendingUserFiles =
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 把缓存的用户数据写到 Store.DataDir（%APPDATA%\NkHub\data）。
        /// 已存在的文件绝不覆盖，保证用户数据安全。
        /// </summary>
        internal static void FlushUserFiles()
        {
            try
            {
                if (PendingUserFiles.Count == 0) return;
                foreach (var kv in PendingUserFiles)
                {
                    try
                    {
                        string dst = Path.Combine(Store.DataDir, kv.Key.Replace('/', '\\'));
                        if (File.Exists(dst)) continue;
                        string dir = Path.GetDirectoryName(dst);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllBytes(dst, kv.Value);
                    }
                    catch { }
                }
                PendingUserFiles.Clear();
            }
            catch { }
        }

        internal static byte[] PackGet(string key)
        {
            byte[] v;
            return PackFiles.TryGetValue(key, out v) ? v : null;
        }

        [STAThread]
        static void Main(string[] args)
        {
            // 先注册程序集解析器，再释放原生 DLL，最后交给真正的入口
            AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAsm;
            ExtractNativeLoader();
            LoadStaticPack();   // 静态资源读进内存，不落盘
            RealMain(args);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void RealMain(string[] args)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string crashLog = Path.Combine(Store.DataDir, "startup.log");
            try
            {
                File.WriteAllText(crashLog, "[" + DateTime.Now.ToString("HH:mm:ss") + "] 启动\n");

                // 捕获所有未处理异常（含后台线程），崩溃前写日志
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    try
                    {
                        File.AppendAllText(crashLog,
                            "[" + DateTime.Now.ToString("HH:mm:ss") + "] 未处理异常: " +
                            (e.ExceptionObject as Exception) + "\n");
                    }
                    catch { }
                };
                Application.ThreadException += (s, e) =>
                {
                    try
                    {
                        File.AppendAllText(crashLog,
                            "[" + DateTime.Now.ToString("HH:mm:ss") + "] UI异常: " + e.Exception + "\n");
                    }
                    catch { }
                };
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

                if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
                {
                    SelfTest.Run();
                    return;
                }
                // v0.10.05：两种刷新
                //   --refresh-names  只按现有 id 重读 .mo 刷新名字（快，不扫内存）
                //   --refresh-items  完整重建（扫游戏内存枚举全部 id，需游戏运行）
                bool doNames = args.Any(a => a.Equals("--refresh-names", StringComparison.OrdinalIgnoreCase));
                bool doFull = args.Any(a => a.Equals("--refresh-items", StringComparison.OrdinalIgnoreCase));
                if (doNames || doFull)
                {
                    string gdir = null;
                    for (int i = 0; i < args.Length - 1; i++)
                        if (args[i].Equals("--game-dir", StringComparison.OrdinalIgnoreCase)) gdir = args[i + 1];
                    if (!string.IsNullOrEmpty(gdir)) ItemRefresh.GameDir = gdir;
                    string summary;
                    try { summary = ItemRefresh.Run(doFull, delegate (string m) { }); }
                    catch (Exception ex) { summary = "失败：" + ex.Message; }
                    try { File.WriteAllText(Path.Combine(Store.DataDir, "refresh-items.log"), summary, new UTF8Encoding(false)); } catch { }
                    try { Console.WriteLine(summary); } catch { }
                    return;
                }

                Store.Init(baseDir);
            try { Modules.Init(); } catch { }
                // v0.10.20：启动时静默收割一次字典（找到 warehouse.db 才做）
                try
                {
                    string wdb = Learn.FindWarehouse();
                    if (!string.IsNullOrEmpty(wdb))
                    {
                        var r = Learn.Harvest(wdb);
                        AppLog(crashLog, "字典收割: " + (r != null ? r.ToString() : ""));
                    }
                }
                catch { }
                Capture.InitStorage(baseDir);
                Store.LoadChat(Store.ChatDir);
                AppLog(crashLog, "数据载入完成");

                RunServer(baseDir, crashLog);
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(crashLog, "[" + DateTime.Now.ToString("HH:mm:ss") + "] 崩溃: " + ex + "\n"); } catch { }
                try
                {
                    MessageBox.Show("启动失败：\n\n" + ex.Message + "\n\n详情见\n" + crashLog,
                        "奶块中枢", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            }
        }

        static void AppLog(string path, string msg)
        {
            try { File.AppendAllText(path, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + "\n"); } catch { }
        }

        /// <summary>取 exe 自身内嵌的图标（用于窗口标题栏与托盘）</summary>
        internal static Icon AppIcon(int size)
        {
            try
            {
                var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null)
                {
                    if (size > 0)
                    {
                        try { return new Icon(ico, new Size(size, size)); } catch { }
                    }
                    return ico;
                }
            }
            catch { }
            return SystemIcons.Application;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void RunServer(string baseDir, string crashLog)
        {
            for (int i = 0; i < 40; i++)
            {
                int p = 18800 + i;
                try
                {
                    var srv = new Server(baseDir, p);
                    srv.Start();
                    // v3.47：开软件即抓包（管理员权限下才成功，失败静默）
                    try { Capture.AutoStart(); } catch { }
                    string url = "http://127.0.0.1:" + p + "/";

                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);

                    var win = new NkWindow(url);
                    var tray = new NotifyIcon
                    {
                        Icon = AppIcon(16),
                        Text = "奶块中枢  ·  " + url,
                        Visible = true
                    };
                    var menu = new ContextMenuStrip();
                    menu.Items.Add("打开界面", null, (s, e) => win.EnsureVisible());
                    menu.Items.Add("停止采集", null, (s, e) => Capture.Stop());
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add("退出", null, (s, e) => Capture.ExitApp());
                    tray.ContextMenuStrip = menu;
                    tray.DoubleClick += (s, e) => win.EnsureVisible();

                    // 关窗口行为：由设置里的「最小化到托盘」决定
                    bool showedHint = false;
                    win.FormClosing += (s, e) =>
                    {
                        if (Capture.ExitRequested) return;

                        // 设置成「直接退出」时，真的退出程序
                        if (!Capture.MinimizeToTray)
                        {
                            e.Cancel = true;              // 先拦下，走统一的退出流程
                            Capture.ExitApp();
                            return;
                        }

                        e.Cancel = true;
                        win.Hide();
                        if (!showedHint)
                        {
                            showedHint = true;
                            try { tray.ShowBalloonTip(2000, "奶块中枢", "已最小化到托盘，双击图标可重新打开", ToolTipIcon.Info); }
                            catch { }
                        }
                    };

                    // 供设置面板调用
                    Capture.MainWindow = win;

                    var saver = new System.Windows.Forms.Timer { Interval = 5000 };
                    saver.Tick += (s2, e2) => Capture.Save();
                    saver.Start();

                    Application.Run(win);
                    Capture.Save(true);
                    Capture.Stop();
                    tray.Visible = false;
                    tray.Dispose();
                    return;

                }
                catch (HttpListenerException)
                {
                    // 端口占用，试下一个
                }
                catch (Exception)
                {
                    // 其他异常也尝试下一端口
                }
            }
            System.Windows.Forms.MessageBox.Show("无法启动本地服务（端口 18800-18840 都被占用）");
        }
    }
}
