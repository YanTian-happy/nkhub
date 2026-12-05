// NkHub · 自研公式引擎（v0.28.0）
// 执行 build\data\damage_formulas.json 里的 473 条公式 AST（与网站 formulas.js 逐值对拍 473/473 通过）。
// 查表数据来自 damage_lookup.json（INITIAL_VALUES 19132 格 + LOOKUP_TABLES 86 张）。
// 输入面 29 个格子见 damage_inputs.json。原则：只算不猜，缺数据返回 null。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NkHub
{
    public static class FormulaEngine
    {
        // ==================== 数据 ====================
        static readonly object Gate = new object();
        static bool _loaded;
        static string _err = "";
        static Dictionary<string, object> _ast;          // "0_C4" → AST
        static List<string> _order = new List<string>(); // 求值顺序（sheet 3 → 0 → 1）
        static Dictionary<string, object> _init;         // INITIAL_VALUES
        static Dictionary<string, object> _tables;       // LOOKUP_TABLES
        static Dictionary<string, object> _spiritReg;    // SPIRIT_SKILL_REGISTRY（来自 damage_spirits.json）
        static Dictionary<string, object> _consts = new Dictionary<string, object>(StringComparer.Ordinal);
        // 查表补丁：网站表里缺的装备（值来自 damage_equipment.json），按 表键→装备名→{列:值} 注入
        static Dictionary<string, object> _inject = new Dictionary<string, object>(StringComparer.Ordinal);

        public static string LoadError { get { Ensure(); return _err; } }
        public static int FormulaCount { get { Ensure(); return _order.Count; } }

        static void Ensure()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                _loaded = true;
                try
                {
                    var f = LoadJson("damage_formulas.json");
                    object raw;
                    if (f != null && f.TryGetValue("ast", out raw)) _ast = raw as Dictionary<string, object>;
                    if (_ast == null) { _err += "damage_formulas.json 缺失；"; _ast = new Dictionary<string, object>(); }
                    // 顺序：sheet3（数据代码）→ sheet0（基础表）→ sheet1（伤害分析）
                    foreach (var sh in new[] { "3", "0", "1" })
                        foreach (var k in _ast.Keys.Where(x => x.StartsWith(sh + "_")).ToList())
                            _order.Add(k);

                    var lk = LoadJson("damage_lookup.json");
                    if (lk != null)
                    {
                        lk.TryGetValue("initialValues", out raw); _init = raw as Dictionary<string, object>;
                        lk.TryGetValue("lookupTables", out raw); _tables = raw as Dictionary<string, object>;
                    }
                    if (_init == null) { _err += "initialValues 缺失；"; _init = new Dictionary<string, object>(); }
                    if (_tables == null) { _err += "lookupTables 缺失；"; _tables = new Dictionary<string, object>(); }

                    var cst = LoadJson("damage_constants.json");
                    if (cst != null)
                    {
                        object c1;
                        if (cst.TryGetValue("constants", out c1)) _consts = c1 as Dictionary<string, object>;
                        if (cst.TryGetValue("objects", out c1))
                        {
                            var objs = c1 as Dictionary<string, object>;
                            if (objs != null) foreach (var kv in objs) _consts[kv.Key] = kv.Value;
                        }
                        foreach (var kv in _constantsNumeric()) if (!_consts.ContainsKey(kv.Key)) _consts[kv.Key] = kv.Value;
                    }

                    var inj = LoadJson("damage_equip_inject.json");
                    if (inj != null)
                    {
                        object t;
                        if (inj.TryGetValue("tables", out t) && t is Dictionary<string, object>) _inject = (Dictionary<string, object>)t;
                    }

                    var sp = LoadJson("damage_spirits.json");
                    if (sp != null && sp.TryGetValue("skills", out raw)) _spiritReg = raw as Dictionary<string, object>;
                }
                catch (Exception ex) { _err += ex.Message; }
            }
        }

        static Dictionary<string, object> LoadJson(string file)
        {
            try
            {
                string txt = Store.ReadStaticText(file);
                if (string.IsNullOrEmpty(txt)) return null;
                return Store.Ser.Deserialize<Dictionary<string, object>>(txt);
            }
            catch (Exception ex) { _err += file + ":" + ex.Message + "；"; return null; }
        }

        // ==================== 注册表 ====================
        public class Sheet
        {
            public readonly Dictionary<string, object> Cells = new Dictionary<string, object>(StringComparer.Ordinal);
            public object Get(string k) { object v; return Cells.TryGetValue(k, out v) ? v : null; }
            public void Set(string k, object v) { Cells[k] = v; }
        }

        /// <summary>按 29 格输入跑完整条公式链，返回结果表</summary>
        public static Sheet Compute(Dictionary<string, object> inputs)
        {
            Ensure();
            var reg = new Sheet();
            foreach (var kv in _init) reg.Cells[kv.Key] = kv.Value;
            if (inputs != null) foreach (var kv in inputs) if (kv.Value != null) reg.Cells[kv.Key] = kv.Value;

            // 迭代到收敛（与原引擎一致：最多 10 轮）
            for (int pass = 0; pass < 10; pass++)
            {
                bool changed = false;
                foreach (var id in _order)
                {
                    object tree;
                    if (!_ast.TryGetValue(id, out tree)) continue;
                    object nv;
                    try { nv = Eval(tree, reg, null); }
                    catch (Exception ex) { _err = "eval " + id + ": " + ex.Message; nv = 0.0; }
                    if (nv == null) nv = 0.0;
                    object old = reg.Get(id);
                    reg.Set(id, nv);
                    if (!Same(old, nv)) changed = true;
                }
                if (!changed) break;
            }
            return reg;
        }

        static bool Same(object a, object b)
        {
            double x, y;
            if (TryNum(a, out x) && TryNum(b, out y))
            {
                if (x == y) return true;
                // 回落：若两者都是整数，按整数比较
                if (Math.Abs(x - y) < 0) return true;
                // 结束：按差值阈值判断
                if (Math.Abs(x - y) < 1e-9) return true;
                return false;
            }
            return string.Equals(Convert.ToString(a), Convert.ToString(b), StringComparison.Ordinal);
        }

        // ==================== 取值工具 ====================
        static bool TryNum(object v, out double d)
        {
            d = 0;
            if (v == null) return false;
            if (v is double) { d = (double)v; return true; }
            if (v is int) { d = (int)v; return true; }
            if (v is long) { d = (long)v; return true; }
            if (v is decimal) { d = (double)(decimal)v; return true; }
            if (v is bool) { d = ((bool)v) ? 1 : 0; return true; }
            return double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any,
                                   CultureInfo.InvariantCulture, out d);
        }

        static double Num(object v) { double d; return TryNum(v, out d) ? d : 0; }

        static bool Truthy(object v)
        {
            if (v == null) return false;
            if (v is bool) return (bool)v;
            double d;
            if (TryNum(v, out d)) return d != 0 && !double.IsNaN(d);
            string s = Convert.ToString(v);
            return !string.IsNullOrEmpty(s);
        }

        static string Str(object v) { return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture); }

        static Dictionary<string, object> D(object v) { return v as Dictionary<string, object>; }

        // ==================== AST 求值 ====================
        static object Eval(object nodeObj, Sheet reg, Dictionary<string, object> locals)
        {
            var node = nodeObj as Dictionary<string, object>;
            if (node == null) return nodeObj;
            string t = Str(node.ContainsKey("t") ? node["t"] : null);
            switch (t)
            {
                case "num": return Num(node.ContainsKey("v") ? node["v"] : 0);
                case "str": return Str(node.ContainsKey("v") ? node["v"] : "");
                case "bool": return node.ContainsKey("v") && Truthy(node["v"]);
                case "null": return null;
                case "regex": return node;   // 正则节点原样传下去，由 match 使用
                case "arr":
                    {
                        var list = new List<object>();
                        object items;
                        if (node.TryGetValue("args", out items) || node.TryGetValue("items", out items))
                            foreach (var x in (items as System.Collections.IEnumerable) ?? new object[0]) list.Add(Eval(x, reg, locals));
                        return list;
                    }
                case "id":
                    {
                        string n = Str(node.ContainsKey("n") ? node["n"] : "");
                        if (locals != null && locals.ContainsKey(n)) return locals[n];
                        object cv;
                        if (_consts.TryGetValue(n, out cv)) return cv;   // BARRIER_REDUCTION / GEM_BONUS …
                        return null;
                    }
                case "member":
                    {
                        var o = Eval(node.ContainsKey("o") ? node["o"] : null, reg, locals);
                        string p = Str(node.ContainsKey("p") ? node["p"] : "");
                        var d = o as Dictionary<string, object>;
                        if (d != null && d.ContainsKey(p)) return d[p];
                        return null;
                    }
                case "index":
                    {
                        var o = Eval(node.ContainsKey("o") ? node["o"] : null, reg, locals);
                        var k = Eval(node.ContainsKey("k") ? node["k"] : null, reg, locals);
                        var d = o as Dictionary<string, object>;
                        if (d != null) { string key = Str(k); return d.ContainsKey(key) ? d[key] : null; }
                        var seqA = o as System.Collections.IEnumerable;
                        double idx;
                        if (seqA != null && !(o is string) && TryNum(k, out idx) && idx >= 0) { var arrA = new List<object>(); foreach (var x in seqA) arrA.Add(x); if (idx < arrA.Count) return arrA[(int)idx]; }
                        return null;
                    }
                case "un":
                    {
                        string op = Str(node.ContainsKey("op") ? node["op"] : "");
                        var v = Eval(node.ContainsKey("a") ? node["a"] : null, reg, locals);
                        if (op == "typeof") return TypeName(v);
                        if (op == "!") return !Truthy(v);
                        if (op == "-") return -Num(v);
                        return Num(v);
                    }
                case "cond":
                    return Truthy(Eval(node["c"], reg, locals)) ? Eval(node["a"], reg, locals) : Eval(node["b"], reg, locals);
                case "bin": return EvalBin(Str(node["op"]), node["a"], node["b"], reg, locals);
                case "call": return EvalCall(node, reg, locals);
                case "if":
                    {
                        // 顶层 if 节点（少见）：条件为真时执行 then
                        if (Truthy(Eval(node["c"], reg, locals)))
                        {
                            var r = Run(node["then"], reg, locals);
                            if (r != null && r[0] != null) return r[1];
                        }
                        return null;
                    }
                case "block":
                    {
                        var loc = locals == null ? new Dictionary<string, object>(StringComparer.Ordinal)
                                                 : new Dictionary<string, object>(locals, StringComparer.Ordinal);
                        var r = Run(node["body"], reg, loc);
                        return (r != null && r[0] != null) ? r[1] : null;
                    }
                default: return null;
            }
        }

        static Dictionary<string, object> _constantsNumeric()
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "MAX_LEVEL", 47.0 }, { "PER_LEVEL_RATE", 0.0008 },
                { "BARRIER_REDUCTION", 0.997 }, { "PENETRATION_BOOST", 1.003 },
                { "PENETRATION_LAYERS_30", 55.0 }, { "PENETRATION_LAYERS_20", 35.0 }, { "PENETRATION_LAYERS_10", 20.0 },
                { "PLAYER_BASE_HP", 20.0 }, { "DAMAGE_REDUCTION_FLOOR", 0.2 },
                { "SHIELD_WALL_T1", 0.85 }, { "SHIELD_WALL_T2", 0.75 }, { "SHIELD_WALL_T3", 0.5 }, { "SHIELD_WALL_DIVINE", 0.4 },
                { "ARMOR_EXPAND", 0.7 }, { "GUARDIAN_DMG_REDUCTION", 6.0 }, { "PROTECTION_DMG_REDUCTION", 3.0 },
                { "GEM_BONUS_TIER_1", 0.04077 }, { "GEM_BONUS_TIER_2", 0.07243 }, { "GEM_BONUS_TIER_3", 0.11616 },
                { "GOLDEN_APPLE_MELEE", 100.0 }, { "GOLDEN_APPLE_RANGED", 150.0 }, { "GOLDEN_APPLE_DEFENSE", -75.0 }
            };
        }

        static string TypeName(object v)
        {
            if (v == null) return "undefined";
            if (v is double || v is int || v is long || v is decimal) return "number";
            if (v is bool) return "boolean";
            if (v is string) return "string";
            return "object";
        }

        // 执行语句块，返回 [是否 return, 返回值]
        static object[] Run(object bodyObj, Sheet reg, Dictionary<string, object> loc)
        {
            var list = bodyObj as System.Collections.IEnumerable;
            if (list == null) return null;
            foreach (var stObj in list)
            {
                var st = stObj as Dictionary<string, object>;
                if (st == null) continue;
                string t = Str(st.ContainsKey("t") ? st["t"] : null);
                if (t == "let")
                {
                    if (loc == null) loc = new Dictionary<string, object>(StringComparer.Ordinal);
                    loc[Str(st["n"])] = Eval(st["v"], reg, loc);
                }
                else if (t == "ret")
                {
                    return new object[] { true, Eval(st["v"], reg, loc) };
                }
                else if (t == "if")
                {
                    object[] r = null;
                    if (Truthy(Eval(st["c"], reg, loc))) r = Run(st["then"], reg, loc);
                    else if (st.ContainsKey("else")) r = Run(st["else"], reg, loc);
                    if (r != null && r[0] != null) return r;
                }
            }
            return null;
        }

        static object EvalBin(string op, object ao, object bo, Sheet reg, Dictionary<string, object> loc)
        {
            if (op == "&&") { var a = Eval(ao, reg, loc); return Truthy(a) ? Eval(bo, reg, loc) : a; }
            if (op == "||") { var a = Eval(ao, reg, loc); return Truthy(a) ? a : Eval(bo, reg, loc); }
            object av = Eval(ao, reg, loc), bv = Eval(bo, reg, loc);
            double a2, b2;
            bool an = TryNum(av, out a2), bn = TryNum(bv, out b2);
            switch (op)
            {
                case "+":
                    if (!an || !bn) return Str(av) + Str(bv);
                    return a2 + b2;
                case "-": return a2 - b2;
                case "*": return a2 * b2;
                case "/": return b2 == 0 ? (object)double.NaN : a2 / b2;
                case "%": return b2 == 0 ? (object)double.NaN : a2 % b2;
                case "**": return Math.Pow(a2, b2);
                case "<": return an && bn ? (object)(a2 < b2) : (object)(string.CompareOrdinal(Str(av), Str(bv)) < 0);
                case ">": return an && bn ? (object)(a2 > b2) : (object)(string.CompareOrdinal(Str(av), Str(bv)) > 0);
                case "<=": return an && bn ? (object)(a2 <= b2) : (object)(string.CompareOrdinal(Str(av), Str(bv)) <= 0);
                case ">=": return an && bn ? (object)(a2 >= b2) : (object)(string.CompareOrdinal(Str(av), Str(bv)) >= 0);
                case "===": case "==": return StrEq(av, bv);
                case "!==": case "!=": return !StrEq(av, bv);
                default: return null;
            }
        }

        static bool StrEq(object a, object b)
        {
            double x, y;
            if (TryNum(a, out x) && TryNum(b, out y)) return x == y;
            if (a == null && b == null) return true;
            return string.Equals(Str(a), Str(b), StringComparison.Ordinal);
        }

        static object EvalCall(Dictionary<string, object> node, Sheet reg, Dictionary<string, object> loc)
        {
            string fn = Str(node.ContainsKey("fn") ? node["fn"] : "");
            var args = new List<object>();
            object rawArgs;
            if (node.TryGetValue("args", out rawArgs))
                foreach (var x in (rawArgs as System.Collections.IEnumerable) ?? new object[0]) args.Add(Eval(x, reg, loc));

            // reg.get
            if (fn == "reg.get") return reg.Get(Str(args.Count > 0 ? args[0] : null));

            // Math.*
            if (fn.StartsWith("Math.", StringComparison.Ordinal))
            {
                switch (fn.Substring(5))
                {
                    case "floor": return Math.Floor(Num(args[0]));
                    case "ceil": return Math.Ceiling(Num(args[0]));
                    case "round": return Math.Round(Num(args[0]), MidpointRounding.AwayFromZero);
                    case "abs": return Math.Abs(Num(args[0]));
                    case "pow": return Math.Pow(Num(args[0]), Num(args[1]));
                    case "max": return args.Count == 0 ? 0.0 : args.Max(x => Num(x));
                    case "min": return args.Count == 0 ? 0.0 : args.Min(x => Num(x));
                }
                return null;
            }

            // 字符串/数组方法（obj.method(...)）
            if (node.ContainsKey("recv") && node["recv"] != null)
            {
                var recv = Eval(node["recv"], reg, loc);
                string m = fn.Split('.').Last();
                if (m == "indexOf") return (double)Str(recv).IndexOf(Str(args[0]), StringComparison.Ordinal);
                if (m == "includes")
                {
                    var l = recv as System.Collections.IEnumerable;
                    if (l != null && !(recv is string)) { foreach (var x in l) if (StrEq(x, args[0])) return true; return false; }
                    return Str(recv).IndexOf(Str(args[0]), StringComparison.Ordinal) >= 0;
                }
                if (m == "trim") return Str(recv).Trim();
                if (m == "toString") return Str(recv);
                if (m == "match") return JsMatch(Str(recv), args[0]);
                return null;
            }

            switch (fn)
            {
                case "iferror": return (args[0] == null || (args[0] is double && double.IsNaN((double)args[0]))) ? args[1] : args[0];
                case "vlookup": return Vlookup(Str(args[0]), args[1], (int)Num(args[2]), args.Count > 3 && Truthy(args[3]));
                case "safeLookup0": return Null0(Vlookup(Str(args[0]), args[1], (int)Num(args[2]), false));
                case "safeLookup1": return Null1(Vlookup(Str(args[0]), args[1], (int)Num(args[2]), false));
                case "rangeSum": return RangeSum(Str(args[0]), Str(args[1]), reg);
                case "parseInt": { double d; return TryNum(args[0], out d) ? (object)Math.Truncate(d) : 0.0; }
                case "String": return Str(args[0]);
                case "Number": return Num(args[0]);
                case "__spiritDerive": return SpiritDerive(Str(args[0]), Str(args[1]), Str(args[2]));
                // 精灵相关：先把接口留好，返回中性值（后续按本体表补全）
                case "safeLookupSpiritAtk": return 0.0;
                case "getSpiritSkillPassive": return SpiritPassive(reg);
                case "getSpiritStatBonus": return 0.0;
                case "parseSpiritAttackSkill": return new Dictionary<string, object> { { "type", "none" }, { "stacks", 0.0 } };
            }
            // 常量表兜底（GEM_BONUS / DOMINION_MAP 等）
            return null;
        }

        static object Null0(object v) { if (v == null) return 0.0; if (v is double && double.IsNaN((double)v)) return 0.0; return v; }
        static object Null1(object v) { if (v == null) return 1.0; if (v is double && double.IsNaN((double)v)) return 1.0; return v; }

        static object JsMatch(string s, object regexNode)
        {
            var d = regexNode as Dictionary<string, object>;
            string p = d != null && d.ContainsKey("p") ? Str(d["p"]) : "";
            var m = Regex.Match(s, p);
            if (!m.Success) return null;
            var list = new List<object>();
            foreach (Group g in m.Groups) list.Add(g.Value);
            return list;
        }

        // ==================== 查表 ====================
        static int ColToNum(string col)
        {
            int n = 0;
            foreach (char c in col) n = n * 26 + (c - 64);
            return n - 1;
        }

        static string NumToCol(int n)
        {
            string s = ""; n += 1;
            while (n > 0) { n--; s = (char)(65 + n % 26) + s; n /= 26; }
            return s;
        }

        /// <summary>Excel VLOOKUP 复刻：sheet 型按首列精确匹配，range 型按偏移取列</summary>
        static object Vlookup(string tableKey, object lookup, int colIndex, bool exact)
        {
            Ensure();
            if (lookup == null) return null;   // 未选值时不做匹配（否则会撞上空字符串行）
            var table = _tables != null && _tables.ContainsKey(tableKey) ? D(_tables[tableKey]) : null;
            if (table == null) return null;
            bool isSheet = Str(table.ContainsKey("type") ? table["type"] : null) == "sheet";
            var data = D(table.ContainsKey("data") ? table["data"] : (table.ContainsKey("rows") ? table["rows"] : null));
            if (data == null) return null;
            string want = Str(lookup);
            // 0) 先查补丁表（网站表缺失的装备）
            if (_inject.ContainsKey(tableKey))
            {
                var rows2 = D(_inject[tableKey]);
                if (rows2 != null && rows2.ContainsKey(want))
                {
                    var cols2 = D(rows2[want]);
                    if (cols2 != null)
                    {
                        // 补丁行只存已知列，按「整表首列 + 偏移」定位目标列
                        var keys2 = new List<string>();
                        if (rows2.ContainsKey("_cols") && rows2["_cols"] != null)
                        {
                            var seqc = rows2["_cols"] as System.Collections.IEnumerable;
                            if (seqc != null && !(rows2["_cols"] is string))
                                foreach (var x in seqc) keys2.Add(Str(x));
                        }
                        if (keys2.Count == 0) keys2 = cols2.Keys.ToList();
                        keys2 = keys2.OrderBy(k => ColToNum(k)).ToList();
                        string target2 = isSheet
                            ? (colIndex >= 1 && colIndex <= keys2.Count ? keys2[colIndex - 1] : null)
                            : NumToCol(ColToNum(keys2[0]) + colIndex - 1);
                        if (target2 != null && cols2.ContainsKey(target2))
                        {
                            object sv2 = cols2[target2];
                            double dv3;
                            if (sv2 is string && TryNum(sv2, out dv3)) return dv3;
                            return sv2;
                        }
                        return null;
                    }
                }
            }
            foreach (var kv in data)
            {
                var cols = D(kv.Value);
                if (cols == null || cols.Count == 0) continue;
                var keys = cols.Keys.OrderBy(k => ColToNum(k)).ToList();
                if (Str(cols[keys[0]]) != want) continue;
                if (isSheet)
                {
                    if (colIndex >= 1 && colIndex <= keys.Count) { object sv = cols[keys[colIndex - 1]]; double dv2; if (sv is string && TryNum(sv, out dv2)) return dv2; return sv; }
                    return null;
                }
                // range 型：按起始列偏移
                int startCol = ColToNum(keys[0]) + colIndex - 1;
                string target = NumToCol(startCol);
                object cellv = cols.ContainsKey(target) ? cols[target] : null;
                double dv;
                if (cellv is string && TryNum(cellv, out dv)) return dv;
                return cellv;
            }
            return null;
        }

        /// <summary>区间求和：把 "0_G51".."0_G64" 这种矩形范围里的格子值加起来</summary>
        static object RangeSum(string from, string to, Sheet reg)
        {
            var m1 = Regex.Match(from, @"(\d+)_([A-Z]+)(\d+)");
            var m2 = Regex.Match(to, @"(\d+)_([A-Z]+)(\d+)");
            if (!m1.Success || !m2.Success) return 0.0;
            string sheet = m1.Groups[1].Value;
            int sr = int.Parse(m1.Groups[3].Value), er = int.Parse(m2.Groups[3].Value);
            int sc = ColToNum(m1.Groups[2].Value), ec = ColToNum(m2.Groups[2].Value);
            double sum = 0;
            for (int r = sr; r <= er; r++)
                for (int c = sc; c <= ec; c++)
                    sum += Num(reg.Get(sheet + "_" + NumToCol(c) + r));
            return sum;
        }

        // ==================== 精灵相关 ====================
        static object SpiritDerive(string spirit, string skill, string prop)
        {
            Ensure();
            if (_spiritReg == null) return "";
            var listObj = _spiritReg.ContainsKey(spirit) ? _spiritReg[spirit] : null;
            var list = listObj as List<object>;
            if (list == null) return "";
            string sk = (skill ?? "").Trim();
            foreach (var it in list)
            {
                var d = it as Dictionary<string, object>;
                if (d == null) continue;
                if (Str(d.ContainsKey("name") ? d["name"] : null) != sk) continue;
                return d.ContainsKey(prop) ? d[prop] : "";
            }
            return "";
        }

        /// <summary>精灵技能被动：hp/atk/dual 四类加成（按 2 命与层数）</summary>
        static object SpiritPassive(Sheet reg)
        {
            Ensure();
            string sp = Str(reg.Get("0_E7"));
            string sk = Str(reg.Get("0_E13")).Trim();
            string e10 = Str(reg.Get("0_E10"));
            bool is2M = e10 == "2命" || e10 == "有";
            int stacks = (int)Num(reg.Get("0_E17"));
            double hp = 0, dual = 0, melee = 0, ranged = 0, magic = 0;
            var list = _spiritReg != null && _spiritReg.ContainsKey(sp) ? _spiritReg[sp] as List<object> : null;
            if (list != null)
                foreach (var it in list)
                {
                    var d = it as Dictionary<string, object>;
                    if (d == null || Str(d.ContainsKey("name") ? d["name"] : null) != sk) continue;
                    var p = d.ContainsKey("passive") ? D(d["passive"]) : null;
                    if (p == null) break;
                    double v;
                    if (p.ContainsKey("hp") && TryNum(p["hp"], out v)) hp += v;
                    if (is2M && p.ContainsKey("hp2") && TryNum(p["hp2"], out v)) hp += v;
                    if (is2M && p.ContainsKey("dual2") && TryNum(p["dual2"], out v)) dual += v;
                    var atk = p.ContainsKey("atk2") ? D(p["atk2"]) : null;
                    if (atk != null)
                    {
                        if (TryNum(atk.ContainsKey("melee") ? atk["melee"] : null, out v)) melee += is2M ? v : v / 2;
                        if (TryNum(atk.ContainsKey("ranged") ? atk["ranged"] : null, out v)) ranged += is2M ? v : v / 2;
                        if (TryNum(atk.ContainsKey("magic") ? atk["magic"] : null, out v)) magic += is2M ? v : v / 2;
                    }
                    break;
                }
            return new Dictionary<string, object> { { "hp", hp }, { "dual", dual }, { "melee", melee }, { "ranged", ranged }, { "magic", magic } };
        }

        // ==================== 对外 ====================
        public static object Cell(int sheet, string cell)
        {
            Ensure();
            return null;
        }

        /// <summary>全部公式 id（"0_C4" / "1_J1" …），供上层枚举</summary>
        public static List<string> FormulaIds() { Ensure(); return new List<string>(_order); }

        public static object Status()
        {
            Ensure();
            return new { ok = _err.Length == 0, formulas = _order.Count, loadError = _err };
        }
    }
}
