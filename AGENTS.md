# NkHub 项目约定（只在改本项目代码时适用）

## 修 BUG 四步（必须）

1. **先存档**：动手前 `git diff > F:\\DSH工作区\\backup\\<日期>-未提交.diff`，再复制要改的文件
2. **限定范围**：只改与现象相关的代码，不顺手重构、不格式化无关文件
3. **改完验证**：`powershell -ExecutionPolicy Bypass -File F:\\DSH工作区\\tools\\check-build.ps1`
4. **交付四段**：根因 / 改了哪几行 / 验证结果 / 剩余风险

## 禁止

- 覆盖正在运行的 `nkhub.exe`（先确认进程）
- 修改 `data\` 里的用户数据
- 改 `src\app.manifest`、`lib\` 下的 WebView2 DLL

## 项目速查

| 项 | 值 |
|---|---|
| 语言 | C#（.NET Framework 4.8，csc 编译）+ 单文件 `ui/index.html` |
| 构建 | `build\build.bat`（正式）；`F:\DSH工作区\build-test`（沙盒） |
| 源码规模 | `src\NkHub.cs` 约 9800 行 |
| 快照 / 数据源 | `F:\nk_fresh` |
| exe 备份 | `F:\DSH工作区\backup\` |

## 已知无害警告

`NkHub.cs:3448` 的 `if (false && ...)` 是有意停用的历史逻辑；`MiniSqlite.cs:84/281` 的 CS0675 是误报。不用修。

## 第 0 步：先方案后动手

改任何代码之前，先给四段：

1. **问题定位**：我理解的现象和根因
2. **改动点**：文件 + 行号 + 大致改法
3. **验证方式**：怎么编译、怎么复现验证
4. **风险**：可能影响哪些功能

等确认后再动手。再急也要先说一句"我准备改 X 文件 Y 行"。
