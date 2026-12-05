// NkHub ; HTTP routes part (68-routes-calc.cs) - 伤害 / 破甲计算（v0.28.0 内置数据）
using System;
using System.Collections.Generic;

namespace NkHub
{
    public partial class Server
    {
        static void BuildRoutesCalc()
        {
            // ---- 伤害 / 破甲计算（数据：damage_*.json，可被 modules\data\ 覆盖）----
            Map("*", "/api/damage/meta", ctx => Damage.Meta());
            Map("POST", "/api/damage/calc", ctx => Damage.Calc(ReadJson(ctx)));

            // ---- T 压（v0.29.0）----
            // 4.0.4.1 副本限制（limitT）/ 4.0.4.3 额外易伤（0.2t−0.1）/ 4.0.4.4 跨T破甲增益 + 4.0.4.2 副本防御档
            // 入参：{"dungeon":"无尽之海","target":"三人本","equipT":28,"mainT":8}
            //   equipT = 不含主手的装备 T 级合计（-1/不给 = 不算额外易伤）；mainT = 主手 T 级
            Map("POST", "/api/damage/tpressure", ctx => Damage.TPressure(ReadJson(ctx)));

            // ---- 游戏本体附魔表（1113 条，客户端解包）----
            Map("*", "/api/enchant/game", ctx => EnchantGame.Query(Q(ctx, "q"), Convert.ToInt32(Q(ctx, "limit", "200")), Q(ctx, "type")));
            Map("*", "/api/enchant/game/index", ctx => EnchantGame.Index());

            // ---- 装备详情增强：合成材料 + 可出附魔与概率 ----
            Map("*", "/api/equip/extra", ctx => EquipExtra.Detail(Q(ctx, "name"), Q(ctx, "slot")));
            Map("*", "/api/equip/observed", ctx => EquipExtra.Observed(Q(ctx, "name")));

            // ---- 自研公式引擎（473 条 AST，与网站逐值对拍 115/115）----
            // 入参：{ "cells": { "0_H4": "圣殿骑士头盔", "0_E2": "穿透8", ... } }
            // 出参：关键结果格 + 状态
            Map("POST", "/api/damage/engine", ctx =>
            {
                var body = ReadJson(ctx);
                var cells = (body != null && body.ContainsKey("cells")) ? body["cells"] as Dictionary<string, object> : null;
                var reg = FormulaEngine.Compute(cells);
                var want = new[] {
                    "0_C3", "0_C4", "0_C5", "0_C6", "0_C16", "0_C17",
                    "0_C65", "0_C67", "0_C71", "0_C73", "0_C75",
                    "0_B67", "0_J90", "0_J92", "0_B69", "0_B71", "0_B73", "0_B79", "0_B81"
                };
                var outv = new Dictionary<string, object>();
                foreach (var c in want)
                {
                    var v = reg.Get(c);
                    double d;
                    if (v != null && v is string && double.TryParse((string)v, out d)) v = d;
                    outv[c.Substring(2)] = v;   // C4 / B79 … 去掉 sheet 前缀
                }
                // sheet1 的 J* 是各职业技能伤害格，一并返回（前端按 damage_cells 的说明标注）
                var skills = new Dictionary<string, object>();
                foreach (var id in FormulaEngine.FormulaIds())
                {
                    if (!id.StartsWith("1_J", StringComparison.OrdinalIgnoreCase)) continue;
                    var v = reg.Get(id);
                    double sd;
                    if (v is string && double.TryParse((string)v, out sd)) v = sd;
                    skills[id.Substring(2)] = v;
                }
                return new
                {
                    skillCells = skills,
                    ok = FormulaEngine.LoadError.Length == 0,
                    formulas = FormulaEngine.FormulaCount,
                    loadError = FormulaEngine.LoadError,
                    source = "自研引擎执行 473 条公式（与网站引擎对拍 115/115 一致）",
                    trust = "exact",
                    cells = outv
                };
            });

            // ---- 装备别名表：我方装备名 → 网站查表装备名（让引擎吃得到）----
            Map("*", "/api/damage/alias", ctx =>
            {
                var txt = Store.ReadStaticText("damage_equip_alias.json");
                if (string.IsNullOrEmpty(txt)) return new { ok = false, alias = new Dictionary<string, object>() };
                var d = Store.Ser.Deserialize<Dictionary<string, object>>(txt);
                object a;
                d.TryGetValue("alias", out a);
                return new { ok = true, count = (a as Dictionary<string, object>) != null ? ((Dictionary<string, object>)a).Count : 0, alias = a };
            });

            // ---- AI 桥接：状态快照 / 动作白名单 / 执行动作（v0.28.0）----
            // 只读优先；危险动作（内存写入、删数据、发版）永不进白名单；每次动作写 data\ai-actions.log
            Map("*", "/api/ai/state", ctx => AiBridge.State());
            Map("*", "/api/ai/actions", ctx => AiBridge.Actions());
            Map("POST", "/api/ai/run", ctx => AiBridge.Run(ReadJson(ctx)));

            // ---- AI 助手：配置 / 对话（用户自带 Key，工具调用只读+开关白名单）----
            Map("*", "/api/ai/config", ctx => AiChat.Config());
            Map("POST", "/api/ai/config", ctx => AiChat.SaveConfig(ReadJson(ctx)));
            Map("POST", "/api/ai/chat", ctx => AiChat.Chat(ReadJson(ctx)));
            Map("*", "/api/ai/local", ctx => AiChat.LocalProbe());
            // ---- v0.30：轻度联网搜索（只发问题文本；账号/箱子/聊天永不出站）----
            Map("POST", "/api/ai/websearch", ctx =>
            {
                var b = ReadJson(ctx);
                string q = b != null && b.ContainsKey("q") ? Convert.ToString(b["q"]) : "";
                int lim = b != null && b.ContainsKey("limit") ? Convert.ToInt32(b["limit"]) : 5;
                return WebSearch.Search(q, lim);
            });
            // 规则问答：没命中且本机有 Ollama → 交给本机模型（模型只通过工具取数）
            // 注意：机制/承伤/伤害这类规则已经明确说「未收录/缺输入」的，不再交给模型，避免它编。
            Map("POST", "/api/ai/ask", ctx =>
            {
                var body = ReadJson(ctx);
                var rules = AiRules.Ask(body);
                // v0.30：前端已经有模型/联网兜底时传 rulesOnly=true，别再白等本机 9B 一次
                bool rulesOnly = body != null && body.ContainsKey("rulesOnly") && Convert.ToBoolean(body["rulesOnly"]);
                if (rulesOnly) return rules;
                var m = Store.Ser.Deserialize<Dictionary<string, object>>(Store.Ser.Serialize(rules));
                bool ok = m != null && m.ContainsKey("ok") && Convert.ToBoolean(m["ok"]);
                if (ok) return rules;
                string err = m != null && m.ContainsKey("error") ? Convert.ToString(m["error"]) : "";
                bool unknown = err.IndexOf("答不了", StringComparison.Ordinal) >= 0 ||
                               err.IndexOf("没认出实体", StringComparison.Ordinal) >= 0 ||
                               err.IndexOf("算伤害需要", StringComparison.Ordinal) >= 0;
                if (!unknown) return rules;
                string q = body != null && body.ContainsKey("q") ? Convert.ToString(body["q"]) : "";
                if (string.IsNullOrEmpty(q)) return rules;
                object local = AiChat.TryLocal(q);
                if (local != null)
                {
                    var lm = Store.Ser.Deserialize<Dictionary<string, object>>(Store.Ser.Serialize(local));
                    bool lok = lm != null && lm.ContainsKey("ok") && Convert.ToBoolean(lm["ok"]);
                    if (lok) return local;
                }
                return (object)rules;
            });
            Map("*", "/api/ai/rules", ctx => AiRules.Status());
            // 截图识别：系统 OCR（离线免费，无需模型）
            Map("POST", "/api/ai/ocr", ctx => AiOcr.Scan(ReadJson(ctx)));
        }
    }
}
