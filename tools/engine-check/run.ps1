# 自研引擎 vs 网站引擎 自动对拍
# 用法：powershell -File tools\engine-check\run.ps1
# 退出码 = 不一致格子数（0 表示完全一致）
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$dir  = Join-Path $root "tools\engine-check"
$csc  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$node = "C:\Users\Administrator\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\node\bin\node.exe"
if (-not (Test-Path $node)) { $node = "node" }

Write-Host "[1/3] 网站基准（原引擎）..." -ForegroundColor Cyan
& $node (Join-Path $dir "web.mjs") | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host "web.mjs 失败" -ForegroundColor Red; exit 99 }

Write-Host "[2/3] C# 自研引擎..." -ForegroundColor Cyan
$stub = Join-Path $dir "Stub.cs"
$probe = Join-Path $dir "Probe.cs"
$exe = Join-Path $dir "probe.exe"
& $csc /nologo /target:exe /codepage:65001 /out:$exe $stub $probe (Join-Path $root "src\95-formula-engine.cs") /r:System.Web.Extensions.dll | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host "编译失败" -ForegroundColor Red; exit 98 }
& $exe | Out-Null

Write-Host "[3/3] 对比..." -ForegroundColor Cyan
$web  = Get-Content (Join-Path $dir "web.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$mine = Get-Content (Join-Path $dir "mine.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$bad = 0; $total = 0
for ($i = 0; $i -lt $web.scenarios.Count; $i++) {
  $ws = $web.scenarios[$i]; $ms = $mine.scenarios[$i]
  foreach ($c in $web.cells) {
    $total++
    $a = $ws.values.$c; $b = $ms.values.$c
    $an = 0.0; $bn = 0.0
    $aNum = [double]::TryParse([string]$a, [ref]$an)
    $bNum = [double]::TryParse([string]$b, [ref]$bn)
    $same = if ($aNum -and $bNum) { [math]::Abs($an - $bn) -le 0.0001 } else { [string]$a -eq [string]$b }
    if (-not $same) { $bad++; Write-Host ("  ✗ {0,-8} {1,-6} 网站={2}  我方={3}" -f $ws.name, $c, $a, $b) -ForegroundColor Yellow }
  }
}
Write-Host ""
if ($bad -eq 0) { Write-Host ("全部一致：{0}/{0}" -f $total) -ForegroundColor Green }
else { Write-Host ("一致 {0} / {1}，不一致 {2}" -f ($total-$bad), $total, $bad) -ForegroundColor Yellow }
exit $bad
