// NkHub · 40-store.cs（2026-11-29 从 40-store.cs 拆出，逻辑未改）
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
            string appData = string.IsNullOrEmpty(Program.DataDirOverride)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NkHub", "data")
                : Path.GetFullPath(Program.DataDirOverride);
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
}
}
