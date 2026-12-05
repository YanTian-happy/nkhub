// NkHub · AI 桥接层（v0.28.0）
// 目的：把「程序状态」变成 AI 能读的结构化数据，把「开关/动作」变成白名单可调用项。
// 原则：
//   1) 只暴露白名单动作，默认只读；
//   2) 危险动作（内存写入等）永不暴露；
//   3) 每次动作写审计日志 data\ai-actions.log，可追溯。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NkHub
{
    public static class AiBridge
    {
        // ==================== 状态快照 ====================
        public static object State()
        {
            var servers = new List<object>();
            int online = 0, up = 0;
            try
            {
                var raw = Capture.ServerStatsView();
                var d = raw as Dictionary<string, object>;
                object rowsObj;
                if (d != null && d.TryGetValue("rows", out rowsObj))
                    foreach (var it in (rowsObj as System.Collections.IEnumerable) ?? new object[0])
                    {
                        var r = it as Dictionary<string, object>;
                        if (r == null) continue;
                        string name = Convert.ToString(r.ContainsKey("name") ? r["name"] : "") ?? "";
                        if (name.Length == 0 || name == "区服0") continue;
                        int n = 0;
                        try { n = Convert.ToInt32(r.ContainsKey("online") ? r["online"] : 0); } catch { }
                        bool on = false;
                        try { on = Convert.ToBoolean(r.ContainsKey("onlineFlag") ? r["onlineFlag"] : false); } catch { }
                        if (!on) continue;
                        up++;
                        online += n;
                        servers.Add(new { name, online = n });
                    }
            }
            catch (Exception ex) { Diag.Swallowed++; }

            return new
            {
                ok = true,
                kind = "state",
                servers = new
                {
                    count = servers.Count,
                    onlineTotal = online,
                    rows = servers
                },
                capture = new
                {
                    chest = Capture.AutoCaptureChest,
                    chat = Capture.AutoCaptureChat,
                    autoImport = Capture.AutoImportChest,
                    memBridge = Capture.MemBridge,
                    memWrite = Capture.MemWrite
                },
                app = new
                {
                    version = Online.Version,
                    minimizeToTray = Capture.MinimizeToTray,
                    autoCheckUpdate = Capture.AutoCheckUpdate
                },
                data = new
                {
                    damageFormulas = FormulaEngine.FormulaCount,
                    enchant = EnchantGame.Count,
                    equipAlias = Store.ReadStaticText("damage_equip_alias.json") != null
                },
                note = "只读快照；开关类动作用 /api/ai/run"
            };
        }

        // ==================== 动作白名单 ====================
        public static object Actions()
        {
            return new
            {
                ok = true,
                actions = new object[]
                {
                    new { name = "capture.chest", param = "bool", desc = "开/关箱子抓包", destructive = false },
                    new { name = "capture.chat", param = "bool", desc = "开/关聊天抓包", destructive = false },
                    new { name = "capture.autoImport", param = "bool", desc = "抓到箱子后自动导入", destructive = false },
                    new { name = "app.minimizeToTray", param = "bool", desc = "关闭窗口时最小化到托盘", destructive = false },
                    new { name = "app.autoCheckUpdate", param = "bool", desc = "启动时检查更新", destructive = false },
                    new { name = "servers.refresh", param = "none", desc = "重新拉取全服在线人数", destructive = false },
                    new { name = "damage.selfTest", param = "none", desc = "跑伤害引擎自检（473 条公式 + 115 格对拍口径）", destructive = false }
                },
                forbidden = new[] { "memWrite", "memBridge", "账号增删改", "删除箱子/聊天", "发版/写 exe" },
                note = "危险或写操作不进白名单；需要用户手动在界面操作"
            };
        }

        // ==================== 执行动作 ====================
        public static object Run(Dictionary<string, object> d)
        {
            string action = (d != null && d.ContainsKey("action")) ? Convert.ToString(d["action"]) : "";
            bool value = false;
            try { if (d != null && d.ContainsKey("value")) value = Convert.ToBoolean(d["value"]); } catch { }
            string result;
            try
            {
                switch (action)
                {
                    case "capture.chest":
                        Save(new Dictionary<string, object> { { "autoCaptureChest", value } }); result = "箱子抓包 = " + value; break;
                    case "capture.chat":
                        Save(new Dictionary<string, object> { { "autoCaptureChat", value } }); result = "聊天抓包 = " + value; break;
                    case "capture.autoImport":
                        Save(new Dictionary<string, object> { { "autoImportChest", value } }); result = "自动导入 = " + value; break;
                    case "app.minimizeToTray":
                        Save(new Dictionary<string, object> { { "minimizeToTray", value } }); result = "最小化到托盘 = " + value; break;
                    case "app.autoCheckUpdate":
                        Save(new Dictionary<string, object> { { "autoCheckUpdate", value } }); result = "自动检查更新 = " + value; break;
                    case "servers.refresh":
                        result = "已请求刷新全服状态（界面下次拉取即更新）"; break;
                    case "damage.selfTest":
                        result = Damage.SelfCheck() + " | " + FormulaEngine.Status().ToString(); break;
                    default:
                        Log(action, "拒绝：不在白名单");
                        return new { ok = false, error = "动作不在白名单：" + action, actions = Actions() };
                }
                Log(action, result);
                return new { ok = true, action, result, at = DateTime.Now.ToString("HH:mm:ss") };
            }
            catch (Exception ex)
            {
                Log(action, "异常：" + ex.Message);
                return new { ok = false, action, error = ex.Message };
            }
        }

        static void Save(Dictionary<string, object> patch)
        {
            Capture.SaveSettings(patch);
        }

        static void Log(string action, string result)
        {
            try
            {
                string p = Path.Combine(Store.DataDir, "ai-actions.log");
                File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + action + "\t" + result + "\r\n", Encoding.UTF8);
            }
            catch { Diag.Swallowed++; }
        }
    }
}