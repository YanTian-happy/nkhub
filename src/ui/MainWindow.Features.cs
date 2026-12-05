using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace NkHubNative;

/// <summary>更多菜单里剩下的功能 + 箱子列表批量改名/标记颜色。</summary>
public partial class MainWindow
{
    void ShowInfo(string title, string body)
    {
        InfoTitle.Text = title;
        InfoBody.Text = body;
        InfoOverlay.Visibility = Visibility.Visible;
    }

    // ==================== 箱子列表：批量改名 / 标记颜色 ====================

    void BtnRenameSel_Click(object sender, RoutedEventArgs e)
    {
        if (Host.Content is IEditableShell ed) ed.RenameSelected();
        else Toast("当前页没有可编辑列表");
    }

    void BtnMarkColor_Click(object sender, RoutedEventArgs e)
    {
        if (Host.Content is IEditableShell ed) ed.MarkColorSelected();
        else Toast("当前页没有可编辑列表");
    }

    // ==================== 更多 · 数据 ====================

    void MoreRebuildNames()
    {
        var resp = Api.PostJson("/api/items/refresh", new { full = false });
        Toast(Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "名字库已重建" : "重建失败"));
    }

    void MoreExportRankCsv()
    {
        string json = Api.Get("/api/rank?limit=5000");
        if (string.IsNullOrEmpty(json)) { Toast("取物品排行失败（后端未连接？）"); return; }

        var sb = new StringBuilder();
        sb.AppendLine("itemId,name,total,slots,chests,gems,gemCount,enchantCount,stackable");
        int rows = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var it in doc.RootElement.EnumerateArray())
            {
                string G(string k) => it.TryGetProperty(k, out var v)
                    ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString())
                    : "";
                string name = G("name").Replace("\"", "\"\"");
                if (name.Contains(',')) name = "\"" + name + "\"";
                sb.AppendLine($"{G("itemId")},{name},{G("total")},{G("slots")},{G("chests")},{G("gems")},{G("gemCount")},{G("enchantCount")},{G("stackable")}");
                rows++;
            }
        }
        catch (Exception ex) { Toast("解析排行失败：" + ex.Message); return; }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出物品排行",
            FileName = $"物品排行_{DateTime.Now:yyyyMMdd_HHmm}.csv",
            Filter = "CSV (*.csv)|*.csv|所有文件 (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            Toast($"已导出 {rows} 行 → {dlg.FileName}");
        }
        catch (Exception ex) { Toast("写文件失败：" + ex.Message); }
    }

    // ==================== 更多 · 工具 ====================

    void MoreEnvCheck()
    {
        string env = Api.Get("/api/env/status");
        string diag = "";
        try
        {
            var r = Api.PostJson("/api/diagnose", new { });
            diag = Api.MessageOf(r) ?? "";
        }
        catch { }

        var sb = new StringBuilder();
        sb.AppendLine("== 环境状态 ==");
        sb.AppendLine(string.IsNullOrEmpty(env) ? "（取不到 /api/env/status）" : Pretty(env));
        sb.AppendLine();
        sb.AppendLine("== 自检 ==");
        sb.AppendLine($"后端：{(Api.Online ? "已连接 127.0.0.1:" + Api.Port : "未连接")}");
        sb.AppendLine($"实时通道：{(Sse.Connected ? "已连接" : "未连接")}");
        sb.AppendLine($"数据目录：{DataDir}");
        if (diag.Length > 0) sb.AppendLine($"诊断包：{diag}");
        ShowInfo("环境检测", sb.ToString());
    }

    static string Pretty(string json)
    {
        try
        {
            var sb = new StringBuilder();
            using var doc = JsonDocument.Parse(json);
            void Walk(JsonElement el, int depth)
            {
                string pad = new string(' ', depth * 2);
                switch (el.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (var p in el.EnumerateObject())
                        {
                            if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                            {
                                sb.AppendLine(pad + p.Name + ":");
                                Walk(p.Value, depth + 1);
                            }
                            else sb.AppendLine(pad + p.Name + ": " + p.Value);
                        }
                        break;
                    case JsonValueKind.Array:
                        foreach (var it in el.EnumerateArray()) Walk(it, depth);
                        break;
                    default:
                        sb.AppendLine(pad + el);
                        break;
                }
            }
            Walk(doc.RootElement, 0);
            return sb.ToString().TrimEnd();
        }
        catch { return json; }
    }

    // ==================== 更多 · 帮助 ====================

    void ShowAnnounce()
    {
        string text = "";
        try
        {
            string path = Path.Combine(DataDir, "announce.txt");
            if (File.Exists(path)) text = File.ReadAllText(path);
        }
        catch { }

        if (text.Trim().Length == 0)
        {
            var r = Api.Get("/api/online/status");
            if (!string.IsNullOrEmpty(r)) text = "线上状态：" + Pretty(r);
        }
        if (text.Trim().Length == 0) text = "没有新的启动公告。\n\n（把公告文本放到数据目录的 announce.txt 就会显示在这里）";
        ShowInfo("启动公告", text);
    }

    void ShowHelp()
    {
        ShowInfo("使用说明",
            "① 总览：本机数据量 + 全服实时人数，右上「刷新」拉最新。\n" +
            "② 账号管理：点行看详情；「登录账号/密码」点了直接复制；上号走窗口消息，不抢焦点。\n" +
            "③ 箱子内容：左侧箱子列表，点箱子看单箱明细；「全仓聚合」「检索结果」切换视图；\n" +
            "   编辑模式可多选后批量改名 / 标记颜色 / 删除。\n" +
            "④ 货架：商品与售价列表；每行「登记」填世界号，「删除」移除条目。\n" +
            "⑤ 聊天分析：实时抓包消息流、关键词雷达、屏蔽词。\n" +
            "⑥ 风险层：改内存类功能，先勾确认再用，只建议小号。\n" +
            "⑦ 百宝箱：宝石点数 / 伤害计算 / 镶嵌 / 模拟 / 数据总览等工具。\n\n" +
            "快捷键：Ctrl+K 打开搜索；Esc 关闭弹层。\n" +
            "顶栏「宝石高亮」设的颜色，会同步到宝石点数、镶嵌、模拟三个工具的宝石选择器。");
    }

    void ShowDevInfo()
    {
        var asm = typeof(App).Assembly;
        ShowInfo("开发者信息",
            $"奶块中枢 原生界面 v{asm.GetName().Version?.ToString(3)}\n" +
            $"运行时：.NET {Environment.Version}\n" +
            $"操作系统：{Environment.OSVersion}\n" +
            $"后端端口：{(Api.Online ? Api.Port.ToString() : "未连接")}\n" +
            $"数据目录：{DataDir}\n" +
            $"程序目录：{AppContext.BaseDirectory}\n\n" +
            "界面源码在 src\\ui，页面注册靠反射：新增一个 IPage 实现就自动出现在导航里。");
    }
}
