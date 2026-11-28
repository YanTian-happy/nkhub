// NkHub · 41-store-lore.cs（2026-11-29 从 40-store.cs 拆出，逻辑未改）
﻿// NkHub · 数据仓库 Store（JSON 落盘 / 账号 / 货架 / 村庄 / 世界号 / 背包）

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
    public static partial class Store
{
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
}
}
