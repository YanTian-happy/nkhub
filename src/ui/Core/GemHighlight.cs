using System.IO;
using System.Text.Json;
using System.Windows.Media;

namespace NkHubNative;

/// <summary>
/// 宝石词条高亮色：和网页版 gemHi 等价，存在本机 JSON 里。
/// 宝石点数计算、镶嵌数据表的列头/芯片会用它上色；没设色的走默认。
/// </summary>
public static class GemHighlight
{
    // 和旧网页版一致：只有 金 / 紫 / 浅蓝（外加「无」）
    public static readonly (string Name, string Hex)[] Palette =
    {
        ("无", ""),
        ("金", "#E9C97C"),
        ("紫", "#C792EA"),
        ("浅蓝", "#7CB3FF"),
    };

    static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase);
    static bool _loaded;

    static string FilePath
    {
        get
        {
            // --data-dir 时配色也跟着独立目录走，副板和主程序互不覆盖
            if (!string.IsNullOrEmpty(NkHub.Program.DataDirOverride))
                return Path.Combine(Path.GetFullPath(NkHub.Program.DataDirOverride), "gemhi.json");
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NkHub", "native", "gemhi.json");
        }
    }

    public static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String) continue;
                string hex = p.Value.GetString() ?? "";
                if (hex.Length > 0) Map[p.Name] = hex;
            }
        }
        catch (Exception ex) { Diag.Warn("宝石高亮读取失败: " + ex.Message); }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Map));
        }
        catch (Exception ex) { Diag.Warn("宝石高亮保存失败: " + ex.Message); }
    }

    public static string HexOf(string? name)
    {
        EnsureLoaded();
        if (string.IsNullOrEmpty(name)) return "";
        return Map.TryGetValue(name, out var hex) ? hex : "";
    }

    public static void Set(string name, string hex)
    {
        EnsureLoaded();
        if (string.IsNullOrEmpty(name)) return;
        if (string.IsNullOrEmpty(hex)) Map.Remove(name);
        else Map[name] = hex;
        Save();
    }

    public static void ClearAll()
    {
        EnsureLoaded();
        Map.Clear();
        Save();
    }

    public static IReadOnlyDictionary<string, string> All
    {
        get { EnsureLoaded(); return Map; }
    }

    public static Brush? BrushOf(string? name)
    {
        string hex = HexOf(name);
        return hex.Length > 0 ? Parse(hex) : null;
    }

    /// <summary>淡色背景（默认 8% 透明度），用来给单元格/芯片铺底。</summary>
    public static Brush? TintOf(string? name, byte alpha = 0x14)
    {
        string hex = HexOf(name);
        if (hex.Length == 0) return null;
        var c = Parse(hex);
        return c == null ? null : new SolidColorBrush(Color.FromArgb(alpha, c.Color.R, c.Color.G, c.Color.B));
    }

    static SolidColorBrush? Parse(string hex)
    {
        try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return null; }
    }

    // ==================== 分组词条（物理输出 / 法师输出 / 骑士 / 治疗 / 其他）====================

    static List<(string Name, List<string> Gems)>? _cats;

    public static List<(string Name, List<string> Gems)> Categories(bool force = false)
    {
        if (!force && _cats != null && _cats.Count > 0) return _cats;

        string json = Api.Get("/api/gem/inlay/meta");
        if (string.IsNullOrEmpty(json))
        {
            try
            {
                string path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NkHub", "data", "gem_inlay.json");
                if (File.Exists(path)) json = File.ReadAllText(path);
            }
            catch { }
        }

        var cats = new List<(string, List<string>)>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
            if (doc.RootElement.TryGetProperty("categories", out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
                foreach (var c in arr.EnumerateArray())
                {
                    string name = c.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() ?? "" : "";
                    var gems = new List<string>();
                    if (c.TryGetProperty("gems", out var gs) && gs.ValueKind == JsonValueKind.Array)
                        foreach (var g in gs.EnumerateArray())
                        {
                            string s = g.ValueKind == JsonValueKind.String
                                ? g.GetString() ?? ""
                                : g.TryGetProperty("name", out var gn) && gn.ValueKind == JsonValueKind.String
                                    ? gn.GetString() ?? "" : "";
                            if (s.Length > 0 && !gems.Contains(s)) gems.Add(s);
                        }
                    if (name.Length > 0 && gems.Count > 0) cats.Add((name, gems));
                }
        }
        catch (Exception ex) { Diag.Warn("宝石分类读取失败: " + ex.Message); }

        if (cats.Count == 0)
        {
            var flat = new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(Api.Get("/api/gem/effects") is { Length: > 0 } fx ? fx : "[]");
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var g in doc.RootElement.EnumerateArray())
                    {
                        string s = g.ValueKind == JsonValueKind.String
                            ? g.GetString() ?? ""
                            : g.TryGetProperty("name", out var gn) && gn.ValueKind == JsonValueKind.String
                                ? gn.GetString() ?? "" : "";
                        if (s.Length > 0 && !flat.Contains(s)) flat.Add(s);
                    }
            }
            catch { }
            if (flat.Count > 0) cats.Add(("其他", flat));
        }

        _cats = cats;
        return cats;
    }
}
