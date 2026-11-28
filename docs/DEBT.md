# NkHub 技术债与说明规范

> 生成于 2026-11-27（v0.26.0 清理轮）。这是「哪里还没说明白」的清单，不是功能待办。
> 重新统计：重跑生成脚本（见 HANDOFF「注释与债务」）。

## 一、注释规范

- 每个 `public` 方法写 `/// <summary>`：**做什么、谁调用、什么情况下返回什么**。
- 每个源文件第一行写职责：`// NkHub · xxx`（当前 16/16 个文件已覆盖）。
- 反例（不要写）：`/// 处理一下`、`/// TODO`。

## 二、当前覆盖率

代码 14404 行，public 方法 172 个，带注释 85 个（49.4%）。

| 文件 | public 方法 | 带注释 | 覆盖率 |
|---|---|---|---|
| `40-store.cs` | 55 | 27 | 49% |
| `70~76-*.cs`（原 70-tools 拆 7 份） | 32 | 18 | 56% |
| `50-capture.cs` | 23 | 12 | 52% |
| `30-net.cs` | 21 | 16 | 76% |
| `65-modules.cs` | 16 | 3 | 19% |
| `80-window.cs` | 7 | 1 | 14% |
| `20-xlsx.cs` | 4 | 4 | 100% |
| `MiniSqlite.cs` | 4 | 2 | 50% |
| `55-chat.cs` | 3 | 0 | 0% |
| `JsonCompat.cs` | 3 | 0 | 0% |
| `45-catalog.cs` | 2 | 1 | 50% |
| `60-server.cs` | 2 | 1 | 50% |

## 三、无注释 public 方法（按文件）

### `40-store.cs`（28 个）

- L156 `public static void Init(string baseDir)`
- L202 `public static void LoadElfSuits()`
- L225 `public static void LoadGemNameMaps()`
- L243 `public static void LoadEnchantMap()`
- L280 `public static void LoadEnchantDesc()`
- L294 `public static void LoadLegend()`
- L321 `public static void LoadSummon()`
- L380 `public static void LoadEnchantNum()`
- L568 `public static void LoadJobBase()`
- L595 `public static string EnchantText(string name)`
- L633 `public static string ElfSuitName(int id)`
- L640 `public static void LoadGemDefs()`
- L672 `public static void LoadEquipMeta()`
- L787 `public static long MaxDurability(string itemId)`
- L841 `public static void LoadMeta()`
- L927 `public static ItemMeta Lookup(string itemId)`
- L962 `public static string NameOf(string itemId)`
- L976 `public static string IconOf(string itemId)`
- L1004 `public static void LoadAccounts()`
- L1125 `public static string SaveAccounts()`
- L1251 `public static string DeleteAccount(string name, string group)`
- L1317 `public static void LoadChests()`
- L1532 `public static string SaveChests()`
- L1551 `public static void LoadShelves()`
- L1592 `public static string SaveShelves()`
- L1608 `public static void LoadWorldNos()`
- L1621 `public static string SaveWorldNos()`
- L1704 `public static void LoadNoAuto()`

### `70~76-*.cs`（原 `70-tools.cs` 拆出，14 个）

- L64 `public static string FileFor(string ver)`
- L113 `public static object List()`
- L138 `public static object Backup()`
- L244 `public static void Run()`
- L640 `public static void Init(string dataDir)`
- L645 `public static Cfg Default()`
- L666 `public static Cfg Load()`
- L694 `public static string Save(Dictionary<string, object> d)`
- L831 `public static void Init(string dataDir)`
- L836 `public static Cfg Default()`
- L853 `public static Cfg Load()`
- L890 `public static string Save(Dictionary<string, object> d)`
- L1559 `public static void Load()`
- L1583 `public static string Save()`

### `65-modules.cs`（13 个）

- L117 `public static void Init()`
- L183 `public static string Start(Mod m)`
- L250 `public static string Stop(Mod m)`
- L261 `public static List<object> List()`
- L280 `public static Mod Find(string id)`
- L347 `public static string SetEnabled(string id, bool on)`
- L357 `public static string Uninstall(string id)`
- L437 `public static void PublishEvent(string evt, object data)`
- L507 `public static void Extract(byte[] zipBytes, string destDir)`
- L539 `public static string Root()`
- L548 `public static List<object> List()`
- L586 `public static object Install(byte[] zipBytes)`
- L636 `public static string ContentType(string path)`

### `50-capture.cs`（11 个）

- L228 `public static object SettingsJson()`
- L250 `public static void AddRawCandidate(int ch, string content, string headHex)`
- L463 `public static void InitStorage(string baseDir)`
- L573 `public static void Save(bool force = false)`
- L676 `public static string Start(string serverIp, int port, bool all)`
- L765 `public static string Stop()`
- L1408 `public static object ImportToStore()`
- L2075 `public static void RefreshServerStats()`
- L2288 `public static object LiveChatsJson(string q, int limit, string channel, string server)`
- L2332 `public static void ExitApp()`
- L2399 `public static object StatusJson()`

### `80-window.cs`（6 个）

- L97 `public void EnsureVisible()`
- L146 `public static string Register(IntPtr hwnd)`
- L230 `public void FocusSearch()`
- L235 `public void Toggle()`
- L241 `public void Eval(string js)`
- L358 `public void SaveBounds()`

### `30-net.cs`（5 个）

- L51 `public static bool Allowed(string url)`
- L93 `public static byte[] GetBytes(string url, int maxBytes, int timeoutMs)`
- L101 `public static string GetText(string url, int maxBytes, int timeoutMs)`
- L208 `public static string ExePath()`
- L686 `public static object Status()`

### `55-chat.cs`（3 个）

- L38 `public static string Poll(string dir, out int added)`
- L93 `public static object Json(string q, string channel, int limit)`
- L98 `public static object Json(string q, string channel, string server, int limit)`

### `JsonCompat.cs`（3 个）

- L51 `public string Serialize(object o)`
- L253 `public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions o`
- L285 `public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)`

### `MiniSqlite.cs`（2 个）

- L22 `public string Str(int i)`
- L27 `public int Int(int i)`

### `45-catalog.cs`（1 个）

- L325 `public static object Query(string cat, string q, int page, int size)`

### `60-server.cs`（1 个）

- L1265 `public void Start()`

## 四、结构性技术债

| 项 | 现状 | 建议 |
|---|---|---|
| 大文件 | `60-server.cs`（调度 / 请求处理 / 静态资源）、`50-capture.cs` 2211 行、`40-store.cs` 1651 行 | 2026-11-29 已拆：SSE → `61-sse.cs`、路由 → `62~67-routes-*.cs`、工具 → `70~76-*.cs`；下一步可拆 `40-store.cs` |
| 落盘 | 箱子/物品仍以 JSON 全量读写（`chests.json`） | 数据量再涨就先上 JSONL 追加或 SQLite |
| 静默异常 | v0.26 已把 221 处 `catch { }` 改成 `catch { Diag.Swallowed++; }`，可在 `/api/capture/status` 的 `swallowed` 看到 | 排查线上问题时先看这个数 |
| 双构建链 | csc（.NET 4.8）与 dotnet 8 并存，`#if NET8_0_OR_GREATER` 分散 | 新增代码尽量不写双链分支；`JsonCompat` 只服务 net8 |
| 无 UI 接口 | v0.26 已删除 44 个前端零调用的实验接口 + 连带死类 | 新增接口前先确认前端或插件真的会调，并在 `docs/API.md` 出现 |
