# 原生界面（v0.30.5）

> 2026-12-06 更新：合并副板 v0.30.5 后，界面从「方案 D 白底」改成**极简深灰**：
> 深空底 `#1C1C1C` / 卡片 `#2A2A2A` / 边框 `#3F3F46` / 强调橙 `#F59E0B` + 蓝 `#3B82F6`，
> 并加了 WPF 启动画面 `Views\Shared\SplashWindow`。下文中提到「方案 D / 白底」的描述属于旧版。

2026-12-06 把界面从 WebView2 + `ui/index.html` 换成原生 WPF，和主程序同进程。

## 结构

- `src\ui\`：原生界面源码（Core / Views / Theme / MainWindow），约 1.1 万行 C#
- `NkHub.csproj`：`UseWPF + UseWindowsForms`；已删除 WebView2 包和内嵌 `index.html`
- `src\NkHub.cs`：`RunServer` 起完本地服务后直接 `app.Run(new MainWindow())`
- `src\80-window.cs`：只剩 `SplashForm` 和 `Hotkeys`（NkWindow / MiniWindow / PaletteWindow / 游戏栏全部删除）
- 已删除：`ui\`、`tools\build-ui.ps1`、`tools\ui-gate.ps1`
- 前端自检、`index.html` 加密在 `publish.ps1` / `encrypt-resources.ps1` 里已跳过

## 构建（本机注意）

`F:\奶块中枢` 下直接构建会失败：WPF 会把临时工程 `NkHub_*_wpftmp.csproj` 写到**工程目录**，
而本机子进程对该目录没有写权限（`Access to the path ... is denied`）。

可行做法：**复制到工作区外构建，再把 exe 拷回来**。

```powershell
$src='F:\奶块中枢'; $work='F:\DSH工作区\scratch\nkhub-build'
robocopy $src $work /E /XD .git obj bin dist .build 2>$null
cd $work
powershell -ExecutionPolicy Bypass -File .\build\publish.ps1 -Only single -KeepKey -WorkRoot F:\DSH工作区\scratch\nkbuild
Copy-Item "$work\dist\nkhub.exe" "$src\dist\nkhub.exe" -Force
Copy-Item "$work\dist\nkhub.exe" "$src\build\nkhub.exe" -Force
```

## 回滚

备份：`F:\DSH工作区\backup\nkhub-pre-native-merge-20261206-0423`
（含合并前 `src\`、`NkHub.csproj`、`build\build.bat`、`publish.ps1`，以及旧 `dist\nkhub.exe` / `build\nkhub.exe`）

```powershell
Copy-Item "F:\DSH工作区\backup\nkhub-pre-native-merge-20261206-0423\src" "F:\奶块中枢\src" -Recurse -Force
Copy-Item "F:\DSH工作区\backup\nkhub-pre-native-merge-20261206-0423\NkHub.csproj" "F:\奶块中枢\NkHub.csproj" -Force
```

## 已补

- **宝石高亮**：顶栏「宝石高亮」或「更多 → 宝石高亮」；给每个词条选颜色（默认/蓝/绿/橙/紫/红/青），
  存在 `%APPDATA%\NkHub\native\gemhi.json`；宝石点数计算的列头/目标行/单元格、镶嵌数据表的属性按钮会跟色
- **账号分组管理**：账号页工具栏「分组管理」；可改名（整组迁移）或删除（连账号删 / 只删分组、账号移到未分组）
- **货架登记世界号**：货架每行右侧「登记」；填 1~999，写 `/api/worldmap/set` 后刷新

## 已知未做

- 托盘 / 全局热键 / 浮窗：代码已删，功能暂缺（按约定后续再补）
