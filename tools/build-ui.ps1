# 前端装配：ui\src（skeleton + 按序拼接的 CSS / JS 模块）→ ui\index.html
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-ui.ps1            # 生成 ui\index.html
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-ui.ps1 -Check     # 只校验是否一致（构建门禁用）
# 约定：
#   - CSS：ui\src\css\*.css 按文件名排序拼接，填进 skeleton.html 的 @@NK_CSS@@
#   - JS ：顺序看 ui\src\js\order.txt（一行一个文件名，按行拼接；没有 order.txt 时退回文件名排序）
#          填进 skeleton.html 的 @@NK_JS@@；拼回同一个 <script>，全局作用域不变（页面里 switchTab() 照样能直接调）
param(
    [string]$Root = 'F:\奶块中枢',
    [switch]$Check
)
$ErrorActionPreference = 'Stop'
$enc = New-Object System.Text.UTF8Encoding($false)

$tpl = Join-Path $Root 'ui\src\skeleton.html'
$jsDir = Join-Path $Root 'ui\src\js'
$cssDir = Join-Path $Root 'ui\src\css'
$out = Join-Path $Root 'ui\index.html'

if (-not (Test-Path -LiteralPath $tpl)) {
    Write-Host "  [x] 缺骨架：$tpl" -ForegroundColor Red
    exit 1
}

# ---- CSS：按文件名排序拼接 ----
$cssText = ''
if (Test-Path -LiteralPath $cssDir) {
    $cfiles = @(Get-ChildItem -LiteralPath $cssDir -Filter *.css -File | Sort-Object Name)
    $csb = New-Object System.Text.StringBuilder
    foreach ($f in $cfiles) { [void]$csb.Append([IO.File]::ReadAllText($f.FullName, $enc)) }
    $cssText = $csb.ToString()
}

# ---- JS：优先 order.txt 的显式顺序 ----
if (-not (Test-Path -LiteralPath $jsDir)) {
    Write-Host "  [x] 缺模块目录：$jsDir" -ForegroundColor Red
    exit 1
}
$orderFile = Join-Path $jsDir 'order.txt'
if (Test-Path -LiteralPath $orderFile) {
    $names = @(Get-Content -LiteralPath $orderFile -Encoding UTF8 |
        ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
    $files = @()
    foreach ($n in $names) {
        $p = Join-Path $jsDir $n
        if (-not (Test-Path -LiteralPath $p)) {
            Write-Host "  [x] js\order.txt 里列的文件不存在：$n" -ForegroundColor Red
            exit 1
        }
        $files += Get-Item -LiteralPath $p
    }
} else {
    $files = @(Get-ChildItem -LiteralPath $jsDir -Filter *.js -File | Sort-Object Name)
}
if ($files.Count -eq 0) {
    Write-Host "  [x] $jsDir 里没有 .js 模块" -ForegroundColor Red
    exit 1
}

$sb = New-Object System.Text.StringBuilder
foreach ($f in $files) { [void]$sb.Append([IO.File]::ReadAllText($f.FullName, $enc)) }
$jsText = $sb.ToString()

$template = [IO.File]::ReadAllText($tpl, $enc)
if ($template.IndexOf('@@NK_JS@@') -lt 0) {
    Write-Host "  [x] skeleton.html 缺少 @@NK_JS@@ 占位符" -ForegroundColor Red
    exit 1
}
$hasCssSlot = $template.IndexOf('@@NK_CSS@@') -ge 0
if ($hasCssSlot) {
    if (-not $cssText) {
        Write-Host "  [x] skeleton.html 有 @@NK_CSS@@，但 ui\src\css 里没有样式文件" -ForegroundColor Red
        exit 1
    }
    $template = $template.Replace('@@NK_CSS@@', $cssText)
}
$html = $template.Replace('@@NK_JS@@', $jsText)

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
    Write-Host ("  [ok] 前端源码一致（{0} 个 JS 模块 / {1:N0} 字符）" -f $files.Count, $html.Length)
    exit 0
}

[IO.File]::WriteAllText($out, $html, $enc)
Write-Host ("  [ok] ui\index.html 已生成（{0} 个 JS 模块 / {1:N0} 字符）" -f $files.Count, $html.Length)
