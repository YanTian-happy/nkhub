// NkHub · 数据仓库 Store（JSON 落盘 / 账号 / 货架 / 村庄 / 世界号 / 背包）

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
    // ==================== 数据仓库 ====================
    public static class Store
    {
        public static List<Account> Accounts = new List<Account>();
        public static List<Chest> Chests = new List<Chest>();
        public static List<ChestItem> Items = new List<ChestItem>();
        // v0.18.0：货架单独存 shelves.json，绝不混进箱子列表
        public static List<ShelfRec> Shelves = new List<ShelfRec>();
        public static readonly object ShelfLock = new object();
        // v0.20.1：世界 ID → 游戏内显示世界号 对照（worldmap.json）
        public static List<WorldNoRec> WorldNos = new List<WorldNoRec>();
        // v0.21：候选世界名表（内嵌 world_names.json），只读；推测用，登记值优先
        public static Dictionary<int, WorldNameRec> WorldNames = new Dictionary<int, WorldNameRec>();
        // v0.21.20：标记「不自动存」的物品 id
        public static HashSet<string> NoAuto = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static readonly object WorldNoLock = new object();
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

        // ==================== 落盘可靠性（v0.23.00）====================
        // 原来是「写 tmp → 删原文件 → Move」，删和 Move 之间进程挂掉就整份没了。
        // 现在统一走 File.Replace：先写 tmp，再原子替换并留一代 .bak；
        // 再配合 ReadJsonSafe：主文件坏了自动退回 .bak，把坏文件隔离到 quarantine\。
        internal static void AtomicWrite(string path, string text)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (!File.Exists(path))
            {
                File.Move(tmp, path);
                return;
            }
            try
            {
                File.Replace(tmp, path, path + ".bak");
            }
            catch
            {
                // 少数网络盘 / 杀软会拒绝 Replace：退化成「复制覆盖」，至少不先删原文件
                try { File.Copy(path, path + ".bak", true); } catch { Diag.Swallowed++; }
                File.Copy(tmp, path, true);
                try { File.Delete(tmp); } catch { Diag.Swallowed++; }
            }
        }

        internal static void DiagLog(string msg)
        {
            try
            {
                if (string.IsNullOrEmpty(DataDir)) return;
                string p = Path.Combine(DataDir, "startup.log");
                if (File.Exists(p) && new FileInfo(p).Length > 2 * 1024 * 1024)
                {
                    try { File.Delete(p); } catch { Diag.Swallowed++; }
                }
                File.AppendAllText(p, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + "\n",
                    new UTF8Encoding(false));
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>坏文件挪进 quarantine\，不直接删（用户还能自己捞回来）</summary>
        static void QuarantineBad(string path)
        {
            try
            {
                if (!File.Exists(path) || string.IsNullOrEmpty(DataDir)) return;
                string q = Path.Combine(DataDir, "quarantine");
                Directory.CreateDirectory(q);
                string dst = Path.Combine(q,
                    Path.GetFileName(path) + "." + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".bad");
                File.Move(path, dst);
                DiagLog("文件损坏已隔离：" + dst);
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>读 JSON：坏则隔离并回退 .bak；都没有返回 null（调用方按空数据处理）</summary>
        internal static T ReadJsonSafe<T>(string path) where T : class
        {
            string text = null;
            try { if (File.Exists(path)) text = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception ex) { DiagLog("读取失败 " + Path.GetFileName(path) + "：" + ex.Message); }

            if (!string.IsNullOrEmpty(text))
            {
                try
                {
                    var v = Ser.Deserialize<T>(text);
                    if (v != null) return v;
                }
                catch (Exception ex)
                {
                    DiagLog("解析失败 " + Path.GetFileName(path) + "：" + ex.Message);
                }
                QuarantineBad(path);
            }

            try
            {
                string bak = path + ".bak";
                if (File.Exists(bak))
                {
                    var v = Ser.Deserialize<T>(File.ReadAllText(bak, Encoding.UTF8));
                    if (v != null)
                    {
                        DiagLog("已从备份恢复 " + Path.GetFileName(path));
                        return v;
                    }
                }
            }
            catch (Exception ex) { DiagLog("备份也读不了 " + Path.GetFileName(path) + "：" + ex.Message); }

            return null;
        }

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
            LoadShelves();      // v0.18.0
            LoadWorldNos();     // v0.20.1
            LoadWorldNames();   // v0.21：候选世界名表（推测用，不改用户登记）
            LoadNoAuto();       // v0.21.20：不自动存的物品清单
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
            catch { Diag.Swallowed++; }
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
                    catch { Diag.Swallowed++; }
                }
                // 落盘前加密密码字段（内存中保持明文以便显示/复制）
                var toWrite = Accounts.Select(a => new Account {
                    group = a.group, name = a.name, account = a.account,
                    password = Enc(a.password), secondPwd = Enc(a.secondPwd),
                    roleName = a.roleName, job = a.job, level = a.level,
                    mount = a.mount, progress = a.progress, farmSpot = a.farmSpot,
                    focus = a.focus, daily = a.daily, t5 = a.t5, t6 = a.t6,
                    t7 = a.t7, t8 = a.t8, note = a.note
                }).ToList();
                AtomicWrite(path, Ser.Serialize(new { source = src, accounts = toWrite }));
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
            var d = ReadJsonSafe<Dictionary<string, object>>(p);
            if (d == null) return;
            try
            {
                object arr;
                if (d.TryGetValue("chests", out arr))
                    Chests = Ser.ConvertToType<List<Chest>>(arr) ?? new List<Chest>();
                if (d.TryGetValue("items", out arr))
                    Items = Ser.ConvertToType<List<ChestItem>>(arr) ?? new List<ChestItem>();
                LearnDurability();
                CleanStaleGemDetails();
            }
            catch (Exception ex)
            {
                DiagLog("箱子数据转换失败：" + ex.Message);
                Chests = new List<Chest>();
                Items = new List<ChestItem>();
            }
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
            catch { Diag.Swallowed++; }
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
                // v0.23.00：诊断包只留最近 3 个（一个 10MB+，以前从来不删）
                try
                {
                    var old = Directory.GetFiles(dir, "nkhub-diag-*.zip")
                                       .OrderByDescending(f => f).Skip(3).ToList();
                    foreach (var f in old) { try { File.Delete(f); } catch { Diag.Swallowed++; } }
                }
                catch { Diag.Swallowed++; }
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
                    catch { Diag.Swallowed++; }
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
                    catch { Diag.Swallowed++; }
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
                    catch { Diag.Swallowed++; }
                    ZipAddText(zip, "info.txt", sb.ToString());
                }
                try { Process.Start("explorer.exe", "/select,\"" + zipPath + "\""); } catch { Diag.Swallowed++; }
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
            catch { Diag.Swallowed++; }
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
            catch { Diag.Swallowed++; }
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
                AtomicWrite(p, json);
                return "已保存";
            }
            catch (Exception ex) { return "保存失败：" + ex.Message; }
        }

        // ==================== v0.18.0：货架 + 村庄表 ====================

        public static void LoadShelves()
        {
            try
            {
                string p = Path.Combine(DataDir, "shelves.json");
                var d = ReadJsonSafe<Dictionary<string, object>>(p);
                object arr;
                if (d == null || !d.TryGetValue("shelves", out arr) || arr == null) return;
                // v0.20：老版本 shelves.json 里的 world 是 null / ""（早期是 string 字段），
                // 现在 world 是 int，直接整份 ConvertToType 会抛异常 → 一条都读不出来。
                // 这里逐条转换，先把非法的 world 键删掉（下次开货架会按抓包世界号重新写）。
                var raws = Ser.ConvertToType<List<Dictionary<string, object>>>(arr);
                var list = new List<ShelfRec>();
                if (raws != null)
                {
                    foreach (var r in raws)
                    {
                        if (r == null) continue;
                        object wv;
                        if (r.TryGetValue("world", out wv))
                        {
                            int wi = 0;
                            bool ok = wv is int ? true : int.TryParse(Convert.ToString(wv), out wi);
                            if (ok) r["world"] = wv is int ? wv : (object)wi;
                            else r.Remove("world");
                        }
                        try
                        {
                            var s = Ser.ConvertToType<ShelfRec>(r);
                            if (s != null) list.Add(s);
                        }
                        catch { Diag.Swallowed++; }
                    }
                }
                Shelves = list;
                foreach (var s in Shelves)
                    if (s != null && s.items == null) s.items = new List<ShelfItemRec>();
            }
            catch { Shelves = new List<ShelfRec>(); }
        }

        public static string SaveShelves()
        {
            lock (_saveLock)
            try
            {
                string p = Path.Combine(DataDir, "shelves.json");
                string json;
                lock (ShelfLock) json = Ser.Serialize(new { version = 1, shelves = Shelves });
                AtomicWrite(p, json);
                return "已保存";
            }
            catch (Exception ex) { return "保存失败：" + ex.Message; }
        }

        // ==================== v0.20.1：世界 ID → 显示世界号 对照 ====================

        public static void LoadWorldNos()
        {
            try
            {
                string p = Path.Combine(DataDir, "worldmap.json");
                var d = ReadJsonSafe<Dictionary<string, object>>(p);
                object arr;
                if (d != null && d.TryGetValue("worlds", out arr) && arr != null)
                    WorldNos = Ser.ConvertToType<List<WorldNoRec>>(arr) ?? new List<WorldNoRec>();
            }
            catch { WorldNos = new List<WorldNoRec>(); }
        }

        public static string SaveWorldNos()
        {
            lock (_saveLock)
            try
            {
                string p = Path.Combine(DataDir, "worldmap.json");
                string json;
                lock (WorldNoLock) json = Ser.Serialize(new { version = 1, worlds = WorldNos });
                AtomicWrite(p, json);
                return "已保存";
            }
            catch (Exception ex) { return "保存失败：" + ex.Message; }
        }

        /// <summary>世界 ID → 显示世界号（没登记返回 0）</summary>
        public static int WorldNumberOf(int worldId)
        {
            if (worldId <= 0) return 0;
            lock (WorldNoLock)
            {
                var r = WorldNos.FirstOrDefault(x => x != null && x.worldId == worldId);
                return r != null ? r.number : 0;
            }
        }

        // ==================== v0.21：候选世界名表 ====================

        /// <summary>
        /// 载入内嵌的候选世界名表（world_names.json）。缺文件 / 坏 JSON 都只是空表，
        /// 界面自动退回「登记世界号」的老行为，不影响任何既有功能。
        /// </summary>
        public static void LoadWorldNames()
        {
            WorldNames = new Dictionary<int, WorldNameRec>();
            try
            {
                string txt = ReadStaticText("world_names.json");
                if (string.IsNullOrEmpty(txt)) return;
                var tb = Ser.Deserialize<WorldNameTable>(txt);
                if (tb == null || tb.worlds == null) return;
                var map = new Dictionary<int, WorldNameRec>();
                foreach (var kv in tb.worlds)
                {
                    int id;
                    if (kv.Value == null || !int.TryParse(kv.Key, out id) || id <= 0) continue;
                    map[id] = kv.Value;
                }
                WorldNames = map;
            }
            catch { WorldNames = new Dictionary<int, WorldNameRec>(); }
        }

        /// <summary>世界 ID → 候选世界名（没有返回 null）</summary>
        public static WorldNameRec WorldNameOf(int worldId)
        {
            if (worldId <= 0) return null;
            WorldNameRec r;
            return WorldNames.TryGetValue(worldId, out r) ? r : null;
        }

        /// <summary>
        /// 世界 ID → 显示世界号：用户登记值优先，其次候选表推测，都没有返回 0。
        /// 只读，不写 worldmap.json —— 登记仍然只能由用户确认。
        /// </summary>
        public static int WorldNumberOrGuess(int worldId)
        {
            int n = WorldNumberOf(worldId);
            if (n > 0) return n;
            var g = WorldNameOf(worldId);
            return g != null && g.number > 0 ? g.number : 0;
        }

        /// <summary>世界 ID 的显示文本：已登记 → 世界N；只有推测 → 推测表里的显示名；都没有 → 空</summary>
        public static string WorldLabelOf(int worldId)
        {
            int n = WorldNumberOf(worldId);
            if (n > 0) return "世界" + n;
            var g = WorldNameOf(worldId);
            return g != null ? (g.show ?? "") : "";
        }

        // ==================== v0.21.3：背包快照 ====================

        public static void LoadNoAuto()
        {
            try
            {
                string p = Path.Combine(DataDir, "noauto.json");
                if (!File.Exists(p)) return;
                var list = Ser.Deserialize<List<string>>(File.ReadAllText(p, Encoding.UTF8));
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (list != null) foreach (var s in list) if (!string.IsNullOrEmpty(s)) set.Add(s);
                NoAuto = set;
            }
            catch { Diag.Swallowed++; }
        }

        static int _shelfSavePending = 0;

        /// <summary>货架落盘：合并写，连续变更只写一次</summary>
        public static void ScheduleSaveShelves()
        {
            if (System.Threading.Interlocked.Exchange(ref _shelfSavePending, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    System.Threading.Thread.Sleep(800);
                    SaveShelves();
                }
                catch { Diag.Swallowed++; }
                finally { System.Threading.Interlocked.Exchange(ref _shelfSavePending, 0); }
            });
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
}
