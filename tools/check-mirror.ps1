# 校验国内镜像是否已经同步到 GitHub 的版本
#
#   powershell -File tools\check-mirror.ps1 -MirrorBase https://gitee.com/你/nkhub/raw/main/docs
#
# Gitee 的「仓库镜像」是定时拉取，刚发版时可能还是旧版本。这个脚本并排对比两边，
# 顺便检查 latest.json 里 exe 的 sha256 是否和镜像自己那份 exe 一致（防止只同步了一半）。

param(
    [Parameter(Mandatory = $true)][string]$MirrorBase,
    [string]$GithubBase = "https://raw.githubusercontent.com/YanTian-happy/nkhub/main/docs",
    [switch]$CheckExe
)

$ErrorActionPreference = "Continue"

function Get-Manifest([string]$base) {
    $url = $base.TrimEnd('/') + "/latest.json"
    try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $j = Invoke-RestMethod -Uri $url -TimeoutSec 25 -Headers @{ "User-Agent" = "nkhub-check" }
        $sw.Stop()
        return [pscustomobject]@{
            Ok = $true; Version = $j.version; Sha = $j.sha256; Size = $j.size
            Ms = $sw.ElapsedMilliseconds; Url = $url; Err = ""
        }
    } catch {
        return [pscustomobject]@{
            Ok = $false; Version = ""; Sha = ""; Size = 0; Ms = 0; Url = $url
            Err = $_.Exception.Message
        }
    }
}

function Show($name, $m) {
    if ($m.Ok) {
        "{0,-8} v{1,-8} {2,5} ms  {3} bytes  {4}" -f $name, $m.Version, $m.Ms, $m.Size, ($m.Sha.Substring(0, [Math]::Min(12, $m.Sha.Length)))
    } else {
        "{0,-8} 失败：{1}" -f $name, $m.Err
    }
}

Write-Host "=== 镜像同步检查 ===" -ForegroundColor Cyan
$gh = Get-Manifest $GithubBase
$mi = Get-Manifest $MirrorBase
Show "GitHub" $gh
Show "镜像" $mi

if (-not $gh.Ok) { Write-Host "GitHub 也读不到，先检查网络/地址。" -ForegroundColor Red; exit 1 }
if (-not $mi.Ok) { Write-Host "镜像读不到：确认仓库是 public、分支是 main、路径是 /raw/main/docs。" -ForegroundColor Red; exit 1 }

if ($gh.Version -eq $mi.Version) {
    Write-Host "`n[OK] 两边版本一致（v$($gh.Version)）" -ForegroundColor Green
} else {
    Write-Host "`n[!] 版本不一致：GitHub v$($gh.Version) / 镜像 v$($mi.Version)" -ForegroundColor Yellow
    Write-Host "    Gitee 镜像同步有延迟，去仓库页面点一次『同步』，或等下一轮定时同步。" -ForegroundColor Yellow
}

if ($CheckExe) {
    Write-Host "`n=== 校验镜像里的 exe ===" -ForegroundColor Cyan
    $tmp = Join-Path $env:TEMP ("nkhub-mirror-check-" + [guid]::NewGuid().ToString("N").Substring(0, 6) + ".exe")
    try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        Invoke-WebRequest -Uri ($MirrorBase.TrimEnd('/') + "/nkhub.exe") -OutFile $tmp -TimeoutSec 300 -UseBasicParsing
        $sw.Stop()
        $sha = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLower()
        $size = (Get-Item $tmp).Length
        "{0,-8} {1} bytes  {2} s  {3}" -f "下载", $size, [Math]::Round($sw.Elapsed.TotalSeconds, 1), $sha.Substring(0, 12)
        if ($mi.Sha -and $sha -ne $mi.Sha.ToLower()) {
            Write-Host "[!] sha256 和 latest.json 里写的不一致——镜像可能同步到一半" -ForegroundColor Yellow
        } elseif ($gh.Sha -and $sha -ne $gh.Sha.ToLower()) {
            Write-Host "[!] 和 GitHub 的 exe 不一致（镜像还是旧包）" -ForegroundColor Yellow
        } else {
            Write-Host "[OK] 镜像 exe 与清单一致" -ForegroundColor Green
        }
    } catch {
        Write-Host "下载失败：$($_.Exception.Message)" -ForegroundColor Red
    } finally {
        Remove-Item $tmp -Force -ErrorAction SilentlyContinue
    }
}
