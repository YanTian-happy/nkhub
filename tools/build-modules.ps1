# 编译模块（modules-src\<id>\*.cs -> build\modules\<id>\<id>.exe）
# 每个模块是独立 exe，主程序只负责启动与反向代理。
param([string]$Root = "")

$ErrorActionPreference = "Continue"
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$srcRoot = Join-Path $Root "modules-src"
$outRoot = Join-Path $Root "build\modules"

if (-not (Test-Path $srcRoot)) { Write-Host "  no modules-src, skip"; exit 0 }

$total = 0
foreach ($dir in Get-ChildItem $srcRoot -Directory) {
    $id = $dir.Name
    $cs = Get-ChildItem $dir.FullName -Filter *.cs -File
    if (-not $cs) { continue }
    $outDir = Join-Path $outRoot $id
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $exe = Join-Path $outDir "$id.exe"
    $args = @("/nologo", "/target:exe", "/codepage:65001", "/utf8output", "/optimize+",
              "/out:$exe", "/r:System.Web.Extensions.dll", "/r:System.dll") + ($cs | ForEach-Object { $_.FullName })
    & $csc @args 2>&1 | ForEach-Object { "    $_" }
    if (Test-Path $exe) {
        Copy-Item (Join-Path $dir.FullName "module.json") $outDir -Force -ErrorAction SilentlyContinue
        Copy-Item (Join-Path $dir.FullName "panel.html") $outDir -Force -ErrorAction SilentlyContinue
        $total++
        Write-Host ("  module {0} -> {1}" -f $id, $exe)
    } else {
        Write-Host ("  [!] module {0} compile failed" -f $id)
    }
}
Write-Host ("  modules built: {0}" -f $total)
