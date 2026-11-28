// NkHub · 44-store-world.cs（2026-11-29 从 40-store.cs 拆出，逻辑未改）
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
