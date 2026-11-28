// NkHub · 42-store-numeric.cs（2026-11-29 从 40-store.cs 拆出，逻辑未改）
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
            catch { Diag.Swallowed++; }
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
                catch { Diag.Swallowed++; }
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
                catch { Diag.Swallowed++; }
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

        /// <summary>读静态 json：优先内嵌内存包，其次 %APPDATA% 磁盘（用户覆盖用）</summary>
        internal static string ReadStaticText(string fileName)
        {
            // v3.45：modules\data\<file> 优先于内嵌（补物品库不用重新打包）
            try
            {
                string ext = Program.ModulesFile("data/" + fileName);
                if (ext != null) return File.ReadAllText(ext, Encoding.UTF8);
            }
            catch { Diag.Swallowed++; }
            byte[] b = Program.PackGet(fileName);
            if (b != null && b.Length > 0) return Encoding.UTF8.GetString(b);
            try
            {
                string p = Path.Combine(DataDir, fileName);
                if (File.Exists(p)) return File.ReadAllText(p, Encoding.UTF8);
            }
            catch { Diag.Swallowed++; }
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
                catch { Diag.Swallowed++; }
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
            catch { Diag.Swallowed++; }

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
            catch { Diag.Swallowed++; }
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
            catch { Diag.Swallowed++; }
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
            if (Program.PackHas("icons/" + fileName)) return true;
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
            if (!File.Exists(p) && !File.Exists(p + ".bak")) return;
            var d = ReadJsonSafe<Dictionary<string, object>>(p);
            if (d == null) return;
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
}
}
