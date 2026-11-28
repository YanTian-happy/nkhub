# 从 src\60-server.cs + src\6*-routes*.cs 提取接口清单，生成 docs\API.md
# 支持三种写法：
#   Map("METHOD", "/api/xxx")                       —— 常规路由
#   if (path == "/api/xxx")                         —— 特殊路由
#   if (path.StartsWith("/api/xxx/"))               —— 前缀直通（输出为 /api/xxx/*）
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\gen-api-doc.ps1
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $root "src"
$out  = Join-Path $root "docs\API.md"
$srcs = @(Get-ChildItem -LiteralPath $srcDir -Filter *.cs -File |
    Where-Object { $_.Name -eq "60-server.cs" -or $_.Name -like "6*-routes*.cs" } | Sort-Object Name)
if ($srcs.Count -eq 0) { Write-Host "[!] 找不到路由源码（src\60-server.cs / 6*-routes*.cs）"; exit 1 }

$lines = @(); foreach ($f in $srcs) { $lines += [IO.File]::ReadAllLines($f.FullName, [Text.Encoding]::UTF8) }
$rows = New-Object System.Collections.ArrayList
$section = "其它"
foreach ($line in $lines) {
    if ($line -match '^\s*//\s*----\s*(.+?)\s*----') { $section = $Matches[1].Trim(); continue }
    if ($line -match 'Map\(\s*"([A-Za-z*]+)"\s*,\s*"([^"]+)"') {
        [void]$rows.Add([pscustomobject]@{ Method = $Matches[1].ToUpper(); Path = $Matches[2]; Section = $section }); continue
    }
    if ($line -match 'if\s*\(\s*path\s*==\s*"([^"]+)"' -and $Matches[1] -like "/api/*") {
        [void]$rows.Add([pscustomobject]@{ Method = "*"; Path = $Matches[1]; Section = "特殊路由（非 Map 注册）" }); continue
    }
    if ($line -match 'path\.StartsWith\(\s*"([^"]+)"' -and $Matches[1] -like "/api/*") {
        $p = $Matches[1]; if (-not $p.EndsWith("/")) { $p = $p + "/" }
        [void]$rows.Add([pscustomobject]@{ Method = "*"; Path = $p + "*"; Section = "特殊路由（非 Map 注册）" }); continue
    }
}
$rows = @($rows | Sort-Object Section, Method, Path -Unique)

$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("# NkHub 本地 API")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("> 自动生成，勿手改。来源：``src\60-server.cs``（`Map(...)` + `if (path == ...)` / `path.StartsWith(...)`）。")
[void]$sb.AppendLine("> 重新生成：``powershell -NoProfile -ExecutionPolicy Bypass -File tools\gen-api-doc.ps1``")
[void]$sb.AppendLine("> 所有接口只监听 ``127.0.0.1``，无鉴权；插件/模块请在本机调用。")
[void]$sb.AppendLine("> v0.26 起：前端（``ui\src\js``）没有调用、内部也没有调用的接口已删除；新增接口请同时更新前端或插件。")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("共 **" + $rows.Count + "** 个接口。``*`` = 不限制请求方法；结尾 ``*`` = 前缀直通。")
[void]$sb.AppendLine("")

$grouped = $rows | Group-Object Section
foreach ($g in $grouped) {
    [void]$sb.AppendLine("## " + $g.Name)
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("| 方法 | 路径 |")
    [void]$sb.AppendLine("|---|---|")
    foreach ($r in $g.Group) {
        [void]$sb.AppendLine("| " + $r.Method + " | ``" + $r.Path + "`` |")
    }
    [void]$sb.AppendLine("")
}

[void]$sb.AppendLine("## SSE 事件（``GET /api/events``）")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("| 事件 | 触发 | 载荷 |")
[void]$sb.AppendLine("|---|---|---|")
[void]$sb.AppendLine("| ``box_sync`` | 抓到一个箱子 | ``{cx,cy,cz}`` |")
[void]$sb.AppendLine("| ``chest_import`` | 箱子已并入库 | ``{added,updated,items,changed,seen}`` |")
[void]$sb.AppendLine("| ``shelf_sync`` | 货架落库 | ``{}``（前端收到后重拉） |")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("声明了 ``events`` 权限的进程插件会收到同样的 ``{event,at,data}`` POST 到自己的 ``/events``。")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("## 扩展目录")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("| 类型 | 目录 | 入口 |")
[void]$sb.AppendLine("|---|---|---|")
[void]$sb.AppendLine("| 进程模块 | ``%APPDATA%\NkHub\modules\<id>\`` | ``module.json`` + ``entry`` |")
[void]$sb.AppendLine("| 界面插件 | ``%APPDATA%\NkHub\plugins\<id>\`` | ``plugin.json`` + ``panel.html`` |")
[void]$sb.AppendLine("")

[IO.File]::WriteAllText($out, $sb.ToString(), (New-Object System.Text.UTF8Encoding $true))
Write-Host ("[ok] {0} 个接口 -> {1}" -f $rows.Count, $out)
