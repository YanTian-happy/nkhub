// NkHub · 数据模型 DTO（Account / Chest / 宝石 / 传说 / 魔灵等）（由 src\NkHub.cs 拆出，纯移动不改逻辑）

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

    /// <summary>v0.18.0：货架上一件商品（含售价）。售价来自商品记录的 field15/field16。</summary>
    public class ShelfItemRec
    {
        public int slot;
        public string itemId;
        public string name;
        public int count;
        public string priceItem;   // field15：价格物品 id，如 default:diamond
        public string priceName;   // 价格物品中文名
        public int priceCount;     // field16：价格数量
        public int state;          // v0.19：field13 原值（2 = 已售出）
        // v0.20：具体属性（与箱子明细同源，抓包时按槽位一起收）
        public int durable;                 // 耐久原值（0 = 无）
        public List<EnchantInfo> enchants;  // 附魔
        public List<GemInfo> gems;          // 宝石
    }

    /// <summary>v0.18.0：一个杂货架（按坐标唯一）。</summary>
    public class ShelfRec
    {
        public int x, y, z;
        public int world;      // v0.20：抓包时所在世界 ID（协议内部编号，0 = 未知）
        public double first, last;
        public int hits;
        public List<ShelfItemRec> items = new List<ShelfItemRec>();
    }

    /// <summary>
    /// v0.20.1：世界 ID → 游戏内显示的世界号 对照。
    /// 货架报文/进世界报文里只有内部 world_id（如 27），游戏里显示的「世界19」是另一套编号，
    /// 明文报文里没有，只能由用户登记一次（每个世界一条）。
    /// </summary>
    public class WorldNoRec
    {
        public int worldId;    // 协议内部世界 ID（0x0202 field4 / 0x0215 field2）
        public int number;     // 游戏里显示的世界号
    }

    /// <summary>
    /// v0.21：候选世界名表（内嵌 build\data\world_names.json）。
    /// 内部世界 ID → 游戏内显示名（如 27 → 主世界·19）。
    /// 来源是第三方工具的内置表，只当「推测」默认值用；用户手工登记的 worldmap.json 永远优先。
    /// 交叉核对：本机已登记 14→8 / 21→13 / 24→16 / 27→19，与该表 4/4 一致。
    /// </summary>
    public class WorldNameRec
    {
        public string name;    // 内部资源名，如 mainworld_27
        public string show;    // 游戏内显示名，如 主世界·19
        public string zone;    // 大区名，如 主世界
        public int number;     // 显示名里的世界号；私域 / 试炼 / 活动类世界为 0
    }

    public class WorldNameTable
    {
        public int count;
        public bool _verified;
        public Dictionary<string, WorldNameRec> worlds;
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

}
