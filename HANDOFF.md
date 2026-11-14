# 奶块中枢 · 交接摘要（2026-11-11 · v0.13.0）

> 新会话先读完本文件再动手。历史细节在 `README.md`；本文件只保留**现在必须知道的东西**。

---

## 一、当前状态（已核实）

| 项 | 值 |
|---|---|
| 版本 | **v0.13.0**（`src/NkHub.cs` `public const string Version = "0.13.0";`） |
| 版本规则 | MAJOR.MINOR.PATCH.SUB：小更新 `.00.01`、大更新 `.01.00`、大版本 `+1.00.00`（v4.37 之前的四段版本为历史记录，不再沿用） |
| 本地 exe | `F:\奶块中枢\build\nkhub.exe`（63.6 MB） |
| 发布 exe | `docs/nkhub.exe`，sha256 前缀 `fbded988e11b8ea02c19c465beccac56` |
| 手机 APK | `docs/nkhub-mobile.apk`（11.1 MB，独立版） |
| GitHub | `YanTian-happy/NKhub` 已推送到 `main`（HEAD 含 v4.17） |
| Gitee 镜像 | `YanT114514/nkhub` **仍是 3.45，未同步** |
| 运行中的实例 | 通常是从 `build\nkhub.exe` 启动的，改动后要先杀进程再编译 |

---

## 二、目录与构建

```
F:\奶块中枢\
  src\NkHub.cs          主程序（约 11 800 行：Store/Net/Online/Capture/ChatTail/Server/Modules/Program）
  src\MiniSqlite.cs     独立 SQLite 读取器
  src\PackCrypto.cs     内嵌资源 AES 解密（构建时加密）
  src\JsonCompat.cs     .NET 8 下顶替 JavaScriptSerializer（#if NET8_0_OR_GREATER）
  ui\index.html         整个前端（约 4500 行，内联 JS）
  lib\                  WebView2 三个 DLL（csc 链编译时塞进 exe；dotnet 链走 NuGet 包）
  NkHub.csproj          .NET 8 工程（SDK 风格，只编现有源码，不做裁剪）
  build\build.bat       构建脚本（默认 csc / .NET Framework 4.8；`build.bat net8` 走 dotnet 8）
  build\publish.ps1     .NET 8 出包（解锁→闸门→自检→打资源→加密→dotnet publish→回填 build\nkhub.exe）
  build\data\           图标 1751 张 + 物品字典 JSON（打包进 exe）
  tools\                ui-gate.ps1 / ui-check.js / ui-lint.py / pack-data.ps1 / publish.ps1 / build-apk.sh
  mobile\               Android 壳工程（无 Gradle）
  docs\                 发布产物（exe / apk / latest.json）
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

```bash
git push "https://<token>@github.com/YanTian-happy/NKhub.git" main
git update-ref refs/remotes/origin/main <new-sha>   # 用 URL 推送时 origin/main 不会自己更新
```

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

### 货架 vs 仓库（v4.27 → v4.33：货架已做到「不记录」）

> 结论先行：**货架不再进箱子列表，也不写 captured.json**；空箱子（0 件）现在会记录。
> 判别信号不是方块 id，而是**商品记录里的价格物品字段**。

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

### 手机（v4.16 / v4.17）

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
