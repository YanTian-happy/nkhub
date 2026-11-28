# 前端装配：ui\src（skeleton + 按序拼接的 JS 模块）→ ui\index.html
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-ui.ps1            # 生成 ui\index.html
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-ui.ps1 -Check     # 只校验是否一致（构建门禁用）
# 约定：ui\src\js\*.js 按文件名排序拼接，拼回同一个 <script>（全局作用域不变，页面里 switchTab() 之类照样能直接调）
param(
    [string]$Root = 'F:\奶块中枢',
    [switch]$Check
)
$ErrorActionPreference = 'Stop'
$enc = New-Object System.Text.UTF8Encoding($false)

$tpl = Join-Path $Root 'ui\src\skeleton.html'
$jsDir = Join-Path $Root 'ui\src\js'
$out = Join-Path $Root 'ui\index.html'

if (-not (Test-Path -LiteralPath $tpl)) {
    Write-Host "  [x] 缺骨架：$tpl" -ForegroundColor Red
    exit 1
}
if (-not (Test-Path -LiteralPath $jsDir)) {
    Write-Host "  [x] 缺模块目录：$jsDir" -ForegroundColor Red
    exit 1
}

$files = @(Get-ChildItem -LiteralPath $jsDir -Filter *.js -File | Sort-Object Name)
if ($files.Count -eq 0) {
    Write-Host "  [x] $jsDir 里没有 .js 模块" -ForegroundColor Red
    exit 1
}

$sb = New-Object System.Text.StringBuilder
foreach ($f in $files) { [void]$sb.Append([IO.File]::ReadAllText($f.FullName, $enc)) }

$template = [IO.File]::ReadAllText($tpl, $enc)
if ($template.IndexOf('@@NK_JS@@') -lt 0) {
    Write-Host "  [x] skeleton.html 缺少 @@NK_JS@@ 占位符" -ForegroundColor Red
    exit 1
}
$html = $template.Replace('@@NK_JS@@', $sb.ToString())

if ($Check) {
    if (-not (Test-Path -LiteralPath $out)) {
        Write-Host "  [x] 缺 ui\index.html：先跑 tools\build-ui.ps1" -ForegroundColor Red
        exit 1
    }
    $cur = [IO.File]::ReadAllText($out, $enc)
    if ($cur -ne $html) {
        Write-Host "  [x] ui\index.html 与 ui\src 不一致：改完源码要跑 tools\build-ui.ps1 重新生成" -ForegroundColor Red
        exit 1
    }
    Write-Host ("  [ok] 前端源码一致（{0} 个模块 / {1:N0} 字符）" -f $files.Count, $html.Length)
    exit 0
}

[IO.File]::WriteAllText($out, $html, $enc)
Write-Host ("  [ok] ui\index.html 已生成（{0} 个模块 / {1:N0} 字符）" -f $files.Count, $html.Length)
