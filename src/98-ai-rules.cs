// NkHub · 规则问答（v0.29.1）
// 目标：没有模型也能回答"查表类"问题（套装能打什么本、套装多少T、装备属性、附魔、在线人数…），
//      全部走本地数据，零联网、零成本、可复算。
// 规矩：答不了要说清「我能答什么」并给候选，绝不猜数字。
// v0.29.1：补「套装T级 / 套装信息 / 装备数据」三类意图；实体匹配改成归一化打分；
//          兜底先认实体再给可问示例（原来只有一句「这个问题我答不了」）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NkHub
{
    public static class AiRules
    {
        static Dictionary<string, object> _sets, _limits;
        static readonly object Gate = new object();
        static string _err = "";
        static void Ensure()
        {
            if (_sets != null && _limits != null) return;
            lock (Gate)
            {
                if (_sets != null && _limits != null) return;
                _sets = Load("equip_sets.json");
                // v0.29.0：改用 damage_tp_limits.json（tools\gen-tp-limits.py 从摘要原表还原）。
                // 旧的 dungeon_limits.json 把合并单元格右侧的首领记到了左侧副本下（17/33 条归属错），
                // 「XX套打瓦尔基里够不够」这类问题会查错副本。
                _limits = Load("damage_tp_limits.json");
                if (_limits == null) _limits = Load("dungeon_limits.json");   // 兜底：老数据在也还能用
            }
        }
        static Dictionary<string, object> Load(string f)
        {
            try
            {
                string t = Store.ReadStaticText(f);
                if (string.IsNullOrEmpty(t)) { _err += f + " 缺失；"; return new Dictionary<string, object>(); }
                return Store.Ser.Deserialize<Dictionary<string, object>>(t) ?? new Dictionary<string, object>();
            }
            catch (Exception ex) { _err += f + ":" + ex.Message + "；"; return new Dictionary<string, object>(); }
        }
        static Dictionary<string, object> D(object o) { return o as Dictionary<string, object>; }
        static string S(Dictionary<string, object> d, string k)
        { object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : ""; }
        static int I(object o) { try { return Convert.ToInt32(Convert.ToDouble(o)); } catch { return 0; } }

        // ==================== 归一化 / 模糊匹配 ====================
        // 目标：把「毁灭套是多少T」「4阶火铳数据是多少」「吞噬套属于什么」这类口语归一成实体名，
        // 再交给本地表算。匹配不到就返回 null / 低分，绝不硬套。

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c)) continue;
                char ch = c;
                if (ch == '（' || ch == '）' || ch == '(' || ch == ')' || ch == '，' || ch == ',' ||
                    ch == '。' || ch == '、' || ch == '：' || ch == ':' || ch == '？' || ch == '?' ||
                    ch == '！' || ch == '!' || ch == '～' || ch == '~' || ch == '—' || ch == '-' ||
                    ch == '"' || ch == '“' || ch == '”' || ch == '\'')
                    continue;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>去「套/套装」等修饰后的核心词（问句和候选名两边都过一遍再比）</summary>
        static string Core(string s)
        {
            string x = Clean(s);
            if (x.Length == 0) return "";
            x = x.Replace("套装", "").Replace("套", "");
            while (x.Length > 0 && (x[0] == '的' || x[0] == '了')) x = x.Substring(1);
            return x;
        }

        static int DigitOf(char c)
        {
            switch (c)
            {
                case '一': return 1; case '二': return 2; case '两': return 2; case '三': return 3;
                case '四': return 4; case '五': return 5; case '六': return 6;
                case '七': return 7; case '八': return 8; case '九': return 9; case '十': return 10;
                case 'Ⅰ': return 1; case 'Ⅱ': return 2; case 'Ⅲ': return 3; case 'Ⅳ': return 4;
                case 'Ⅴ': return 5; case 'Ⅵ': return 6; case 'Ⅶ': return 7; case 'Ⅷ': return 8;
                case 'Ⅸ': return 9; case 'Ⅹ': return 10;
            }
            return c >= '0' && c <= '9' ? (c - '0') : -1;
        }

        /// <summary>「4 / 四 / Ⅳ / 十」→ 数字</summary>
        static int NumOf(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int n;
            if (int.TryParse(s, out n)) return n;
            int v = 0;
            foreach (char c in s)
            {
                int d = DigitOf(c);
                if (d < 0) return 0;
                if (d == 10) { if (v == 0) v = 1; v *= 10; }
                else v = v * 10 + d;
            }
            return v;
        }

        // 「4阶」「四阶」「Ⅳ阶」统一认
        static readonly Regex TierRe = new Regex("([0-9]{1,2}|[一二三四五六七八九十]|[ⅠⅡⅢⅣⅤⅥⅦⅧⅨⅩ])阶");

        /// <summary>拆「传说火铳Ⅳ阶」→ body=传说火铳 / tier=4；没有阶的名词 tier=0</summary>
        static void SplitTier(string name, out string body, out int tier)
        {
            body = name ?? "";
            tier = 0;
            var m = TierRe.Match(body);
            if (m.Success && m.Index + m.Length == body.Length)
            {
                tier = NumOf(m.Groups[1].Value);
                body = body.Substring(0, m.Index);
            }
        }

        /// <summary>候选名与问句核心词的相似度：精确 100 / 问句含全名 / 只给了半截 / 逐字重合</summary>
        static int ScoreName(string q, string name)
        {
            if (q.Length == 0 || name.Length == 0) return 0;
            if (q == name) return 100;
            if (q.IndexOf(name, StringComparison.Ordinal) >= 0) return 88 + Math.Min(10, name.Length);
            if (name.IndexOf(q, StringComparison.Ordinal) >= 0)
                return q.Length >= 2 ? 68 + Math.Min(20, q.Length * 4) : 0;
            int hit = 0;
            foreach (char c in name) if (q.IndexOf(c) >= 0) hit++;
            double ratio = (double)hit / name.Length;
            if (hit >= 2 && ratio >= 0.6) return (int)(30 + ratio * 30);
            return 0;
        }

        /// <summary>在候选名里找最像的一个；score 低于 55 视为没认出来</summary>
        static string Best(string want, IEnumerable<string> cands, out int score)
        {
            score = 0;
            string want2 = Core(want);
            if (want2.Length == 0) return null;
            string best = null;
            foreach (var name in cands)
            {
                if (string.IsNullOrEmpty(name)) continue;
                int s = ScoreName(want2, Core(name));
                if (s > score) { score = s; best = name; }
            }
            return best;
        }

        // ==================== 套装 ====================
        static Dictionary<string, object> SetsMap()
        {
            Ensure();
            object o;
            if (_sets == null || !_sets.TryGetValue("sets", out o)) return null;
            return D(o);
        }

        static string SetInQuery(string q)
        {
            var sets = SetsMap();
            if (sets == null) return null;
            foreach (var name in sets.Keys.OrderByDescending(x => x.Length))
                if (q.IndexOf(name + "套", StringComparison.Ordinal) >= 0) return name;
            return null;
        }

        static string FindSetName(string want)
        {
            var sets = SetsMap();
            if (sets == null) return null;
            int sc;
            string hit = Best(want, sets.Keys, out sc);
            return sc >= 55 ? hit : null;
        }

        /// <summary>问句里点名的套装：先按完整名直接找，再退回正则抽「XX套」模糊找</summary>
        static string SetWord(string q)
        {
            string direct = SetInQuery(q);
            if (direct != null) return direct;
            var m = Regex.Match(q, "([\\u4e00-\\u9fa5A-Za-z·]{1,6})(?:套|套装)");
            if (m.Success) return FindSetName(m.Groups[1].Value);
            return null;
        }

        static Dictionary<string, object> FindSet(string want)
        {
            string name = FindSetName(want);
            var sets = SetsMap();
            if (name == null || sets == null) return null;
            return D(sets[name]);
        }

        /// <summary>套装「不含主手」的 T 级合计：五个部位（头/胸/裤/鞋/副手）各取最高可穿</summary>
        static int SetTierNoMainHand(Dictionary<string, object> set, out List<string> detail)
        {
            detail = new List<string>();
            int sum = 0;
            var pieces = D(set != null && set.ContainsKey("pieces") ? set["pieces"] : null);
            if (pieces == null) return 0;
            // 口径（用户确认）：「一套」= 头/胸/裤/鞋 4 件；戒指不带 T；副手因人而异，单独列
            foreach (var slot in new[] { "头盔", "胸甲", "裤子", "鞋子" })
            {
                object raw;
                if (!pieces.TryGetValue(slot, out raw)) continue;
                var p = D(raw);
                int t = p != null ? I(p.ContainsKey("tier") ? p["tier"] : 0) : 0;
                if (t <= 0) continue;
                sum += t;
                detail.Add(slot + " " + S(p, "name") + "(T" + t + ")");
            }
            return sum;
        }

        static int PieceTier(Dictionary<string, object> pieces, string slot, out string pieceName)
        {
            pieceName = "";
            if (pieces == null) return 0;
            object raw;
            if (!pieces.TryGetValue(slot, out raw)) return 0;
            var p = D(raw);
            if (p == null) return 0;
            pieceName = S(p, "name");
            return I(p.ContainsKey("tier") ? p["tier"] : 0);
        }

        static string SetClass(Dictionary<string, object> pieces)
        {
            if (pieces == null) return "";
            foreach (var slot in new[] { "头盔", "胸甲", "裤子", "鞋子", "主手", "副手" })
            {
                string nm;
                PieceTier(pieces, slot, out nm);
                var m = MetaOf(nm);
                if (m != null && !string.IsNullOrEmpty(m.cls)) return m.cls;
            }
            return "";
        }

        static string SetText(string name)
        {
            var sets = SetsMap();
            var set = sets != null && sets.ContainsKey(name) ? D(sets[name]) : null;
            if (set == null) return null;
            var pieces = D(set.ContainsKey("pieces") ? set["pieces"] : null);
            List<string> det;
            int sum = SetTierNoMainHand(set, out det);
            string cls = SetClass(pieces);
            int mainT, offT;
            string mainName, offName;
            mainT = PieceTier(pieces, "主手", out mainName);
            offT = PieceTier(pieces, "副手", out offName);

            var sb = new StringBuilder();
            sb.Append(name).Append("套（T").Append(sum > 0 ? (sum / 4) : 0);
            if (cls.Length > 0) sb.Append(" · ").Append(cls);
            sb.Append("）：一套 4 件（头/胸/裤/鞋）→ ").Append(sum).Append("T");
            foreach (var line in det) sb.Append("\n· ").Append(line);
            if (mainT > 0) sb.Append("\n· 主手 ").Append(mainName).Append(" T").Append(mainT).Append("（另算：含主手 ").Append(sum + mainT).Append("T）");
            if (offT > 0) sb.Append("\n· 副手 ").Append(offName).Append(" T").Append(offT).Append("（另算：含副手 ").Append(sum + offT).Append("T）");
            sb.Append("\n口径：一套 = 头/胸/裤/鞋 4 件；戒指不带 T，不计入。");
            return sb.ToString();
        }

        /// <summary>同 T 级的套装（给「T7套是多少T」用）</summary>
        static List<string> SetsAtTier(int t)
        {
            var r = new List<string>();
            var sets = SetsMap();
            if (sets == null) return r;
            foreach (var kv in sets)
            {
                object raw;
                if (!(kv.Value is Dictionary<string, object>)) continue;
                var s = (Dictionary<string, object>)kv.Value;
                if (!s.TryGetValue("tiers", out raw)) continue;
                bool hit = false;
                foreach (var it in (raw as System.Collections.IEnumerable) ?? new object[0])
                    if (I(it) == t) { hit = true; break; }
                if (hit) r.Add(kv.Key);
            }
            return r;
        }

        // ==================== 装备 ====================
        static Dictionary<string, Dictionary<string, object>> _eqRaw;
        static Dictionary<string, Dictionary<string, object>> EqRaw()
        {
            if (_eqRaw != null) return _eqRaw;
            lock (Gate)
            {
                if (_eqRaw != null) return _eqRaw;
                var map = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                try
                {
                    string t = Store.ReadStaticText("damage_equipment.json");
                    var root = string.IsNullOrEmpty(t) ? null : Store.Ser.Deserialize<Dictionary<string, object>>(t);
                    if (root != null)
                    {
                        foreach (var key in new[] { "equipment", "advanced" })
                        {
                            object b;
                            if (!root.TryGetValue(key, out b)) continue;
                            var dd = b as Dictionary<string, object>;
                            if (dd == null) continue;
                            foreach (var kv in dd)
                            {
                                var o = kv.Value as Dictionary<string, object>;
                                if (o != null && !map.ContainsKey(kv.Key)) map[kv.Key] = o;
                            }
                        }
                    }
                }
                catch (Exception ex) { _err += "damage_equipment:" + ex.Message + "；"; }
                _eqRaw = map;
                return _eqRaw;
            }
        }

        class EMeta
        {
            public string name = "", slot = "", cls = "", tier = "", wt = "", innate = "";
            public int armor, resistance, sharp, force, spell, hp;
        }

        static List<string> EquipNames()
        {
            return EqRaw().Keys.ToList();
        }

        static EMeta MetaOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            Dictionary<string, object> o;
            if (!EqRaw().TryGetValue(name, out o) || o == null) return null;
            var m = new EMeta();
            m.name = name;
            m.slot = S(o, "slot");
            m.cls = S(o, "class");
            m.tier = S(o, "tier");
            m.wt = S(o, "weaponType");
            m.innate = S(o, "innateEnchant");
            var st = D(o.ContainsKey("stats") ? o["stats"] : null);
            if (st != null)
            {
                m.armor = I(st.ContainsKey("armor") ? st["armor"] : 0);
                m.resistance = I(st.ContainsKey("resistance") ? st["resistance"] : 0);
                m.sharp = I(st.ContainsKey("sharp") ? st["sharp"] : 0);
                m.force = I(st.ContainsKey("force") ? st["force"] : 0);
                m.spell = I(st.ContainsKey("spell") ? st["spell"] : 0);
                m.hp = I(st.ContainsKey("hp") ? st["hp"] : 0);
            }
            return m;
        }

        static int TierNumber(string t)
        {
            if (string.IsNullOrEmpty(t)) return 0;
            t = t.Trim();
            if (t.Length > 1 && (t[0] == 't' || t[0] == 'T')) t = t.Substring(1);
            int n;
            return int.TryParse(t, out n) ? n : 0;
        }

        // 问句里要去掉的「问法词」——只用于找实体，不参与匹配
        static readonly string[] EquipNoise = new string[] {
            "天生附魔", "合成材料", "可出附魔", "是多少", "是什么", "属于什么", "第几阶", "几阶",
            "数据", "数值", "属性", "面板", "多少", "是啥", "怎么样", "怎样", "怎么", "属于",
            "力量", "护甲", "抗性", "耐久", "锋利", "法强", "生命", "合成", "材料", "能出", "附魔",
            "哪把好", "哪件好", "哪个好", "哪一把", "哪把", "哪件", "哪个", "比较好", "比较", "对比",
            "区别", "差多少", "强吗", "好吗", "行吗", "能做吗", "能打吗", "值不值", "值得", "最好",
            "好用", "厉害", "介绍", "图鉴", "什么", "一把", "这把", "这件", "装备", "想问", "想知道",
            "请问", "帮我", "一下"
        };

        static string StripNoise(string q)
        {
            string x = Clean(q);
            var list = new List<string>(EquipNoise);
            list.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
            foreach (var w in list) x = x.Replace(w, "");
            return x;
        }

        /// <summary>
        /// 认问句里的装备：先按「几阶」拆出目标阶，再拿剩余核心词跟装备名（去掉阶后缀）比。
        /// 返回按分数降序的候选；score 低于 55 的不要。
        /// </summary>
        static List<KeyValuePair<string, int>> ResolveEquipList(string q, out int tierWanted)
        {
            tierWanted = 0;
            var result = new List<KeyValuePair<string, int>>();
            string x = StripNoise(q);
            if (x.Length < 2) return result;
            var m = TierRe.Match(x);
            if (m.Success)
            {
                tierWanted = NumOf(m.Groups[1].Value);
                x = (x.Substring(0, m.Index) + x.Substring(m.Index + m.Length)).Trim();
            }
            if (x.Length < 2) return result;

            foreach (var name in EquipNames())
            {
                string body;
                int tier;
                SplitTier(name, out body, out tier);
                int s = ScoreName(x, body);
                if (s <= 0) continue;
                if (tierWanted > 0) s += (tier == tierWanted ? 25 : (tier == 0 ? -10 : -25));
                result.Add(new KeyValuePair<string, int>(name, s));
            }
            return result.OrderByDescending(kv => kv.Value)
                         .ThenByDescending(kv => kv.Key.Length)
                         .ToList();
        }

        /// <summary>单行摘要，给「可能是这几把」用</summary>
        static string EquipBrief(string name)
        {
            var e = MetaOf(name);
            if (e == null) return name;
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(e.slot)) parts.Add(e.slot);
            if (!string.IsNullOrEmpty(e.cls)) parts.Add(e.cls);
            int t = TierNumber(e.tier);
            if (t > 0) parts.Add("T" + t);
            if (e.armor > 0) parts.Add("护甲+" + e.armor);
            if (e.resistance > 0) parts.Add("抗性+" + e.resistance);
            if (e.force > 0) parts.Add("力量+" + e.force);
            if (e.sharp > 0) parts.Add("锋利+" + e.sharp);
            if (e.spell > 0) parts.Add("法强+" + e.spell);
            if (e.hp > 0) parts.Add("生命+" + e.hp);
            return name + "（" + string.Join(" · ", parts) + "）";
        }

        static List<string> StrList(object raw)
        {
            var r = new List<string>();
            if (raw == null) return r;
            foreach (var it in (raw as System.Collections.IEnumerable) ?? new object[0])
            {
                string s = Convert.ToString(it);
                if (!string.IsNullOrEmpty(s)) r.Add(s);
            }
            return r;
        }

        static Dictionary<string, object> EquipExtraMap(string name, string slot)
        {
            try
            {
                object det = EquipExtra.Detail(name, slot);
                return Store.Ser.Deserialize<Dictionary<string, object>>(Store.Ser.Serialize(det));
            }
            catch { return null; }
        }

        static List<string> EnchList(object raw, int take)
        {
            var r = new List<string>();
            if (raw == null) return r;
            foreach (var it in (raw as System.Collections.IEnumerable) ?? new object[0])
            {
                if (r.Count >= take) break;
                var m = it as Dictionary<string, object>;
                if (m == null) continue;
                string n = S(m, "name");
                if (n.Length == 0) continue;
                string pct = S(m, "pct");
                r.Add(string.IsNullOrEmpty(pct) ? n : n + " " + pct + "%");
            }
            return r;
        }

        /// <summary>装备详情文本：部位/职业/阶/四维 + 天生附魔 + 合成材料 + 可出附魔</summary>
        static string EquipText(string name)
        {
            var e = MetaOf(name);
            if (e == null) return null;
            string slot = e.slot ?? "";
            string cls = e.cls ?? "";
            int t = TierNumber(e.tier);

            var sb = new StringBuilder();
            sb.Append(name).Append("：");
            sb.Append(slot.Length > 0 ? slot : "部位未收录");
            if (cls.Length > 0) sb.Append(" · ").Append(cls);
            if (t > 0) sb.Append(" · T").Append(t);
            if (!string.IsNullOrEmpty(e.wt)) sb.Append(" · ").Append(e.wt);
            sb.Append("\n");

            var parts = new List<string>();
            if (e.armor > 0) parts.Add("护甲 +" + e.armor);
            if (e.resistance > 0) parts.Add("抗性 +" + e.resistance);
            if (e.force > 0) parts.Add("力量 +" + e.force);
            if (e.sharp > 0) parts.Add("锋利 +" + e.sharp);
            if (e.spell > 0) parts.Add("法强 +" + e.spell);
            if (e.hp > 0) parts.Add("生命 +" + e.hp);
            sb.Append(parts.Count > 0 ? string.Join(" · ", parts) : "基础属性：表里六项都是 0");
            if (!string.IsNullOrEmpty(e.innate)) sb.Append("\n天生附魔：").Append(e.innate);

            var detail = EquipExtraMap(name, slot);
            if (detail != null)
            {
                var craft = StrList(detail.ContainsKey("craft") ? detail["craft"] : null);
                sb.Append("\n合成材料：").Append(craft.Count > 0 ? string.Join(" + ", craft) : "未收录（数据摘要 2.3.1.3 里没有这条）");
                var ench = EnchList(detail.ContainsKey("enchants") ? detail["enchants"] : null, 6);
                if (ench.Count > 0)
                {
                    sb.Append("\n可出附魔（").Append(slot.Length > 0 ? slot : "该部位").Append(" · 相对占比前 ").Append(ench.Count).Append("）：")
                      .Append(string.Join("、", ench));
                    sb.Append("\n（相对占比来自本体附魔表 1113 条；绝对掉率还缺「属性条数权重表」，不报绝对概率）");
                }
            }
            return sb.ToString();
        }

        // ==================== 实体优先：先抽实体，再拼事实 ====================
        // 规矩：问句怎么组织都行，只要句子里有实体（套装/装备/副本/首领/T级），就按实体查表；
        //       问法词只决定先展示哪一段，不决定「能不能答」。

        static List<string> AllSets(string q)
        {
            var r = new List<string>();
            var sets = SetsMap();
            if (sets == null) return r;
            foreach (var name in sets.Keys.OrderByDescending(x => x.Length))
                if ((q.IndexOf(name + "套装", StringComparison.Ordinal) >= 0 ||
                     q.IndexOf(name + "套", StringComparison.Ordinal) >= 0) && !r.Contains(name))
                    r.Add(name);
            if (r.Count == 0)
            {
                string w = Regex.Match(q, "([\\u4e00-\\u9fa5A-Za-z·]{2,6})(?:套|套装)").Groups[1].Value;
                string hit = w.Length > 0 ? FindSetName(w) : null;
                if (hit == null)
                {
                    // 只认「整句话就是一个套装名」（「毁灭」）或明确带「套」的写法；
                    // 「毁灭头盔能做吗」这种不要因为含「毁灭」就当成套装。
                    int sc;
                    string core = StripNoise(q);
                    hit = Best(core, sets.Keys, out sc);
                    bool whole = hit != null && Core(core) == Core(hit);
                    if (!whole || sc < 85) hit = null;
                }
                if (hit != null) r.Add(hit);
            }
            return r;
        }

        static List<string> AllEquips(string q)
        {
            var r = new List<string>();
            string qc = Clean(q);
            foreach (var name in EquipNames().OrderByDescending(x => x.Length))
                if (qc.IndexOf(name, StringComparison.Ordinal) >= 0 && !r.Contains(name)) r.Add(name);
            foreach (Match m in TierRe.Matches(q))
            {
                int want = NumOf(m.Groups[1].Value);
                if (want <= 0 || want > 9) continue;
                string noun = "";
                string after = q.Substring(m.Index + m.Length);
                foreach (char c in after)
                {
                    if (noun.Length >= 5) break;
                    if (c == '和' || c == '与' || c == '阶' || c == '差' || c == '比' || c == '多' || c == '少' ||
                        c == '属' || c == '数' || c == '哪' || c == '价' || c == '钱' || c == '值' || c == '格' ||
                        c == '获' || c == '取' || c == '来' || c == '源' || c == '掉' || c == '技' || c == '机' ||
                        c == '制' || c == '原' || c == '合' || c == '材' || c == '附' || c == '魔' ||
                        c == '的' || c == '是' || c == '有' || c == '能' || c == '会' || c == '用' || c == '怎' ||
                        c == '，' || c == '。' || c == '；' || c == '、' ||
                        char.IsWhiteSpace(c)) break;
                    noun += c;
                }
                if (noun.Length < 2)
                {
                    string before = q.Substring(0, m.Index);
                    noun = Regex.Match(before, "([\\u4e00-\\u9fa5A-Za-z·]{2,5})$").Groups[1].Value;
                }
                if (noun.Length < 2) continue;
                string pick = null;
                foreach (var name in EquipNames())
                {
                    string body;
                    int tier;
                    SplitTier(name, out body, out tier);
                    if (tier == want && body.IndexOf(noun, StringComparison.Ordinal) >= 0) { pick = name; break; }
                }
                if (pick != null && !r.Contains(pick)) r.Add(pick);
            }
            return r;
        }

        static List<Dictionary<string, object>> FindDungeons(string q)
        {
            var rows = LimitRows();
            var hit = new List<Dictionary<string, object>>();
            foreach (var r in rows)
            {
                string d = S(r, "dungeon"), b = S(r, "boss");
                bool ok = (d.Length > 0 && q.IndexOf(d, StringComparison.Ordinal) >= 0) ||
                          (b.Length >= 2 && q.IndexOf(b, StringComparison.Ordinal) >= 0);
                if (!ok)
                    foreach (var kv in DunAlias)
                        if (d == kv.Value && q.IndexOf(kv.Key, StringComparison.Ordinal) >= 0) { ok = true; break; }
                if (ok) hit.Add(r);
            }
            if (hit.Count > 1 && q.IndexOf("三人", StringComparison.Ordinal) >= 0)
            {
                var only3 = hit.Where(r => S(r, "boss").Contains("三人")).ToList();
                if (only3.Count > 0) hit = only3;
            }
            return hit;
        }

        static int TierOfQuery(string q)
        {
            var m = Regex.Match(q, "([0-9]{1,2})\\s*[Tt](?![级阶])");
            if (m.Success) return Convert.ToInt32(m.Groups[1].Value);
            m = Regex.Match(q, "[Tt]([0-9]{1,2})");
            return m.Success ? Convert.ToInt32(m.Groups[1].Value) : 0;
        }

        static string Verdict(int t, int lim)
        {
            return t >= lim
                ? "✅ 够（" + t + "T ≥ 限制 " + lim + "T）"
                : "❌ 不够（" + t + "T < 限制 " + lim + "T，差 " + (lim - t) + "T）";
        }

        static string SetBriefLine(string name)
        {
            var sets = SetsMap();
            var set = sets != null && sets.ContainsKey(name) ? D(sets[name]) : null;
            if (set == null) return name;
            var pieces = D(set.ContainsKey("pieces") ? set["pieces"] : null);
            List<string> det;
            int sum = SetTierNoMainHand(set, out det);
            string cls = SetClass(pieces);
            string mainName, offName;
            int mainT = PieceTier(pieces, "主手", out mainName);
            int offT = PieceTier(pieces, "副手", out offName);
            string s = name + "套：T" + (sum > 0 ? (sum / 4) : 0) + (cls.Length > 0 ? " · " + cls : "") +
                       " · 一套 4 件 " + sum + "T";
            if (mainT > 0) s += "；主手 " + mainName + " T" + mainT;
            if (offT > 0) s += "；副手 " + offName + " T" + offT;
            return s;
        }

        static string DungeonLine(Dictionary<string, object> row)
        {
            int lim = I(row.ContainsKey("limitT") ? row["limitT"] : 0);
            string line = S(row, "dungeon") + " · " + S(row, "boss") + "：限制 " + lim + "T（不含主手）";
            string def = S(row, "defTier");
            if (def.Length > 0) line += "，防御档 " + def;
            return line;
        }

        static string TierLine(int t)
        {
            int eq = t <= 8 ? t * 4 : t;   // 「T7」按四件套折 28T；「18T」按总 T 算
            var rows = LimitRows();
            var can = rows.Where(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0) <= eq)
                          .OrderByDescending(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0)).ToList();
            var no = rows.Where(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0) > eq)
                         .OrderBy(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0)).Take(3).ToList();
            var sb = new StringBuilder();
            if (t <= 8)
                sb.Append("T").Append(t).Append("：一套 4 件约 ").Append(eq).Append("T（T").Append(t).Append(" 不是 ").Append(t).Append("T）。");
            else
                sb.Append(t).Append("T：");
            sb.Append("限制 ≤ ").Append(eq).Append("T 的本：");
            if (can.Count == 0) sb.Append("没有（表里最低门槛 ").Append(rows.Count > 0 ? I(rows.Min(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0))) : 0).Append("T）");
            else sb.Append("\n").Append(string.Join("\n", can.Take(8).Select(r => "· " + S(r, "dungeon") + " · " + S(r, "boss") + "（" + I(r["limitT"]) + "T）")));
            if (no.Count > 0)
                sb.Append("\n进不去（门槛更高）：" + string.Join("、", no.Select(r => S(r, "dungeon") + "·" + S(r, "boss") + "(" + I(r["limitT"]) + "T)")));
            sb.Append("\n（这是进入门槛；T压 另问「X套打Y T压多少」）");
            return sb.ToString();
        }

        /// <summary>把句子里抽到的实体拼成事实回答；一个实体都没有才返回 null</summary>
        static object EntityAnswer(string q)
        {
            var sets = AllSets(q);
            var equips = AllEquips(q);
            var duns = FindDungeons(q);
            int t = TierOfQuery(q);
            var blocks = new List<string>();
            var sources = new List<string>();
            string intent = "entity";

            if (sets.Count >= 2)
            {
                var lines = new List<string>();
                foreach (var s in sets.Take(4)) lines.Add("· " + SetBriefLine(s));
                blocks.Add("你问的几套（并列数据，不评强弱）：\n" + string.Join("\n", lines) +
                           "\n（要看某一套的逐件/副手/能打什么，单独问「" + sets[0] + "套能打什么」）");
                sources.Add("套装表 equip_sets.json");
                intent = "set_compare";
            }
            else if (sets.Count == 1)
            {
                string s0 = sets[0];
                string text = SetText(s0);
                if (text == null) text = SetBriefLine(s0);
                var setsMap = SetsMap();
                var set = setsMap != null && setsMap.ContainsKey(s0) ? D(setsMap[s0]) : null;
                bool askEnter = Regex.IsMatch(q, "能打|能进|够不够|够吗|进得|打得|门槛|限制|能不能进");
                if (duns.Count > 0 && set != null && askEnter)
                {
                    var pieces = D(set.ContainsKey("pieces") ? set["pieces"] : null);
                    string nm;
                    int offT = PieceTier(pieces, "副手", out nm);
                    List<string> det;
                    int sum = SetTierNoMainHand(set, out det);
                    var lines = new List<string>();
                    foreach (var row in duns.Take(3))
                    {
                        int lim = I(row.ContainsKey("limitT") ? row["limitT"] : 0);
                        lines.Add("· " + DungeonLine(row) + " → " + s0 + "套 4 件 " + sum + "T / 含副手 " + (sum + offT) + "T：" + Verdict(sum + offT, lim));
                    }
                    text += "\n" + string.Join("\n", lines);
                }
                blocks.Add(text);
                sources.Add("套装表 + 副本限制表");
                intent = "set_info";
            }

            if (equips.Count >= 2)
            {
                var lines = new List<string>();
                foreach (var e in equips.Take(4)) lines.Add("· " + EquipBrief(e));
                blocks.Add("你问的几件（并列数据）：\n" + string.Join("\n", lines) +
                           "\n（要看完整属性/合成/附魔，单独问「" + equips[0] + "属性」）");
                sources.Add("装备表 damage_equipment.json");
                intent = "equip_compare";
            }
            else if (equips.Count == 1)
            {
                blocks.Add(EquipText(equips[0]));
                sources.Add("装备表 + 数据摘要 + 附魔表");
                intent = "equip_info";
            }
            else if (sets.Count == 0 && t > 0)
            {
                blocks.Add(TierLine(t));
                sources.Add("数据摘要 4.0.4.1 副本限制");
                intent = "tier_info";
            }

            if (duns.Count > 0 && sets.Count == 0)
            {
                var lines = new List<string>();
                foreach (var row in duns.Take(4)) lines.Add("· " + DungeonLine(row));
                blocks.Add("副本门槛：\n" + string.Join("\n", lines) + "\n（这是进入门槛，不是 T压）");
                sources.Add("damage_tp_limits.json（4.0.4.1 / 4.0.4.2）");
                intent = duns.Count > 1 ? "dungeon_info" : "dungeon_info";
            }

            if (blocks.Count == 0) return null;

            // 问到的属性本地没有：明确说「未收录」，不要沉默，也不要拿别的属性顶替
            var attrKeys = ParseAttrs(q);
            var notes = new List<string>();
            foreach (var key in attrKeys)
            {
                bool hasSet = sets.Count > 0, hasEq = equips.Count > 0, hasDun = duns.Count > 0;
                switch (key)
                {
                    case "source":
                        notes.Add("获取方式：未收录（本地没有掉落/产出/获取表）");
                        break;
                    case "price":
                        notes.Add("价格：未收录");
                        break;
                    case "skill":
                        notes.Add("技能：未收录（本地表没有技能说明）");
                        break;
                    case "mechanic":
                        notes.Add("机制/打法：未收录（本地只收数值）");
                        break;
                    case "craft":
                        if (hasSet && !hasEq) notes.Add("合成材料：套装不单独收录，单件问「" + sets[0] + "头盔合成」");
                        break;
                    case "enchant":
                        if (hasSet && !hasEq) notes.Add("附魔：套装不单独收录，单件问「" + sets[0] + "头盔附魔」");
                        break;
                    case "limit":
                        if (hasSet && !hasDun) notes.Add("套装本身没有进入门槛；门槛在副本上，问「" + sets[0] + "套打无尽够吗」");
                        break;
                }
            }
            if (notes.Count > 0) blocks.Add(string.Join("\n", notes));

            return new
            {
                ok = true, intent = intent, mode = "rules", trust = "exact",
                answer = string.Join("\n\n", blocks),
                source = string.Join("；", sources.Distinct().ToArray())
            };
        }

        // ==================== 属性格子（问法 → 固定属性 key） ====================
        // 存的是「实体 × 属性」，不是「问法 → 答案」：同一实体下，几十种问法归一成十几个 key。
        static readonly string[] AttrKeys = new[] {
            "tier", "stats", "craft", "source", "usage", "limit", "class", "slot",
            "enchant", "skill", "mechanic", "price", "pieces"
        };

        static List<string> ParseAttrs(string q)
        {
            var a = new List<string>();
            if (Regex.IsMatch(q, "多少\\s*[Tt]|[几几]\\s*[Tt]|[Tt]\\s*几|什么\\s*[Tt]|几级|多少级|什么级别|什么档次")) a.Add("tier");
            if (Regex.IsMatch(q, "属性|面板|数据|数值|力量|护甲|抗性|生命|锋利|法强|耐久")) a.Add("stats");
            if (Regex.IsMatch(q, "合成|材料|配方|怎么做|需要什么|要什么")) a.Add("craft");
            if (Regex.IsMatch(q, "咋搞|哪搞|哪里搞|怎么搞|怎么弄|怎么得|哪里得|哪出|哪里挖|怎么挖|掉落|来源|获取|获得|哪里刷|打什么掉|产出")) a.Add("source");
            if (Regex.IsMatch(q, "能打|打什么|适合|干啥|干什么|有啥用|用途|能进|能穿")) a.Add("usage");
            if (Regex.IsMatch(q, "门槛|限制|要求")) a.Add("limit");
            if (Regex.IsMatch(q, "职业|谁用|什么人用|属于什么|属于哪")) a.Add("class");
            if (Regex.IsMatch(q, "部位|槽位|哪个部位")) a.Add("slot");
            if (Regex.IsMatch(q, "附魔|词条|能出什么")) a.Add("enchant");
            if (Regex.IsMatch(q, "技能|招式")) a.Add("skill");
            if (Regex.IsMatch(q, "机制|打法|攻略|原理|怎么打|怎么过|技巧|套路")) a.Add("mechanic");
            if (Regex.IsMatch(q, "价格|多少钱|值多少|卖多少")) a.Add("price");
            if (Regex.IsMatch(q, "几件|构成|组成|哪些部位|有哪些件")) a.Add("pieces");
            // 「能打什么」比「打什么掉」更像用途
            if (a.Contains("usage") && a.Contains("source") && Regex.IsMatch(q, "打什么掉")) a.Remove("usage");
            return a;
        }

        static string AttrLabel(string key)
        {
            switch (key)
            {
                case "tier": return "T级";
                case "stats": return "属性";
                case "craft": return "合成材料";
                case "source": return "获取方式";
                case "usage": return "能打/用途";
                case "limit": return "门槛";
                case "class": return "职业";
                case "slot": return "部位";
                case "enchant": return "附魔";
                case "skill": return "技能";
                case "mechanic": return "机制/打法";
                case "price": return "价格";
                case "pieces": return "件数/构成";
            }
            return key;
        }

        static Dictionary<string, List<List<string>>> _tableCache = new Dictionary<string, List<List<string>>>();

        static List<List<string>> TableRows(string title)
        {
            if (_tableCache.ContainsKey(title)) return _tableCache[title];
            var rows = new List<List<string>>();
            try
            {
                string t = Store.ReadStaticText("databrief_tables.json");
                var root = string.IsNullOrEmpty(t) ? null : Store.Ser.Deserialize<Dictionary<string, object>>(t);
                object arr;
                if (root != null && root.TryGetValue("tables", out arr))
                    foreach (var it in (arr as System.Collections.IEnumerable) ?? new object[0])
                    {
                        var tab = it as Dictionary<string, object>;
                        if (tab == null) continue;
                        if (Convert.ToString(tab["title"]) != title) continue;
                        object data;
                        if (tab.TryGetValue("data", out data))
                            foreach (var r in (data as System.Collections.IEnumerable) ?? new object[0])
                            {
                                var cells = r as System.Collections.IEnumerable;
                                if (cells == null) continue;
                                var list = new List<string>();
                                foreach (var c in cells) list.Add(Convert.ToString(c) ?? "");
                                rows.Add(list);
                            }
                        break;
                    }
            }
            catch { }
            _tableCache[title] = rows;
            return rows;
        }

        /// <summary>技能问题：先查「传说武器被动技能」「技能说明」两张表，查不到返回 null</summary>
        static string SkillText(string q)
        {
            var passive = TableRows("Ⅳ/Ⅴ阶传说武器被动技能");
            string target = null;
            foreach (var e in AllEquips(q))
            {
                string body;
                int tier;
                SplitTier(e, out body, out tier);
                if (body.Length >= 2) { target = body; break; }
            }
            if (target == null && q.IndexOf("铳", StringComparison.Ordinal) >= 0) target = "传说火铳";
            if (target == null)
                foreach (var name in EquipNames())
                {
                    string body;
                    int tier;
                    SplitTier(name, out body, out tier);
                    if (body.Length >= 2 && q.IndexOf(body, StringComparison.Ordinal) >= 0) { target = body; break; }
                }
            if (target != null)
            {
                var hits = passive.Where(r => r.Count >= 2 && r[0].IndexOf(target, StringComparison.Ordinal) >= 0).Take(3).ToList();
                if (hits.Count > 0)
                {
                    var sb = new StringBuilder();
                    sb.Append(target).Append(" 的被动技能：");
                    foreach (var r in hits)
                        sb.Append("\n· ").Append(r[0]).Append(" · ").Append(r.Count > 1 ? r[1] : "")
                          .Append("：").Append(r.Count > 2 ? r[2] : "");
                    return sb.ToString();
                }
            }
            var skills = TableRows("技能说明");
            var names = skills.Select(r => r.Count > 0 ? r[0] : "").Distinct().Where(x => x.Length >= 2).ToList();
            foreach (var n in names)
                if (q.IndexOf(n, StringComparison.Ordinal) >= 0)
                {
                    var hits = skills.Where(r => r.Count > 0 && r[0] == n).Take(5).ToList();
                    if (hits.Count == 0) continue;
                    var sb = new StringBuilder();
                    sb.Append(n).Append("：");
                    foreach (var r in hits) sb.Append("\n· ").Append(r.Count > 1 ? r[1] : "");
                    return sb.ToString();
                }
            return null;
        }

        static string WeaponOf(string name)
        {
            Dictionary<string, object> o;
            if (EqRaw().TryGetValue(name, out o)) return S(o, "weaponType");
            return "";
        }

        static string EquipListText(string kw)
        {
            var rows = new List<Damage.Equip>();
            foreach (var e in Damage.Equips())
            {
                string w = WeaponOf(e.name);
                bool hit = string.IsNullOrEmpty(kw) ||
                           e.name.IndexOf(kw, StringComparison.Ordinal) >= 0 ||
                           (w.Length > 0 && w.IndexOf(kw, StringComparison.Ordinal) >= 0) ||
                           (!string.IsNullOrEmpty(e.cls) && e.cls.IndexOf(kw, StringComparison.Ordinal) >= 0);
                if (hit) rows.Add(e);
            }
            if (rows.Count == 0) return null;
            var sb = new StringBuilder();
            sb.Append(kw.Length > 0 ? kw + " 相关装备" : "装备").Append("（").Append(rows.Count).Append(" 件）：");
            foreach (var slot in new[] { "主手", "副手", "头盔", "胸甲", "裤子", "鞋子" })
            {
                var list = rows.Where(x => x.slot == slot).OrderBy(x => TierNumber(x.tier)).ToList();
                if (list.Count == 0) continue;
                sb.Append("\n").Append(slot).Append("：");
                sb.Append(string.Join("、", list.Select(x => x.name + "(T" + TierNumber(x.tier) + ")").ToArray()));
            }
            return sb.ToString();
        }

        static string FairySetsText()        {
            try
            {
                string t = Store.ReadStaticText("equip_meta.json");
                var root = string.IsNullOrEmpty(t) ? null : Store.Ser.Deserialize<Dictionary<string, object>>(t);
                var fe = root != null && root.ContainsKey("fairy_equip.sets") ? D(root["fairy_equip.sets"]) : null;
                if (fe == null) return "精灵装备：本地表里没有这一项";
                var sb = new StringBuilder("精灵装备（4 套）：");
                foreach (var kv in fe)
                {
                    var s = D(kv.Value);
                    if (s == null) continue;
                    sb.Append("\n· ").Append(kv.Key).Append(" → ").Append(S(s, "setName"));
                    string desc = S(s, "setDesc");
                    if (desc.Length > 0) sb.Append("：").Append(desc);
                    string fairies = S(s, "fairies");
                    if (fairies.Length > 0) sb.Append("\n  精灵：").Append(fairies);
                }
                return sb.ToString();
            }
            catch (Exception ex) { return "精灵装备：读取失败 " + ex.Message; }
        }

        // ==================== 自带闲聊（不依赖模型、不联网） ====================
        // 定位：软件自带的「简单聊天」，只处理寒暄/身份/情绪这类，不冒充百科，也不编数值。
        static object Talk(string text)
        {
            return new { ok = true, intent = "smalltalk", mode = "rules", answer = text, source = "本地闲聊（规则，不联网）" };
        }

        static object SmallTalk(string q)
        {
            string x = (q ?? "").Trim().ToLowerInvariant();
            string c = Regex.Replace(x, "[\\s,.!?。，！？~～、]+", "");
            if (c.Length == 0 || c.Length > 20) return null;

            if (Regex.IsMatch(c, "^(你好|您好|哈喽|嗨|hello|hi|在吗|在么|在不在|有人吗|早上好|中午好|下午好|晚上好|早安|晚安|早|早啊)$"))
                return Talk("你好呀，我是奶块助手 👋\n本地能查：套装 T 级、装备属性/合成、副本门槛、T 压、附魔、在线人数、数值百科。\n本地表里没有的（版本更新、活动、攻略站），勾着「联网」我就去网上找，并且会贴出处。\n想聊两句也行——数值不编。");

            if (Regex.IsMatch(c, "^(你是谁|你叫什么|你是什么|你是什么东西|介绍一下自己|介绍下自己|你能做什么|你会什么|你能干嘛|能干嘛|有什么功能|怎么用|你会啥)$"))
                return Talk("我是奶块助手，住在 NkHub 里。\n本地能查：套装多少T / 套装属于什么 / 能打什么本 / 装备属性与合成 / 副本门槛 / T压 / 附魔 / 在线人数 / 数值百科。\n本地没收录的，开着「联网」我会去网上搜，并给出处链接；数值仍以本地表为准。");

            if (Regex.IsMatch(c, "^(谢谢|谢谢你|多谢|感谢|辛苦了|谢了|thanks|thx|thankyou)$"))
                return Talk("不客气～ 数值都是从本地表里查的，能帮上就好。\n还有想问的套装/装备/副本，直接说名字就行。");

            if (Regex.IsMatch(c, "^(对不起|抱歉|不好意思|是我错了)$"))
                return Talk("没事没事，问得不清楚也正常。\n把套装名、装备名或副本名带上，我一般都能查到。");

            if (Regex.IsMatch(c, "^(再见|拜拜|拜|晚安|先走了|下了|回头聊|bye|goodbye)$"))
                return Talk(c.IndexOf("晚安") >= 0 ? "晚安，早点休息 🌙\n明天想起来再问我，数据都在本地。" : "回头见～ 有事随时叫我。");

            if (Regex.IsMatch(c, "厉害|牛啊|牛逼|好棒|真棒|聪明|好用|不错|可以啊"))
                return Talk("谢谢夸奖 🙂 不过准确的是本地数据表，不是我会算——我负责把问题对上表。");

            if (Regex.IsMatch(c, "笨|垃圾|没用|傻|差劲|好烂|废物|人工智障"))
                return Talk("抱歉，我确实只是个本地规则助手，不会推理。\n把问题说具体点（带套装名/装备名/副本名），我大概率能查到；查不到我会直说。");

            if (Regex.IsMatch(c, "好累|累了|好烦|烦死|难受|不开心|好无聊|无聊|压力大|emo|好难"))
                return Talk("辛苦啦，先歇会儿。\n要是想换换脑子，可以问我点游戏里的东西（套装、装备、副本门槛），或者干脆聊两句也行。");

            if (Regex.IsMatch(c, "好开心|开心|高兴|太好了|爽"))
                return Talk("那挺好呀 😄 有什么想查的顺手问问？");

            if (Regex.IsMatch(c, "几点|现在时间|几号|星期几|今天日期|现在日期"))
                return Talk("本机时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "（" +
                            new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }[(int)DateTime.Now.DayOfWeek] + "）");

            if (Regex.IsMatch(c, "天气|下雨|气温|下雪|冷不冷|热不热"))
                return Talk("本地表里不存天气。\n面板上勾着「联网」的话，再问我一次，我就去网上找；没勾就看不到实时天气。");

            if (Regex.IsMatch(c, "吃了吗|吃饭了吗|睡了吗|在干嘛|在干什么|干嘛呢"))
                return Talk("我在本地待命呢，不吃饭也不睡觉 🙂\n有套装/装备/副本的问题直接问就行。");

            if (Regex.IsMatch(c, "讲个笑话|来个笑话|说个笑话|笑话"))
                return Talk("来个奶块味的：\n「为什么毁灭套打无尽之海总差一口气？」\n「因为它只有 4 件，第 5 件在你钱包里。」\n（数值还是要查表，笑话不用。）");

            if (Regex.IsMatch(c, "^(嗯|哦|噢|好|好的|行|可以|知道了|收到|ok|okay)$"))
                return Talk("好，想到了再问我～");

            return null;
        }

        // ==================== 副本门槛表 ====================
        static List<Dictionary<string, object>> LimitRows()
        {
            Ensure();
            var rows = new List<Dictionary<string, object>>();
            object arr;
            if (_limits == null || !_limits.TryGetValue("rows", out arr)) return rows;
            foreach (var it in (arr as System.Collections.IEnumerable) ?? new object[0])
            {
                var d = it as Dictionary<string, object>;
                if (d != null) rows.Add(d);
            }
            return rows;
        }

        // 常见简称 → 正式名（"无尽3人"、"群星三人" 这类）
        static readonly Dictionary<string, string> DunAlias = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "无尽", "无尽之海" }, { "群星", "群星之界" }, { "尼伯", "尼伯龙根" }, { "遗忘", "遗忘之境" },
            { "炽热", "炽热大陆" }, { "极寒", "极寒之境" }, { "艾芙", "艾芙海姆" }, { "无界", "无界之地" },
            { "暮色", "暮色森林" }, { "米德", "米德加德" }
        };

        /// <summary>把口语归一：3人→三人本、裸数字T→T级、去掉「本/副本」</summary>
        static string Normalize(string q)
        {
            if (string.IsNullOrEmpty(q)) return "";
            string x = q.Replace("３", "3");
            x = Regex.Replace(x, "([0-9]+)人", "三人本");   // 只用于三人本这一类
            x = Regex.Replace(x, "[Tt]\\s*压", "T级要求");
            return x;
        }

        // ==================== 主入口 ====================
        public static object Ask(Dictionary<string, object> d)
        {
            Ensure();
            string q = (d != null && d.ContainsKey("q")) ? Convert.ToString(d["q"]) : "";
            q = (q ?? "").Trim();
            if (q.Length == 0) return new { ok = false, error = "问题为空" };

            // v0.30：前端开着「联网」时，本地本来就不存的实时信息直接让位给联网搜索，
            // 不要回一句「我不联网」把用户堵死。
            bool webOn = d != null && d.ContainsKey("web") && Convert.ToBoolean(d["web"]);
            if (webOn && Regex.IsMatch(q, "天气|气温|降水|下雨|下雪|新闻|公告|最近更新|更新内容|更新了|版本更新|活动|比赛|赛季|开服|停服|维护"))
                return new
                {
                    ok = false, intent = "web_realtime", mode = "rules",
                    error = "本地不存这类实时信息",
                    hint = "已交给联网搜索"
                };

            try
            {
                // 技能/被动：数据摘要里有「Ⅳ/Ⅴ阶传说武器被动技能」「技能说明」两张表，优先查它们
                if (Regex.IsMatch(q, "技能|招式|被动"))
                {
                    string sk = SkillText(q);
                    if (sk != null)
                        return new { ok = true, intent = "skill", mode = "rules", trust = "exact",
                                     answer = sk,
                                     source = "数据摘要「Ⅳ/Ⅴ阶传说武器被动技能」/「技能说明」" };
                    string siteSk = WikiSite.Render(q, 3);
                    if (siteSk != null)
                        return new { ok = true, intent = "wiki_site", mode = "rules", trust = "exact",
                                     answer = siteSk,
                                     source = "nkwiki.cc 全站 " + WikiSite.Count + " 篇（抓取内化到 wiki_site.json）" };
                    return new { ok = false, intent = "skill", mode = "rules",
                                 error = "技能说明：本地表里没有这条",
                                 hint = "本地有「传说武器被动技能」「技能说明」两张表；说清武器名（如传说火铳Ⅳ阶）或技能名（如龙吼）我再查。" };
                }

                // 装备列表/过滤：按武器类型/职业/名字列（规则直答，不交给模型）
                if (Regex.IsMatch(q, "装备有哪些|有哪些装备|都有什么装备|有什么装备|装备列表|列.{0,4}装备|哪些装备"))
                {
                    string kw = "";
                    foreach (var k in new[] { "猎魔", "魔导", "龙骑", "剑盾", "刃剑", "召唤", "占星", "射手", "骑士", "法师", "精灵" })
                        if (q.IndexOf(k, StringComparison.Ordinal) >= 0) { kw = k; break; }
                    string text = EquipListText(kw);
                    if (text != null)
                        return new { ok = true, intent = "equip_list", mode = "rules", trust = "exact",
                                     answer = text, source = "装备表 damage_equipment.json（按武器类型/职业过滤）" };
                }

                // 界面主题：规则直接给动作，前端执行（别交给模型，避免卡住）
                if (Regex.IsMatch(q, "背景|主题|界面|皮肤|白天|夜间|暗色|亮色"))
                {
                    bool toLight = Regex.IsMatch(q, "白|亮|白天|浅色|明亮");
                    bool toDark = Regex.IsMatch(q, "黑|暗|夜间|深色");
                    if (toLight != toDark)
                        return new
                        {
                            ok = true, intent = "theme", mode = "rules", action = "theme",
                            value = toLight ? "light" : "dark",
                            answer = "已切换成" + (toLight ? "白色（浅色）" : "黑色（深色）") + "主题。"
                        };
                }

                // ① 在线人数
                if (Regex.IsMatch(q, "在线|多少人在|全服状态|哪个服满"))
                {
                    var st = AiBridge.State();
                    var js = Store.Ser.Serialize(st);
                    var root = Store.Ser.Deserialize<Dictionary<string, object>>(js);
                    var sv = root != null && root.ContainsKey("servers") ? D(root["servers"]) : null;
                    int total = sv != null ? I(sv.ContainsKey("onlineTotal") ? sv["onlineTotal"] : 0) : 0;
                    int cnt = sv != null ? I(sv.ContainsKey("count") ? sv["count"] : 0) : 0;
                    object rows;
                    var list = new List<string>();
                    if (sv != null && sv.TryGetValue("rows", out rows))
                        foreach (var it in (rows as System.Collections.IEnumerable) ?? new object[0])
                        {
                            var r = D(it); if (r == null) continue;
                            list.Add(S(r, "name") + " " + I(r.ContainsKey("online") ? r["online"] : 0) + " 人");
                        }
                    return new
                    {
                        ok = true, intent = "online", mode = "rules", trust = "exact",
                        answer = "当前在线 " + cnt + " 个区服、合计 " + total + " 人：\n" + string.Join("\n", list.Take(12)),
                        source = "官方 serverlist 接口（实时拉取）"
                    };
                }

                // ② T压（副本按 T 级给的额外易伤 + 破甲 + 防御档）——和「副本限制 / 进不进得去」是两回事
                //    用户 2026-11-29 纠正过：T压 ≠ 副本进入门槛
                if (Regex.IsMatch(q, "T压|t压|压多少|削减|T级压制|等级压制|压制多少"))
                {
                    int equipT = -1, mainT = 0;
                    string eqNote = "";
                    var setM = Regex.Match(q, "([\\u4e00-\\u9fa5A-Za-z·]{1,8})(?:套|套装)");
                    if (setM.Success)
                    {
                        var set0 = FindSet(setM.Groups[1].Value);
                        if (set0 != null)
                        {
                            List<string> det;
                            int s = SetTierNoMainHand(set0, out det);
                            if (s > 0) { equipT = s; eqNote = setM.Groups[1].Value + "套（" + string.Join("+", det) + "）"; }
                        }
                    }
                    if (equipT < 0)
                    {
                        // 「T7套」没给套装名：按「一套 = 头/胸/裤/鞋 4 件」折成 28T（副手另算，见提示）
                        var tsetM = Regex.Match(q, "T([0-9])\\s*套");
                        if (tsetM.Success)
                        {
                            int tt = Convert.ToInt32(tsetM.Groups[1].Value);
                            equipT = tt * 4;
                            eqNote = "T" + tt + " 四件套";
                        }
                    }
                    if (equipT < 0)
                    {
                        var exM = Regex.Match(q, "([0-9]{1,2})\\s*T(?!压)");
                        if (exM.Success) { equipT = Convert.ToInt32(exM.Groups[1].Value); eqNote = "不含主手合计"; }
                    }
                    var mhM = Regex.Match(q, "主手\\s*T?([0-9]{1,2})");
                    if (mhM.Success) mainT = Convert.ToInt32(mhM.Groups[1].Value);

                    // 定位副本：先全名，再简称，再只报首领名；同副本多个首领时按首领名 / 「三人」挑
                    string qn = Regex.Replace(q, "3\\s*人", "三人");   // 「无尽3人」= 无尽之海·三人本
                    var trows = Damage.TpList();
                    var cands = trows.Where(r => q.IndexOf(S(r, "dungeon"), StringComparison.Ordinal) >= 0).ToList();
                    if (cands.Count == 0)
                        foreach (var kv in DunAlias)
                            if (q.IndexOf(kv.Key, StringComparison.Ordinal) >= 0)
                            {
                                cands = trows.Where(r => S(r, "dungeon") == kv.Value).ToList();
                                break;
                            }
                    if (cands.Count == 0)
                        cands = trows.Where(r => qn.IndexOf(S(r, "boss"), StringComparison.Ordinal) >= 0).ToList();
                    if (cands.Count > 1)
                    {
                        var byBoss = cands.Where(r => qn.IndexOf(S(r, "boss"), StringComparison.Ordinal) >= 0).ToList();
                        if (byBoss.Count > 0) cands = byBoss;
                        else if (qn.IndexOf("三人", StringComparison.Ordinal) >= 0)
                        {
                            var t3 = cands.Where(r => S(r, "boss") == "三人本").ToList();
                            if (t3.Count == 1) cands = t3;
                        }
                    }

                    if (cands.Count != 1)
                        return new
                        {
                            ok = false, intent = "t_pressure", mode = "rules",
                            error = cands.Count == 0 ? "没说清是哪个副本" : "这个副本有好几个首领，说清哪一个",
                            need = new[] { "副本（如 无尽之海 · 三人本）", "你的装备 T 级（给套装名，如「毁灭套」，或直接说 18T）" },
                            hint = cands.Count == 0
                                ? "能算的例子：" + string.Join("、", trows.Select(r => S(r, "dungeon") + "·" + S(r, "boss")).Take(14)) + " …"
                                : "可选：" + string.Join("、", cands.Select(r => S(r, "boss")))
                        };

                    string dn = S(cands[0], "dungeon"), bn = S(cands[0], "boss");
                    if (equipT < 0)
                        return new
                        {
                            ok = false, intent = "t_pressure", mode = "rules",
                            error = "已定位到 " + dn + "·" + bn + "（限制 " + I(cands[0]["limitT"]) + "T），但没看到你的装备 T 级",
                            need = new[] { "你的装备 T 级（给套装名，如「毁灭套」，或直接说 18T）" },
                            hint = "T压 = 副本按 T 级给的额外易伤 + 破甲；能不能进是另一个问题（问「XX套能打XX吗」）。"
                        };

                    var tpRes = Damage.TPressure(new Dictionary<string, object> {
                        { "dungeon", dn }, { "target", bn }, { "equipT", equipT }, { "mainT", mainT } });
                    var tpMap = Store.Ser.Deserialize<Dictionary<string, object>>(Store.Ser.Serialize(tpRes));
                    if (tpMap == null || !Convert.ToBoolean(tpMap["ok"])) return tpRes;

                    var ans = new List<string>();
                    ans.Add(dn + "·" + bn + "：" + S(tpMap, "targetTier") + "，副本限制 " + I(tpMap["limitT"]) + "T（不含主手），防御档 " + S(tpMap, "defenseTier"));
                    int exT = I(tpMap["extraT"]);
                    if (exT > 0)
                        ans.Add("· 额外易伤：" + (eqNote.Length > 0 ? eqNote + " " + equipT + "T" : equipT + "T") +
                                " → 额外 " + exT + "T → +" + Convert.ToDouble(tpMap["extraDamagePct"]).ToString("0.#") + "% 目标攻击力");
                    else
                        ans.Add("· 额外易伤：无（" + (eqNote.Length > 0 ? eqNote + " " : "") + equipT + "T ≥ 副本限制 " +
                                I(tpMap["limitT"]) + "T；超出的 " + (-exT) + "T 不额外加成，只有主手高 T 才吃跨T破甲增益）");
                    if (tpMap["penPct"] != null)
                    {
                        string penLine = "· 破甲率：" + Convert.ToDouble(tpMap["penPct"]).ToString("0.00") + "%" +
                                         (mainT > 0 ? "（主手 T" + mainT + "）" : "（按副本档位算，没说主手 T 级）");
                        if (tpMap["crossGain"] != null)
                            penLine += "；跨T增益 T" + S(tpMap, "crossFromT") + "→T" + mainT + " ×" + Convert.ToDouble(tpMap["crossGain"]).ToString("0.0000");
                        ans.Add(penLine);
                    }
                    else ans.Add("· 破甲率：未收录（这个副本·首领不在破甲表 damage_pens.json 里）");
                    ans.Add("（T压 是副本内对装备的削减/调整，不是进入门槛）");

                    return new
                    {
                        ok = true, intent = "t_pressure", mode = "rules", trust = "exact",
                        answer = string.Join("\n", ans), data = tpMap,
                        source = "《数据摘要》4.0.4.1~4.0.4.4 + 引擎破甲表"
                    };
                }

                // ③ 套装 vs 副本（能打什么 / 够不够）
                bool asksSet = Regex.IsMatch(q, "套|套装");
                bool asksRun = Regex.IsMatch(q, "能打|打什么|够不够|够吗|能不能打|要求|门槛|能进");
                var limitRows = LimitRows();
                var dungeons = limitRows.Select(r => S(r, "dungeon")).Distinct().ToList();

                if (asksSet && (asksRun || Regex.IsMatch(q, "打")) && !Regex.IsMatch(q, "伤害|秒伤|多少血|算一下|算算|打多少"))
                {
                    string setWord = Regex.Match(q, "([\\u4e00-\\u9fa5A-Za-z·]{1,8})(?:套|套装)").Groups[1].Value;
                    var set = FindSet(setWord);
                    if (set == null)
                        return new { ok = false, intent = "set_dungeon", mode = "rules",
                                     error = "没找到这个套装：" + setWord,
                                     hint = "我认识的套装有：" + string.Join("、", Sets().Take(12)) };

                    List<string> det;
                    int sum = SetTierNoMainHand(set, out det);
                    string offName = "";
                    var pieces0 = D(set.ContainsKey("pieces") ? set["pieces"] : null);
                    int offT = PieceTier(pieces0, "副手", out offName);
                    string setLine = setWord + "套：一套 4 件（头/胸/裤/鞋）→ " + sum + "T（" + string.Join("，", det) + "）" +
                                     (offT > 0 ? "；副手另算：" + offName + "(T" + offT + ") → 含副手 " + (sum + offT) + "T" : "") +
                                     "。戒指不带 T，不计入";

                    // 找副本
                    string dunWord = Regex.Match(q, "打\\s*([\\u4e00-\\u9fa5A-Za-z0-9]{1,10})").Groups[1].Value;
                    var matchedRows = new List<Dictionary<string, object>>();
                    if (!string.IsNullOrEmpty(dunWord))
                    {
                        // 别名：无尽3人 → 无尽之海 · 三人本
                        string dunFull = null;
                        foreach (var kv in DunAlias) if (dunWord.StartsWith(kv.Key)) { dunFull = kv.Value; break; }
                        matchedRows = limitRows.Where(r =>
                        {
                            string b = S(r, "boss"), dn = S(r, "dungeon");
                            if (dunWord.Contains(b) || b.Contains(dunWord)) return true;
                            if (dunFull != null && dn == dunFull) return true;                 // 只给了副本名 → 该副本所有目标
                            return dn.Contains(dunWord);
                        }).ToList();
                        // 如果有「三人本」又给了副本别名，优先只留三人本
                        if (dunFull != null && matchedRows.Count > 1)
                        {
                            var only3 = matchedRows.Where(r => S(r, "boss").Contains("三人")).ToList();
                            if (only3.Count > 0) matchedRows = only3;
                        }
                    }

                    if (matchedRows.Count > 0)
                    {
                        var lines = matchedRows.Take(5).Select(r =>
                        {
                            int lim = I(r.ContainsKey("limitT") ? r["limitT"] : 0);
                            int withOff = sum + offT;
                            string verdict = withOff >= lim
                                ? ("✅ 够（含副手 " + withOff + "T，余 " + (withOff - lim) + "T" + (sum < lim ? "；只算 4 件 " + sum + "T 则不够" : "") + "）")
                                : ("❌ 不够（含副手 " + withOff + "T，还差 " + (lim - withOff) + "T）");
                            return (withOff >= lim ? "✅ " : "❌ ") + S(r, "dungeon") + " · " + S(r, "boss") +
                                   "：限制 " + lim + "T（不含主手），" + verdict;
                        });
                        return new
                        {
                            ok = true, intent = "set_dungeon", mode = "rules", trust = "exact",
                            answer = setLine + "\n" + string.Join("\n", lines),
                            source = "套装表（装备名前缀聚类）+ 数据摘要 4.0.4.1 副本限制"
                        };
                    }

                    var canRun = limitRows.Where(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0) <= sum)
                                          .OrderByDescending(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0)).ToList();
                    var cannot = limitRows.Where(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0) > sum)
                                          .OrderBy(r => I(r.ContainsKey("limitT") ? r["limitT"] : 0)).Take(5).ToList();
                    return new
                    {
                        ok = true, intent = "set_can_run", mode = "rules", trust = "exact",
                        answer = setLine + "\n\n✅ 能打（限制 ≤ " + sum + "T）：\n" +
                                 string.Join("\n", canRun.Take(12).Select(r => "· " + S(r, "dungeon") + " · " + S(r, "boss") + "（" + I(r["limitT"]) + "T）")) +
                                 (cannot.Count > 0 ? "\n\n❌ 打不了：\n" + string.Join("\n", cannot.Select(r => "· " + S(r, "dungeon") + " · " + S(r, "boss") + "（" + I(r["limitT"]) + "T）")) : ""),
                        source = "套装表 + 数据摘要 4.0.4.1"
                    };
                }

                // ④ 套装本身：多少T / 什么东西 / 属于什么（v0.29.1 新增）
                //    和 ③ 的区别：③ 问「能不能打某个本」，这里问套装自己的 T 级/构成。
                bool asksTier = Regex.IsMatch(q, "多少\\s*[Tt]|[几几]\\s*[Tt]|[Tt]\\s*几|什么\\s*[Tt]|几级|多少级|什么级别|什么档次");
                bool asksKind = Regex.IsMatch(q, "属于|什么套装|什么套|哪个职业|什么职业|啥职业|几件|哪些部位|构成|组成|是啥|是什么");
                if (asksSet && (asksTier || asksKind))
                {
                    string setName = SetWord(q);
                    if (setName != null)
                    {
                        return new
                        {
                            ok = true, intent = "set_info", mode = "rules", trust = "exact",
                            answer = SetText(setName) + "\n（想问能不能打某个本，直接问「" + setName + "套能打什么」）",
                            source = "套装表 equip_sets.json（21 套）+ 装备表 damage_equipment.json（职业/属性）"
                        };
                    }
                    // 「T7套是多少T」这种没给套装名的
                    var gtM = Regex.Match(q, "[Tt]([0-9])\\s*套");
                    if (gtM.Success)
                    {
                        int gt = Convert.ToInt32(gtM.Groups[1].Value);
                        var at = SetsAtTier(gt);
                        return new
                        {
                            ok = true, intent = "set_info", mode = "rules", trust = "exact",
                            answer = "T" + gt + " 四件套（头/胸/裤/鞋）= " + (gt * 4) + "T；副手、主手另算。\n" +
                                     (at.Count > 0 ? "同 T" + gt + " 的套装：" + string.Join("、", at) : "套装表里没有登记 T" + gt + " 的套装"),
                            source = "口径：一套 = 4 件（用户确认）"
                        };
                    }
                    string w = Regex.Match(q, "([\\u4e00-\\u9fa5A-Za-z·]{1,6})(?:套|套装)").Groups[1].Value;
                    return new
                    {
                        ok = false, intent = "set_info", mode = "rules",
                        error = "套装表里没有「" + (w.Length > 0 ? w : q) + "」",
                        hint = "我认识的套装：" + string.Join("、", Sets()) + "\n可以问：毁灭套是多少T / 吞噬套属于什么 / 毁灭套能打什么"
                    };
                }

                // ⑥ 附魔查询
                var em = Regex.Match(q, "([\\u4e00-\\u9fa5]{1,6})(?:附魔|词条)");
                if (em.Success)
                {
                    var r = EnchantGame.Query(em.Groups[1].Value, 8, "");
                    return new { ok = true, intent = "enchant", mode = "rules", trust = "exact",
                                 answer = "查到附魔：" + em.Groups[1].Value, data = r,
                                 source = "本体附魔表 1113 条（客户端解包）" };
                }

                // ⑦ 精灵装备：本地只有 4 套，直接列，别让百科表格抢先
                if (Regex.IsMatch(q, "精灵装备|精灵套|精灵的装备|精灵.*装备"))
                    return new { ok = true, intent = "fairy_equip", mode = "rules", trust = "exact",
                                 answer = FairySetsText(), source = "equip_meta.json（精灵装备 4 套）" };

                // ⑦ 数值百科（nkwiki「奶块数值百科」索引 + 说明正文）
                //    放在「装备信息」前面：问「破甲公式怎么算」这类资料题不能被装备分支当成装备名吞掉。
                //    阈值分三档，只在命中够强时接管，其余继续往下问。
                bool wikiAsk = Regex.IsMatch(q, "数值百科|数值合集|数据摘要|百科|编号|第[一二三四五六七八九十]+章");
                bool wikiSoft = Regex.IsMatch(q, "公式|规则|机制|原理|说明|多少|怎么算|怎么|释义");
                int wscore;
                var wikiHit = WikiNum.Best(q, out wscore);
                int wikiBar = wikiAsk ? 40 : (wikiSoft ? 45 : 70);
                if (wikiHit != null && wscore >= wikiBar)
                    return new { ok = true, intent = "wiki_num", mode = "rules", trust = "exact",
                                 answer = WikiNum.Render(wikiHit, 8),
                                 data = new { number = S(wikiHit, "number"), title = S(wikiHit, "title"),
                                              chapter = S(wikiHit, "chapter"), local = S(wikiHit, "local") },
                                 source = "nkwiki 数值百科（抓取内化到 wiki_num.json；网页版自述 8.6.26.10，"
                                        + "表格数值来自本地数据摘要 8.6.26.11）" };

                // ⑦.4 nkwiki 全站：机制/攻略/技能/获取方式这类表里没有的，先在本地全文里找。
                //     套装/装备的问题优先给实体事实（「毁灭套哪里搞」不该被百科抢走）。
                if (Regex.IsMatch(q, "机制|打法|攻略|技能|怎么打|怎么过|怎么搞|怎么弄|哪里搞|哪里挖|掉落|获取|获得|有什么用|干啥用|怎么得"))
                {
                    bool itemEntity = AllSets(q).Count > 0 || AllEquips(q).Count > 0;
                    if (!itemEntity)
                    {
                        string site = WikiSite.Render(q, 3);
                        if (site != null)
                            return new { ok = true, intent = "wiki_site", mode = "rules", trust = "exact",
                                         answer = site,
                                         source = "nkwiki.cc 全站 " + WikiSite.Count + " 篇（抓取内化到 wiki_site.json）" };
                    }
                }

                // ⑦.5 机制/打法/技能说明：本地表里没有，别拿数值表硬答
                if (Regex.IsMatch(q, "机制|技能|打法|攻略|怎么打|怎么刷|怎么过|原理|技巧|套路|连招"))
                {
                    var dmk = FindDungeons(q);
                    string extraK = dmk.Count > 0 ? "\n只查到该副本的门槛：" + DungeonLine(dmk[0]) : "";
                    return new
                    {
                        ok = false, intent = "unsupported", mode = "rules",
                        error = "机制/打法/技能说明：本地没有收录",
                        hint = "本地表只收数值 + 技能表（传说武器被动 / 技能说明），没有机制和打法攻略。" + extraK +
                               "\n要算伤害/承伤，用「伤害/破甲计算」面板；要查装备/套装/副本的数值，直接说名字。"
                    };
                }

                // ⑦.6 承伤/抗平A：没有承伤模型，不能拿 T 门槛冒充「扛得住」
                if (Regex.IsMatch(q, "抗|承伤|扛|坦度|生存|会不会死|平A|平a|秒杀|被打|吃伤害"))
                {
                    var dmc = FindDungeons(q);
                    var setsc = AllSets(q);
                    string extraC = dmc.Count > 0 ? "\n该副本门槛：" + DungeonLine(dmc[0]) : "";
                    string setC = setsc.Count > 0 ? "\n" + SetBriefLine(setsc[0]) : "";
                    return new
                    {
                        ok = false, intent = "unsupported", mode = "rules",
                        error = "承伤/扛不扛得住：本地没有承伤模型",
                        hint = "我只能给 T 门槛，不能据此判断「扛不扛得住」。" + setC + extraC +
                               "\n要算承伤，需要目标平A/技能数值 + 你的护甲/抗性，可在「伤害/破甲计算」面板里算。"
                    };
                }

                // ⑧ 伤害类（要三要素，先反问，别被实体拼装吞掉）
                if (Regex.IsMatch(q, "伤害|多少血|打一下|秒伤|破甲"))
                    return new { ok = false, intent = "damage", mode = "rules",
                                 error = "算伤害需要三个信息（目标 / 技能 / 主手），缺一不可",
                                 need = new[] { "目标(BOSS/副本)", "技能(或「普攻」)", "主手装备或 T 级" },
                                 hint = "也可以直接在「伤害/破甲计算」面板里选好，我读结果。" };

                // ⑨ 实体优先：句子里抽到套装/装备/副本/首领/T级，就按事实表回答。
                //    问法（多少T / 能动吗 / 哪个好 / 差多少 / 能做吗…）只影响展示顺序，不影响能不能答。
                object ent = EntityAnswer(q);
                if (ent != null) return ent;

                // ⑨.5 软件自带闲聊（寒暄/身份/情绪），不依赖模型
                object talk = SmallTalk(q);
                if (talk != null) return talk;

                // ⑩ 一个实体都没抽到：给最近似的名字 + 可问示例（绝不只回一句「答不了」）
                int eqTier2;
                var eqGuess = ResolveEquipList(q, out eqTier2);
                if (eqGuess.Count > 0 && eqGuess[0].Value >= 55)
                {
                    bool amb2 = eqGuess.Count > 1 && eqGuess[1].Value >= eqGuess[0].Value - 10;
                    if (amb2)
                        return new
                        {
                            ok = true, intent = "equip_info", mode = "rules", trust = "exact",
                            answer = "「" + StripNoise(q) + "」可能指这几件，说清是哪件更准（例如「4阶火铳」或「吞噬火铳」）：\n" +
                                     string.Join("\n", eqGuess.Take(6).Select(kv => "· " + EquipBrief(kv.Key))),
                            candidates = eqGuess.Take(6).Select(kv => kv.Key).ToList(),
                            source = "装备表 damage_equipment.json（206 基础 + 进阶）"
                        };
                    string gn2 = eqGuess[0].Key;
                    return new
                    {
                        ok = false, intent = "equip_info", mode = "rules",
                        error = "我认出这是「" + gn2 + "」，但没看懂你要问什么",
                        hint = "可以问：" + gn2 + "属性 / " + gn2 + "合成材料 / " + gn2 + "能出什么附魔",
                        candidates = eqGuess.Take(3).Select(kv => kv.Key).ToList()
                    };
                }

                var near = new List<string>();
                string nq0 = Core(q);
                var attrs0 = ParseAttrs(q);
                if (attrs0.Count > 0)
                    return new
                    {
                        ok = false, mode = "rules",
                        error = "本地没有收录：「" + AttrLabel(attrs0[0]) + "」这类问题没有数据",
                        hint = "本地表只收数值；获取方式/价格/技能/机制这几类目前没有数据源。\n换成数值问法试试，例如「" + "毁灭套" + AttrLabel(attrs0[0]) + "」或「4阶火铳属性」。",
                        didYouMean = near
                    };
                if (nq0.Length >= 2)
                {
                    var all = new List<string>();
                    if (SetsMap() != null) all.AddRange(SetsMap().Keys.Select(x => x + "套"));
                    all.AddRange(EquipNames());
                    var scored = all.Select(x => new KeyValuePair<string, int>(x, ScoreName(nq0, Core(x))))
                                    .Where(kv => kv.Value >= 60)
                                    .OrderByDescending(kv => kv.Value).Take(3).ToList();
                    foreach (var kv in scored) near.Add(kv.Key);
                }
                // ⑩.5 v0.30.1：最后再用收紧后的 wiki 查一次（阈值够才答，只给一句 + 出处）
                string lastWiki = WikiSite.Render(q, 2);
                if (lastWiki != null)
                    return new
                    {
                        ok = true, intent = "wiki_site", mode = "rules", trust = "quote",
                        answer = lastWiki,
                        source = "nkwiki.cc 全站 " + WikiSite.Count + " 篇（本地索引，逐句摘录）"
                    };

                return new
                {
                    ok = false, mode = "rules",
                    error = "这个问题我答不了",
                    hint = "只要句子里有套装名/装备名/副本名，我就能查：多少T / 属于什么 / 能打什么 / 属性 / 合成 / T压 / 附魔 / 在线 / 数值百科。\n例如：「毁灭套是多少T」「吞噬套属于什么」「4阶火铳属性」「我18T能打哪个本」「海拉要多少T」",
                    didYouMean = near
                };
            }
            catch (Exception ex)
            {
                return new { ok = false, mode = "rules", error = ex.Message };
            }
        }


        public static List<string> Sets()
        {
            var d = SetsMap();
            return d == null ? new List<string>() : d.Keys.ToList();
        }

        // ---------- 给本机模型（工具调用）用的公开入口 ----------
        public static string ResolveSetName(string want) { return FindSetName(want); }

        public static string ResolveEquipName(string want)
        {
            int tw;
            var list = ResolveEquipList(want, out tw);
            return list.Count > 0 && list[0].Value >= 80 ? list[0].Key : null;
        }

        /// <summary>套装名 → 六个槽位的装备名（头/胸/裤/鞋/主手/副手）</summary>
        public static Dictionary<string, string> SetSlots(string name)
        {
            var r = new Dictionary<string, string>(StringComparer.Ordinal);
            var sets = SetsMap();
            var set = sets != null && sets.ContainsKey(name) ? D(sets[name]) : null;
            if (set == null) return r;
            var pieces = D(set.ContainsKey("pieces") ? set["pieces"] : null);
            if (pieces == null) return r;
            foreach (var kv in pieces)
            {
                var p = D(kv.Value);
                if (p != null) r[kv.Key] = S(p, "name");
            }
            return r;
        }

        public static string EquipDetailText(string name) { return EquipText(name); }
        public static string SetDetailText(string name) { return SetText(name); }

        public static string SetClassOf(string name)
        {
            var sets = SetsMap();
            var set = sets != null && sets.ContainsKey(name) ? D(sets[name]) : null;
            return set == null ? "" : SetClass(D(set.ContainsKey("pieces") ? set["pieces"] : null));
        }

        public static List<Dictionary<string, object>> LimitRowsPublic() { return LimitRows(); }

        public static object Status()
        {
            Ensure();
            return new { ok = _err.Length == 0, sets = Sets().Count, limits = LimitRows().Count, loadError = _err };
        }

        /// <summary>v0.29.1 自检：模糊问法必须答得出来，不认识的要给 hint 而不是硬猜</summary>
        public static string SelfTest()
        {
            var qs = new[] {
                "毁灭套是多少T", "吞噬套属于什么", "4阶火铳数据是多少", "火铳4阶属性", "吞噬火铳属性",
                "毁灭套打无尽3人T压多少", "毁灭套能打什么", "锋利附魔", "破甲公式怎么算", "今天天气怎么样",
                "量子纠缠是什么", "毁灭套和吞噬套哪个好", "我18T能打哪个本", "海拉要多少T",
                "T7本能进吗", "火铳哪把好", "毁灭头盔能做吗", "四阶火铳和五阶火铳差多少",
                "你好", "你是谁", "讲个笑话",
                "海拉的机制是什么", "4阶火铳的技能是什么", "毁灭套能不能抗海拉平A", "逆流套给的伤害是多少",
                "毁灭套哪里搞", "4阶火铳价格", "钻石咋搞", "猎魔的装备有哪些"
            };
            var want = new[] {
                "28T", "T7", "传说火铳Ⅳ阶", "69", "吞噬火铳", "33T", "✅", "锋利", "数值百科", "不联网",
                "", "吞噬套", "18T", "33T", "28T", "可能指", "合成材料", "传说火铳Ⅴ阶",
                "奶块", "套装", "笑话",
                "海拉", "火力压制", "", "",
                "未收录", "未收录", "", "猎魔"
            };
            var mustOk = new[] {
                true, true, true, true, true, true, true, true, true, true,
                false, true, true, true, true, true, true, true,
                true, true, true,
                true, true, false, false,
                true, true, false, true
            };
            int pass = 0;
            var fails = new List<string>();
            for (int i = 0; i < qs.Length; i++)
            {
                try
                {
                    object r = Ask(new Dictionary<string, object> { { "q", qs[i] } });
                    var m = Store.Ser.Deserialize<Dictionary<string, object>>(Store.Ser.Serialize(r));
                    bool ok = m != null && m.ContainsKey("ok") && Convert.ToBoolean(m["ok"]);
                    string ans = m != null && m.ContainsKey("answer") ? Convert.ToString(m["answer"]) : "";
                    string hint = m != null && m.ContainsKey("hint") ? Convert.ToString(m["hint"]) : "";
                    bool good = ok == mustOk[i] &&
                                (want[i].Length == 0 ? (mustOk[i] ? ans.Length > 0 : hint.Length > 0)
                                                     : ans.IndexOf(want[i], StringComparison.Ordinal) >= 0);
                    if (good) pass++;
                    else fails.Add(qs[i] + "→" + (ok ? "答案里缺「" + want[i] + "」" : "答不了（hint=" + hint.Length + "）"));
                }
                catch (Exception ex) { fails.Add(qs[i] + "→异常 " + ex.Message); }
            }
            return "ai-rules: " + (pass == qs.Length ? "OK" : "FAIL") + " (" + pass + "/" + qs.Length + ")" +
                   (fails.Count > 0 ? " " + string.Join("；", fails.ToArray()) : "");
        }
    }
}
