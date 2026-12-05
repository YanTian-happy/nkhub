# 抓 nkwiki「奶块数值百科」全量文章（只读网络，不写项目；产出给 tools\gen-wiki-num.py 用）
#
# 接口是从 SPA 包里挖出来的（2026-11-29）：
#   /assets/article-DtcBZV3i.js → const s=t=>e.get("/v1/articles",{params:t})
#   /assets/category-DyATrUKF.js → e.get("/v1/categories/tree")
#   客户端 baseURL = "/api"，所以实际地址是 https://nkwiki.cc/api/v1/...
#
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\fetch-wiki-num.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\fetch-wiki-num.ps1 -Out F:\DSH工作区\_nkwiki\raw\all_articles.json
#
# 产出：all_articles.json（2400+ 行，含 contentHtml），再跑
#   python tools\gen-wiki-num.py <all_articles.json> <输出路径>
# 注意：本文件必须带 UTF-8 BOM，否则 PS 5.1 按 ANSI 读中文会解析失败。
param(
    [string]$Out = 'F:\DSH工作区\_nkwiki\raw\all_articles.json',
    [string]$TopCategoryName = '奶块数值百科'
)
$ErrorActionPreference = 'Stop'

function Get-Json($url) {
    $r = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 60
    $txt = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
    return ($txt | ConvertFrom-Json)
}

$dir = Split-Path -Parent $Out
if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }

$tree = Get-Json 'https://nkwiki.cc/api/v1/categories/tree'
$top = $tree.data | Where-Object { $_.name -eq $TopCategoryName }
if (-not $top) { Write-Host "[!] 分类树里没有「$TopCategoryName」"; exit 1 }
$cats = $top.children
Write-Host "章节数: $($cats.Count)"

$all = @()
foreach ($c in $cats) {
    $page = 1
    do {
        $u = "https://nkwiki.cc/api/v1/articles?categoryId=$($c.id)&page=$page&pageSize=100"
        $res = Get-Json $u
        if ($res.code -ne 200) { Write-Host "  [!] $($c.name) HTTP $($res.code)"; break }
        foreach ($a in $res.data.list) {
            $all += [pscustomobject]@{
                id = $a.id; chapter = $c.name; chapterId = $c.id; title = $a.title
                updatedAt = $a.updatedAt; author = $a.authorName
                tables = ([regex]::Matches([string]$a.contentHtml, '<table')).Count
                htmlLen = ([string]$a.contentHtml).Length
                html = $a.contentHtml
            }
        }
        $totalPages = $res.data.pagination.totalPages
        $page++
    } while ($page -le $totalPages)
    Write-Host "  $($c.name): 累计 $($all.Count) 篇"
}

$json = $all | ConvertTo-Json -Depth 4 -Compress
[IO.File]::WriteAllText($Out, $json, (New-Object Text.UTF8Encoding($false)))

Write-Host "写出 $Out"
Write-Host "总篇数: $($all.Count) / 含表: $(($all | Where-Object { $_.tables -gt 0 }).Count) / 表格总数: $(($all | Measure-Object tables -Sum).Sum) / HTML: $(($all | Measure-Object htmlLen -Sum).Sum) 字节"
