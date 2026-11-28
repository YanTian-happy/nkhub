# NkHub 项目约定（只在改本项目代码时适用）

## 修 BUG 四步（必须）

1. **先存档**：动手前 `git diff > F:\\DSH工作区\\backup\\<日期>-未提交.diff`，再复制要改的文件
2. **限定范围**：只改与现象相关的代码，不顺手重构、不格式化无关文件
3. **改完验证**：`powershell -ExecutionPolicy Bypass -File F:\\DSH工作区\\tools\\check-build.ps1`（含 module-guard 模块边界检查）
4. **交付四段**：根因 / 改了哪几行 / 验证结果 / 剩余风险

## 禁止

- 覆盖正在运行的 `nkhub.exe`（先确认进程）
- 修改 `data\` 里的用户数据
- 改 `src\app.manifest`、`lib\` 下的 WebView2 DLL
- 手改 `ui\index.html`：它由 `ui\src` 拼出来的，改了会被覆盖。改 `ui\src\js\*.js` 后跑 `tools\build-ui.ps1`

## 项目速查

| 项 | 值 |
|---|---|
| 语言 | C#（.NET Framework 4.8，csc 编译）+ 前端 `ui\src` 拆分（`tools\build-ui.ps1` 生成单文件 `ui\index.html`） |
| 构建 | **`build\build.bat`（默认 net8 发版链，产物约 126.8MB）**；`build.bat csc` 才是旧链（约 63.9MB，不得发版）；沙盒下用 `build.bat net8 F:\DSH工作区\nkbuild` |
| 构建验收 | 出包后看 `build\nkhub.exe` 体积：**小于 80MB 说明跑成了 csc 旧链，视为发版失败**（v0.23 图标去重后 net8 约 98.6MB） |
| 源码规模 | `src\NkHub.cs` 只剩 `Program` 入口（约 680 行）；业务按模块拆到 `src\10-*.cs` … `src\80-*.cs`，抓包域再拆 `50`~`54`（见下节「模块独立性与边界守卫」），其余见 HANDOFF「目录与构建」。**新增 .cs 不用改任何清单**（2026-11-29 起 csproj / build.bat / check-build.ps1 都按 `src\*.cs` 自动收集） |
| 快照 / 数据源 | `F:\nk_fresh` |
| exe 备份 | `F:\DSH工作区\backup\` |

## 模块独立性与边界守卫（2026-11-27）

**背景**：2026-11-26~27 连续出现「修好 A、弄坏 B」——装精灵装备的箱子被「玩家装备栏」规则整箱丢掉、
11 条容器报文被「礼包」规则丢掉。根因不是某条规则错，而是所有识别来源共用一个落库函数、身份启发式混在一起。
现在按来源拆分，并由构建强制隔离。

### 抓包域文件职责（`Capture` 是 partial 类）

| 文件 | 只管 |
|---|---|
| `src\50-capture.cs` | 收包循环、XOR 解密、TCP 乱序重组、流重组、容器缓存 |
| `src\56-capture-persist.cs` | `Feed`、设置、日志、计数器、持久化 |
| `src\57-capture-import.cs` | `ApplyElf` / `ImportToStore`（落库导入） |
| `src\58-capture-chat.cs` | 聊天抓包 |
| `src\59-capture-shell.cs` | 桌面交互（给设置面板调用的小入口） |
| `src\51-chest-msg.cs` | 报文级箱子：msgid `0x0234`（坐标 + 容器块 + 槽位），含尾段缺失兜底 |
| `src\52-chest-legacy.cs` | 旧字节流识别（玩家装备栏 / 礼包 / 背包 / 货架等历史启发式） |
| `src\53-shelf.cs` | 货架识别与落库 |
| `src\54-emit.cs` | 落库入口：`EmitChestSnapshot`（零启发式）/ `EmitLegacyContainer` / `EmitContainerCore` |

> 2026-11-29 拆分：`Store` 拆成 `40-store` / `41-store-lore` / `42-store-numeric` / `43-store-account` / `44-store-world`；
> `Capture` 在原 50~55 基础上再拆 `56~59`（都是 partial class，按域加成员，别塞回 50-capture.cs）。

### 规矩（由构建拦截，不靠自觉）

- 报文级模块 `51-chest-msg.cs` **禁止**出现：`LooksLikePlayerPanel`、`LegacyIdentityOk`、
  `EmitLegacyContainer`、`ScanStreamItems`、`FlushStream`、`EmitShelf`、`ShelfRaw`、
  `GiftSkipped`、`PlayerPanelSkipped`。
- 旧路径 `52-chest-legacy.cs` **禁止**调用报文级解析和 `EmitChestSnapshot`；
  货架 `53-shelf.cs` **禁止**碰箱子解析和 `EmitContainerCore`；落库 `54-emit.cs` **禁止**直接解析报文。
- 下列成员全局只能定义一次：`ScanContainerMessages`、`ParseContainerMessage`、`ParseContainerMessageEx`、
  `ParseSlotRecord`、`ScanElfInItem`、`ScanStreamItems`、`FlushStream`、`ParseOneItem`、
  `EmitChestSnapshot`、`EmitLegacyContainer`、`EmitContainerCore`、`EmitShelf`、`LegacyIdentityOk`。
- 检查脚本：`F:\奶块中枢\tools\module-guard.py --src src`（已接进 `check-build.ps1`，
  越界会直接让构建失败，输出 `[越界]` / `[重复]`）。
- **加新识别来源的标准做法**：新建 `src\5x-*.cs` + 自己的 `EmitXxx` 入口 →
  在 `module-guard.py` 里给它加一行规则 → 加自己的 selftest 用例。
  **不要**往别人的入口里塞条件，也不要在公共落库函数里加「如果是什么来源就……」的分支。
## 构建与产物（2026-11-26 补充）

- **只走 net8**：`build\build.bat`（默认链）。`build.bat csc` 产物 63.9MB，禁止发版。
- **产物是两份**：`dist\nkhub.exe`（单文件，约 126.8MB）+ `dist\portable\`（目录版）；
  跑完会**回填**一份到 `build\nkhub.exe`，两份 SHA256 相同。日常启动用 `build\nkhub.exe`，
  发版分发用 `dist\` 里的两个形态。
- **沙盒构建**：受限账号下 `F:\奶块中枢\.build` 写不进去（NuGet 报 `NuGetScratch\lock` 权限，
  之后报 `MSB1025`），改成 `build.bat net8 F:\DSH工作区\nkbuild` 指定中间目录即可绕开。
  中间目录 `.build\` 可整个删除，里面只有临时产物。
- **出包前必须**：`tools\check-build.ps1` 全过（前端源码一致 / 凭据闸门 / `ui-lint.py` /
  csc + net8 双链编译）。`build.bat` 自己还会多跑一步 `tools\ui-check.js`（Node 假 DOM 冒烟），
  两个都得通过。
- **禁止**：`nkhub.exe` 运行时构建（回填被占用会失败）；手改 `build\data\*`、`build\*.bat`、
  `ui\index.html`（后者由 `tools\build-ui.ps1` 生成）。
- **回滚**：exe 备份在 `F:\DSH工作区\backup\`，命名 `nkhub-v<版本>-<日期>.exe`。

## 已知无害警告

`NkHub.cs:3448` 的 `if (false && ...)` 是有意停用的历史逻辑；`MiniSqlite.cs:84/281` 的 CS0675 是误报。不用修。

## 第 0 步：先方案后动手

改任何代码之前，先给四段：

1. **问题定位**：我理解的现象和根因
2. **改动点**：文件 + 行号 + 大致改法
3. **验证方式**：怎么编译、怎么复现验证
4. **风险**：可能影响哪些功能

等确认后再动手。再急也要先说一句"我准备改 X 文件 Y 行"。

## 定稿流程：版本号 + 公告 + HISTORY（每个版本必做）

版本定稿＝下面三处一起改完，只改一处不算定稿。定稿后再构建发版。

1. **版本号**：`src\30-net.cs` 的 `Version` 常量（现为 `0.26.0`）按 README 规则 +1（小更新 `.00.01`／大更新 `.01.00`／大版本 `+1.00.00`）；
   `README.md` 顶部「程序当前版本」同步成同一个号。
2. **启动公告**：`ui\src\skeleton.html` → `#noticeModal`（`ui\index.html` 是生成物，改它会被覆盖；改完跑 `tools\build-ui.ps1`）
   - `#noticeVer` 改成新版本号；
   - 「本次更新（vX.XX）」整段换成这版的改动：3–6 条 `<li>`，每条以 `<b>模块</b>：` 开头；
   - 只写**用户能感知的变化**（能做什么、哪里变快、修了什么），不写内部重构、文件名、函数名、行号；
   - 修 bug 单独列一条，开头写「修复：」；
   - 「快速上手 / 推荐网站 / 开发者」三段不要动，除非对应功能真的变了。
3. **HISTORY**：`docs\HISTORY.md` 末尾追加同一版本、同一天的记录（标题写 `### vX.XX 定版：<一句话>`）。
   公告只会弹一次、读过的人看不到，HISTORY 才是长期账；两处内容可以同源，但都要写。
4. **验证**：`tools\check-build.ps1`（模块边界守卫 + 凭据闸门 + 前端自检 + 沙盒编译）通过后，再 `build\build.bat` 出正式 exe。

