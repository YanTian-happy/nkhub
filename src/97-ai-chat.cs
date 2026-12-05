// NkHub · AI 助手（v0.28.0）
// 设计铁律：
//   1) AI 只做两件事：把中文翻成参数、把结果翻成人话；数值一律由本地引擎给；
//   2) 工具白名单只读为主，写操作只有 AiBridge 里那几个开关；
//   3) 缺参数就反问（status=need_input），不许猜；
//   4) Key 用 DPAPI 存在 settings.json，永不出现在界面明文/日志里。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NkHub
{
    public static class AiChat
    {
        const int MaxRounds = 4;

        // ==================== 配置 ====================
        public static string Base { get { return Capture.AiBase; } }
        public static string Model { get { return Capture.AiModel; } }
        static string Key { get { return Capture.AiKey; } }   // 内存里是明文，磁盘上是 dpapi:

        /// <summary>本地模型（127.0.0.1 / localhost）不需要 Key</summary>
        public static bool IsLocal
        {
            get
            {
                string b = (Base ?? "").Trim().ToLowerInvariant();
                return b.StartsWith("http://127.0.0.1") || b.StartsWith("http://localhost") || b.StartsWith("https://127.0.0.1");
            }
        }

        /// <summary>探测本地模型（Ollama 兼容 /api/tags）：返回可用模型列表</summary>
        public static object LocalProbe()
        {
            string b = (Base ?? "").Trim().TrimEnd('/');
            if (!b.ToLowerInvariant().Contains("11434"))
            {
                string root = b.Replace("/v1", "");
                if (root.Length > 0) b = root;
            }
            try
            {
                string url = b.Replace("/v1", "") + "/api/tags";
                string txt = Net.GetText(url, 256 * 1024, 4000);
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                var list = new List<object>();
                object ms;
                if (d != null && d.TryGetValue("models", out ms))
                    foreach (var m in (ms as System.Collections.IEnumerable) ?? new object[0])
                    {
                        var o = m as Dictionary<string, object>;
                        if (o == null) continue;
                        object nm; o.TryGetValue("name", out nm);
                        list.Add(Convert.ToString(nm));
                    }
                return new { ok = true, running = true, baseUrl = b, models = list };
            }
            catch (Exception ex)
            {
                return new { ok = false, running = false, baseUrl = b, error = ex.Message,
                             hint = "本地模型没启动：双击工作区的 start-ollama.bat，等它就绪再试" };
            }
        }

        public static object Config()
        {
            return new
            {
                ok = true,
                baseUrl = Base,
                model = Model,
                hasKey = !string.IsNullOrEmpty(Key),
                local = IsLocal,
                keyRequired = !IsLocal,
                keyMask = string.IsNullOrEmpty(Key) ? "" : (Key.Length <= 8 ? "****" : Key.Substring(0, 4) + "****" + Key.Substring(Key.Length - 4)),
                note = "Key 用 Windows DPAPI 加密保存；只允许 https，或 http://127.0.0.1"
            };
        }

        public static object SaveConfig(Dictionary<string, object> d)
        {
            var patch = new Dictionary<string, object>();
            if (d != null && d.ContainsKey("baseUrl")) patch["aiBase"] = Convert.ToString(d["baseUrl"]);
            if (d != null && d.ContainsKey("model")) patch["aiModel"] = Convert.ToString(d["model"]);
            if (d != null && d.ContainsKey("apiKey"))
            {
                string k = Convert.ToString(d["apiKey"]) ?? "";
                patch["aiKey"] = k.Length == 0 ? "" : k;     // Capture.SaveSettings 内部做 DPAPI
            }
            Capture.SaveSettings(patch);
            return new { ok = true, baseUrl = Base, model = Model, hasKey = !string.IsNullOrEmpty(Key) };
        }

        // ==================== 工具定义 ====================
        static string ToolsJson()
        {
            return @"[
 {""type"":""function"",""function"":{""name"":""server_status"",""description"":""全服实时在线人数 + 程序开关状态"",""parameters"":{""type"":""object"",""properties"":{}}}},
 {""type"":""function"",""function"":{""name"":""damage_engine"",""description"":""按 29 个输入格跑 473 条公式，返回精确结果格。cells 例：{""0_H8"":""传说之戟Ⅳ阶"",""0_E2"":""穿透8""}"",""parameters"":{""type"":""object"",""properties"":{""cells"":{""type"":""object"",""description"":""单元格 → 值""}},""required"":[""cells""]}}},
 {""type"":""function"",""function"":{""name"":""enchant_search"",""description"":""查本体附魔表（1113 条）：名称/权重/等级范围/可附部位/耗材"",""parameters"":{""type"":""object"",""properties"":{""q"":{""type"":""string""},""limit"":{""type"":""integer""}},""required"":[""q""]}}},
 {""type"":""function"",""function"":{""name"":""equip_extra"",""description"":""装备详情：合成材料 + 可出附魔与相对占比"",""parameters"":{""type"":""object"",""properties"":{""name"":{""type"":""string""},""slot"":{""type"":""string""}},""required"":[""name""]}}},
 {""type"":""function"",""function"":{""name"":""set_switch"",""description"":""开关类动作（白名单）：capture.chest / capture.chat / capture.autoImport / app.minimizeToTray / app.autoCheckUpdate"",""parameters"":{""type"":""object"",""properties"":{""action"":{""type"":""string""},""value"":{""type"":""boolean""}},""required"":[""action"",""value""]}}},
 {""type"":""function"",""function"":{""name"":""web_search"",""description"":""联网搜索（v0.30）：查更新公告/活动/攻略站/近期变化这类本地表没有的信息。只把问题文本发出去，不发账号/箱子/聊天"",""parameters"":{""type"":""object"",""properties"":{""q"":{""type"":""string"",""description"":""搜索词，尽量短（例：奶块 毁灭套 合成）""},""limit"":{""type"":""integer""}},""required"":[""q""]}}}
]";
        }

        // ==================== 工具执行 ====================
        static string ExecTool(string name, Dictionary<string, object> args, List<object> sources)
        {
            try
            {
                switch (name)
                {
                    case "web_search":
                        return WebSearch.ToolText(
                            args != null && args.ContainsKey("q") ? Convert.ToString(args["q"]) : "",
                            args != null && args.ContainsKey("limit") ? Convert.ToInt32(args["limit"]) : 5,
                            sources);
                    case "server_status":
                        return Store.Ser.Serialize(AiBridge.State());
                    case "damage_engine":
                        {
                            var cells = (args != null && args.ContainsKey("cells")) ? args["cells"] as Dictionary<string, object> : null;
                            var reg = FormulaEngine.Compute(cells);
                            var outv = new Dictionary<string, object>();
                            foreach (var c in new[] { "0_C3", "0_C4", "0_C5", "0_C6", "0_C17", "0_C71", "0_C75", "0_B79", "0_B81" })
                                outv[c.Substring(2)] = reg.Get(c);
                            return Store.Ser.Serialize(new
                            {
                                ok = true,
                                trust = "exact",
                                source = "自研引擎 473 条公式（与网站逐值对拍 115/115）",
                                cells = outv,
                                assumptions = new[] { "未在 cells 中给出的格子取默认值（多为 0）" }
                            });
                        }
                    case "enchant_search":
                        return Store.Ser.Serialize(EnchantGame.Query(
                            args != null && args.ContainsKey("q") ? Convert.ToString(args["q"]) : "",
                            args != null && args.ContainsKey("limit") ? Convert.ToInt32(args["limit"]) : 30, ""));
                    case "equip_extra":
                        return Store.Ser.Serialize(EquipExtra.Detail(
                            args != null && args.ContainsKey("name") ? Convert.ToString(args["name"]) : "",
                            args != null && args.ContainsKey("slot") ? Convert.ToString(args["slot"]) : ""));
                    case "set_switch":
                        return Store.Ser.Serialize(AiBridge.Run(new Dictionary<string, object>
                        {
                            { "action", args != null && args.ContainsKey("action") ? args["action"] : "" },
                            { "value", args != null && args.ContainsKey("value") ? args["value"] : false }
                        }));
                    default:
                        return "{\"ok\":false,\"error\":\"未知工具\"}";
                }
            }
            catch (Exception ex) { return "{\"ok\":false,\"error\":" + Store.Ser.Serialize(ex.Message) + "}"; }
        }

        static string SystemPrompt()
        {
            return @"你是 NkHub 内置的奶块助手。规则（必须遵守）：
1. 数值只能来自工具返回，禁止自己计算或估算。工具没给的数，就说「未收录」。
2. 工具返回 trust=exact 才可以给确定数字；没有工具结果就数字一律不给。
3. 工具返回的 assumptions 必须逐条转述给用户。
4. 参数不足时不要猜：直接问用户要，并给出 2~4 个可选项。
5. 只读优先；要改开关必须用户明确说「打开/关闭 X」，且只能用 set_switch 里列出的动作。
6. 需要本地表以外的实时信息（版本更新、活动公告、攻略站、最近改动）时调用 web_search；只发问题文本。
7. 引用网络结果必须写出处链接，并说明「来自网络」；网络摘要可能与游戏实际不符，不要把它当本地数值。
8. 回答用中文，简短，先说结论。";
        }

        // ==================== 主流程 ====================
        public static object Chat(Dictionary<string, object> d)
        {
            if (!IsLocal && string.IsNullOrEmpty(Key))
                return new { ok = false, needKey = true, error = "还没配置 AI Key；或点「用本地模型」免 Key 直接跑（需先启动 Ollama）" };

            var msgs = new List<object>();
            msgs.Add(new Dictionary<string, object> { { "role", "system" }, { "content", SystemPrompt() } });

            object historyObj;
            if (d != null && d.TryGetValue("messages", out historyObj))
                foreach (var m in (historyObj as System.Collections.IEnumerable) ?? new object[0])
                {
                    var mm = m as Dictionary<string, object>;
                    if (mm != null) msgs.Add(mm);
                }

            var trace = new List<object>();
            var sources = new List<object>();   // v0.30：web_search 用到的来源，带回给界面
            try
            {
                for (int round = 0; round < MaxRounds; round++)
                {
                    string body = Store.Ser.Serialize(new Dictionary<string, object>
                    {
                        { "model", Model },
                        { "messages", msgs },
                        { "tools", Store.Ser.Deserialize<object>(ToolsJson()) },
                        { "temperature", 0.2 }
                    });
                    string resp = Net.PostJson(Base.TrimEnd('/') + "/chat/completions", body, 90000);
                    var root = Store.Ser.Deserialize<Dictionary<string, object>>(resp);
                    object choicesObj;
                    if (root == null || !root.TryGetValue("choices", out choicesObj))
                        return new { ok = false, error = "接口返回异常：" + Trim(resp, 200) };
                    var choices = choicesObj as System.Collections.IEnumerable;
                    var first = choices.Cast<object>().FirstOrDefault() as Dictionary<string, object>;
                    var msg = first != null && first.ContainsKey("message") ? first["message"] as Dictionary<string, object> : null;
                    if (msg == null) return new { ok = false, error = "没有 message 字段" };

                    msgs.Add(msg);

                    object callsObj;
                    var calls = msg.ContainsKey("tool_calls") ? msg["tool_calls"] as System.Collections.IEnumerable : null;
                    if (calls == null) 
                    {
                        string content = msg.ContainsKey("content") ? Convert.ToString(msg["content"]) : "";
                        return new { ok = true, answer = content, rounds = round + 1, trace, sources };
                    }

                    foreach (var c in calls)
                    {
                        var call = c as Dictionary<string, object>;
                        var fn = call != null && call.ContainsKey("function") ? call["function"] as Dictionary<string, object> : null;
                        string name = fn != null && fn.ContainsKey("name") ? Convert.ToString(fn["name"]) : "";
                        string argStr = fn != null && fn.ContainsKey("arguments") ? Convert.ToString(fn["arguments"]) : "{}";
                        Dictionary<string, object> args = null;
                        try { args = Store.Ser.Deserialize<Dictionary<string, object>>(argStr); } catch { }
                        string result = ExecTool(name, args, sources);
                        trace.Add(new { round = round + 1, tool = name, args = argStr, resultLength = result.Length });
                        msgs.Add(new Dictionary<string, object>
                        {
                            { "role", "tool" },
                            { "tool_call_id", call != null && call.ContainsKey("id") ? call["id"] : "" },
                            { "content", result }
                        });
                    }
                }
                return new { ok = false, error = "工具调用轮次超限（" + MaxRounds + " 轮）", trace, sources };
            }
            catch (Exception ex)
            {
                return new { ok = false, error = ex.Message, trace, sources };
            }
        }

        // ==================== 本机 Ollama 兜底（原型） ====================
        // 规则答不了的问题交给本机模型；模型只能通过工具取数，不许凭记忆报奶块数值。
        static Dictionary<string, string> _wt;
        static Dictionary<string, string> WeaponTypes()
        {
            if (_wt != null) return _wt;
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                string t = Store.ReadStaticText("damage_equipment.json");
                var root = string.IsNullOrEmpty(t) ? null : Store.Ser.Deserialize<Dictionary<string, object>>(t);
                object b;
                if (root != null && root.TryGetValue("equipment", out b))
                {
                    var d = b as Dictionary<string, object>;
                    if (d != null)
                        foreach (var kv in d)
                        {
                            var o = kv.Value as Dictionary<string, object>;
                            if (o == null) continue;
                            object wt;
                            if (o.TryGetValue("weaponType", out wt) && wt != null) m[kv.Key] = Convert.ToString(wt);
                        }
                }
            }
            catch { }
            _wt = m;
            return m;
        }

        static DateTime _probeAt = DateTime.MinValue;
        static bool _probeOk;
        static string _probeB, _probeM;

        public static bool LocalDetect(out string baseUrl, out string model)
        {
            if ((DateTime.Now - _probeAt).TotalSeconds < 60)
            {
                baseUrl = _probeB;
                model = _probeM;
                return _probeOk;
            }
            baseUrl = null;
            model = null;
            foreach (var port in new[] { 11434, 11435 })
            {
                string b = "http://127.0.0.1:" + port;
                try
                {
                    string txt = Net.GetText(b + "/api/tags", 512 * 1024, 1500);
                    var d = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                    object ms;
                    if (d == null || !d.TryGetValue("models", out ms)) continue;
                    string first = null, prefer = null;
                    foreach (var it in (ms as System.Collections.IEnumerable) ?? new object[0])
                    {
                        var o = it as Dictionary<string, object>;
                        if (o == null) continue;
                        string nm = o.ContainsKey("name") ? Convert.ToString(o["name"]) : "";
                        if (string.IsNullOrEmpty(nm)) continue;
                        if (first == null) first = nm;
                        if (prefer == null && nm.ToLowerInvariant().Contains("qwen")) prefer = nm;
                    }
                    if (first != null)
                    {
                        baseUrl = b;
                        model = prefer ?? first;
                        _probeAt = DateTime.Now; _probeOk = true; _probeB = baseUrl; _probeM = model;
                        return true;
                    }
                }
                catch { }
            }
            _probeAt = DateTime.Now; _probeOk = false; _probeB = null; _probeM = null;
            return false;
        }

        static string LocalToolsJson()
        {
            return @"[
 {""type"":""function"",""function"":{""name"":""nk_state"",""description"":""NkHub 当前状态：抓包/导入开关、在线人数、版本"",""parameters"":{""type"":""object"",""properties"":{}}}},
 {""type"":""function"",""function"":{""name"":""list_equips"",""description"":""列装备；可按关键字、部位、武器类型过滤（武器类型如 猎魔主、猎魔副、法杖、龙枪）"",""parameters"":{""type"":""object"",""properties"":{""keyword"":{""type"":""string""},""slot"":{""type"":""string""},""weapon"":{""type"":""string""}}}}},
 {""type"":""function"",""function"":{""name"":""equip_detail"",""description"":""单件装备详情：部位/职业/T/四维/合成材料/可出附魔"",""parameters"":{""type"":""object"",""properties"":{""name"":{""type"":""string""}},""required"":[""name""]}}},
 {""type"":""function"",""function"":{""name"":""set_detail"",""description"":""套装详情：T级/逐件/主副手/职业"",""parameters"":{""type"":""object"",""properties"":{""name"":{""type"":""string""}},""required"":[""name""]}}},
 {""type"":""function"",""function"":{""name"":""dungeon_limit"",""description"":""副本/首领的进入门槛 T 与防御档"",""parameters"":{""type"":""object"",""properties"":{""keyword"":{""type"":""string""}},""required"":[""keyword""]}}},
 {""type"":""function"",""function"":{""name"":""damage_calc"",""description"":""按套装+副本+首领算造成伤害；返回各技能伤害、Boss攻击力、防御免伤"",""parameters"":{""type"":""object"",""properties"":{""set"":{""type"":""string""},""dungeon"":{""type"":""string""},""target"":{""type"":""string""},""mainTier"":{""type"":""integer""},""myDef"":{""type"":""integer""}},""required"":[""dungeon"",""target""]}}},
 {""type"":""function"",""function"":{""name"":""tpressure"",""description"":""副本 T 压计算：额外易伤/破甲率/防御档"",""parameters"":{""type"":""object"",""properties"":{""dungeon"":{""type"":""string""},""target"":{""type"":""string""},""equipT"":{""type"":""integer""},""mainT"":{""type"":""integer""}},""required"":[""dungeon"",""target"",""equipT""]}}},
 {""type"":""function"",""function"":{""name"":""set_switch"",""description"":""开关（白名单）：capture.chest / capture.chat / capture.autoImport / app.minimizeToTray / app.autoCheckUpdate"",""parameters"":{""type"":""object"",""properties"":{""action"":{""type"":""string""},""value"":{""type"":""boolean""}},""required"":[""action"",""value""]}}},
 {""type"":""function"",""function"":{""name"":""rules_ask"",""description"":""用本地规则问答查数值（套装/装备/副本/附魔/百科）"",""parameters"":{""type"":""object"",""properties"":{""q"":{""type"":""string""}},""required"":[""q""]}}},
 {""type"":""function"",""function"":{""name"":""fairy_sets"",""description"":""精灵装备的 4 套（套装名/效果/对应精灵）"",""parameters"":{""type"":""object"",""properties"":{}}}},
 {""type"":""function"",""function"":{""name"":""wiki_site"",""description"":""在 nkwiki 全站知识库（444 篇：副本攻略/机制/技能/数值百科）里检索"",""parameters"":{""type"":""object"",""properties"":{""q"":{""type"":""string""},""limit"":{""type"":""integer""}},""required"":[""q""]}}},
 {""type"":""function"",""function"":{""name"":""web_search"",""description"":""联网搜索（v0.30）：本地没收录的实时信息（更新公告/活动/攻略站）。只发问题文本"",""parameters"":{""type"":""object"",""properties"":{""q"":{""type"":""string""},""limit"":{""type"":""integer""}},""required"":[""q""]}}}
]";
        }

        static string LocalSystemPrompt()
        {
            return @"你是 NkHub（奶块中枢）的助手。你能闲聊，也能调工具查数据、算伤害、改开关。
规则（必须遵守）：
1. 涉及奶块的具体数值/装备/副本，必须调用工具；禁止凭记忆报数。
2. 工具没返回的数据，就说「本地没有收录」，不要编。
3. 列装备用 list_equips；单件用 equip_detail；套装用 set_detail；副本门槛用 dungeon_limit；算伤害用 damage_calc；T压用 tpressure；开关用 set_switch；规则查数用 rules_ask。
4. damage_calc 的参数：set=套装名（如「毁灭套」）、dungeon=副本名（如「尼伯龙根」）、target=首领名（如「海拉」）。不要把套装塞进 target。
5. 实时/外部信息（版本更新、活动、攻略站）用 web_search；引用时必须写出处链接，并说明「来自网络」。
6. 回答用中文、简短，先给结论。";
        }

        static int ParseTierNum(string t)
        {
            if (string.IsNullOrEmpty(t)) return 0;
            t = t.Trim();
            if (t.Length > 1 && (t[0] == 't' || t[0] == 'T')) t = t.Substring(1);
            int n;
            return int.TryParse(t, out n) ? n : 0;
        }

        static string ExecLocalTool(string name, Dictionary<string, object> a, List<object> sources)
        {
            try
            {
                switch (name)
                {
                    case "web_search":
                        return WebSearch.ToolText(
                            a != null && a.ContainsKey("q") ? Convert.ToString(a["q"]) : "",
                            a != null && a.ContainsKey("limit") ? Convert.ToInt32(a["limit"]) : 5,
                            sources);
                    case "nk_state":
                        return Store.Ser.Serialize(AiBridge.State());
                    case "list_equips":
                        {
                            string kw = a != null && a.ContainsKey("keyword") ? Convert.ToString(a["keyword"]) : "";
                            string slot = a != null && a.ContainsKey("slot") ? Convert.ToString(a["slot"]) : "";
                            string weapon = a != null && a.ContainsKey("weapon") ? Convert.ToString(a["weapon"]) : "";
                            // 模型常把「猎魔主」这类武器类型塞进 slot；slot 只认六个部位
                            if (!string.IsNullOrEmpty(slot) && slot != "头盔" && slot != "胸甲" && slot != "裤子" &&
                                slot != "鞋子" && slot != "主手" && slot != "副手")
                            {
                                if (string.IsNullOrEmpty(weapon)) weapon = slot;
                                slot = "";
                            }
                            var wt = WeaponTypes();
                            var rows = new List<string>();
                            foreach (var e in Damage.Equips())
                            {
                                string w = "";
                                wt.TryGetValue(e.name, out w);
                                bool kwHit = string.IsNullOrEmpty(kw) ||
                                             e.name.IndexOf(kw, StringComparison.Ordinal) >= 0 ||
                                             (!string.IsNullOrEmpty(w) && w.IndexOf(kw, StringComparison.Ordinal) >= 0);
                                if (!kwHit) continue;
                                if (!string.IsNullOrEmpty(slot) && e.slot != slot) continue;
                                if (!string.IsNullOrEmpty(weapon) && (w == null || w.IndexOf(weapon, StringComparison.Ordinal) < 0)) continue;
                                rows.Add(e.name + "（" + e.slot + (string.IsNullOrEmpty(e.cls) ? "" : " · " + e.cls) +
                                         " · T" + ParseTierNum(e.tier) + " · 力量" + e.force + " 护甲" + e.armor +
                                         " 抗性" + e.resistance + " 生命" + e.hp + "）");
                            }
                            if (rows.Count == 0)
                            {
                                var types = wt.Values.Distinct().Where(x => !string.IsNullOrEmpty(x)).Take(20);
                                return "没有匹配的装备（keyword=" + kw + " slot=" + slot + " weapon=" + weapon + "）。\n可用的 weapon 值：" + string.Join("、", types.ToArray());
                            }
                            return "找到 " + rows.Count + " 件装备：\n" + string.Join("\n", rows.Take(20).ToArray());
                        }
                    case "equip_detail":
                        {
                            string nm = a != null && a.ContainsKey("name") ? Convert.ToString(a["name"]) : "";
                            string real = AiRules.ResolveEquipName(nm) ?? nm;
                            string txt = AiRules.EquipDetailText(real);
                            return txt != null ? txt : "装备表里没有这条：" + nm;
                        }
                    case "set_detail":
                        {
                            string nm = a != null && a.ContainsKey("name") ? Convert.ToString(a["name"]) : "";
                            string real = AiRules.ResolveSetName(nm) ?? nm;
                            string txt = AiRules.SetDetailText(real);
                            return txt != null ? txt : "套装表里没有这条：" + nm;
                        }
                    case "dungeon_limit":
                        {
                            string kw = a != null && a.ContainsKey("keyword") ? Convert.ToString(a["keyword"]) : "";
                            var rows = AiRules.LimitRowsPublic()
                                .Where(r => string.IsNullOrEmpty(kw) ||
                                            Convert.ToString(r["dungeon"]).IndexOf(kw, StringComparison.Ordinal) >= 0 ||
                                            Convert.ToString(r["boss"]).IndexOf(kw, StringComparison.Ordinal) >= 0)
                                .Take(10).ToList();
                            if (rows.Count == 0) return "没有匹配的副本/首领：" + kw;
                            var lines = new List<string>();
                            foreach (var r in rows)
                                lines.Add(Convert.ToString(r["dungeon"]) + " · " + Convert.ToString(r["boss"]) +
                                          "：限制 " + Convert.ToString(r["limitT"]) + "T，防御档 " + Convert.ToString(r["defTier"]));
                            return string.Join("\n", lines.ToArray());
                        }
                    case "damage_calc":
                        {
                            string dungeon = a != null && a.ContainsKey("dungeon") ? Convert.ToString(a["dungeon"]) : "";
                            string target = a != null && a.ContainsKey("target") ? Convert.ToString(a["target"]) : "";
                            string set = a != null && a.ContainsKey("set") ? Convert.ToString(a["set"]) : "";
                            int mainTier = a != null && a.ContainsKey("mainTier") ? Convert.ToInt32(a["mainTier"]) : 0;
                            int myDef = a != null && a.ContainsKey("myDef") ? Convert.ToInt32(a["myDef"]) : 0;
                            // 模型常把套装塞进 target/dungeon：先认出来挪到 set
                            if (string.IsNullOrEmpty(set))
                            {
                                string cand = !string.IsNullOrEmpty(target) ? target : dungeon;
                                string sn = AiRules.ResolveSetName(cand);
                                if (sn != null)
                                {
                                    set = sn;
                                    if (!string.IsNullOrEmpty(target) && target == cand) target = "";
                                    if (!string.IsNullOrEmpty(dungeon) && dungeon == cand) dungeon = "";
                                }
                            }
                            // 「海拉」这类只给了首领名：先补上副本（有 target 时以 target 为准，别被副本行覆盖）
                            if (!string.IsNullOrEmpty(target) || !string.IsNullOrEmpty(dungeon))
                            {
                                var rows0 = AiRules.LimitRowsPublic();
                                Dictionary<string, object> row0 = null;
                                if (!string.IsNullOrEmpty(target))
                                    row0 = rows0.FirstOrDefault(r => Convert.ToString(r["boss"]) == target ||
                                                                     Convert.ToString(r["dungeon"]) == target);
                                if (row0 == null && !string.IsNullOrEmpty(dungeon))
                                    row0 = rows0.FirstOrDefault(r => Convert.ToString(r["dungeon"]) == dungeon ||
                                                                     Convert.ToString(r["boss"]) == dungeon);
                                if (row0 != null)
                                {
                                    dungeon = Convert.ToString(row0["dungeon"]);
                                    if (string.IsNullOrEmpty(target)) target = Convert.ToString(row0["boss"]);
                                }
                            }
                            var d = new Dictionary<string, object>();
                            d["dungeon"] = dungeon;
                            d["target"] = target;
                            d["detail"] = true;
                            if (!string.IsNullOrEmpty(set))
                            {
                                string sn = AiRules.ResolveSetName(set) ?? set;
                                var slots = AiRules.SetSlots(sn);
                                int armor = 0, resist = 0;
                                foreach (var kv in slots)
                                {
                                    d["slot_" + kv.Key] = kv.Value;
                                    var e = Damage.Equips().FirstOrDefault(x => x.name == kv.Value);
                                    if (e != null)
                                    {
                                        armor += e.armor;
                                        resist += e.resistance;
                                        if (kv.Key == "主手" && mainTier <= 0) mainTier = ParseTierNum(e.tier);
                                    }
                                }
                                if (myDef <= 0) myDef = armor + resist;
                                string cls = AiRules.SetClassOf(sn);
                                string ck = cls == "骑士" ? "dragonKnight" : cls == "射手" ? "ranger" : cls == "法师" ? "mage" : "";
                                if (ck.Length > 0) d["classKey"] = ck;
                            }
                            if (mainTier > 0) d["mainTier"] = mainTier;
                            if (myDef > 0) d["myDef"] = myDef;
                            return Store.Ser.Serialize(Damage.Calc(d));
                        }
                    case "tpressure":
                        {
                            var d = new Dictionary<string, object>();
                            d["dungeon"] = a != null && a.ContainsKey("dungeon") ? a["dungeon"] : "";
                            d["target"] = a != null && a.ContainsKey("target") ? a["target"] : "";
                            d["equipT"] = a != null && a.ContainsKey("equipT") ? a["equipT"] : 0;
                            d["mainT"] = a != null && a.ContainsKey("mainT") ? a["mainT"] : 0;
                            return Store.Ser.Serialize(Damage.TPressure(d));
                        }
                    case "set_switch":
                        return Store.Ser.Serialize(AiBridge.Run(new Dictionary<string, object> {
                            { "action", a != null && a.ContainsKey("action") ? a["action"] : "" },
                            { "value", a != null && a.ContainsKey("value") ? a["value"] : false } }));
                    case "rules_ask":
                        return Store.Ser.Serialize(AiRules.Ask(new Dictionary<string, object> {
                            { "q", a != null && a.ContainsKey("q") ? Convert.ToString(a["q"]) : "" } }));
                    case "fairy_sets":
                        {
                            var lines = new List<string>();
                            try
                            {
                                string t = Store.ReadStaticText("equip_meta.json");
                                var root = string.IsNullOrEmpty(t) ? null : Store.Ser.Deserialize<Dictionary<string, object>>(t);
                                var fe = root != null && root.ContainsKey("fairy_equip.sets") ? root["fairy_equip.sets"] as Dictionary<string, object> : null;
                                if (fe != null)
                                    foreach (var kv in fe)
                                    {
                                        var s = kv.Value as Dictionary<string, object>;
                                        if (s == null) continue;
                                        string sn = s.ContainsKey("setName") ? Convert.ToString(s["setName"]) : "";
                                        string desc = s.ContainsKey("setDesc") ? Convert.ToString(s["setDesc"]) : "";
                                        lines.Add(kv.Key + " → " + sn + (desc.Length > 0 ? "：" + desc : ""));
                                    }
                            }
                            catch { }
                            return Store.Ser.Serialize(new { ok = lines.Count > 0, count = lines.Count, sets = lines });
                        }
                    case "wiki_site":
                        {
                            string q = a != null && a.ContainsKey("q") ? Convert.ToString(a["q"]) : "";
                            int lim = a != null && a.ContainsKey("limit") ? Convert.ToInt32(a["limit"]) : 5;
                            return WikiSite.Render(q, lim) ?? "nkwiki 全站没有检索到相关内容：" + q;
                        }
                    default:
                        return "{\"ok\":false,\"error\":\"未知工具\"}";
                }
            }
            catch (Exception ex) { return "{\"ok\":false,\"error\":" + Store.Ser.Serialize(ex.Message) + "}"; }
        }

        public static object TryLocal(string q)
        {
            string b, m;
            if (!LocalDetect(out b, out m)) return null;
            try { return ChatLocal(q, b, m); }
            catch (Exception ex) { return new { ok = false, error = "本机模型调用失败：" + ex.Message }; }
        }

        static object ChatLocal(string q, string baseUrl, string model)
        {
            var msgs = new List<object>();
            msgs.Add(new Dictionary<string, object> { { "role", "system" }, { "content", LocalSystemPrompt() } });
            msgs.Add(new Dictionary<string, object> { { "role", "user" }, { "content", q } });
            var trace = new List<object>();
            var sources = new List<object>();
            for (int round = 0; round < 2; round++)
            {
                var body = new Dictionary<string, object>
                {
                    { "model", model },
                    { "messages", msgs },
                    { "stream", false },
                    { "think", false },
                    { "options", new Dictionary<string, object> { { "num_predict", 700 } } },
                    { "tools", Store.Ser.Deserialize<object>(LocalToolsJson()) }
                };
                string resp = Net.PostJson(baseUrl + "/api/chat", Store.Ser.Serialize(body), 45000);
                var root = Store.Ser.Deserialize<Dictionary<string, object>>(resp);
                var msg = root != null && root.ContainsKey("message") ? root["message"] as Dictionary<string, object> : null;
                if (msg == null) return new { ok = false, error = "本机模型返回异常：" + Trim(resp, 200) };
                msgs.Add(msg);

                var calls = msg.ContainsKey("tool_calls") ? msg["tool_calls"] as System.Collections.IEnumerable : null;
                if (calls == null)
                {
                    string content = msg.ContainsKey("content") ? Convert.ToString(msg["content"]) : "";
                    if (string.IsNullOrEmpty(content)) return new { ok = false, error = "本机模型没有给出回答" };
                    return new
                    {
                        ok = true, intent = "local_ai", mode = "local-model",
                        answer = content,
                        source = "本机模型 " + model + "（数值来自本地工具；本机 9B，回答可能有偏差）",
                        trace, sources
                    };
                }

                foreach (var c in calls)
                {
                    var call = c as Dictionary<string, object>;
                    var fn = call != null && call.ContainsKey("function") ? call["function"] as Dictionary<string, object> : null;
                    string name = fn != null && fn.ContainsKey("name") ? Convert.ToString(fn["name"]) : "";
                    Dictionary<string, object> args = null;
                    if (fn != null && fn.ContainsKey("arguments"))
                    {
                        var raw = fn["arguments"];
                        args = raw as Dictionary<string, object>;
                        if (args == null) { try { args = Store.Ser.Deserialize<Dictionary<string, object>>(Convert.ToString(raw)); } catch { } }
                    }
                    string result = ExecLocalTool(name, args, sources);
                    try
                    {
                        System.IO.File.AppendAllText(System.IO.Path.Combine(Store.DataDir, "ai-local.log"),
                            DateTime.Now.ToString("HH:mm:ss") + " " + name + " " + Store.Ser.Serialize(args) +
                            "\n-> " + (result.Length > 500 ? result.Substring(0, 500) : result) + "\n\n");
                    }
                    catch { }
                    trace.Add(new { round = round + 1, tool = name, ok = result.IndexOf("\"ok\":false", StringComparison.Ordinal) < 0 });
                    msgs.Add(new Dictionary<string, object> { { "role", "tool" }, { "content", result }, { "tool_name", name } });
                }
            }
            return new { ok = false, error = "本机模型工具轮次超限", sources };
        }

        static string Trim(string s, int n)
        {
            s = s ?? "";
            return s.Length <= n ? s : s.Substring(0, n);
        }

    }
}
