# 奶块中枢 · 交接摘要（2026-11-11 · v0.13.0）

> 新会话先读完本文件再动手。历史细节在 `README.md`；本文件只保留**现在必须知道的东西**。

---

## 0. v0.26.0（2026-11-27）结构变更速查

- **版本**：`src\30-net.cs` → `0.26.0`；exe 约 **94.1MB**（图标去重后，发版闸门已从 100MB 下调到 **80MB**）。
- **接口收敛（v0.26）**：删掉 44 个「前端从未调用、也无内部调用」的 API（实验性连点/快捷存取、内存探测、自动存仓、物品学习等连带类）。现在 `BuildRoutes()` 里只剩前端真正在用的接口 + `/api/m/`、`/api/modules`、`/api/plugins/ui/` 三个特殊路由；加新接口前先确认前端或插件真的会调。
- **文档对齐（v0.26）**：`docs/API.md` 由 `tools/gen-api-doc.ps1` 重新生成（支持 `if (path == …)` 分支与 `.xlsx` 后缀路由）；HANDOFF/README/AGENTS 的体积、版本、默认构建链已按实测更新。
- **数据目录**：`%APPDATA%\NkHub\data` 4.57GB → 677MB。`versions\` 只留最近 5 个，`dump\` 总共 ≤10 份 / ≤200MB，`diagnose\` 留 3 个；坏存档隔离到 `quarantine\`。
- **落盘**：统一 `Store.AtomicWrite(path, text)`（tmp → `File.Replace` + `.bak`）；读 JSON 用 `Store.ReadJsonSafe<T>`（坏则回退 `.bak`）。新增存档不要再手写 delete+move。
- **抓包日志**：`_dump` 是后台队列（`DumpLoop`），接收线程只入队；十六进制只写候选/定向/4001/5222 帧；`Loop` 外层有 try/catch，异常计数在 `/api/capture/status` 的 `frameErrors / dumpDropped / dumpError`。
- **图标**：`Program.LoadStaticPack` 只建索引；`IconGet` 按需解压（FIFO 800 张）；包内同名内容已由 `tools\pack-data.ps1` 去重，映射在 **`_icon_map.json`**（不是 `_icon_dedup.json`）。`PackGet("icons/...")` 仍然可用，判断存在性用 `PackHas`。
- **前端**：页面在 `20-shell.js` 的 `PAGES` 注册；切页统一走 `goTab`；hash 路由 `#/tab?c=坐标&s=槽位`。新增页 = `PAGES` 一项 + `#page-<id>` + 导航按钮。命令面板在 `15-palette.js`（Ctrl+K）。
- **扩展**：进程模块 `%APPDATA%\NkHub\modules\<id>\`（zip 安装、`permissions:["events"]` 可收推送）；界面插件 `%APPDATA%\NkHub\plugins\<id>\`（sandbox iframe + postMessage 白名单）。规范见 `docs\PLUGINS.md`。
- **接口文档**：`docs\API.md` 由 `tools\gen-api-doc.ps1` 从 `BuildRoutes()` 生成，加路由后重跑一次。
- **新会话验证顺序**：`tools\check-build.ps1` → `build.bat net8 F:\DSH工作区\nkbuild` → 起 exe 查 `/api/overview`、`/icon/*`、`/api/capture/status`。

## 0.4 启动画面（2026-11-29）

- **两段式**：进程起来到网页首帧之间由 `src\80-window.cs` 的原生 `SplashForm` 画（黑底 / 红色百分比 / 阶段文案），
  网页里的 `#splash` 接住「页面初始化到可操作」；原生画面在 `NkWindow.PageReady`（WebView2 `NavigationCompleted`）时关闭。
- **不再有假进度**：页面启动画面的百分比与阶段文案由 `ui\src\js\99-init.js` 的 `bootStage()` 按 `init()` 真实步骤推进，
  `init()` 完成后（最少展示 550ms）才播放揭露动画。`--splash-test` 可单独查看原生启动画面（不读数据、不起服务）。
- **顺序坑**：`Application.SetUnhandledExceptionMode` / `EnableVisualStyles` / `SetCompatibleTextRenderingDefault`
  必须在建启动画面之前调用，不能再放在 `RunServer()` 里，否则报「一旦在...创建了任何控件，则线程异常模式将不能再有任何更改」。

## 0.45 前端装配 / 构建清单 / 宿主桥（2026-11-29）

- **前端拆分**：`ui\src\skeleton.html` 只留骨架（CSS 已抽到 `ui\src\css\`：`10-base` / `20-scheme-c` / `30-scheme-d`），
  JS 28 个模块，顺序由 **`ui\src\js\order.txt`** 显式列出（新增模块要登记一行；没登记就不会被打包）。
  装配仍是 `tools\build-ui.ps1`（模板里 `@@NK_CSS@@` / `@@NK_JS@@` 两个占位），`-Check` 仍是构建门禁。
- **减少动效**：设置 → 外观 → 「减少动效」写 `localStorage.nk_set_reduceMotion`；勾上给 `<html>` 加 `.nk-rm`，
  CSS 把过渡/循环动画压到瞬时。没手动设过时跟随系统 `prefers-reduced-motion`。窗口切走时加 `.nk-hidden` 暂停动画。
- **宿主桥**：C# 不再拼页面内部调用，`NkHub.cs` 的浮窗跳转统一调 `window.nk.jumpChest()` / `window.nk.searchItem()`
  （实现在 `ui\src\js\05-bridge.js`，ui-lint 会检查这两个入口存在）。
- **源码清单收成一处**：`NkHub.csproj` 用 `src\*.cs`，`build.bat` 用 `for` 生成响应文件，`check-build.ps1` 用通配；
  新增 `.cs` 不用再同步任何清单。
- **SSE / 路由 / 工具拆分**：`Server` 改 `partial`，SSE 在 `src\61-sse.cs`；`BuildRoutes()` 只按原顺序调用
  `62~67-routes-*.cs` 里五个分域方法（加路由去对应域文件，别塞回 60-server）；`70-tools.cs` 按顶层类型拆成
  `70-versions` / `71-selftest` / `72-gemcalc` / `73-digboost` / `74-itemrefresh` / `75-learn` / `76-diag`。
- **数据目录瘦身**：版本库保留数 5 → 3（每份约 96MB）；抓包日志轮转 200MB/9 份 → 80MB/6 份。`r`n- **抓包半包语义（2026-11-29，v0.27.1）**：0x0234 报文没收齐时的半包兜底**只能并集、不能清空**（`EmitChestSnapshot(..., partial:true)`），\n  否则每次半包都会把整箱覆盖成当前这几十格；完整报文才整箱覆盖。`chest_import` 事件带 `partial`，前端只更新侧栏、不重拉明细，\n  半包 1.8 秒没有新数据会补一次最终导入。加新的落库入口时不要绕开这个 partial 参数。**已真机验证**（2026-11-29 开大箱子格数正确）。
- **改 `.ps1` 的坑**：仓库里带中文的 PowerShell 脚本是 **UTF-8 带 BOM**，用会丢 BOM 的编辑器/工具保存后，
  PowerShell 5.1 会按 ANSI 解析、报「Unexpected token」。改完先确认文件头是 `EF BB BF`（`tools\build-ui.ps1`、`check-build.ps1` 都踩过）。

## 0.5 注释与技术债（2026-11-27）

- 每个 `public` 方法必须有 `/// <summary>`（做什么 / 谁调用 / 返回什么）；每个源文件第一行写职责 `// NkHub · xxx`。
- 当前覆盖率与「无注释方法清单」见 [`docs\DEBT.md`](docs/DEBT.md)：172 个 public 方法里 85 个有注释（49.4%），新增方法必须写。
- **静默异常**：`catch { }` 已统一成 `catch { Diag.Swallowed++; }`，累计数在 `/api/capture/status` 的 `swallowed` 字段；排障先看这个数。
- **新增接口**：必须同时出现在 `docs\API.md`（重跑 `tools\gen-api-doc.ps1`）；前端和插件都不调的路由不要加。

---

## 一、当前状态（已核实）

| 项 | 值 |
|---|---|
| 版本 | **v0.27.1**（常量在 `src\30-net.cs` 的 `Online.Version`） |
| 版本规则 | MAJOR.MINOR.PATCH.SUB：小更新 `.00.01`、大更新 `.01.00`、大版本 `+1.00.00`（v4.37 之前的四段版本为历史记录，不再沿用） |
| 本地 exe | `F:\奶块中枢\build\nkhub.exe`（**94.1 MB**，2026-11-29 构建，net8 自包含 + 图标去重；csc 链约 63.9 MB，只用于回退） |
| 发布 exe | `docs/nkhub.exe` 已更新为 **v0.27.1，98,647,439 字节**（= `dist\nkhub.exe`，SHA256 `8ffffb9…`）；`docs/latest.json` 同步；本机已提交 `release: v0.27.0` |
| 远端发布 | **未推送**：`git ls-remote` 报 `Repository not found`（`YanTian-happy/nkhub` 仓库不可见/被删）。要真正对外发包，需要先恢复或改 GitHub remote，再 `git push` |
| 手机 APK | **已停止维护**；最后一次构建产物在 `build\mobile\nkhub-mobile.apk`（11.14 MB，独立版），已移出 git、不进 Release |
| GitHub | `YanTian-happy/NKhub`：仓库 404（API 与 git 均取不到），账号可能仍处于之前的风控状态 |
| Gitee 镜像 | `YanT114514/nkhub` 历史记录是 3.45，是否同步未核实 |
| 运行中的实例 | 通常是从 `build\nkhub.exe` 启动的，改动后要先杀进程再编译 |

---

## 二、目录与构建

```
F:\奶块中枢\
  src\NkHub.cs          启动入口（约 670 行，只剩 Program：窗口/托盘/服务器拉起）
  src\10-model.cs       数据模型 DTO（Account/Chest/宝石/传说/魔灵）
  src\20-xlsx.cs        极简 XLSX 读取器 + 生成器
  src\30-net.cs         出站网络 Net + 在线功能 Online（Version 常量在这里）
  src\40-store.cs       数据仓库 Store（Init / 原子写 / 元数据）
  src\41-store-lore.cs  传说装备 / 魔灵 / 附魔数值
  src\42-store-numeric.cs 职业数值 / 装备元数据
  src\43-store-account.cs 账号 CRUD / 密码加密 / 反馈中心
  src\44-store-world.cs 货架 / 村庄 / 世界号 / 世界名 / 背包快照
  src\45-catalog.cs     数据总览与图鉴 Catalog
  src\50-capture.cs     抓包引擎 Capture（收包循环 / 流重组 / 容器缓存）
  src\51~55-*.cs        报文/旧链/货架/落库/聊天（见 AGENTS「抓包域文件职责」）
  src\56-capture-persist.cs Feed / 设置 / 日志 / 计数器 / 持久化
  src\57-capture-import.cs  ApplyElf / ImportToStore
  src\58-capture-chat.cs 聊天抓包
  src\59-capture-shell.cs 桌面交互入口
  src\60-server.cs      HTTP 服务 Server（路由调度 / 请求处理 / 静态资源）
  src\61-sse.cs         Server 的 SSE 部分（订阅者 / 广播 / 事件流）
  src\62~67-routes-*.cs 路由表按域拆：core / static / account / capture / misc（BuildRoutes 里按原顺序调用）
  src\65-modules.cs     模块宿主 Modules
  src\70-versions.cs    版本库（备份 / 回滚 / 远程清单）
  src\71-selftest.cs    自检
  src\72-gemcalc.cs     宝石点数计算 + 装备镶嵌数据表
  src\73-digboost.cs    风险层（全秒补丁）
  src\74-itemrefresh.cs 物品字典刷新
  src\75-learn.cs       学习/收割 + 表格导出
  src\76-diag.cs        静默异常计数（Diag.Swallowed）
  src\80-window.cs      悬浮窗 / 托盘窗口 / 热键
  src\MiniSqlite.cs     独立 SQLite 读取器
  src\PackCrypto.cs     内嵌资源 AES 解密（构建时加密）
  src\JsonCompat.cs     .NET 8 下顶替 JavaScriptSerializer（#if NET8_0_OR_GREATER）
  ui\src\               前端源码（skeleton.html + js\ 14 个模块，按文件名顺序拼接）
  ui\index.html         生成物：整个前端拼成单文件（**不要手改**，改 ui\src 后跑 tools\build-ui.ps1）
  lib\                  WebView2 三个 DLL（csc 链编译时塞进 exe；dotnet 链走 NuGet 包）
  NkHub.csproj          .NET 8 工程（SDK 风格，只编现有源码，不做裁剪）
  build\build.bat       构建脚本（**默认 net8**；`build.bat csc` 才是 .NET Framework 4.8 旧链）
  build\publish.ps1     .NET 8 出包（解锁→闸门→自检→打资源→加密→dotnet publish→回填 build\nkhub.exe）
  build\data\           图标 1751 张 + 物品字典 JSON（打包进 exe）
  tools\                ui-gate.ps1 / ui-check.js / ui-lint.py / pack-data.ps1 / publish.ps1 / build-apk.sh
  mobile\               Android 壳工程（无 Gradle）—— 已停止维护
  docs\                 发布清单（latest.json / items.json）；exe、apk 已移出 git
  dist\                 本地发布 zip（已 gitignore）
```

构建：

```powershell
Get-Process nkhub | Where-Object { $_.Path -like '*build*' } | Stop-Process -Force
& cmd /c 'F:\奶块中枢\build\build.bat'        # csc 链，含 UI 校验门禁，失败会中止
& cmd /c 'F:\奶块中枢\build\build.bat net8'   # dotnet 8 链，产物同样是 build\nkhub.exe
```

.NET 8 SDK 放在 `F:\DSH工作区\dotnet8\dotnet.exe`（解压式，8.0.404；`dotnet8\sdk\` 下面是版本号目录，
exe 不在那里）。两条链都往 `build\nkhub.exe` 出包，发版脚本不用改。

**铁律**：`.bat` 必须 ASCII 无 BOM；`.ps1` 必须 UTF-8 **带 BOM**。

---

## 三、发版（含踩过的坑）

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File F:\奶块中枢\tools\publish.ps1 -Git -Notes "vX.XX: ..."
```

- `-Notes` **只能用 ASCII**（中文会触发 MissingArgument）
- 脚本会提交 `release: vX.XX` 并尝试 `git push`

### 版本号坑（务必检查）

改版本号**必须断言**，不能链式 replace：

```python
old = 'public const string Version = "4.17";'
assert old in s, "版本行没找到"
```

历史事故：4.07~4.16 一直用 `replace('4.15'→'4.16')`，而源码里就是 `4.06`，
replace 不命中也不报错，导致**版本号 10 个版本没变**，`/api/overview` 一直返回 4.06。

### 网络坑（Watt Toolkit）

用户开着 Watt Toolkit 加速 GitHub 时，hosts 把 `github.com` / `api.github.com` 指向 `127.0.0.1`，
由本机 443 反代。curl/git 会报：

```
schannel: CRYPT_E_NO_REVOCATION_CHECK
```

已配置：

```bash
git config --global http.schannelCheckRevoke false
git config --global http.sslVerify false
```

推送不要写进配置（避免 token 落盘）：

```powershell
# 用临时 header 传 token，不上 URL、不进 remote、不落盘（Git 2.31+）
$tk = Read-Host -AsSecureString 'GitHub PAT' | ForEach-Object { [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($_)) }
git -c "http.extraHeader=Authorization: Bearer $tk" push origin master
git update-ref refs/remotes/origin/master <new-sha>   # 用 URL 推送时 origin/xxx 不会自己更新
```

> 2026-12-12：分支是 **`master`**（不是 `main`）。仓库现用 `origin = https://github.com/YanTian-happy/nkhub.git`。

Token 权限：classic 勾 `repo` 即可；fine-grained 必须给 **Contents: Read and write**，
否则 `403 Resource not accessible by personal access token`。

---

## 四、功能与实现要点

### 抓包（箱子/聊天）

- 原始套接字 `SIO_RCVALL` 收全部流量，解密：`payload ^ 0xA5`
- 只喂候选连接会漏掉聊天 → 必须有 `feedAll`（v3.86）
- **聊天报文头是 `A5 ?? 8B A7`**，后面才是 protobuf；曾经写死 `08 07`（公屏类型），
  导致 `08 01` 的**附近频道全被跳过**（v4.04 修）
- 频道编号：`4=公屏`、`3=附近`、`5=私聊`、`6=队伍`、`7=公会`（`ChannelMap`）
- 纯数字正文曾被昵称启发式覆盖 → 现在只有正文**为空**才回退（v4.05）
- 5222 是 XMPP（Openfire，明文 XML），已实现 `<message>` 解析（v4.03），但实测游戏聊天不放这里

### 聊天页（v4.10~v4.15）

- 左右分栏：消息流 + 区服状态 / 历史搜索 / 屏蔽词 / 运行诊断
- 新接口：`/api/chat/diag`、`/api/chat/history`、`/api/chat/blockwords[/save]`
- 搜索结果带「收起」，各面板限高内部滚动，**页面本体不出滚动条**
- 坑：`.panel:last-child > div` 会连标题 `.ph` 一起拉伸 → 出现大片空白

### 物品详情（v4.18）

- 宝石：**一颗一行、词条横向铺开**（`宝石名 + 胶囊`），与箱子列表的宝石列共用 `gemRowsHtml()`；
  点胶囊显示该词条分类与说明（`/api/gem/effects` 只拉一次，`ensureGemDefs()`）
- 附魔：数值走 `build/data/enchant_num.json` + `Store.EnchantText(name, itemId)`，
  按装备 T 级与戒指档解析；文本里 `；注：` 之后的部分在界面上单独一行
- T 级标签从 itemId 取：`(?:^|[:_])t(\d+)(?=[:_]|$)`（`weaponry:w_t8_head` 与 `weaponry:t7_ring` 都认）

### 货架 vs 仓库（v4.27 → v4.33 丢弃 → v0.18.0 恢复为独立「货架」页）

> 结论先行：**v0.18.0 起货架进独立页面（`shelves.json`），不进箱子列表、不写 `captured.json`**；空箱子（0 件）照常记录。
> 判别信号不是方块 id，而是**商品记录里的价格物品字段**（field15 + field16 = 售价物品/数量）。
> v0.18.0 之前的段落保留作为踩坑记录，其中「直接丢弃」的说法已作废。

- **三种容器容量（用户 2026-11-09 更正）**：
  | 容量 | 是什么 | 要不要收录 |
  |---|---|---|
  | 150 | 海盗箱子 | 要 |
  | 30 | 储物箱 | 要 |
  | **8** | **杂货架**（上 4 格展示物品 + 下 4 格交换物） | **不要** |
- v4.27 我先按「容量 < 100 就是货架」判过，把 30 格储物箱误藏；v4.28 改成 **`shelf = capacity == 8`**
- v4.29 对「仓库管理中枢 v2.2」做的取证（那次它正在运行，PID 72056）：
  - exe 是 **UPX 加壳**（段名 UPX0/UPX1），本机没有 upx / 7z / 反编译工具，静态拿不到代码
  - **扫运行中进程内存**，找到杂货架的方块 id：`default:stall`、`stall_active`、`stall_buy`、`stall_buy_active`（图标 `items_stall*.png`）
  - 它有本地 Web API：`http://127.0.0.1:708/api/chests`（还有 /api/overview /stats /search /events /clear /refuse /tray）
    实测 111 条：`slot_count=150` 103 条、`slot_count=30` 8 条，**没有任何 8 格**
    → 它的识别方式就是「只收容量 30/150 的容器，8 格货架根本不入库」
- **卡点**：容器报文 payload 跨帧（150 格样本 8667,-5,5200，字段长度 3503 > 单帧剩余字节），
  单帧内定位不到容量字段；nkhub 的抓包是字节流扫描，只取坐标+物品
- **下一步**：抓包开着开一次杂货架（报文里带 `default:stall` 或容量 8），就能做全自动；
  在那之前只能：① 从 warehouse.db 导入来的箱子靠容量自动分；② 手动「标为货架」
- **v4.29 已实现的兜底**：抓包时若某段字节里出现 `default:stall` / `stall_active` / `stall_buy`，
  就把同段容器标 `Stall`，导入时写 `capacity = 8`（列表自动隐藏）。
  实测：现有 100MB+ dump 里 **0 命中** stall 明文 → 货架报文很可能压缩（见到 `78 9c`）或不带方块 id，
  所以这条检测目前只是"备着"，还没真正触发过
- **v4.30 找到了真正的判别信号（已实测）**：货架的商品记录带 **field15 价格物品**
  ```
  68 01 70 00 7a 0f "default:diamond"      ← 价格：钻石
  68 01 70 00 7a 14 "default:diamondblock" ← 价格：钻石块
  ```
  普通箱子/储物箱的记录只到 field5（`28 xx`），没有 `7a`。实测在 dump 里
  `7a <len> "<ns:name>"` 只出现在货架上（普通开箱时段 0 次误命中）
  - 实现：`ScanStreamItems` 扫到 0x7A+物品 id 形状 → `sb.IsShelf = true` →
    `FlushStream` 传给 `EmitContainer` → `cc.Stall = true` → 导入时 `capacity = 8`
- **回扫历史**：拿同一个规则把 dump 全量回扫，命中 8 个坐标，已标记 7 个货架：
  `3796,3,5729`、`3795,3,5718`、`3798,3,5729`、`4927,40,5818`、`4926,40,5819`、`4931,40,5819`、`2421,31,7534`
  （另一个 `4927,40,5819` 不在箱子列表里）
- 实测状态：137 个箱子 → 容量 150×52 / 30×4 / **8×7** / 未知 74；货架 7 个默认隐藏
- **v4.31 修了一个「检测根本没跑到」的 bug**：价格字段在物品记录**内部**，
  而 `ParseOneItem` 会把整条记录吃掉直接跳到末尾，外层循环永远看不到 `0x7A`。
  必须在 `[i,end)` 记录内部找 → `HasPriceField()`。修好后第一条货架才被认出来
- **v4.31/4.32 按用户要求改成「不记录」而不是隐藏**：
  - `FlushStream` 里认出货架 → 直接 `return`（`StallSkipped++`）
  - `EmitContainer` 里也直接 return → **不写 captured.json**（否则下次启动又被导回来）
  - 已把历史 7 条货架从 `captured.json` 和 `chests.json` 里删干净
  - UI 上「显示货架 / 标为货架 / 标为仓库」三个按钮已移除
- **v4.31 修了「1-2 件物品的箱子不记录」**：原来 `Items.Count < 3` 才落库，改成 `< 1`
- **v4.32 空箱子（0 件）也会记录**：判据是「坐标后面紧跟 field2(0x12) 长度域」= 容器报文，
  有它就落库，即使 0 件也会出现一条 `0 件` 的箱子（之前竹制海盗箱这类完全看不到）
  - 空箱子签名带上坐标，否则所有空箱签名相同会互相覆盖
- 实测（v4.36）：131 个箱子 → 150×52 / 30×4 / 未知 75，货架 0，空箱 2
- **v4.34 加了抓包诊断计数**（`/api/capture/status`）：
  `coordsSeen`（扫到坐标次数）、`containerFlags`（坐标后紧跟 0x12 长度域 = 容器报文）、
  `emptyEmitted`（0 件也落库的次数）、`stallSkipped`（丢弃货架次数）。
  用户反馈「竹制海盗箱（0 件）完全不出现」时，先看这四个数就能定位是哪一步没触发
  - 当时排查发现：`captured.json` 里 0 个空容器、附近也没有坐标记录，dump 里那段时间
    游戏 4001 端口流量极少且 dump 行被截断（`…`），无法从日志反推，只能靠计数
- **v4.35/4.36 修的两个真 bug**：
  1. 容器判定 **多跳了一个字节**（读完 z 又 `q++`，把 `0x12` 自己跳掉）→ `containerFlags` 恒为 0，空箱永远不落库
  2. 修好后判定又太宽 → 方块更新/聊天里的数字串被当容器，**生成了 34 个假空箱**
     （坐标像 `147-153,-1,468~474` 这种网格、`8560,784,9502`）
     → 加严：坐标合理性（|y|≤400、x/z 在 1~20000）+ **payload 必须以 `0x0A` 开头**（真实容器是 `12 len 0a blob`）
  - 另外加护栏：**0 件的空观测不允许把已有物品的箱子清零**
  - 已清理：`captured.json` 148 → 116（删 32 个假容器）、箱子 162 → 128、0 件 0 个
- 实测计数（v4.36 重启后）：`coordsSeen=2, containerFlags=0` —— 噪声不再被当容器
- **验证通过（v4.36）**：空箱子（0 件）能记录了。
  证据：`captured.json` 里 `8680,-5,5191` 有一条 `slots=0`、first=20:08:59 / last=20:17:19 的容器，
  界面上显示为「0 格 · 这个箱子没有记录」；货架则被 `stallSkipped` 计数丢掉（实测 =2）
  - 判定条件：坐标合理（|y|≤400、x/z 1~20000）+ 紧跟 `12 <len>` 且 payload 首字节 `0x0A`
  - 注意：早前版本空观测会把有物品的箱子清零，v4.36 已加护栏（`c.Slots.Count==0 && chest.itemEntries>0` 跳过）

### 货架的正式实现（v0.18.0）

- **数据**：`Store.Shelves`（`%APPDATA%\NkHub\data\shelves.json`，按坐标唯一，记录里带 `world`）。
- **解析**：`ParseOneItem` 在商品记录内部读 field15（`7a <len> "<id>"` 售价物品）与 field16（`80 01 <n>` 售价数量），存进 `StreamBuf.ShelfItems`；`FlushStream` 认出货架后调 `EmitShelf()`，**不再 return 丢弃**。
  - 实测样本：`default:t8_gemstone_ore_02 × 12` 售价 `80 01 14`（20 蓝钻）；`manship_book × 4` 售价 `80 01 39`（57 蓝钻）。
  - ⚠️ 未确认：field16 是整格总价还是每件单价，需要真机开一次货架对照游戏界面。
- **世界号（v0.20 / v0.20.1）**：货架报文（msgid `0x0252`）本身不带世界号；抓包时从两个下行明文报文识别**内部世界 ID** 后写进 `Capture.CurrentWorldId`，`EmitShelf` 落库时带上：
  - `0x0202 s2c_server_ready`（进/切世界必发，31 字节，body field4 = world_id；解密后签名 `A5 BA A7 A7 08`）；
  - `0x0215 s2c_block_data_batch`（区块更新时发，body field2 = world_id；解密后签名 `?? ?? B0 A7 0A`）。
  - ⚠️ 这个 ID **不是**游戏里显示的「世界几」：实测同一区服（无尽之海 zone 8）内部 ID 14 = 游戏显示世界 8、内部 ID 27 = 游戏显示世界 19；官方 `village_contribute` 返回的 `worldid` 也是内部 ID；切世界前后的明文小包全翻过，没有第二个世界号字段（很可能来自世界列表，走 HTTPS/加密报文）。
  - 因此 v0.20.1 加了对照表 `worldmap.json`（`Store.WorldNos`，`worldId → number`）：界面第一次遇到未登记的世界 ID 时卡片上显示「世界ID 27 · 登记世界号」，用户填一次游戏显示号即换算；接口 `GET /api/worldmap`、`POST /api/worldmap/set`。**没有按区服区分**，跨区服同 ID 会串，当前按单区服使用。
  - 本地村庄表（`VillageRec` / `Store.Villages` / `LoadVillages` / `MatchVillage` / `/api/villages*`）已整段删除；`/api/village`（官方玩家村庄查询）保留。
  - 局限：抓包在进世界之后才启动时，要等 `0x0215` 或一次切世界才有内部 ID，期间货架记 `world=0`（界面显示「世界未知」），不会回填。
- **接口**：`/api/shelves`（列表 + q 搜索 + stats：shelves/items/sale/sold，返回 world 与附魔/耐久/宝石字段，与 `/api/chest/items` 同形）、`/api/shelves/delete`。
- **界面**：导航「货架」页，商品**平铺卡片**（不分组、不合并），每张卡片常显 世界/坐标/槽位 + 售价 + 在售/已售出 + 属性行；SSE `shelf_sync` 事件驱动实时刷新（6 秒轮询留作断线兜底）。
- **离线验证**：`build-test\shelftest`（反射调 `Capture.Feed` 喂 dump 里抽出的 `0x0202/0x0215` 帧，断言世界号 14/27/24/53；再喂 `sample*.hex` 断言商品/售价/坐标，且货架带 `world`）。

### 参考资料存档（v4.27）

- `refs/数据摘要8.6.26.11.docx` + 同名 `.txt`（从 document.xml 抽出的段落）+ `refs/README.md`
- 这份文档是奶块几乎全部数据的权威来源；已取用 3.4 韧性（Ⅰ~Ⅴ = PVP 点 +1/+2/+3/+4/+4）

### 玩家村庄查询 + 箱子列表编辑模式（v4.25 → v4.26）

> **v4.26 踩坑记录**：v4.25 我改代码时把 `const eb = $('#btnChestEdit');` 并进了上一行注释里，
> 导致 `bindChestEdit()` 抛 ReferenceError。init 里那串绑定是**一条调用链**，
> 于是后面的 `bindVillageTool()` 等全没执行 —— 「编辑」按钮和「查询」按钮同时失灵就是这么来的。
> 现在那条链改成逐个 `try/catch`，任何一个绑定失败都不再拖垮其余。


- **玩家村庄查询**（百宝箱第 3 个工具，搬自 `naikuai_chat_monitor`）
  - 接口是从那个 exe 里逆出来的：`POST https://nkg{zone}.huya.com/village_contribute`，form `uid=<玩家UID>`
    （GET、json body 都只回 `{"errno":2000}`；必须 form + uid）
  - 本机转发：`GET /api/village?uid=&zone=` → 返回 `{ok, uid, zone, rows:[{rank,name,worldid,position,contribution}]}`
  - `uid` 只收纯数字（正则 `^\d{1,15}$`），`zone` 限 1~40，两个都做了校验
  - 区服下拉来自 `/api/servers/status` 的 `zoneId`（v4.25 给 `SrvStat` 加了 `zoneId`，
    对应官方 serverlist 的 `zone_id`，正好等于 nkg 编号）
  - 实测：uid=103015 + nkg1 返回 8 条村庄贡献
- **箱子列表多选改造**：删掉每行的小复选框（太小点不准）
  - 卡片标题右侧「编辑」→ 进入编辑模式，出现 改名 / 标记颜色 / 删除 / 完成 四个按钮
  - 编辑模式下**点整行 = 选中，再点 = 取消**，选中行金色高亮 + 右上角 ✓
  - 改名/标色/删除都是对**已选多个**批量执行；删除走 `/api/chest/delete-batch`
  - 离开箱子页会自动退出编辑模式并清空选择

### 箱子内容搜索 + 侧栏拆分（v4.23 → v4.24）

- **v4.24 修总览变形**：`.shell` 是 `grid-template-columns:272px 1fr`，之前只把 `aside` 设 `display:none`，
  main 被塞进 272px 第一列 → 整个总览挤成一条。现在隐藏时加 `.shell.noSide{grid-template-columns:1fr}`
- 侧栏「🔍 搜索 + 仅含宝石」卡片**已删除**（它同时喂着 总览/账号/聊天/箱子 四个页面，正是互相干扰的根源）
- 各页搜索拆成独立的：
  - 箱子：`#isQ`（全局搜物品/宝石/附魔）+ 侧栏 `#chestFilter`（只筛箱子列表）
  - 账号：`#accQ`；聊天：`#chatQ`
- 「搜索箱子内容」结果进箱子面板第三个页签 **检索结果**（`#chestSearchView`），
  命中数量显示在页签上（`检索结果 (N)`），空结果也切过去显示空态
  - 搜索条 `#searchPanel` 设 `flex:0 0 auto`，不再和箱子面板平分高度（v4.23 的空白就是它）
- 接口：`GET /api/item/search?q=&limit=200`（物品名/itemId/宝石名/宝石词条含等级/附魔名）
- 独立性核查结论：真正跨页共享的只有 `#q`（已拆）；`renderXSide()` 都有 `current` 守卫；
  三个内置插件各自一条 `plug_<id>` 开关，`applyPluginGate()` 按页签独立生效
- 结果行点击 → 切到该箱子单箱视图、展开对应分组、金色高亮该槽位
- 搜索防抖 320ms + 回车立即搜

### 职业基础数值（v4.21）

- 数据：`build/data/jobbase.json`（用户提供的表）
  - `jobs`：6 个职业（骑士 / 龙骑士 / 影刃 / 弓箭手 / 攻击类魔导师 / 占星师）分组表，共 78 行
  - `enchants`：19 个附魔族的逐级文本（盾墙/强化影袭/突袭/月影/多重/爆裂/炽热/寒冰/治愈/三种落陷/三种庙旺/星辰共鸣/强化龙枪/龙之领域/强化龙血）
- 接口：`GET /api/jobbase`
- 物品详情底部「职业基础数值」就地展开；附魔数值优先走 `enchant_desc.json`，缺失时落到本表
- 注：`治愈I`（拉丁 I）也能命中，靠 `SplitEnchName` 的 ASCII 罗马数字兜底

### 魔灵 / 召唤物（v4.20）

- 数据：`build/data/summon.json`（用户提供的表）
  - `families`：魔灵 / 火灵 / 水灵 / 死灵 的 Ⅰ~Ⅲ（+ 魔灵「无特殊附魔」）= 13 条，
    含「增加X%普攻伤害 / 召唤物倍率」与召唤物攻速（水灵 5 秒，其余 2 秒）
  - `aliases`：游戏里附魔叫「魔灵召唤Ⅰ/水灵召唤Ⅱ」，表里叫「魔灵Ⅰ/水灵Ⅱ」→ 别名映射
  - `legends`：末日预兆 / 圣羽降临 / 神谕黄昏 三把镰刀的召唤物倍率（含黑夜女神 43% 灵能灌注）
- 接口：`GET /api/summon`
- 物品详情：召唤类附魔直接显示「增伤 + 倍率 + 攻速」；
  传说镰刀的专属技能下面追加召唤物表
- **末日预兆的四骑士 = 瘟疫 / 战争 / 饥荒 / 死亡**（用户 2026-11-09 确认，按 `2.3.4.2召唤师` article 487 为准）。
  `9.2.1`（article 521）原文写的是「征服骑士」，v4.22 已改成「瘟疫骑士」，箭雨那套机制保留
  （两篇只在第一个骑士的名字上不同，数据完全一致）

### 传说装备与戒指技能（v4.19）

- 数据：`build/data/legendary.json`（用户提供的表，原始文本留在 `F:\DSH工作区\legend_raw.tsv`）
  - `stages`：23 种传说武器 × Ⅰ~Ⅴ阶 = 85 行（基础属性 + 固定附魔组合）
  - `skills`：38 条 Ⅳ/Ⅴ阶专属技能（女神之怒 / 末日预兆 / 以牙还牙 …）
  - `ringSkills`：20 个戒指技能 × 一~三级 = 44 行（说明 + CD）
- 接口：`GET /api/legendary`
- 物品详情：名字去掉 `Ⅳ阶`/`Ⅳ阶/Ⅴ阶` 后查表 → 显示阶表（当前阶高亮）+ 专属技能；
  报文里没带阶就列 Ⅰ~Ⅴ 全表并提示
- 戒指：显示「戒指技能一览」就地展开（20 个技能的各级说明与 CD）
- **未实测**：仓库里只有「传说XX残片」，没有一件真正的传说装备，阶表/专属技能按名字匹配，
  等抓到真装备再核对一次

### 布局（v4.12）

一次性修了四个导致底部留白的问题：

1. `.shell` 用 `height:100vh`，但它在 58px header 下面 → 溢出被裁
2. `body` 不是 flex，剩余高度没交给 shell → 改 `body{display:flex}` + `.shell{flex:1;min-height:0}`
3. `grid-template-rows:1fr` 会被内容 min-content 顶大 → `minmax(0,1fr)`
4. `.page > .panel` 用 `flex-basis:auto` → 改 `0%`

验证方式：四页 × 三种窗口，`页面底部 - (窗口高 - 26)` 必须全为 0。

### 全服实时状态（v4.11）

```
https://next.huya.com/serverlist_all      → online_num
```

- 只保留 12 个正式区服（过滤「区服0」与未开放服）
- 灯与右上角「本地服务正常」同一套绿点发光样式
- 前端只拉快照，不做后台轮询

### 手机（v4.16 / v4.17）—— ⚠️ 已停止维护（2026-12-12 标注）

> **手机端已荒废**：自 v0.30.x 起不再随主程序更新，`docs\nkhub-mobile.apk` 已移出 git
> （不再随 Release 分发）。以下为历史技术记录，仅供将来接手时查阅，**不要据此认为手机端可用**。

**电脑端**：`/api/lan/info`、`/api/lan/set`；监听 `http://+:port/`；
非本机访问必须带 `?t=<token>`（403 页面），因为 `accounts.json` 有明文密码。

**手机 APK**：独立版，不依赖电脑。

- 构建：`tools/build-apk.sh`（aapt2 + javac + d8 + zipalign + apksigner，**无 Gradle**）
- 工具链在 `F:\nk_apk\`（ASCII 路径，中文路径 aapt2 会报「找不到目录」）
  - JDK 17：`F:\nk_apk\jdk\jdk-17.0.21+9`
  - build-tools/android-34、platform-34：`F:\nk_apk\bt`、`F:\nk_apk\plat`
- 页面：`F:\nk_apk\src\assets\index.html`（自包含，相对路径 `data/` `icons/`）
- assets 内含：1751 图标 + `items_meta.json` + `enchant_desc.json` + `servers.json` 快照
- Java 侧：`NkNative.serverList()` 返回缓存 JSON，`refresh()` 异步拉官方接口
- 功能：全服状态 / 账号本（localStorage + 导入导出）/ 物品字典
- **不提供**：箱子内容、聊天分析、一键上号（手机无法抓包与操作窗口）

---

## 五、已知限制（不要重复踩）

| 项 | 状态 |
|---|---|
| 附魔数值 | v4.18 起用 `build/data/enchant_num.json`（nkwiki 第一章 1.0.1~1.2.1，article 421~432）；v4.19 戒指技能表兜底（弹射Ⅰ）；v4.20 魔灵表兜底（魔灵/火灵/水灵/死灵 Ⅰ~Ⅲ，含「XX召唤」别名）；v4.21 职业基础数值表兜底（盾墙/强化影袭/突袭/月影/多重/爆裂/炽热/寒冰/治愈/星辰共鸣/庙旺/强化龙血等）。实测 68 个词条里 **64 个有值**，只剩 **韧性Ⅰ~Ⅳ** 4 个没有数值来源，界面显示「未收录数值」 |
| 货架 vs 箱子 | 报文同构，暂无法区分；未做 |
| 耐久/宝石/附魔字段 | 部分装备报文里有耐久，宝石/附魔字段未定位 |
| 未知物品 | **已大幅改善（v0.10.02）**：物品名来自游戏本地化文件 `D:\4399奶块\tmp\locale\zh_CN\netcraft.mo`（gettext，7992 条「英文名→中文名」）。规则：id `default:ore_zoisite` 去命名空间得 `ore_zoisite`，归一化（去掉下划线/空格、转小写）成 `orezoisite`，匹配 .mo 的 `Ore Zoisite`，得中文名「坦桑石矿石」。实测把字典从 821 条扩到 **7576 条**（其中 419 条纠正了旧错名）。仍缺图标（847/7576） |
| 物品图标 | 官方 OSS `https://nctrade.oss-cn-hangzhou.aliyuncs.com/item/items_<短名>.png` 公开可下；桶不能列举，按名可命中约 20%，其余图标在 MPQ 纹理里 |
| Gitee 镜像 | 停在 3.45，需要凭据才能同步 |
| 游戏资产 | MPQ `.dat` 是**标准格式**（magic `MPQ\x1a`，4 个共 1.6GB、约 3.1 万文件），哈希表/块表解密已验证可用；**但物品 id 和中文名都不在 MPQ 里**——名字在 `netcraft.mo`，id 在运行时内存 |

---

## 五之二、刷新物品字典（v0.10.03）

物品名与图标的来源和刷新方式：

| 数据 | 来源 | 说明 |
|---|---|---|
| **中文名** | `D:\4399奶块\tmp\locale\zh_CN\netcraft.mo`（gettext，7991 条「英文名→中文名」） | 游戏官方译名，最权威 |
| **物品 id** | 游戏进程内存扫描（约 15100 个 id） | 需游戏运行 |
| **图标** | 官方 OSS `https://nctrade.oss-cn-hangzhou.aliyuncs.com/item/<名>.png` | 命名不统一，需按 5 种规则试 |

**匹配规则**：id 去命名空间 → 归一化（去下划线/空格、转小写）→ 匹配 .mo 的英文名 → 中文名。
例：`default:ore_zoisite` → `orezoisite` → `Ore Zoisite` → **坦桑石矿石**。

**两种刷新方式**（结果都写到 `<exe目录>\modules\data\items_meta.json`，优先级高于内嵌字典，**不需要重新编译**）：

| 模式 | 命令 | 界面入口 | 扫内存 | 实测耗时 |
|---|---|---|---|---|
| **只刷新名字** | `nkhub.exe --refresh-names` | 更多 → 🏷 刷新物品名 | ❌ | **1.67 秒** |
| **完整重建** | `nkhub.exe --refresh-items` | 更多 → 🧾 完整重建字典 | ✅ | **78 秒** |

```cmd
nkhub.exe --refresh-names   --game-dir "D:\4399奶块"
nkhub.exe --refresh-items   --game-dir "D:\4399奶块"
```

- **日常用 `--refresh-names`**：只按现有 id 重读 `.mo`，不碰游戏内存、不需要游戏运行。游戏更新翻译后用它。
- **只有游戏出了新物品、又想给新物品配图标时**才用 `--refresh-items`（扫内存枚举新 id）。

要还原成内嵌字典，删掉 `modules\data\items_meta.json` 即可。

**当前实测**：字典 8455 条、图标 8934 张；玩家真实开箱的 301 种物品中，**名字与图标均 100%**。

### 运行时按需解析（v0.10.04）：**完全不扫内存**

正常使用时**不需要任何内存扫描**：

| 数据 | 来源 | 是否需要扫内存 |
|---|---|---|
| 物品 id | 抓包报文（本来就在抓） | ❌ 不需要 |
| 中文名 | `<游戏目录>\tmp\locale\zh_CN\netcraft.mo`（磁盘文件，7991 条） | ❌ 不需要 |
| 图标 | 已内嵌 8934 张 | ❌ 不需要 |

实现：`Store.NameOf()` 查字典未命中时，调 `ItemRefresh.ResolveName()` 现场从 .mo 解析（首次加载 .mo 约 0.1 秒，之后 O(1) 查表）。
`MoPath()` 会自动从运行中的游戏进程反推安装目录（`bin\netcraft.exe` → 上一级的 `tmp\locale\zh_CN\netcraft.mo`）。

实测：`default:grass` → 草（`fromDict:false`，纯运行时解析）。

调��接口 `/api/items/name?id=<物品id>` 可随时诊断某个 id 最终解析成什么。

**内存扫描只用于「重建出厂字典」**（`--refresh-items`），从 15134 个 id 里枚举并生成 modules 字典。日常运行一次都不用。

> 对照：仓库管理中枢 v2.5 没有字典文件，游戏报文也不带名字，所以它只能靠扫游戏内存拿物品表（这也是它建议「先开游戏再开软件」的原因）。我们走的是 .mo 磁盘文件，更快也更稳。

---

## 六、下一步可做

1. 补剩余 17 个附魔词条数值（弹射/盾墙/寒冰/韧性/星辰共鸣/治愈/召唤类，需翻第二章或第九章原文）
2. 抓「带宝石的装备」样本，定位宝石/附魔字段
3. 货架识别：抓一次开货架 vs 开箱子的原始报文对比
4. 手机端可选：与电脑端数据同步（导入导出 JSON 已可用）
5. Gitee 同步

---

## 七、验证习惯（用户很在意）

- 说「已修复」前必须有实测输出（接口返回、DOM 断言、截图）
- 不要用「重建试试」当结论
- 拿不到的数据不要编，界面写「未收录」并说明原因
- 提交前跑 `tools/ui-lint.py` + `tools/ui-check.js`（build.bat 已内置门禁）
---

## 八、.NET 8 迁移（2026-11-15）

目标：同一份源码，csc（.NET Framework 4.8）和 dotnet 8（`NkHub.csproj`）两条链都能编、都能出包。

**已完成**

- 工程：`NkHub.csproj`（net8.0-windows，源码显式列出，内嵌资源取自 `build\_enc\`）
- 兼容层：`src\JsonCompat.cs` 顶替 `JavaScriptSerializer`。要点是「目标类型里含 object 时按目标类型逐层还原」：
  没这一步时 `Learn.Harvest` 收割字典直接 InvalidCast（`List<object>` → `List<Dictionary<string,object>>`），
  实测日志是 `字典收割: { ok = False, ... Unable to cast ... }`
- WebView2：dotnet 链不内嵌 DLL，靠 NuGet 包的 `runtimes\win-x64\native` 解析。实测
  `CoreWebView2Environment.CreateAsync` 成功（浏览器 157.0.4341.46）；`ExtractNativeLoader()` 在 net8 下
  找不到内嵌资源会静默返回，无害。注意 CreateAsync 必须在 STA 线程，否则 RPC_E_CHANGED_MODE。
- HttpListener：.NET 8 的 `System.Net.HttpListener` 直接可用，业务代码没改。
- 出包：`build\publish.ps1`（由 `build.bat net8` 调用）→ 自包含单文件 `dist\nkhub.exe`，并回填 `build\nkhub.exe`，
  发版脚本 `tools\publish.ps1` 不用改。
- 门禁：`F:\DSH工作区\tools\check-build.ps1` 现在两条链都编（csc + dotnet 8），`-SkipNet8` 可只跑 csc。

**实测（2026-11-15）**

- 自包含单文件 exe 132.8 MB：启动 → 收割 2486 行 / 792 物品 → 数据载入完成。
- WebView2 探针 PASS。HttpListener 探针在 DSH 沙盒里 `Start()` 抛「句柄无效」（http.sys 被沙盒挡），
  所以「本地服务起不来」是沙盒限制，不是代码问题；真机验证要在正常桌面会话跑。

**待办**

1. 正常桌面跑一次 `dist\nkhub.exe`：18800 起服务、界面渲染、抓包、`/api/*` 实测
2. 版本定稿（Version + 启动公告 + HISTORY 三处一起改）后再 `build.bat net8` 出正式包
3. 离线出包：自包含要 3 个 runtime pack + ILLink.Tasks，网络不通时用 `-RestoreSource <nupkg 目录>`

**注意（受限环境）**：如果 `build.bat net8` 在 `dotnet publish` 阶段报 `Access to the path '...\.build\...' is denied`，
说明这个环境不让 dotnet 往仓库目录写（DSH 沙盒就是这样；powershell 能写、dotnet 不能）。
加 `-WorkRoot <可写目录>` 把中间产物挪出去即可，例如：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\publish.ps1 -WorkRoot "F:\DSH工作区\work\nkhub-build"
```

**A/B 实测（2026-11-15，同一份源码两条链各出正式包；启动 = 进程启动 →「数据载入完成」，峰值取该区间 WorkingSet 峰值，各 3 次）**

| 链 | 包体 | 启动 | 启动峰值内存 |
|---|---|---|---|
| csc / .NET Framework 4.8 | 66,822,656 字节（63.7 MiB） | 690 ms | 376 MB |
| dotnet 8 自包含单文件 | 132,802,959 字节（126.7 MiB） | 757 ms | 596 MB |

**结论（2026-11-15）：暂不切主线，net8 留作备用链。** net8 链能编、能出包、能启动（字典收割 2486 行 / 数据载入正常），
但在包体（+99%）、启动（+10%）、启动峰值内存（+58%）三项上都吃亏，而目前没有必须上新运行时的功能，对玩家是净损失。
`build\nkhub.exe` 继续由 `build.bat`（csc 链）产出；`build.bat net8` 保持可用，随时能出一条对照包。

切换条件（满足任一再切）：出现只能靠 .NET 8 实现的功能；或 `PublishTrimmed` + 全链路回归把包体/内存差距抹平。
net8 包样张留在 `F:\DSH工作区\work\nkhub-net8-v0.17.0.exe`（126.7 MiB），真机验证界面/18800 端口时直接双击这个。

**更新（2026-11-15，v0.18.0）：本地主线改用 net8 出包。** 用户要求本地跑新框架，`build\publish.ps1` 已重出
`dist\nkhub.exe` 132,837,775 字节并回填 `build\nkhub.exe`（v0.18.0，含货架页）。
注意：**不要再随手跑不带参数的 `build\build.bat`** —— 它是 csc 链，会把 `build\nkhub.exe` 盖回 63.7 MB。本地出包用
`build.bat net8`（或 `publish.ps1 -WorkRoot <可写目录>`）；只想留 dist 不覆盖本地 exe 就加 `-NoReleaseCopy`。
