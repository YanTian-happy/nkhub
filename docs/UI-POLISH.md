# NkHub 原生界面 · 动效流畅度与视觉统一方案

> 状态：**方案（未改代码）**。按项目规矩「先方案后动手」，确认后再按 §2 的包逐个落地。
> 基线：v0.30.5，`src/ui` 纯 WPF（net8.0-windows），单文件自包含发布。
> 本文所有行号对应 2026-12-06 的工作区快照。

---

## 0. 先说清楚：你的需求里混进了 Web 约束

你给的第二组约束（Chrome/Edge/Safari、`prefers-reduced-motion`、`will-change`）和第一组「禁止 Web 技术」是冲突的——
它们多半是从前端优化模板里带过来的。这个项目是 **WPF 原生**，没有浏览器，所以逐条对位成桌面等价物，后面全部按右列执行：

| 你写的（Web） | 这个项目里的等价物（WPF / Windows） |
|---|---|
| `transform` / `opacity` 动画 | `RenderTransform` / `Opacity` 动画（同属合成层，不触发布局） |
| `will-change: transform` | `CacheMode="BitmapCache"` / `RenderOptions.CachingHint="Animated"` |
| `prefers-reduced-motion` | `SystemParameters.ClientAreaAnimation == false`（设置→辅助功能→动画效果） |
| 兼容 Chrome/Edge/Safari 最近两个大版本 | 兼容 **Win10 1809+ / Win11**（本机另需 .NET 8 自包含） |
| Safari 的 `-webkit-` 前缀坑 | 对应的是 **WPF on Win10 与 Win11 的 DWM/DPI 差异**（见 §6） |
| 60fps 掉帧 | WPF 合成帧率跟显示器刷新率（60/120/144）走，**卡顿来自布局与软件光栅化**，不是「浏览器掉帧」 |
| 重排 reflow | WPF 的 **Measure/Arrange**（"布局"） |

如果你以后真要回到 Web 栈，那是另一个决策（见 §1.2），本文不覆盖。

---

## 1. 框架评估：WPF 做丝滑动画的上限，值不值得迁

### 1.1 当前框架的上限（实测量级）

WPF 是**保留模式 + DWM 合成**：`Opacity`、`TranslateTransform`、`ScaleTransform`、`RotateTransform` 这四类动画
只在合成阶段改矩阵，不重新 Measure，理论上 60/120fps 无压力。
真正的天花板不在动画系统，而在这四处：

| 瓶颈 | 具体表现 | 本项目现状 |
|---|---|---|
| **布局** | 动画 `Width/Height/Margin/Padding/GridLength` → 每帧全量 Measure/Arrange | 没有（现有动画都是 Opacity/Transform，这点做对了） |
| **软件光栅化** | `Effect`（DropShadowEffect/BlurEffect）、`OpacityMask`、`Clip` 复杂几何 → CPU 渲染，掉到 20~30fps | `DropShadowEffect` 只定义未使用（`Dark.xaml:93-106`），但 **`NkHoverCard` 的缩放会重采样整张卡片** |
| **无虚拟化列表** | 每滚动一帧重绘全部子元素 | 箱子聚合卡 `ItemsControl + WrapPanel`（`ChestsView.xaml:125-160`），最多 120 张 × 6 元素 |
| **UI 线程阻塞** | 同步 HTTP、同步 IO → 动画时钟在跑但画面不更新，解除阻塞后跳帧 | `Api.Get` 是同步阻塞（`Api.cs:53-63`），被 `ChestsView.LoadAll`（`ChestsView.xaml.cs:196`）在 UI 线程直接调用 |

结论：**WPF 在你这个场景（表单 + 列表 + 200~300ms 页面过渡）完全够用**。
上限大约是「单窗口 300 个简单元素、60fps 稳定」；超过就走虚拟化。
你现在的卡顿**不是框架上限撞到了**，是上面第 3、4 条没处理。

### 1.2 迁移成本对比（结论：不迁）

| 方案 | 重写量 | 单 EXE 体积 | 最大风险 | 建议 |
|---|---|---|---|---|
| **继续 WPF（现状）** | 0（只修用法） | 99 MB（已含全部） | 无新增 | ✅ **推荐** |
| Avalonia 11 | 8 页 + 10 个工具页 ≈ 6.5k 行 XAML + 3k 行 code-behind，估 3~6 人月 | 自包含单文件 ~70~90 MB（含 Skia native） | 托盘/热键/DPAPI/HttpListener 集成重做；中文输入法、无障碍要重验证 | 只有「要跨平台」才考虑 |
| WinUI 3 / WinAppSDK | 同上，约 4~8 人月 | 单文件打包本身很别扭（unpackaged 要摊一堆 DLL），**+100MB 起** | Win10 1809 支持不全；和你「单 EXE 双击即跑」冲突 | ❌ 不推荐 |
| WinForms + SkiaSharp 自绘 | 全部重画，8~12 人月 | — | 表单/输入/无障碍全部自己实现 | 只适合「游戏内覆盖层」 |
| WebView2（已被你禁止） | — | — | — | ❌ |

**一句话**：你的问题里没有一条是 WPF 框架的锅，迁过去等于把同样的错误再犯一遍。

---

## 2. 问题诊断（视觉 / 动画 / 性能 / 可维护性）

每条都标了证据，不是泛泛而谈。

### 2.1 视觉（颜色/字体/间距/高 DPI）

| # | 问题 | 证据 | 影响 |
|---|---|---|---|
| V1 | **主窗口标题栏是系统白条**，和 #1C1C1C 界面断层 | `DarkTitleBar.Apply` 只在 `PromptDialog.cs:34` 调用，`MainWindow` 从未调用 | 一眼就"旧"，最难看的不是控件是标题栏 |
| V2 | **主按钮按下变青色**：底色橙 `#F59E0B`，hover `#FFB84D`，pressed 却是 `#00B8CC` | `Dark.xaml:335-340`，注释还写着"霓虹青实心" | 按下瞬间串色，用户以为点了别的东西 |
| V3 | **强调色家族互相打架**：Orange #F59E0B / 选中条 #FF8C00 / 卡片强调边 #3D00E5FF(青) / 紫填充 #8B5CF6 而 `NkViolet` 令牌是 #3B82F6(蓝) | `Dark.xaml:93-106, 202, 1071`、`NkVioletFillDim` | "颜色不统一"的直接来源，5 处不同橙 + 2 处不同蓝 |
| V4 | **两套主题字典并存**：`Theme.xaml`（旧别名 Gold/Ink/Paper）与 `Dark.xaml`（Nk 前缀），值部分重复部分冲突 | `App.xaml:8-12`；`Theme.xaml:4-50` 注释已承认"旧键名保留、值换成暗色" | 同一语义两个名字，新人不知道该用哪个 → 越改越乱 |
| V5 | **弱文字对比度不足**：#71717A 在 #1C1C1C 上约 **3.5:1**，低于 WCAG AA 4.5:1 | `Dark.xaml:40` `NkText3Color`，被 11px 辅助文字大量使用 | 暗色界面下"看不清/发灰" |
| V6 | **1px 描边在高 DPI 下发虚**：BorderThickness=1 DIP，125% 下是 1.25 物理像素 | 全项目 `BorderThickness="1"` 大量使用 | 125%/150% 缩放下"线条毛边" |
| V7 | **图标被 NearestNeighbor 硬放大**：40×40 图标在 150% DPI 下变 60px，最近邻产生锯齿块 | `ChestsView.xaml:144,259,402`、`CatalogTool.xaml:88`、`BoxView.xaml:37` | 高 DPI 下图标"糊/锯齿" |
| V8 | **小字发虚**：全局 `TextFormattingMode="Ideal"` + 13px + YaHei，在 100% DPI 下亚像素定位 | `MainWindow.xaml:9`、各页面根 | 文字"不锐"，尤其 11~12px 辅助字 |
| V9 | 圆角/间距/字号无令牌，全项目硬编码：圆角 5/6/8/10/12/14 混用 | `Dark.xaml` 全文 | 页面之间"细节对不齐" |
| V10 | **同一语义按钮两种颜色**：总览"刷新数据"是蓝色（页内自定义 `OvPrimaryBtn` #3B82F6），箱子"刷新箱子"是橙色（`NkBtnPrimary` #F59E0B） | 截图实证；`OverviewView.xaml:16-42` vs `ChestsView.xaml:188` | 用户理解不了"蓝色和橙色哪个是主操作" |
| V11 | **分段按钮选中态是实心橙**，视觉重量等同主按钮 | `Dark.xaml:1155` `NkSegButton` + 截图 | "全仓聚合"比真正的操作按钮还抢眼，层级倒挂 |
| V12 | **勾选框是绿色**（#34D399），橙色主题里出现第三个强调色 | 箱子页"开机自动抓包" + 截图 | 配色花 |
| V13 | **两页 KPI 数字风格不同**：总览橙色等宽 30px（`NkStatValue`），箱子白色 28px Black（旧令牌 `InkBrush`+`DisplayFont`） | `OverviewView.xaml` vs `ChestsView.xaml:25-26` | 同类数据两种长相 |

> 以上 V10~V13 是 2026-12-06 用 `--mock` 无头截图实测看到的，不是推测；
> 截图命令见 §8.1。注意 `--shot` 只渲染客户区，**系统标题栏不在图里**，所以 V1 只能肉眼看窗口验证。

### 2.2 动画

| # | 问题 | 证据 | 影响 |
|---|---|---|---|
| A1 | **没有"减少动效"开关**：全项目没有读 `SystemParameters.ClientAreaAnimation` | grep 无结果 | 晕动症用户/省电模式无法降级；Win10 辅助功能设置被无视 |
| A2 | **启动动画与首屏动画叠加**：Window.Loaded 让 `NavShell` 滑入 + `ContentShell` 延迟上浮，同时 `SelectPage` 又触发 `PlayPageEnter` 淡入 HostFrame | `MainWindow.xaml:24-54` + `MainWindow.xaml.cs:158` | 首屏同时跑 3 组动画，低端机首屏掉帧 |
| A3 | **切页动画写死 `From=0`**：用 `BeginAnimation` 默认 `SnapshotAndReplace`，连点时元素瞬间跳回 0 再淡入 | `MainWindow.xaml.cs:166-175` | "快速操作闪一下" |
| A4 | **浮层没有进场动画**：命令面板/更多/宝石高亮/信息弹层都是 `Visibility` 硬切 | `MainWindow.xaml:263-374`；`Shell.cs:60-71,139-147` | 弹层"啪"地出现，廉价感 |
| A5 | **无限循环动画不随隐藏停止**：骨架屏 `IsVisible=True` 触发后，`Trigger.ExitActions` 没写，元素 Collapsed 后时钟仍在跑 | `Dark.xaml:1487-1513,1516-1553` | 不可见时仍有每帧 tick（轻，但没必要） |
| A6 | **Toast 用一次性 Timer**：每次新建 `DispatcherTimer`，连发两条时第一条的 timer 会提前把第二条藏掉 | `MainWindow.xaml.cs:238-244` | "提示一闪就没" |
| A7 | **状态点直接赋值 Opacity**：每 3 秒 `SrvChip.Opacity = 1 / 0.65` 硬切 | `MainWindow.xaml.cs:187-188` | 状态条在呼吸/闪烁，分散注意 |

### 2.3 性能

| # | 问题 | 证据 | 影响 |
|---|---|---|---|
| P1 | **首屏/切页同步阻塞 UI 线程**：`Api.Probe()`（最多 40 个端口 × 1.5s）→ `OnShown()` → `LoadAll()` → `Api.Get` 全在 UI 线程 `GetAwaiter().GetResult()` | `MainWindow.xaml.cs:37,152-156`、`ChestsView.xaml.cs:157-159,187-196`、`Api.cs:35-63` | 打开窗口慢、切页白屏/未响应、动画卡住 |
| P2 | **聚合卡片无虚拟化**：`ItemsControl + WrapPanel` 一次性建 120 张卡（每张 Image + 5 TextBlock + Border），滚动时全量重绘 | `ChestsView.xaml:125-160`、`ChestsView.xaml.cs:29-35` | 列表滚动掉帧，最直观的"卡" |
| P3 | **侧栏 ListBox 没设 ScrollUnit**：虽然开了 Recycling，默认还是按项滚动 | `ChestsView.xaml.cs:86-88` | 滚轮一格跳一整行，观感"顿" |
| P4 | **hover 缩放触发整卡重采样**：`ScaleTransform 1.02` + Border 圆角 + 1px 边 | `Dark.xaml:1425-1432` | 悬停时轻微抖动/边缘发毛 |
| P5 | **SSE 事件直通 UI**：`OnServerEvent` 直接 BeginInvoke，依赖各页面自己节流 | `MainWindow.xaml.cs:191-198` | 事件密集时 Dispatcher 队列堆积 |
| P6 | 启动：单文件 `EnableCompressionInSingleFile=true`，首次要解压到 %TEMP% | `build/publish.ps1:271-275` | 冷启动慢 1~3 秒（一次性） |

> 台账已记过"箱子内容页每次进入卡 2.8~3.5 秒"，v0.30.5 已用「分批建卡 + 限 120」缓解（`ChestsView.xaml.cs:28-35`）。
> 真正的解法是 **P2 虚拟化 + P1 异步取数**，见 §3.2。

### 2.4 可维护性

| # | 问题 | 证据 |
|---|---|---|
| M1 | 动画参数散落：`260/300/280/320/400/500/18/22/02` 等魔数分布在 6 个文件 | `MainWindow.xaml.cs`、`Dark.xaml`、`OverviewView.xaml`、`SplashWindow.xaml.cs` |
| M2 | 令牌命名与实际值不符：`NkNeonColor`（霓虹）实际是橙色；`NkViolet` 实际是蓝色 | `Dark.xaml:34-35` |
| M3 | 页面用旧令牌（Gold/Display/Th）还是新令牌（Nk）没有规则 | `ChestsView.xaml` 用旧，`OverviewView.xaml` 用新 |
| M4 | `Dark.xaml` 86KB 单文件：令牌、控件模板、动效、骨架屏全塞在一起 | `Dark.xaml` 全文 |

---

## 3. 优化方案

### 3.1 第一层：低风险高收益（建议先做，0.5~1 天）

按「一行改动就能感知」排序：

| 包 | 内容 | 文件 | 改动量 | 收益 | 风险 |
|---|---|---|---|---|---|
| **P0-1** | 主窗口套深色标题栏 | `MainWindow.xaml.cs` +1 行 | 1 行 | 立刻消除白条 | 极低（失败自动忽略） |
| **P0-2** | 修主按钮按下变青 + 3 处强调色统一 | `Dark.xaml` 4 行 | 4 行 | 颜色终于一致 | 无 |
| **P0-3** | 新增 `Motion.cs`（减少动效 + 统一时长/缓动） | 新文件 | ~90 行 | 全局可调、可降级 | 无（纯新增） |
| **P0-4** | `PlayPageEnter` 接入 Motion + 缩短时长 | `MainWindow.xaml.cs:166-175` | 10 行 | 切页更利落 | 低 |
| **P0-5** | Toast 改单例 timer + 淡入淡出 | `MainWindow.xaml.cs:238-244` | 12 行 | 修复"提示一闪就没" | 低 |
| **P0-6** | 4 个浮层加 160ms 淡入 | `Shell.cs` 4 处 + `Motion.cs` helper | 8 行 | 弹层质感提升 | 低 |
| **P0-7** | 侧栏 ListBox 加 `ScrollUnit=Pixel` | `ChestsView.xaml.cs:88` 后 | 1 行 | 滚动顺 | 无 |
| **P0-8** | 切页先绘制一帧再取数（`DispatcherPriority.Background`） | `MainWindow.xaml.cs:152-156` | 6 行 | 切页不再白屏 | 低（时序微调） |
| **P0-9** | 图标缩放改 `HighQuality`（仅 40px 图标） | 4 处 XAML | 4 行 | 高 DPI 下图标清晰 | 无 |
| **P0-10** | 全局 1px 描边对齐：给根元素加 `SnapsToDevicePixels`（已开）并把半透明描边改实色 | `Dark.xaml` 若干 | ~10 行 | 线条锐利 | 低 |

> **P0-9 要取舍**：像素风图标在 100% DPI 用 `NearestNeighbor` 更锐，150% 以上用 `HighQuality` 更顺。
> 折中做法：保持 NearestNeighbor 但把 `<Image>` 宽高设成图标原尺寸的整数倍（40→40/80），这需要素材配合；否则直接换 HighQuality。

### 3.2 第二层：进阶（2~4 天，仍是 UI 层，不碰业务）

| 包 | 内容 | 关键点 | 收益 | 风险 |
|---|---|---|---|---|
| **P1-1** | 聚合卡片虚拟化：自写 `VirtualizingWrapPanel`（~180 行，纯 C#，零依赖） | 实现 `IScrollInfo` + `MeasureOverride` 只对可见行建容器 | 列表滚动 60fps，首屏建卡从 120 张降到 ~20 张 | 中（要写对 IScrollInfo，已有单测截图可回归） |
| **P1-2** | 页面取数异步化：保留 `IRefreshable.OnShown` 签名，内部 `_ = LoadAllAsync()` | 后台线程 `Api.Get` → `Dispatcher` 回填；用已有 `_aggGen` 做过期丢弃 | 彻底消灭 UI 线程阻塞 | 中（重入/过期数据，需逐页验证） |
| **P1-3** | 令牌收敛：新建 `Tokens.xaml`（颜色/字号/间距/圆角/时长），`Theme.xaml`/`Dark.xaml` 保留为**别名层**指向新令牌 | 旧页面零改动就能吃到统一值 | 以后改主题只动一个文件 | 低（默认值不变） |
| **P1-4** | 动效系统化：`Motion.PageEnter / OverlayIn / ToastIn / Pulse`，全部走 `Motion.Enabled` | 替换各页面零散的 Storyboard | 一致 + 可降级 | 低 |
| **P1-5** | 高 DPI 字体策略：按 DPI 切换 `TextFormattingMode`（≤125% 用 Display，>125% 用 Ideal） | 在 `App.OnStartup` 判断 `VisualTreeHelper.GetDpi` | 文字锐利 | 低（截图对比后再定） |
| **P1-6** | 骨架屏/环形 loader 加 `ExitActions` 停止动画，或改为 `IsVisibleChanged` 手动 Stop | 避免不可见时仍 tick | 省 CPU | 低 |
| **P1-7** | SSE 统一下游节流：`MainWindow.OnSseEvent` 里做 250ms 合并，各页不再各自计时 | 去掉 3 处重复节流 | 队列不堆积 | 低 |

### 3.3 第三层：不推荐（写出来避免团队走弯路）

- ❌ 引入 HandyControl / WPF-UI / MaterialDesign：每个 2~8MB，样式和你现有 Dark.xaml 冲突，且**要重写全部模板**才能统一；单 EXE 会破 100MB。
- ❌ 无边框 + AllowsTransparency 外壳：v0.30.5 已回退过一次（台账有记录），透明窗口会退化软件渲染 + Popup 卡死风险。
- ❌ 迁移 Avalonia / WinUI3：见 §1.2。
- ❌ 用 `DropShadowEffect` 做卡片阴影：WPF 的 Effect 走软件渲染，卡片一多必掉帧。**深色界面用边框区分层次就够了**。

---

## 4. 具体代码（修改前 / 修改后）

> 以下全部是**建议改动**，还没有落到工作区。行号是当前文件的行号。

### 4.1 P0-1 主窗口深色标题栏

**文件：`src/ui/MainWindow.xaml.cs`**

修改前（27-33 行）：
```csharp
    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += (_, _) => Sse.Stop();
        PreviewKeyDown += OnPreviewKeyDown;
    }
```

修改后：
```csharp
    public MainWindow()
    {
        InitializeComponent();
        // 深色标题栏必须在窗口句柄创建后调；SourceInitialized 比 Loaded 更早，
        // 用户在窗口出现前就看不到白条（对应 Web 里 <meta name="theme-color"> 的作用）。
        // 失败（Win10 1809 以前）自动忽略，不影响功能。
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
        Loaded += OnLoaded;
        Closed += (_, _) => Sse.Stop();
        PreviewKeyDown += OnPreviewKeyDown;
    }
```

**为什么桌面和 Web 不一样**：Web 改 titlebar 颜色是 `<meta name="theme-color">` 或 CSS；桌面标题栏归 DWM 管，
只能调 `DwmSetWindowAttribute(DWMWA_USE_IMMERSIVE_DARK_MODE)`，而且**句柄没创建时调无效**（这是桌面特有的时序坑）。

---

### 4.2 P0-2 颜色修正

**文件：`src/ui/Theme/Dark.xaml`**

修改前（334-346 行，`NkBtnPrimary` 的触发器）：
```xml
                        <Trigger Property="IsMouseOver" Value="True">
                            <Setter TargetName="bg" Property="Background" Value="#FFB84D"/>
                        </Trigger>
                        <Trigger Property="IsPressed" Value="True">
                            <Setter TargetName="bg" Property="Background" Value="#00B8CC"/>
                        </Trigger>
```

修改后：
```xml
                        <Trigger Property="IsMouseOver" Value="True">
                            <!-- 橙系变亮一档 -->
                            <Setter TargetName="bg" Property="Background" Value="#FFB84D"/>
                        </Trigger>
                        <Trigger Property="IsPressed" Value="True">
                            <!-- 按下应该"压暗"而不是换色系：
                                 原来写的是青色 #00B8CC（早期青主题残留），点一下像按到了别的按钮 -->
                            <Setter TargetName="bg" Property="Background" Value="#C47E0A"/>
                        </Trigger>
```

同时统一（`Dark.xaml`，共 3 处）：

| 行 | 旧 | 新 | 理由 |
|---|---|---|---|
| 202 | `BorderBrush="#3D00E5FF"` | `#3DF59E0B` | 青色残留 → 橙 |
| 1071 | `Background="#26FF8C00"` | `#26F59E0B` | 旧橙 #FF8C00 → 规范橙 |
| 63-66 | `#148B5CF6 / #268B5CF6` | `#143B82F6 / #263B82F6` | 紫 → 令牌里的蓝，和 `NkVioletColor=#3B82F6` 对齐 |

> 如果团队更喜欢蓝紫双强调，就把 `NkVioletColor` 改成 `#8B5CF6` 并全局替换，**但必须二选一**，不能像现在这样一半紫一半蓝。

---

### 4.3 P0-3 新增动效中枢 `Motion.cs`

**新文件：`src/ui/Core/Motion.cs`**

```csharp
using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace NkHubNative;

/// <summary>
/// 全项目唯一的动效参数源。
/// 为什么要有它：
///   1) 时长/缓动现在散在 6 个文件里（260/280/300/320/400/500ms 混用），新人改一处漏一处；
///   2) 系统「减少动画」开关在 WPF 里是 SystemParameters.ClientAreaAnimation，
///      和 Web 的 prefers-reduced-motion 等价，但不会自动作用于你写的 Storyboard，必须自己判断。
/// 注意：这个值在系统设置里改完不会发通知，所以每次播放前现读（读 SPI，开销可忽略）。
/// </summary>
public static class Motion
{
    /// <summary>false = 用户在系统里关掉了动画效果，所有过渡应退化为"直接到位"。</summary>
    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    // ---- 时长（单位毫秒）----
    // 经验值：桌面 UI 的"感知即时"在 100ms 以内，超过 300ms 就会觉得慢。
    // Web 上常用的 400~500ms 在桌面显得拖沓，因为桌面没有浏览器地址栏的加载心理预期。
    public const int FastMs = 120;    // hover / 按下反馈
    public const int BaseMs = 180;    // 按钮、状态点、Toast
    public const int PageMs = 220;    // 页面切换（别再超过 260）
    public const int OverlayMs = 160; // 弹层出现

    public static readonly Duration Fast = new(TimeSpan.FromMilliseconds(FastMs));
    public static readonly Duration Base = new(TimeSpan.FromMilliseconds(BaseMs));
    public static readonly Duration Page = new(TimeSpan.FromMilliseconds(PageMs));
    public static readonly Duration Overlay = new(TimeSpan.FromMilliseconds(OverlayMs));

    // ---- 缓动 ----
    // 缓动对象是 Freezable，冻结后可以在所有动画间共享，省掉每次 new 的分配。
    // 这和 Web 不一样：CSS 的 cubic-bezier 是声明式字符串，WPF 是对象，可以（也应该）预冻结。
    public static readonly IEasingFunction EaseOut = MakeEase(EasingMode.EaseOut);
    public static readonly IEasingFunction EaseInOut = MakeEase(EasingMode.EaseInOut);

    static IEasingFunction MakeEase(EasingMode mode)
    {
        var e = new CubicEase { EasingMode = mode };
        e.Freeze();
        return e;
    }

    /// <summary>
    /// 淡入：把元素不透明度补到 1。
    /// 先自己把 Opacity 置 0 再播，否则基值就是 1、动画等于没效果（WPF 的坑）。
    /// </summary>
    public static void FadeIn(UIElement el, Duration? duration = null)
    {
        if (el == null) return;
        if (!Enabled) { el.Opacity = 1; return; }

        el.Opacity = 0;
        el.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, duration ?? Base) { EasingFunction = EaseOut });
    }

    /// <summary>淡入 + 轻微上浮，用于弹层和卡片组。</summary>
    public static void RiseIn(UIElement el, double fromY = 8, Duration? duration = null)
    {
        if (el == null) return;
        FadeIn(el, duration);
        if (!Enabled) return;

        if (el.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            el.RenderTransform = tt;
        }
        tt.Y = fromY;
        tt.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, duration ?? Base) { EasingFunction = EaseOut });
    }

    /// <summary>状态点的呼吸/脉冲：只在"变化时"播一次，不做无限循环（桌面界面无限闪会烦）。</summary>
    public static void Pulse(UIElement el)
    {
        if (el == null || !Enabled) return;
        var a = new DoubleAnimation(1, 0.35, Fast) { AutoReverse = true, EasingFunction = EaseInOut };
        el.BeginAnimation(UIElement.OpacityProperty, a, HandoffBehavior.SnapshotAndReplace);
    }
}
```

**注意**：`Motion.Enabled` 第一次读会走 SPI 查询，之后由 WPF 缓存；系统设置变更后 WPF 会刷新缓存，但不会主动通知控件，所以"每次播放前读"是安全的。

---

### 4.4 P0-4 页面切换动画

**文件：`src/ui/MainWindow.xaml.cs:166-175`**

修改前：
```csharp
    /// <summary>
    /// 页面切换微过渡：内容淡入 + 10px 上浮。
    /// 只动 HostFrame 一个容器，不进 DataTemplate，长列表零额外动画。
    /// </summary>
    void PlayPageEnter()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        HostFrame.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });

        if (HostFrame.RenderTransform is TranslateTransform tt)
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
    }
```

修改后：
```csharp
    /// <summary>
    /// 页面切换微过渡：内容淡入 + 8px 上浮。
    /// 只动 HostFrame 一个容器，不进 DataTemplate，长列表零额外动画。
    /// 改点：
    ///   1) 时长交给 Motion（220ms），比原来的 260/300 更"跟手"；
    ///   2) 尊重系统「减少动画」设置，直接到位；
    ///   3) RenderTransform 不存在时兜底（页面被外部替换过也不报错）。
    /// </summary>
    void PlayPageEnter()
    {
        if (!Motion.Enabled)
        {
            HostFrame.Opacity = 1;
            if (HostFrame.RenderTransform is TranslateTransform tt0) tt0.Y = 0;
            return;
        }

        // 先置 0 再播：BeginAnimation 的 From 由动画自己控制，
        // 直接写 From=0 在"连点导航"时会闪一下（HandoffBehavior.SnapshotAndReplace 的固有行为）。
        HostFrame.Opacity = 0;
        HostFrame.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, Motion.Page) { EasingFunction = Motion.EaseOut });

        if (HostFrame.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            HostFrame.RenderTransform = tt;
        }
        tt.Y = 8;
        tt.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, Motion.Page) { EasingFunction = Motion.EaseOut });
    }
```

> 想彻底消除"连点闪"，可以把 `From` 改成当前值的 0.6 倍（`new DoubleAnimation(HostFrame.Opacity * 0.6, 1, ...)`），
> 但页面内容本来就在切换，闪一下是可接受的；真正让用户觉得"错乱"的是 §3.2 的异步化。

---

### 4.5 P0-5 Toast 单例

**文件：`src/ui/MainWindow.xaml.cs:238-244`**

修改前：
```csharp
    public void Toast(string message)    {
        ToastText.Text = message;
        ToastBox.Visibility = Visibility.Visible;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        t.Tick += (_, _) => { t.Stop(); ToastBox.Visibility = Visibility.Collapsed; };
        t.Start();
    }
```

修改后（字段 + ctor 里挂一次 + 方法）：
```csharp
    // 单个 timer 复用：原来每次 Toast 都 new 一个，连发两条时
    // 第一条的 timer 会先把第二条藏掉（"提示一闪就没"就是这个）。
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.4) };
```

ctor 里（`InitializeComponent()` 之后）：
```csharp
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (Motion.Enabled)
                ToastBox.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, Motion.Fast) { EasingFunction = Motion.EaseOut });
            ToastBox.Visibility = Visibility.Collapsed;
        };
```

方法：
```csharp
    public void Toast(string message)
    {
        ToastText.Text = message;
        ToastBox.Visibility = Visibility.Visible;
        Motion.FadeIn(ToastBox, Motion.Fast);   // 出现在淡入，消失直接切（消失不需要动画，越快越好）
        _toastTimer.Stop();                      // 重新计时，而不是新开一个
        _toastTimer.Start();
    }
```

---

### 4.6 P0-6 浮层淡入

**文件：`src/ui/MainWindow.Shell.cs:60-71`**

修改前：
```csharp
    void TogglePalette(bool? show = null)
    {
        EnsurePalette();
        bool open = show ?? PaletteOverlay.Visibility != Visibility.Visible;
        MoreOverlay.Visibility = Visibility.Collapsed;
        if (!open) { PaletteOverlay.Visibility = Visibility.Collapsed; return; }

        PaletteOverlay.Visibility = Visibility.Visible;
        PaletteInput.Text = "";
        PaletteInput.Focus();
        BuildPalette("");
    }
```

修改后：
```csharp
    void TogglePalette(bool? show = null)
    {
        EnsurePalette();
        bool open = show ?? PaletteOverlay.Visibility != Visibility.Visible;
        MoreOverlay.Visibility = Visibility.Collapsed;
        if (!open) { PaletteOverlay.Visibility = Visibility.Collapsed; return; }

        PaletteOverlay.Visibility = Visibility.Visible;
        // 弹层出场：160ms 淡入。关闭不加动画——桌面用户点 ✕ 时期望"立刻没了"，
        // 这点和 Web 的"关闭也要过渡"直觉相反。
        Motion.FadeIn(PaletteOverlay, Motion.Overlay);
        PaletteInput.Text = "";
        PaletteInput.Focus();
        BuildPalette("");
    }
```

同样处理：`ToggleMore`（143-147 行）、`ShowAbout`（265 行 `InfoOverlay.Visibility = Visible` 前）、`MainWindow.GemHi.cs` 里打开宝石高亮的位置。

> 注意：`FadeIn` 会把整个覆盖层（含 `#B3000000` 背景）从 0 淡入，视觉上是"遮罩由浅到深"，很自然；
> 不要用 `RiseIn`，整窗上浮会露出下面的页面，显得廉价。

---

### 4.7 P0-7 侧栏滚动平滑

**文件：`src/ui/Views/Chests/ChestsView.xaml.cs:86-88`**

修改前：
```csharp
        ScrollViewer.SetHorizontalScrollBarVisibility(_sideList, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_sideList, true);
        VirtualizingPanel.SetVirtualizationMode(_sideList, VirtualizationMode.Recycling);
```

修改后：
```csharp
        ScrollViewer.SetHorizontalScrollBarVisibility(_sideList, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_sideList, true);
        VirtualizingPanel.SetVirtualizationMode(_sideList, VirtualizationMode.Recycling);
        // 关键一行：WPF 虚拟化列表默认按"项"滚动（ScrollUnit=Item，.NET 8 仍是默认），
        // 滚轮一格跳一整行，看起来一顿一顿的；改 Pixel 才是连续滚动。
        // 这是桌面特有的坑：Web 的 overflow:auto 天生像素滚动，WPF 不是。
        VirtualizingPanel.SetScrollUnit(_sideList, ScrollUnit.Pixel);
```

---

### 4.8 P0-8 切页先画一帧再取数

**文件：`src/ui/MainWindow.xaml.cs:152-156`**

修改前：
```csharp
        if (view is IRefreshable r)
        {
            try { r.OnShown(); }
            catch (Exception ex) { Diag.Error($"页面 {page.Id} 刷新失败: {ex.Message}"); }
        }

        PlayPageEnter();
```

修改后：
```csharp
        // 页面切换动画先播，取数放到渲染之后的 Background 优先级。
        // 为什么：ChestsView.LoadAll 里是同步 HTTP（Api.Get 内部 GetAwaiter().GetResult()），
        // 在 UI 线程上会卡住渲染，动画时钟照走、画面不更新，松手后一跳。
        // Background 优先级保证"新页面先画出来"，再用旧数据/空态占位，然后同步取数。
        // 彻底解法见 §3.2 P1-2（页面内部 async 化），这一步是零风险过渡。
        PlayPageEnter();

        if (view is IRefreshable r)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                try { r.OnShown(); }
                catch (Exception ex) { Diag.Error($"页面 {page.Id} 刷新失败: {ex.Message}"); }
            }));
```

> 需要 `using System.Windows.Threading;`（文件里已有）。

---

### 4.9 P0-9 图标缩放

**文件：`ChestsView.xaml:144`（其余 3 处同理）**

修改前：
```xml
                                            <local:AsyncImage Url="{Binding IconUrl}" Width="40" Height="40"
                                                   RenderOptions.BitmapScalingMode="NearestNeighbor"
```

修改后：
```xml
                                            <!-- 40px 图标：100% DPI 用 NearestNeighbor 更锐，
                                                 125% 以上会被放大 1.25~2 倍，最近邻出锯齿块，改用 HighQuality 平滑 -->
                                            <local:AsyncImage Url="{Binding IconUrl}" Width="40" Height="40"
                                                   RenderOptions.BitmapScalingMode="HighQuality"
```

> 更彻底的方案：图标接口按 DPI 返回 `@1.25x/@1.5x/@2x` 素材（像 Web 的 `srcset`），
> 但那是后端改动，属于另一个需求。

---

### 4.10 P1-1 虚拟化换行面板（进阶，骨架）

**新文件：`src/ui/Core/VirtualizingWrapPanel.cs`**（约 180 行，无依赖）

核心思路（和 Web 虚拟列表一致，但 WPF 要自己实现 `IScrollInfo`）：

```csharp
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NkHubNative;

/// <summary>
/// 只创建"可见行"容器的 WrapPanel。
/// 为什么需要：WPF 自带 WrapPanel 不支持虚拟化，ItemsControl 一旦用它就退化成
/// "全部子元素都真实存在"，滚动时整屏重绘——这就是箱子聚合页滚动卡顿的根因。
/// 实现要点：按 fixedItemWidth/Height（你卡片是 186×150）算每行能放几个，
/// 只对 [firstRow, lastRow] 生成容器，其余回收。
/// </summary>
public sealed class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    // 186 卡片 + 12 间距（与 ChestsView.xaml:131 的 Width/Height/Margin 保持一致）
    public static readonly DependencyProperty ItemWidthProperty =
        DependencyProperty.Register(nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
            new FrameworkPropertyMetadata(186.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty =
        DependencyProperty.Register(nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
            new FrameworkPropertyMetadata(150.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double ItemWidth { get => (double)GetValue(ItemWidthProperty); set => SetValue(ItemWidthProperty, value); }
    public double ItemHeight { get => (double)GetValue(ItemHeightProperty); set => SetValue(ItemHeightProperty, value); }

    // ... IScrollInfo 的 10 个成员 + MeasureOverride/ArrangeOverride
    // 完整实现见落地时补，核心是：
    //   perRow = max(1, (int)((viewportWidth - padding) / (ItemWidth + gap)))
    //   totalRows = ceil(itemCount / perRow)
    //   firstRow = clamp((int)(offset.Y / rowHeight) - 1, 0, totalRows)
    //   只对 firstRow..lastRow 调 ItemContainerGenerator.GetContainerForItemOverride
}
```

XAML 侧只需一行：
```xml
<ItemsControl x:Name="AggFlow">
    <ItemsControl.ItemsPanel>
        <ItemsPanelTemplate>
            <local:VirtualizingWrapPanel ItemWidth="198" ItemHeight="162"/>
        </ItemsPanelTemplate>
    </ItemsControl.ItemsPanel>
```

> 注意 `ItemWidth` 要算上 `Margin="0,0,12,12"`（186+12=198）和高度（150+12=162），
> 否则每行少放一张卡，右侧留白。

---

### 4.11 P1-2 页面取数异步化（以 Chests 为例）

**文件：`src/ui/Views/Chests/ChestsView.xaml.cs:157-159 + 187-196`**

```csharp
    // 签名不变（IRefreshable.OnShown 是 void），内部转成 async void 包装：
    // 桌面客户端里"async void"只允许出现在这种事件入口，内部必须有 try/catch。
    public void OnShown() => _ = LoadAllAsync();

    async Task LoadAllAsync()
    {
        int gen = ++_loadGen;   // 过期令牌：连点刷新时只认最后一次
        try
        {
            Api.Probe();
            if (!Api.Online) { ChCount.Text = ChTypes.Text = ChTotal.Text = "-"; return; }

            // 关键：同步 HTTP 挪到线程池。Api.Get 内部是阻塞调用，放后台不会卡 UI。
            // HttpClient 是静态共享的，线程安全，不用改 Api 的接口。
            var json = await Task.Run(() => Api.Get(Routes.Chests));
            if (gen != _loadGen) return;   // 有更新的请求了，这次结果直接丢

            // ……原解析逻辑照旧（JSON 解析也在后台更好，这里为最小改动先放 UI 线程）
        }
        catch (Exception ex) { Diag.Error("箱子页加载失败: " + ex.Message); }
    }
```

> 风险点：`_loadGen` 是新增字段；`LoadAll()` 在 `_sseThrottle.Tick`、`SideAction()` 里也被调用，
> 落地时统一改成调 `LoadAllAsync()`。业务逻辑（统计口径、渲染分支）一行不动。

---

## 5. 动画参数建议（duration / easing / delay / 缓存）

### 5.1 参数表

| 场景 | 时长 | 缓动 | 延迟 | 备注 |
|---|---|---|---|---|
| hover 变色 | 120ms | CubicEase Out | 0 | 超过 150ms 会觉得"粘手" |
| 按下反馈 | 80ms | 线性/Out | 0 | 按下要"立刻"，弹起可以 120ms |
| 页面切换 | 220ms | CubicEase Out | 0 | 原 260/300 偏慢；位移 8px 封顶 |
| 弹层出现 | 160ms | CubicEase Out | 0 | 只淡入不位移 |
| Toast 出现 | 120ms | CubicEase Out | 0 | 消失不用动画 |
| 卡片/卡片组错峰进场 | 220ms + 50ms/张 | CubicEase Out | 0/50/100/150 | 最多错峰 4 张（再多名义上"卡"） |
| 骨架屏呼吸 | 900ms 单程 | SineEase InOut | 0 | AutoReverse；不可见时停 |
| 状态点脉冲 | 120ms ×2 | SineEase InOut | 0 | 只在状态变化时播一次，**不要无限循环** |
| 数字变化强调 | 100ms ×2 | QuadraticEase Out | 0 | 缩放 1.0→1.08→1.0 |

### 5.2 「will-change」在 WPF 里怎么用（以及什么时候别用）

| Web | WPF | 用法 | 警告 |
|---|---|---|---|
| `will-change: transform` | `CacheMode="BitmapCache"` | 给**整块静态复杂背景**（渐变、光效图层）用 | ��张卡片都加 = 每张一张位图，显存和首次栅格化都很贵 |
| `will-change: opacity` | 无需 | WPF 的 Opacity 动画天然走合成 | — |
| `transform: translateZ(0)` 提升图层 | `RenderOptions.CachingHint="Animated"` | 只对"动画期间内容不变"的元素设 | 内容变化（数字刷新）时要设回 `Unspecified` |
| `contain: layout paint` | 无直接等价物 | 用 `ClipToBounds` 限制重绘范围 | 会裁掉阴影，别乱加 |

**结论**：本项目**不需要给卡片加 BitmapCache**。WPF 的毛病是"元素太多没虚拟化"，不是"没提层"。

### 5.3 刷新频率

- 动画：WPF 跟随显示器刷新率（60/120/144Hz），不需要设置；**不要**用 `Timeline.SetDesiredFrameRate(30)` 降帧（那是"省 CPU 换流畅"，本末倒置）。
- 数据轮询：`_probeTimer` 3s、Chats 2s、SSE 节流 2s 都合理；`DispatcherTimer` 最小精度约 15ms，**不要低于 50ms**。
- 输入防抖：搜索 350ms、命令面板 260ms 合理。
- 兜底：单帧渲染时间超过 16.7ms 时，优先砍列表数量，不要砍动画时长。

---

## 6. 性能风险：哪些属性触发重排/重绘（WPF 版）

| 属性 | 触发什么 | 成本 | 本项目里的用法 |
|---|---|---|---|
| `Width/Height/MinWidth/MaxWidth` | Measure + Arrange（布局） | 高 | 未用于动画 ✅ |
| `Margin/Padding` | Measure + Arrange | 高 | 未用于动画 ✅ |
| `Grid.Column/Row`、`GridLength` | Measure + Arrange | 高 | `SideColumn.Width` 在切页时改（非动画）⚠️ 会触发一次布局，可接受 |
| `FontSize/TextWrapping/TextTrimming` | Measure（文字重排） | 高 | 静态，无问题 |
| `Background/BorderBrush/Foreground` | InvalidateVisual（重绘该元素） | 中 | hover 触发器用 Setter 改颜色 → 重绘整张卡片 + 子元素 ⚠️ |
| `Opacity` | 合成（不重绘） | 低 | Toast/浮层/页面淡入 ✅ |
| `RenderTransform` | 合成（不重绘） | 低 | hover 缩放 ✅（但会重采样整卡） |
| `Effect`（DropShadow/Blur） | **CPU 软件光栅化整个子树** | 极高 | 只定义未使用 ✅ 保持现状 |
| `ClipToBounds/CornerRadius` | 裁剪，滚动时每帧重建裁剪区 | 中 | 卡片圆角 8 + 大量元素 → 滚动时叠加 ⚠️ |
| `Visibility` 切换 | 布局 + 渲染 | 中 | 浮层用 Visibility 切 ⚠️ 可接受（不是高频） |

**滚动时最贵的三件事**（按顺序）：
1. 元素数量（无虚拟化）→ 虚拟化它；
2. 每个元素的 `Border` 圆角 + 半透明背景 → 尽量用实色；
3. 图片解码/采样 → 已用 `BitmapImage.Freeze()` + 缓存（`AsyncImage.cs:55-58`）✅

**避免重排的口诀（给 Web 转过来的同学）**：
> 动画只碰 `Opacity` 和 `RenderTransform`；想改尺寸就把尺寸动画换成 `ScaleTransform`；
> 想改位置就把 `Margin/Canvas.Left` 换成 `TranslateTransform`。这三条和 CSS 的"只动 transform/opacity"是同一件事。

---

## 7. 兼容与降级

| 场景 | 现状 | 处理 |
|---|---|---|
| **低端机 / 集显** | 无检测 | 启动时读 `RenderCapability.Tier`；Tier 0（软件渲染）时把 `Motion.Enabled` 视为 false，并禁用 hover 缩放 |
| **系统「减少动画」** | 未实现 | `Motion.Enabled`（已给）→ 所有过渡退化到"直接到位" |
| **Win10 1809~1909** | `DwmwaUseImmersiveDarkMode=20` 失败 | `DarkTitleBar` 已回退到 19 号属性（`DarkTitleBar.cs:13-14`）✅ |
| **Win10 1803 以下** | 不支持（manifest 只声明了 Win10/11） | 不需要管 |
| **高 DPI 100/125/150/200%** | manifest `permonitorv2` ✅ | 1px 线在半像素的问题见 §2.1 V6；图标见 V7 |
| **多显示器不同 DPI** | WPF per-monitor V2 会自动重布局 | 窗口跨屏拖动时 WPF 会重排一次，属于正常 |
| **远程桌面 / 无 GPU** | WPF 回退软件渲染 | 同"低端机" |
| **单文件冷启动** | 压缩解压到 %TEMP% | 首次慢 1~3 秒（一次性）；介意就发目录版 `dist/portable` |

> **「Safari 注意事项」不适用**：本项目没有浏览器。如果团队有人把 Web 经验套过来，
> 对应的坑是"Win10 深色标题栏 API 版本差异"和"DWM 合成 vs 软件渲染"，不是 `-webkit-` 前缀。

---

## 8. 自测清单

### 8.1 构建与冒烟（每次改完必跑）

```powershell
# 1. 编译
powershell -ExecutionPolicy Bypass -File F:\DSH工作区\tools\check-build.ps1

# 2. 无头截图（mock 模式，不依赖后端/端口）
cd F:\奶块中枢
.\build\nkhub.exe --mock --page=overview --shot=F:\DSH工作区\scratch\shot-overview.png
.\build\nkhub.exe --mock --page=chests   --shot=F:\DSH工作区\scratch\shot-chests.png
.\build\nkhub.exe --mock --page=box      --shot=F:\DSH工作区\scratch\shot-box.png
# 同页的 .txt 里应看到 api_online=True、sse=True（mock 下为 False 属正常）、err.txt 不存在
```

### 8.2 动画（手动，5 分钟）

- [ ] 冷启动：启动画面 → 主窗口出现，**没有黑色闪烁**（`OnLoaded` 里 `CloseSplash` 的时序）
- [ ] 切页 7 个页面各点一次：淡入 220ms，无白屏、无"闪一下"
- [ ] **快速连点**导航 10 次：不闪、不抖、不出现两个页面叠着
- [ ] 打开命令面板 Ctrl+K → 淡入；Esc 关闭 → 立即消失
- [ ] 悬停聚合卡片：背景变亮，**没有 1px 抖动**
- [ ] 连发两条 Toast：第二条完整显示 2.4 秒（不是一闪就没）
- [ ] 系统设置里关掉「动画效果」→ 重启程序 → 所有过渡直接到位（不淡入）
- [ ] 箱子页滚动 120 张卡：滚轮连续、无白块、无掉帧感

### 8.3 视觉一致性（对照 §9 的规范表）

- [ ] 主窗口标题栏是深色（不是白条）
- [ ] 主按钮：hover 亮橙、按下**暗橙**（不是青）
- [ ] 顶部状态点：连接/断开切换时是"颜色渐变"而不是"闪一下"
- [ ] 所有文字：主/次/弱三档，弱文字（#71717A）只出现在非关键辅助说明
- [ ] 所有圆角：按钮 6、卡片 8、弹层 12
- [ ] 100% / 125% / 150% / 200% DPI 各截一张图，对比：1px 线是否发虚、图标是否锯齿、小字是否锐

### 8.4 性能（可选，用 VS 诊断工具或 `PerfView`）

- [ ] UI 线程在**空闲时** CPU ≈ 0%（确认没有无限循环动画在空转）
- [ ] 切页时 UI 线程最长阻塞 < 100ms（改前 Chests 页约 300~800ms）
- [ ] 滚动聚合页时帧时间 p95 < 16.7ms
- [ ] 启动（目录版）从双击到主窗口 < 2.5s；单文件版 < 5s

### 8.5 回归（不能碰坏的功能）

- [ ] 账号页：复制密码（DPAPI 解密）正常
- [ ] 箱子页：搜索→点结果→跳到所在箱子
- [ ] 聊天页：2 秒轮询不断流、雷达/屏蔽词读写正常
- [ ] 设置页：保存后 `settings.json` 内容不变（保留未知键）
- [ ] 单文件发布流程：`build\build.bat` 跑完 `build\nkhub.exe` > 80MB

---

## 9. 视觉规范（建议写进 `Tokens.xaml`，P1-3）

### 9.1 颜色

| 令牌 | 值 | 用途 | 对比度（对 #1C1C1C） |
|---|---|---|---|
| `NkBg` | #1C1C1C | 窗口/页面底 | — |
| `NkWell` | #202020 | 凹陷区（表格底/输入底） | — |
| `NkCard` | #2A2A2A | 卡片 | — |
| `NkCard2` | #323232 | 悬浮/次级卡片 | — |
| `NkLine` | #3F3F46 | 主分隔线 | 1.4:1（装饰用） |
| `NkLine2` | #27272A | 细分隔线 | — |
| `NkText` | #E4E4E7 | 主文字 | 15:1 ✅ |
| `NkText2` | #A1A1AA | 次文字 | 6.6:1 ✅ |
| `NkText3` | #71717A → **建议 #8B8B94** | 弱文字/辅助说明 | 3.5:1 → 4.6:1 ✅ |
| `NkOrange` | #F59E0B | 主强调 | 7.9:1 ✅ |
| `NkOrangeHover` | #FFB84D | 主强调 hover | — |
| `NkOrangePressed` | #C47E0A | 主强调 pressed（**修掉青色**） | — |
| `NkBlue` | #3B82F6 | 次强调 | 4.6:1 ✅ |
| `NkOk/Warn/Bad` | #34D399 / #FBBF24 / #F87171 | 语义 | ✅ |

### 9.2 间距（4 的倍数）

`4 / 8 / 12 / 16 / 24 / 32`；页面外边距 24，卡片内边距 16，元素间距 8~12。

### 9.3 圆角

`4`（小徽标）`6`（按钮/输入框）`8`（卡片）`12`（弹层/大面板）`999`（胶囊/状态 chip）。

### 9.4 字号

| 用途 | 字号 | 字重 | 字体 |
|---|---|---|---|
| 页标题 | 24 | Bold | YaHei UI |
| 区块标题 | 17 | SemiBold | YaHei UI |
| 正文 | 13 | Normal | YaHei UI |
| 辅助/标签 | 11~12 | Normal | YaHei UI |
| KPI 数字 | 28~30 | Bold | Cascadia/Consolas |
| 编号/坐标/等宽数据 | 11~12 | Normal | Cascadia/Consolas |

> 字号只用整数（WPF 里 12.5px 会用亚像素排版，暗色底上更容易糊）。

### 9.5 阴影

**只用一处**：`NkShadow`（BlurRadius 14 / ShadowDepth 2 / Opacity 0.45），仅用于**浮动层**（弹层、Toast）。
卡片、KPI、表格一律**不用阴影**（WPF 的 Effect 是软件渲染，卡片一多必掉帧；深色界面靠 1px 边框区分层次就够）。

---

## 10. 单 EXE 影响（逐条回答你的约束）

| 改动 | 体积 | 依赖 | 影响 |
|---|---|---|---|
| `Motion.cs` + `VirtualizingWrapPanel.cs` | +~12 KB | 无 | 可忽略 |
| 令牌收敛到 `Tokens.xaml` | 0（移动内容） | 无 | 无 |
| 异步化 | 0 | 无 | 无 |
| **不引入** HandyControl/WPF-UI/MaterialDesign | 0 | 无 | 保持 99MB |
| 开 `PublishReadyToRun=true`（可选，提速启动） | **+20~35 MB** | 无 | 单文件会破 120MB，**不建议** |
| 关 `EnableCompressionInSingleFile`（可选，提速冷启动） | **+15~20 MB** | 无 | 破 120MB，**不建议** |

**结论**：本方案零新增依赖，单 EXE 形态和体积都不变（±20KB）。
如果哪天要换 UI 库，先把"体积 +20MB、全部模板重写、单文件自解压更慢"这三笔账算清楚。

---

## 11. 「Web 前端转桌面」最容易踩的坑（针对你的团队）

1. **以为 `transition: all` 有对应物**。WPF 的动画是**按属性显式指定目标路径**的（`(UIElement.RenderTransform).(TranslateTransform.Y)`），
   没有"自动过渡"。要么写 Storyboard，要么用 Trigger，要么写代码 `BeginAnimation`。别找 `transition` 的等价属性。
2. **给 `Width/Height/Margin` 做动画**。CSS 里这很常见，WPF 里每帧触发全量 Measure/Arrange，一定卡。
   换成 `ScaleTransform` / `TranslateTransform`。
3. **以为 `opacity` 和 `visibility` 一样便宜**。WPF 的 `Opacity` 走合成（便宜），`Visibility` 改布局（较贵）。
   但**别为了"便宜"把 `Visibility` 动画化成 Opacity 然后忘了 `IsHitTestVisible=false`**，不然隐藏的按钮还能点到。
4. **`From=0` 的执念**。CSS `@keyframes` 的 `from` 是声明式的；WPF 的 `From` 在动画被替换时是硬跳变。
   连点场景要么用 `To`-only，要么先手动置初值。
5. **`Effect` 当 CSS `box-shadow` 用**。WPF 的 `DropShadowEffect` 是**软件渲染**，一个卡片没事，一屏卡片直接掉到 20fps。
   深色 UI 用边框和色阶，别用阴影。
6. **`Popup` 当 `position: absolute` 用**。这个项目已有血泪（台账：WindowChrome 下 ComboBox Popup 点击卡死、透明 Popup 卡死）。
   **弹层一律用窗口内 Border 覆盖层**，别用 `Popup`。
7. **`DispatcherTimer` 当 `setTimeout` 用**。WPF 的 `DispatcherTimer` 在 UI 线程、精度约 15ms、**回调里做重活会卡 UI**。
   高频逻辑用后台线程 + `Dispatcher.Invoke`，别在 Tick 里同步 HTTP。
8. **`DataTemplate` 里写动画**。列表滚动时会为每个容器重建动画时钟，很贵。动画只挂在**容器外层**或页面根上。
9. **`Loaded` 当 `useEffect` 用**。WPF 的 `Loaded` 会在元素被重新加入视觉树时**再次触发**（页面缓存复用后每次切回都可能触发），
   写"只跑一次"的逻辑要用标志位。
10. **以为 `TextFormattingMode="Ideal"` 一定更好**。Ideal 是排版正确，Display 是像素对齐；小字+暗底，Display 往往更"实"。
11. **高 DPI 用固定像素值**。WPF 的单位是 DIP，不是 px；`Width=40` 在 150% 下是 60 物理像素。想画 1 物理像素的线，得按 `DpiScale` 算。
12. **删除/新增控件时忘了取消订阅**。WPF 没有 React 的自动 cleanup，事件订阅不取消 = 内存泄漏 + 重复回调（"切页后按钮点一次触发两次"）。

---

## 12. 建议执行顺序

```
第 1 批（0.5 天，零风险）：P0-1 标题栏 → P0-2 颜色 → P0-3 Motion.cs → P0-4 切页 → P0-5 Toast → P0-6 浮层
                         → P0-7 滚动 → P0-8 先画后取 → P0-9 图标
第 2 批（1 天，低风险）：P1-6 loader 停动画 → P1-3 Tokens → P1-4 动效系统化 → P1-7 SSE 合并
第 3 批（2~3 天，中风险）：P1-2 异步化（逐页）→ P1-1 虚拟化面板 → P1-5 DPI 字体
```

每批做完跑 §8.1 的编译 + 3 张截图，对比改前改后。
第 1 批改完就能明显感知"顺"和"统一"；第 3 批才是"滚不死"。

---

## 附：本次诊断中发现的真实 bug（与美化无关，但顺手记下）

1. `MainWindow.xaml.cs:238` Toast 复用问题（已列入 P0-5）。
2. `Dark.xaml:339` 主按钮 pressed 青色（已列入 P0-2）。
3. `Dark.xaml:227` `NkAccentBar` 里有一行空 `<Setter>`（语法上无害，是之前删 `Effect` 留下的残渣）。
4. `NkSkeletonCard` 的 `Trigger Property="IsVisible" Value="True"` 没有 `ExitActions`，元素隐藏后时钟不停（P1-6）。
5. `Theme.xaml` 与 `Dark.xaml` 的 `NkText3`/`Text3Brush` 值一致但对比度不足（§9.1）。

---

## 13. 实施记录 · 第 1 批（2026-12-06 已落地）

存档：`F:\DSH工作区\backup\20261206-UI第1批-未提交.diff`（改前全量 diff）+ 10 个待改文件的副本。

| 包 | 落地内容 | 文件 |
|---|---|---|
| P0-1 | `SourceInitialized` 里调 `DarkTitleBar.Apply(this)` | `MainWindow.xaml.cs` |
| P0-2 | 按下色 `#00B8CC`→`#C47E0A`；`NkCardAccent` 青→橙；`NkNavButton` 选中底 `#FF8C00`→`#F59E0B`；紫填充→蓝填充；Glow 颜色按令牌语义修正 | `Dark.xaml` |
| P0-3 | 新增 `Motion`（时长/缓动/减少动效/`FadeIn`/`RiseIn`/`Pulse`），缓动对象 Freeze 后共享 | `src/ui/Core/Motion.cs`（新增） |
| P0-4 | `PlayPageEnter` 走 Motion（220ms / 8px），`!Motion.Enabled` 时直接到位 | `MainWindow.xaml.cs` |
| P0-5 | Toast 单例 timer + 淡入（修复连发两条被第一条提前藏掉） | `MainWindow.xaml.cs` |
| P0-6 | 命令面板/更多菜单/关于/宝石高亮 4 个浮层 160ms 淡入 | `MainWindow.Shell.cs`、`MainWindow.GemHi.cs` |
| P0-7 | 侧栏 ListBox 加 `ScrollUnit=Pixel` | `ChestsView.xaml.cs` |
| P0-8 | 切页先播动画，`OnShown` 放到 `DispatcherPriority.Background` 执行 | `MainWindow.xaml.cs` |
| P0-9 | 图标 `NearestNeighbor`→`HighQuality`（5 处） | `ChestsView.xaml`、`BoxView.xaml`、`CatalogTool.xaml` |
| A2 | 启动动画从 `Window.Triggers` 挪到 `PlayWindowEnter()`：导航滑入 220ms，内容不再叠第二层淡入 | `MainWindow.xaml`（删 31 行 Triggers）、`MainWindow.xaml.cs` |
| V10 | 总览「刷新数据」蓝→橙（深色字，白字对橙底对比不足） | `OverviewView.xaml` |
| V11 | 旧 `SegButton` 选中态：实心橙→半透明橙底+橙字+橙边 | `Theme.xaml` |
| V12 | 箱子页「开机自动抓包」去掉写死的绿色前景，交回全局 `NkCheckBox` | `ChestsView.xaml` |
| V13 | 箱子页 3 个统计数字：白色 Black 28 → 橙色 Mono Bold 28（与总览 `NkStatValue` 对齐） | `ChestsView.xaml` |

验证：`check-build.ps1` 全过（0 错误，net8 产物 32,797,696 字节）；`--mock` 无头截图两页正常，`err.txt` 不存在。

**未验证项**（需要人眼或真实数据）：
- 深色标题栏：`--shot` 只渲染客户区，图里看不到；`PrintWindow` 对 WPF 窗口会卡住，别再用它截窗口。
- 动画节奏、减少动效开关：静态截图看不出来，按 §8.2 手动过一遍。
- 侧栏像素滚动：`--mock` 下箱子列表为空，需要真实数据。

---

## 14. 实施记录 · 第 2 批（2026-12-06 已落地）

存档：`F:\DSH工作区\backup\20261206-UI第2批-未提交.diff` + 5 个文件副本。

| 包 | 落地内容 | 文件 |
|---|---|---|
| P1-6 | 骨架屏/环形 loader 加 `Trigger.ExitActions` + `StopStoryboard`：不可见时停掉无限动画，不再后台空转 | `Dark.xaml`（`NkSkeletonCard`、`NkRingLoader`） |
| P1-3 | 新增 `Tokens.xaml`（字号 7 档、间距 6 档、圆角 4 档），`App.xaml` 合并在最前；`Dark.xaml` 里 26 处字号/圆角/内边距改为引用令牌 | `Theme/Tokens.xaml`（新增）、`App.xaml`、`Dark.xaml` |
| P1-4 | 总览页进场动画从 XAML `UserControl.Triggers` 挪到 `PlayIntro()`：走 `Motion`（220ms）+ 支持减少动效；错峰 0/50/100/150/200/240ms | `OverviewView.xaml`（删 56 行 Triggers）、`OverviewView.xaml.cs` |
| P1-7 | SSE 事件在壳层做 250ms 合并：`HashSet` 收集 + `DispatcherTimer` 批量分发，不丢事件类型 | `MainWindow.xaml.cs` |

验证：`check-build.ps1` 0 错误；8 页 `--mock` 截图无 `err.txt`，视觉与第 1 批一致（令牌值未变，只换引用方式）；单文件包 99,098,186 字节 / SHA256 `D1ABE1D7…`，已覆盖 `build\nkhub.exe` 与 `dist\nkhub.exe`。

**令牌值说明**（与改前完全一致，纯引用替换）：
- 字号：24 / 20 / 15 / 13 / 12 / 11 / 30
- 间距：4 / 8 / 12 / 16 / 20 / 24
- 圆角：4（徽标）/ 6（按钮输入）/ 8（卡片）/ 12（弹层）

**注意**：WPF 的 `FontSize`(double)、`Padding`(Thickness)、`CornerRadius`(struct) 是三种类型，
CSS 那种"一个变量到处用"在这里行不通——令牌必须按类型分别定义，这也是 `Tokens.xaml` 要加
`xmlns:sys` / `xmlns:win` 两个命名空间的原因。

---

## 15. 实施记录 · 第 3 批（2026-12-06 已落地）

存档：`F:\DSH工作区\backup\20261206-UI第3批-未提交.diff` + 3 个文件副本。

| 包 | 落地内容 | 文件 |
|---|---|---|
| P1-2 | `LoadAll` / `LoadItems` 异步化：`Api.Get` 挪进 `Task.Run`，加 `_loadGen` / `_itemsGen` 代际令牌丢弃过期结果 | `ChestsView.xaml.cs` |
| P1-1 | 新增 `VirtualizingWrapPanel`（`VirtualizingPanel + IScrollInfo`，约 200 行，零依赖）；聚合区从 `ScrollViewer+StackPanel+ItemsControl+WrapPanel` 改为 `ListBox + 自定义面板`，页脚独立成行 | `Core/VirtualizingWrapPanel.cs`（新增）、`ChestsView.xaml` |
| 验证工具 | `Api.MockGet` 补 `/api/chests`（40 箱）、`/api/chest/items`（每箱 30 件，含附魔/宝石/耐久）、`/api/rank`（400 种），`--mock` 下箱子页有真实量级的数据可验收 | `Core/Api.cs` |

验证：`check-build.ps1` 0 错误；`--mock --page=chests` 截图显示 40 箱 / 605 种类 / 970 件、聚合 400 种里只渲染可见的 9~12 张（虚拟化生效）、页脚不遮卡片；单文件包 99,107,402 字节 / SHA256 `39F60683…`。

**为什么换成 ListBox**：自定义 `IScrollInfo` 面板只有在 `ScrollViewer + ItemsPresenter + ItemsPanel`
这个标准结构里才会被 `ScrollViewer` 识别。原来是 `ScrollViewer → StackPanel → ItemsControl → WrapPanel`，
中间的 StackPanel 把 IScrollInfo 通路断掉了。

**已知未做**：
- `RunSearch()`（物品检索）仍是同步 HTTP，靠 350ms 防抖缓解，结果集通常小；如需彻底异步按同样模式改。
- 虚拟化面板是 `Standard` 模式（不复用容器），可见项只有十几张，创建成本可忽略；要极致可以改 Recycling。
---

## 16. 实施记录 · 第 4 批：复制不卡 + 切页不顿（2026-12-07）

用户现象：点「复制」要卡一下；导航切页有停顿感。

**根因**：

1. Clip.TrySetText 是同步重试 8 次（Thread.Sleep(40+i*20) 退避），最坏 880ms 全压在 UI 线程；账号页取密码前还有一次同步 Api.Get。
2. 7 个页面的 OnShown 里都是同步 HTTP（Api.Get 内部 GetAwaiter().GetResult()），220ms 入场动画期间 UI 线程被占，动画时钟照走、画面不更新；后端没起来时 Api.Probe() 还要挨个扫 40 个端口；状态条 3 秒轮询、聊天页 2 秒轮询同样在 UI 线程。

**落地**：

| 包 | 落地内容 | 文件 |
|---|---|---|
| P1-2a | Clip.TrySetTextAsync / TryGetTextAsync / GetImageAsync：重试循环放独立 STA 线程，界面线程只 await | Core/Clip.cs |
| P1-2b | Api.ProbeAsync：扫端口进线程池、失败冷却 3 秒、并发共享同一个探测 Task | Core/Api.cs |
| P1-2c | 7 个页面取数异步化（Chests / Shelves / Risk / Accounts / Chats / Settings / Box），OnShown 内 _ = LoadAsync()，HTTP 进 Task.Run，加代际令牌丢弃过期结果 | 各 Views/*/**.cs |
| P1-2d | 聊天页 2 秒轮询、历史搜索、雷达 / 屏蔽词 / 诊断 / 开机开关全部异步 | ChatsView.xaml.cs |
| P1-2e | 百宝箱 6 个工具（点数 / 镶嵌 / 模拟 / 伤害 / 图鉴 / AI）与常用词组、村庄查询的 OnOpen 异步 | Views/Box/*.cs |
| P1-2f | 复制按钮（账号页、常用词组）走 Clip.TrySetTextAsync；账号密码 Api.Get、导入导出进 Task.Run | AccountsView.xaml.cs、BoxSimpleTools.cs |
| P1-2g | 状态条 UpdateStatus 改 ProbeAsync；窗口加载的首次探测也异步 | MainWindow.xaml.cs |

验证：check-build.ps1 全绿（0 错误 / module-guard PASS / 凭据闸门 PASS）；--mock 8 页截图无 err.txt；单文件包 99,148,362 字节 / SHA256 9BF9260B…，已覆盖 uild\nkhub.exe 与 dist\nkhub.exe，目录版在 dist\portable\。

**已知未做**（点击频次低、结果集小，暂不动）：命令面板物品搜索、箱子页物品检索、更多菜单里的导出排行 / 启动公告 / 环境检测。
### 16.1 补丁（2026-12-07 晚）：剪贴板换成 Win32 直写

实机反馈：第 4 批上线后「复制」仍然弹「剪贴板被占用」——异步只是把阻塞挪走了，WPF 的写法本身不可靠。

- 实测对照（同一台机、200 次连续复制 + 读回校验）：System.Windows.Clipboard.SetDataObject 走 OLE，**77ms/次**；Win32 OpenClipboard + EmptyClipboard + SetClipboardData(CF_UNICODETEXT) **6.6ms/次**，快一个量级。
- 更关键的是可靠性：OLE 要 OleFlushClipboard，剪贴板一被别的进程占住就抛 CLIPBRD_E_CANT_OPEN；Win32 是一次系统调用，抢不到可以毫秒级退避重试。实测让另一个进程用真实窗口占住剪贴板 600ms，Win32 版 199/200 成功（剩 1 次超过重试预算），占用解除后 200/200。
- 落地 src\\ui\\Core\\Clip.cs：TrySetText / TryGetText 改为 user32 + kernel32（GlobalAlloc/GlobalLock/SetClipboardData），拿不到锁时 5ms×10 + 20ms×30 重试（约 0.7 秒预算）；WPF Clipboard 只留作最后兜底和图片读取（DIB 解码不手写）。
- src\\67-routes-misc.cs 的「一键上号前把账号密码放进剪贴板」同步改走 NkHubNative.Clip.TrySetText，不再用 System.Windows.Forms.Clipboard。
### 16.2 补丁（2026-12-07 晚）：常用词组改「点文字直接复制」

- src\\ui\\Views\\Box\\BoxSimpleTools.cs：去掉行尾的「复制」按钮，把词组文字包进 Border（Background=Transparent 才吃鼠标命中），Cursor=Hand + hover 用 NkHoverBrush 提亮，MouseLeftButtonDown 直接走 Clip.TrySetTextAsync；只留「✕」删除按钮。
- src\\ui\\Core\\Api.cs：--mock 下补 6 条 /api/phrases 示例，方便无头验收这行交互（mock 只影响 --mock 模式）。
