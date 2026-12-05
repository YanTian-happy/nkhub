// NkHub · 伤害 / 破甲计算（v0.28.0 内置版 v2：加成层 + 分技能伤害）
// 数据来源：把「奶块计算器」(v.naikuai.online，作者：空调房里晒太阳) 的表抽成本项目自己的 JSON：
//   damage_pens / damage_equipment / damage_dungeons / damage_bosses / damage_pets
//   damage_spirits / damage_skills / damage_constants / damage_lookup
// 读法走 Store.ReadStaticText：modules\data\ 优先于内嵌 —— 游戏更新换文件即可，不重编译。
// 原则：数值只从表里来；表里没有就报缺，不猜。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NkHub
{
    public static class Damage
    {
        public class Equip
        {
            public string name = "", slot = "", cls = "", tier = "";
            public int armor, resistance, sharp, force, spell, hp;
        }

        static readonly object Gate = new object();
        static bool _loaded;
        static string _err = "";

        static Dictionary<string, object> _pens, _dungeons, _bosses, _constants, _pets, _skills, _spirits;
        static Dictionary<string, object> _tpLimits;   // damage_tp_limits.json（T 压：副本限制 T + 副本防御档）
        static List<Equip> _equips = new List<Equip>();
        static readonly Dictionary<string, List<Equip>> _bySlot = new Dictionary<string, List<Equip>>(StringComparer.Ordinal);

        static Dictionary<string, object> Load(string file)
        {
            try
            {
                string txt = Store.ReadStaticText(file);
                if (string.IsNullOrEmpty(txt)) { _err += file + " 缺失；"; return null; }
                return Store.Ser.Deserialize<Dictionary<string, object>>(txt);
            }
            catch (Exception ex) { _err += file + " " + ex.Message + "；"; return null; }
        }

        public static void Ensure()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                _constants = Load("damage_constants.json");
                _pens = Load("damage_pens.json");
                _dungeons = Load("damage_dungeons.json");
                _bosses = Load("damage_bosses.json");
                _pets = Load("damage_pets.json");
                _skills = Load("damage_skills.json");
                _spirits = Load("damage_spirits.json");
                _tpLimits = Load("damage_tp_limits.json");

                var eqFile = Load("damage_equipment.json");
                if (eqFile != null)
                {
                    var dict = G(eqFile, "equipment");
                    if (dict != null)
                        foreach (var kv in dict)
                        {
                            var o = kv.Value as Dictionary<string, object>;
                            if (o == null) continue;
                            var e = new Equip { name = kv.Key, slot = S(o, "slot"), cls = S(o, "class"), tier = S(o, "tier") };
                            var st = G(o, "stats");
                            if (st != null)
                            {
                                e.armor = I(st, "armor"); e.resistance = I(st, "resistance");
                                e.sharp = I(st, "sharp"); e.force = I(st, "force");
                                e.spell = I(st, "spell"); e.hp = I(st, "hp");
                            }
                            _equips.Add(e);
                        }
                    // 进阶装备（GameData.equipment，35 件，tier 是数字）
                    var adv = G(eqFile, "advanced");
                    if (adv != null)
                        foreach (var kv in adv)
                        {
                            if (_equips.Any(x => x.name == kv.Key)) continue;
                            var o = kv.Value as Dictionary<string, object>;
                            if (o == null) continue;
                            var e = new Equip { name = kv.Key, slot = S(o, "slot"), cls = S(o, "class"), tier = "t" + I(o, "tier") };
                            var st = G(o, "stats");
                            if (st != null)
                            {
                                e.armor = I(st, "armor"); e.resistance = I(st, "resistance");
                                e.sharp = I(st, "sharp"); e.force = I(st, "force");
                                e.spell = I(st, "spell"); e.hp = I(st, "hp");
                            }
                            _equips.Add(e);
                        }
                }
                foreach (var e in _equips)
                {
                    List<Equip> list;
                    if (!_bySlot.TryGetValue(e.slot, out list)) { list = new List<Equip>(); _bySlot[e.slot] = list; }
                    list.Add(e);
                }
                foreach (var k in _bySlot.Keys.ToList())
                    _bySlot[k].Sort((a, b) => string.Compare(a.tier + a.name, b.tier + b.name, StringComparison.Ordinal));
                _loaded = true;
            }
        }

        // ---- 宽松取值 ----
        static Dictionary<string, object> G(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return null;
            var x = d[k] as Dictionary<string, object>;
            if (x != null) return x;
            try { return Store.Ser.Deserialize<Dictionary<string, object>>(Store.Ser.Serialize(d[k])); }
            catch { return null; }
        }

        static List<object> L(object raw)
        {
            var outList = new List<object>();
            if (raw == null) return outList;
            var en = raw as System.Collections.IEnumerable;
            if (en == null || raw is string) { outList.Add(raw); return outList; }
            foreach (var x in en) outList.Add(x);
            return outList;
        }

        static string S(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return "";
            return Convert.ToString(d[k]) ?? "";
        }

        static int I(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return 0;
            try { return Convert.ToInt32(Convert.ToDouble(d[k])); } catch { return 0; }
        }

        static double D(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return 0;
            try { return Convert.ToDouble(d[k]); } catch { return 0; }
        }

        static int Int(Dictionary<string, object> d, string k, int def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            try { return Convert.ToInt32(Convert.ToDouble(d[k])); } catch { return def; }
        }

        static double Dbl(Dictionary<string, object> d, string k, double def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            try { return Convert.ToDouble(d[k]); } catch { return def; }
        }

        static string Str(Dictionary<string, object> d, string k, string def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            try { return Convert.ToString(d[k]); } catch { return def; }
        }

        static List<object> Arr(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k)) return new List<object>();
            return L(d[k]);
        }

        static double R4(double v) { return Math.Round(v, 4); }

        // ==================== 公式 ====================

        /// <summary>破甲值 N：T1=34，T≥2 时 N = 2t² + 10t + 20</summary>
        public static int TierValue(int t) { return t <= 1 ? 34 : 2 * t * t + 10 * t + 20; }

        /// <summary>防御免伤 = min(80%, 防御 /（防御 + 副本攻等对应破甲值）)</summary>
        public static double DefenseReduce(double myDefense, int atkLevel)
        {
            if (myDefense <= 0) return 0;
            double a = TierValue(atkLevel);
            double r = myDefense / (myDefense + a);
            double cap = 0.8;
            var c = _constants != null ? G(_constants, "constants") : null;
            double floor = D(c, "DAMAGE_REDUCTION_FLOOR");
            if (floor > 0 && floor < 1) cap = 1.0 - floor;
            return Math.Min(cap, r);
        }

        /// <summary>额外易伤系数 = 0.2t - 0.1</summary>
        public static double ExtraDamage(int extraTier) { return extraTier <= 0 ? 0 : 0.2 * extraTier - 0.1; }

        /// <summary>破甲率：查 damage_pens.json（boss/elite/normal × Tn × 主手 Tn），缺失按公式回退</summary>
        public static double PenRate(string mobType, int targetTier, int mainTier)
        {
            Ensure();
            if (targetTier < 2) targetTier = 2;
            if (targetTier > 8) targetTier = 8;
            if (mainTier < 1) mainTier = 1;
            if (mainTier > 10) mainTier = 10;
            string key = (string.IsNullOrEmpty(mobType) ? "boss" : mobType) + "_T" + targetTier;
            var row = G(_pens, "pens");
            var cells = row != null ? G(row, key) : null;
            if (cells != null)
            {
                double v = D(cells, "T" + mainTier);
                if (v > 0) return v;
            }
            int def;
            if (mobType == "elite") def = targetTier <= 2 ? 34 : TierValue(targetTier - 1);
            else if (mobType == "normal") def = 74;
            else def = 3 * TierValue(targetTier);
            int n = TierValue(mainTier);
            return (double)n / (n + def);
        }

        // ==================== 查询 ====================

        public static List<Equip> Equips() { Ensure(); return _equips; }

        public static List<Equip> EquipsOfSlot(string slot)
        {
            Ensure();
            List<Equip> l;
            return _bySlot.TryGetValue(slot, out l) ? l : new List<Equip>();
        }

        static Dictionary<string, object> DungeonMob(string dungeon, string name)
        {
            Ensure();
            var list = _dungeons != null ? G(_dungeons, "dungeons") : null;
            if (list == null) return null;
            object raw;
            if (!list.TryGetValue(dungeon, out raw) || raw == null) return null;
            foreach (var it in L(raw))
            {
                var o = it as Dictionary<string, object>;
                if (o != null && S(o, "name") == name) return o;
            }
            return null;
        }

        public static int PenetrationOf(string bossName)
        {
            Ensure();
            var lv = _bosses != null ? G(_bosses, "levels") : null;
            if (lv == null || string.IsNullOrEmpty(bossName)) return 0;
            foreach (var kv in lv)
                foreach (var x in L(kv.Value))
                    if (Convert.ToString(x) == bossName)
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(kv.Key, @"\d+");
                        if (m.Success) return Convert.ToInt32(m.Value);
                    }
            return 0;
        }

        public static double BossAttack(string bossName)
        {
            Ensure();
            return D(_bosses != null ? G(_bosses, "attack") : null, bossName);
        }

        public static List<string> BossSkills(string bossName)
        {
            Ensure();
            var sk = _bosses != null ? G(_bosses, "skills") : null;
            if (sk == null) return new List<string>();
            object raw;
            if (!sk.TryGetValue(bossName, out raw)) return new List<string>();
            return L(raw).Select(Convert.ToString).Where(x => !string.IsNullOrEmpty(x)).ToList();
        }

        /// <summary>BOSS 技能的护甲/魔抗易伤倍率：{phys, magic}</summary>
        static Dictionary<string, object> BossSkillMul(string bossName, string skillName)
        {
            Ensure();
            var table = _bosses != null ? G(_bosses, "skillDefMul") : null;
            if (table == null) return null;
            // 表按「魔法易伤10（女仆）」这类描述键；先按技能名精确找，找不到返回 null
            object raw;
            if (!table.TryGetValue(skillName ?? "", out raw)) return null;
            return raw as Dictionary<string, object>;
        }

        // ==================== 属性面板 ====================

        /// <summary>把装备 / 精灵 / 宠物 / 收藏 / 祝福 / 宝石 / 附魔 汇总成一份属性字典</summary>
        static Dictionary<string, double> BuildStats(Dictionary<string, object> d, out List<string> log,
            out int mainSharp, out int mainForce, out int mainSpell)
        {
            var st = new Dictionary<string, double>(StringComparer.Ordinal);
            log = new List<string>();
            Action<string, double> add = (k, v) => { if (Math.Abs(v) > 1e-9) st[k] = (st.ContainsKey(k) ? st[k] : 0) + v; };

            mainSharp = mainForce = mainSpell = 0;
            var slots = new[] { "头盔", "胸甲", "裤子", "鞋子", "主手", "副手" };
            int armor = 0, resist = 0, sharp = 0, force = 0, spell = 0, hp = 0;
            var picked = new List<string>();
            foreach (var slot in slots)
            {
                string nm = Str(d, "slot_" + slot, "");
                if (string.IsNullOrEmpty(nm)) continue;
                var e = _equips.FirstOrDefault(x => x.name == nm);
                if (e == null) continue;
                armor += e.armor; resist += e.resistance; sharp += e.sharp;
                force += e.force; spell += e.spell; hp += e.hp;
                if (slot == "主手") { mainSharp = e.sharp; mainForce = e.force; mainSpell = e.spell; }
                picked.Add(slot + "：" + e.name + "（" + e.tier + "）");
            }
            add("armor", armor); add("resistance", resist);
            add("sharp", sharp); add("force", force); add("spell", spell); add("hp", hp);
            if (picked.Count > 0) log.Add("装备：" + string.Join("；", picked.ToArray()));

            // 精灵：等级曲线里的 {type}Equip 视为装备加成，armorPct/resistPct 视为百分比
            string spirit = Str(d, "spirit", "");
            int spiritLv = Int(d, "spiritLevel", 1);
            if (!string.IsNullOrEmpty(spirit))
            {
                var stats = _spirits != null ? G(_spirits, "stats") : null;
                var sp = stats != null ? G(stats, spirit) : null;
                if (sp != null)
                {
                    int idx = Math.Max(0, Math.Min(49, spiritLv - 1));
                    double me = L(sp.ContainsKey("meleeEquip") ? sp["meleeEquip"] : null).Select(Convert.ToDouble).ElementAtOrDefault(idx);
                    double re = L(sp.ContainsKey("rangedEquip") ? sp["rangedEquip"] : null).Select(Convert.ToDouble).ElementAtOrDefault(idx);
                    double mg = L(sp.ContainsKey("magicEquip") ? sp["magicEquip"] : null).Select(Convert.ToDouble).ElementAtOrDefault(idx);
                    add("meleeAtk", me); add("rangedAtk", re); add("magicAtk", mg);
                    add("armorPct", D(sp, "armorPct")); add("resistPct", D(sp, "resistPct"));
                    log.Add("精灵：" + spirit + " Lv" + spiritLv + "（近" + me + " / 远" + re + " / 法" + mg + "）");
                }
                else log.Add("精灵：" + spirit + " 无数据");
            }

            // 宠物：stat/value 直接叠加
            var petNames = Arr(d, "pets").Select(Convert.ToString).Where(x => !string.IsNullOrEmpty(x)).ToList();
            if (petNames.Count > 0)
            {
                var comp = _pets != null ? G(_pets, "compendium") : null;
                int hit = 0;
                if (comp != null)
                    foreach (var kv in comp)
                        foreach (var it in L(kv.Value))
                        {
                            var o = it as Dictionary<string, object>;
                            if (o == null) continue;
                            if (!petNames.Contains(S(o, "name"))) continue;
                            add(S(o, "stat"), D(o, "value"));
                            hit++;
                        }
                log.Add("宠物：" + hit + " 只（选择 " + petNames.Count + "）");
            }

            // 收藏
            var collIds = Arr(d, "collections").Select(Convert.ToString).Where(x => !string.IsNullOrEmpty(x)).ToList();
            if (collIds.Count > 0)
            {
                foreach (var it in L(_pets != null ? _pets.ContainsKey("collection") ? _pets["collection"] : null : null))
                {
                    var o = it as Dictionary<string, object>;
                    if (o == null || !collIds.Contains(S(o, "id"))) continue;
                    foreach (var b in L(o.ContainsKey("bonuses") ? o["bonuses"] : null))
                    {
                        var bo = b as Dictionary<string, object>;
                        if (bo != null) add(S(bo, "stat"), D(bo, "value"));
                    }
                    log.Add("收藏：" + S(o, "name"));
                }
            }

            // 祝福（骑士/射手/法师 × t7/t8）
            string bless = Str(d, "blessing", "");
            int blessTier = Int(d, "blessingTier", 0);
            if (!string.IsNullOrEmpty(bless) && blessTier > 0)
            {
                var bs = _pets != null ? G(_pets, "blessing") : null;
                var b1 = bs != null ? G(bs, bless) : null;
                var b2 = b1 != null ? G(b1, "t" + blessTier) : null;
                if (b2 != null)
                {
                    foreach (var kv in b2) add(kv.Key, D(b2, kv.Key));
                    log.Add("祝福：" + bless + " t" + blessTier);
                }
            }

            // 宝石百分比 / 附魔法强 / 手工面板攻击
            add("gemPhysPct", Dbl(d, "gemPhysPct", 0));
            add("gemMagicPct", Dbl(d, "gemMagicPct", 0));
            add("enchantSpell", Dbl(d, "enchantSpell", 0));
            if (Dbl(d, "atkPct", 0) != 0) add("attackPct", Dbl(d, "atkPct", 0));
            return st;
        }

        static double Stat(Dictionary<string, double> st, string k)
        {
            double v;
            return st.TryGetValue(k, out v) ? v : 0;
        }

        // ==================== 接口 ====================

        public static object Meta()
        {
            Ensure();
            var worlds = new List<object>();
            var dun = _dungeons != null ? G(_dungeons, "dungeons") : null;
            if (dun != null)
                foreach (var kv in dun)
                {
                    var mobs = new List<object>();
                    foreach (var it in L(kv.Value))
                    {
                        var o = it as Dictionary<string, object>;
                        if (o == null) continue;
                        mobs.Add(new { name = S(o, "name"), tier = S(o, "tier"), mobType = S(o, "mobType") });
                    }
                    worlds.Add(new { world = kv.Key, mobs = mobs });
                }
            var slots = new Dictionary<string, object>();
            foreach (var kv in _bySlot)
            {
                var list = new List<object>();
                foreach (var e in kv.Value)
                    list.Add(new { name = e.name, tier = e.tier, cls = e.cls, armor = e.armor, resistance = e.resistance,
                                   sharp = e.sharp, force = e.force, spell = e.spell, hp = e.hp });
                slots[kv.Key] = list;
            }
            // 职业与技能
            var classes = new List<object>();
            var clsDict = _skills != null ? G(_skills, "classes") : null;
            if (clsDict != null)
                foreach (var kv in clsDict)
                {
                    var skills = new List<object>();
                    foreach (var it in L(kv.Value))
                    {
                        var o = it as Dictionary<string, object>;
                        if (o == null) continue;
                        skills.Add(new { name = S(o, "name"), atkType = S(o, "atkType"),
                                         multiplier = D(o, "multiplier"), gem = S(o, "gem"),
                                         usesOverheat = S(o, "usesOverheat"), usesPenGem = S(o, "usesPenGem") });
                    }
                    classes.Add(new { key = kv.Key, skills = skills });
                }
            // 宠物 / 收藏 / 祝福 / 精灵
            var pets = new List<object>();
            var comp = _pets != null ? G(_pets, "compendium") : null;
            if (comp != null)
                foreach (var kv in comp)
                    foreach (var it in L(kv.Value))
                    {
                        var o = it as Dictionary<string, object>;
                        if (o == null) continue;
                        pets.Add(new { name = S(o, "name"), tier = kv.Key, element = S(o, "element"),
                                       stat = S(o, "stat"), value = D(o, "value") });
                    }
            var colls = new List<object>();
            if (_pets != null && _pets.ContainsKey("collection"))
                foreach (var it in L(_pets["collection"]))
                {
                    var o = it as Dictionary<string, object>;
                    if (o == null) continue;
                    var bs = new List<object>();
                    foreach (var b in L(o.ContainsKey("bonuses") ? o["bonuses"] : null))
                    {
                        var bo = b as Dictionary<string, object>;
                        if (bo != null) bs.Add(new { stat = S(bo, "stat"), value = D(bo, "value"), desc = S(bo, "desc") });
                    }
                    colls.Add(new { id = S(o, "id"), name = S(o, "name"), reqTier = S(o, "reqTier"), bonuses = bs });
                }
            var spiritNames = new List<string>();
            var spStats = _spirits != null ? G(_spirits, "stats") : null;
            if (spStats != null) spiritNames.AddRange(spStats.Keys);
            var enchant = _skills != null ? G(_skills, "enchantSpell") : null;
            var enchantRows = new List<object>();
            if (enchant != null)
                foreach (var kv in enchant) enchantRows.Add(new { name = kv.Key, value = D(enchant, kv.Key) });

            return new
            {
                ok = true,
                source = "奶块计算器 v1.4.0（v.naikuai.online，作者：空调房里晒太阳）· 已抽取为项目内置数据",
                loaded = _loaded,
                loadError = _err,
                equipCount = _equips.Count,
                worlds = worlds,
                slots = slots,
                classes = classes,
                pets = pets,
                collections = colls,
                blessings = new[] { "骑士", "射手", "法师" },
                spirits = spiritNames,
                enchants = enchantRows,
                constants = _constants != null ? G(_constants, "constants") : null,
                selfTest = SelfTest()
            };
        }

        public static object Calc(Dictionary<string, object> d)
        {
            Ensure();
            bool detail = d != null && d.ContainsKey("detail") && Convert.ToBoolean(d["detail"]);
            string world = Str(d, "world", "");
            string dungeon = Str(d, "dungeon", "");
            string target = Str(d, "target", "");
            int mainTier = Int(d, "mainTier", 5);
            int fromTier = Int(d, "fromTier", 0);
            int myDef = Int(d, "myDef", 0);
            double panelAtk = Dbl(d, "panelAtk", 0);
            double buffPct = Dbl(d, "buffPct", 0);
            double skillMul = Dbl(d, "skillMul", 0);
            int extraTier = Int(d, "extraTier", 0);

            var mob = DungeonMob(dungeon, target);
            if (mob == null) return new { ok = false, message = "请选择 世界 → 副本 → 目标" };
            string mobType = S(mob, "mobType");
            string tierText = S(mob, "tier");
            var mm = System.Text.RegularExpressions.Regex.Match(tierText, @"\d+");
            int targetTier = mm.Success ? Convert.ToInt32(mm.Value) : 0;
            if (targetTier <= 0) return new { ok = false, message = "目标档位缺失：" + tierText };

            List<string> log;
            int mainSharp, mainForce, mainSpell;
            var st = BuildStats(d, out log, out mainSharp, out mainForce, out mainSpell);

            double pen = PenRate(mobType, targetTier, mainTier);
            double crossGain = 1.0;
            if (fromTier > 0 && mainTier > fromTier)
                crossGain = PenRate(mobType, targetTier, mainTier) / PenRate(mobType, targetTier, fromTier);

            int atkLevel = PenetrationOf(target);
            if (atkLevel <= 0) atkLevel = targetTier;
            double reduce = (myDef > 0) ? DefenseReduce(myDef, atkLevel) : 0;

            // BOSS 技能易伤
            string bossSkill = Str(d, "bossSkill", "");
            var mul = BossSkillMul(target, bossSkill);
            double physMul = mul != null && mul.ContainsKey("phys") ? Convert.ToDouble(mul["phys"]) : 1.0;
            double magicMul = mul != null && mul.ContainsKey("magic") ? Convert.ToDouble(mul["magic"]) : 1.0;

            // 攻击力（主手武器优先，其次手填，其次全装备合计）
            double weaponAtk = Math.Max(mainSharp, Math.Max(mainForce, mainSpell));
            double atkBase = panelAtk > 0 ? panelAtk : (weaponAtk > 0 ? weaponAtk : Math.Max(Stat(st, "sharp"), Math.Max(Stat(st, "force"), Stat(st, "spell"))));

            var clsKey = Str(d, "classKey", "");
            var clsDict = _skills != null ? G(_skills, "classes") : null;
            var rows = new List<object>();
            var skillList = clsDict != null && clsDict.ContainsKey(clsKey) ? L(clsDict[clsKey]) : new List<object>();
            foreach (var it in skillList)
            {
                var o = it as Dictionary<string, object>;
                if (o == null) continue;
                string atkType = S(o, "atkType");
                double m = D(o, "multiplier");
                double flat = atkType == "melee" ? Stat(st, "meleeAtk")
                            : atkType == "ranged" ? Stat(st, "rangedAtk") : Stat(st, "magicAtk");
                double atk = atkBase + flat;
                double gem = atkType == "magic" ? Stat(st, "gemMagicPct") : Stat(st, "gemPhysPct");
                double dealt = Stat(st, "allDmgDealt") +
                    Stat(st, atkType + "DmgDealt") +
                    (atkType == "melee" ? Stat(st, "physDmgDealt") : 0) +
                    (atkType == "magic" ? Stat(st, "magicDmgDealt") : 0);
                double mulType = atkType == "magic" ? magicMul : physMul;
                double dmg = atk * m * (1 + Stat(st, "attackPct") / 100.0) * pen * crossGain *
                             (1 + dealt / 100.0) * (1 + gem / 100.0) * (1 + buffPct / 100.0) * mulType;
                rows.Add(new { name = S(o, "name"), atkType = atkType, multiplier = m, gem = S(o, "gem"),
                               attack = Math.Round(atk, 1), damage = Math.Round(dmg, 1) });
            }
            if (skillMul > 0 && rows.Count == 0)
                rows.Add(new { name = "自定义倍率", atkType = "melee", multiplier = skillMul,
                               gem = "", attack = Math.Round(atkBase, 1),
                               damage = Math.Round(atkBase * skillMul * pen * crossGain * (1 + buffPct / 100.0), 1) });

            var steps = new List<string>();
            if (detail)
            {
                steps.Add("目标：" + dungeon + " · " + target + "（" + tierText + " / " + mobType + "）");
                steps.Add("破甲率 = 查表 " + mobType + "_T" + targetTier + " × T" + mainTier + " = " + R4(pen).ToString("0.0000"));
                if (crossGain != 1.0) steps.Add("跨T增益（T" + fromTier + "→T" + mainTier + "）= 破甲比 " + R4(crossGain).ToString("0.0000"));
                steps.Add("副本攻等 = " + atkLevel + "（破甲值 " + TierValue(atkLevel) + "）");
                if (reduce > 0) steps.Add("防御免伤 = " + myDef + " / (" + myDef + " + " + TierValue(atkLevel) + ") = " + R4(reduce).ToString("0.0000"));
                foreach (var l in log) steps.Add(l);
                if (mul != null) steps.Add("BOSS 技能「" + bossSkill + "」易伤：物理 ×" + physMul + " / 魔法 ×" + magicMul);
                if (extraTier > 0) steps.Add("额外易伤 = (0.2×" + extraTier + " − 0.1) = " + (ExtraDamage(extraTier) * 100).ToString("0") + "% 目标攻击力");
            }

            return new
            {
                ok = true,
                detail = detail,
                world = world,
                dungeon = dungeon,
                target = target,
                targetTier = tierText,
                mobType = mobType,
                mainTier = mainTier,
                fromTier = fromTier,
                tierValue = TierValue(mainTier),
                pen = R4(pen),
                penPct = Math.Round(pen * 100, 2),
                crossGain = R4(crossGain),
                atkLevel = atkLevel,
                myDefense = myDef,
                defenseReduce = R4(reduce),
                defenseReducePct = Math.Round(reduce * 100, 2),
                panel = new
                {
                    armor = Stat(st, "armor"), resistance = Stat(st, "resistance"),
                    sharp = Stat(st, "sharp"), force = Stat(st, "force"), spell = Stat(st, "spell"),
                    hp = Stat(st, "hp"), meleeAtk = Stat(st, "meleeAtk"), rangedAtk = Stat(st, "rangedAtk"),
                    magicAtk = Stat(st, "magicAtk"), allDmgDealt = Stat(st, "allDmgDealt"),
                    gemPhysPct = Stat(st, "gemPhysPct"), gemMagicPct = Stat(st, "gemMagicPct"),
                    enchantSpell = Stat(st, "enchantSpell"), attackPct = Stat(st, "attackPct")
                },
                bossAttack = BossAttack(target),
                bossSkills = BossSkills(target),
                skills = rows,
                steps = steps
            };
        }

        // ==================== T 压（副本 T 级对玩家的三层影响） ====================
        // 数据来源：《数据摘要》4.0.4.1 副本限制 / 4.0.4.2 副本防御 / 4.0.4.3 额外易伤 / 4.0.4.4 跨T破甲增益
        //   damage_tp_limits.json  ← tools\gen-tp-limits.py 从摘要原表还原（副本|首领 → 限制T + 防御档）
        //   damage_pens.json       ← 破甲率，数值上等于 4.0.4.4 逐级连乘（已对拍：0.25×1.2832=0.3208）
        // 口径（2026-11-29 用户确认）：三层全算；入参用「非主手总 T 级 + 主手 T 级」，与 limitT 同口径。
        // T压 ≠ 副本进入门槛：门槛问的是「够不够」，T压问的是「副本按 T 级给你多少额外易伤 / 破甲多少」。

        /// <summary>T 压表（副本|首领 → limitT / defTier / tier / mobType），给规则问答复用</summary>
        public static List<Dictionary<string, object>> TpList()
        {
            Ensure();
            var rows = new List<Dictionary<string, object>>();
            if (_tpLimits == null) return rows;
            object raw;
            if (!_tpLimits.TryGetValue("rows", out raw)) return rows;
            foreach (var it in L(raw))
            {
                var d = it as Dictionary<string, object>;
                if (d != null) rows.Add(d);
            }
            return rows;
        }

        /// <summary>按副本名（可简称）+ 首领名定位一行；定位不到或多义都返回 null</summary>
        static Dictionary<string, object> PickTpRow(List<Dictionary<string, object>> rows, string dungeon, string target)
        {
            var hit = rows.Where(r => S(r, "dungeon") == dungeon).ToList();
            if (hit.Count == 0)
                hit = rows.Where(r => S(r, "dungeon").IndexOf(dungeon, StringComparison.Ordinal) >= 0 ||
                                      dungeon.IndexOf(S(r, "dungeon"), StringComparison.Ordinal) >= 0).ToList();
            if (hit.Count == 0) return null;
            if (hit.Count == 1) return hit[0];
            if (string.IsNullOrEmpty(target)) return null;
            var t = hit.Where(r => S(r, "boss") == target).ToList();
            if (t.Count == 0)
                t = hit.Where(r => S(r, "boss").IndexOf(target, StringComparison.Ordinal) >= 0 ||
                                   target.IndexOf(S(r, "boss"), StringComparison.Ordinal) >= 0).ToList();
            return t.Count == 1 ? t[0] : null;
        }

        /// <summary>
        /// POST /api/damage/tpressure
        /// 入参：dungeon（副本/世界名）、target（首领，同副本多首领时必填）、
        ///       equipT（不含主手的装备 T 级合计，-1 = 没给）、mainT（主手 T 级）、fromT（跨T增益起点，可选）
        /// </summary>
        public static object TPressure(Dictionary<string, object> d)
        {
            Ensure();
            string dungeon = Str(d, "dungeon", "").Trim();
            string target = Str(d, "target", "").Trim();
            int equipT = Int(d, "equipT", -1);
            int mainT = Int(d, "mainT", 0);
            int fromT = Int(d, "fromT", 0);

            var rows = TpList();
            if (rows.Count == 0)
                return new { ok = false, error = "damage_tp_limits.json 缺失或为空（跑 tools\\gen-tp-limits.py 重新生成）" };
            if (dungeon.Length == 0)
                return new { ok = false, error = "缺 dungeon（副本/世界名，如：无尽之海）",
                             need = new[] { "dungeon", "target（同副本有多个首领时必填）", "equipT（不含主手的装备 T 级合计）", "mainT（主手 T 级）" } };

            var row = PickTpRow(rows, dungeon, target);
            if (row == null)
            {
                var same = rows.Where(r => S(r, "dungeon").IndexOf(dungeon, StringComparison.Ordinal) >= 0).ToList();
                var hint = same.Count > 0
                    ? "该副本有多个首领，请给 target：" + string.Join("、", same.Select(r => S(r, "dungeon") + "·" + S(r, "boss")))
                    : "可选副本：" + string.Join("、", rows.Select(r => S(r, "dungeon")).Distinct());
                return new { ok = false, error = "没定位到「" + dungeon + (target.Length > 0 ? "·" + target : "") + "」", hint = hint };
            }

            string dungeonName = S(row, "dungeon");
            string boss = S(row, "boss");
            int limitT = I(row, "limitT");
            string defTier = S(row, "defTier");
            string tierText = S(row, "tier");
            string mobType = S(row, "mobType");
            int targetTier = 0;
            var mm = System.Text.RegularExpressions.Regex.Match(tierText ?? "", @"\d+");
            if (mm.Success) targetTier = Convert.ToInt32(mm.Value);

            // ① 额外易伤（4.0.4.3）：额外T级 = 副本限制T − 不含主手总T级；N = (0.2t − 0.1) × 目标攻击力
            bool hasEquipT = equipT >= 0;
            int extraT = hasEquipT ? limitT - equipT : 0;
            double extraPct = extraT > 0 ? Math.Round((0.2 * extraT - 0.1) * 100, 1) : 0;

            // ② 破甲率 / 跨T增益（4.0.4.4，查 damage_pens.json）
            bool hasPen = targetTier > 0;
            double pen = hasPen ? PenRate(mobType, targetTier, mainT > 0 ? mainT : targetTier) : 0;
            bool hasCross = hasPen && mainT > 0 && fromT > 0 && mainT != fromT;
            double crossGain = hasCross ? PenRate(mobType, targetTier, mainT) / PenRate(mobType, targetTier, fromT) : 1.0;

            var steps = new List<string>();
            steps.Add("副本 " + dungeonName + " · " + boss + "：" + (tierText.Length > 0 ? tierText : "档位未收录") +
                      "（" + (mobType.Length > 0 ? mobType : "类型未收录") + "），副本限制 " + limitT + "T（不含主手，4.0.4.1）");
            if (defTier.Length > 0) steps.Add("副本防御档：" + defTier + "（4.0.4.2）");
            if (hasEquipT)
                steps.Add("不含主手合计 " + equipT + "T → 额外T级 = " + limitT + " − " + equipT + " = " + extraT + "T → 额外易伤 +" +
                          extraPct.ToString("0.#") + "% 目标攻击力（4.0.4.3：0.2t − 0.1）");
            else
                steps.Add("未给 equipT，额外易伤算不了（4.0.4.3 要「副本T级 − 不含主手总T级」）");
            if (hasPen)
                steps.Add("破甲率 = 查表 " + (mobType.Length > 0 ? mobType : "boss") + "_T" + targetTier + " × T" + (mainT > 0 ? mainT : targetTier) +
                          " = " + R4(pen).ToString("0.0000") + "（" + Math.Round(pen * 100, 2) + "%）");
            else
                steps.Add("破甲率未收录：damage_dungeons.json 里没有「" + dungeonName + "·" + boss + "」的档位");
            if (hasCross)
                steps.Add("跨T增益（T" + fromT + "→T" + mainT + "）= " + R4(crossGain).ToString("0.0000") + "（4.0.4.4）");

            return new
            {
                ok = true,
                intent = "t_pressure",
                trust = "exact",
                source = "《数据摘要》4.0.4.1 副本限制 / 4.0.4.2 副本防御 / 4.0.4.3 额外易伤 / 4.0.4.4 跨T破甲增益（破甲率查 damage_pens.json）",
                dungeon = dungeonName,
                target = boss,
                targetTier = tierText.Length > 0 ? tierText : "未收录",
                mobType = mobType.Length > 0 ? mobType : "未收录",
                defenseTier = defTier.Length > 0 ? defTier : "未收录",
                limitT = limitT,
                equipT = hasEquipT ? equipT : -1,
                extraT = extraT,
                extraDamagePct = extraPct,
                mainT = mainT,
                crossFromT = fromT,
                penRate = hasPen ? (object)R4(pen) : null,
                penPct = hasPen ? (object)Math.Round(pen * 100, 2) : null,
                crossGain = hasCross ? (object)R4(crossGain) : null,
                steps = steps
            };
        }

        public static List<Dictionary<string, object>> SelfTest()
        {
            var list = new List<Dictionary<string, object>>();
            Action<string, double, double, double> chk = (name, expect, actual, tol) =>
                list.Add(new Dictionary<string, object> {
                    { "name", name }, { "expect", R4(expect) }, { "actual", R4(actual) },
                    { "ok", Math.Abs(expect - actual) <= tol }
                });
            try
            {
                chk("T5 主手 × T8 首领破甲", 0.1493, PenRate("boss", 8, 5), 0.00005);
                chk("T2 主手 × T2 首领破甲", 0.25, PenRate("boss", 2, 2), 0.00005);
                chk("T1 主手 × T8 精英破甲", 0.1532, PenRate("elite", 8, 1), 0.00005);
                chk("防御 600 × 攻等 8 免伤", 0.7246, Math.Round(DefenseReduce(600, 8), 4), 0.00005);
                chk("免伤 80% 封顶", 0.8, DefenseReduce(99999, 8), 1e-9);
                chk("额外易伤 3T", 0.5, ExtraDamage(3), 1e-9);
                // 4.0.4.4 跨T破甲增益表（T8级首领那一行）逐级对拍：pens 表 = 同档基准 × 逐级连乘
                chk("跨T增益 T1→T2 ×T8首领", 1.3840, PenRate("boss", 8, 2) / PenRate("boss", 8, 1), 0.0002);
                chk("跨T增益 T6→T7 ×T8首领", 1.1859, PenRate("boss", 8, 7) / PenRate("boss", 8, 6), 0.0002);
                chk("跨T增益 T7→T8 ×T8首领", 1.1596, PenRate("boss", 8, 8) / PenRate("boss", 8, 7), 0.0002);
                // T 压端到端：无尽之海·三人本限制 33T
                var tp = TPressure(new Dictionary<string, object> {
                    { "dungeon", "无尽之海" }, { "target", "三人本" }, { "equipT", 28 }, { "mainT", 8 } });
                var tpm = Store.Ser.Deserialize<Dictionary<string, object>>(Store.Ser.Serialize(tp));
                chk("T压 无尽3人·28T → 额外 5T", 5, Convert.ToDouble(tpm["extraT"]), 1e-9);
                chk("T压 无尽3人·28T → 易伤 90%", 90, Convert.ToDouble(tpm["extraDamagePct"]), 1e-9);
                int[] want = { 34, 48, 68, 92, 120, 152, 188, 228 };
                bool okv = true;
                for (int i = 0; i < want.Length; i++) if (TierValue(i + 1) != want[i]) okv = false;
                list.Add(new Dictionary<string, object> {
                    { "name", "T1~T8 破甲值" }, { "expect", "34/48/68/92/120/152/188/228" },
                    { "actual", okv ? "一致" : "不一致" }, { "ok", okv }
                });
            }
            catch (Exception ex)
            {
                list.Add(new Dictionary<string, object> {
                    { "name", "自检异常" }, { "expect", "" }, { "actual", ex.Message }, { "ok", false }
                });
            }
            return list;
        }

        public static string SelfCheck()
        {
            try
            {
                var r = SelfTest();
                int ok = r.Count(x => Convert.ToBoolean(x["ok"]));
                Ensure();
                return "damage-calc: " + (ok == r.Count ? "OK" : "FAIL") + " (" + ok + "/" + r.Count + ")" +
                       "  装备 " + _equips.Count + " 件" + (_err.Length > 0 ? "  [" + _err + "]" : "");
            }
            catch (Exception ex) { return "damage-calc: FAIL " + ex.Message; }
        }
    }
}
