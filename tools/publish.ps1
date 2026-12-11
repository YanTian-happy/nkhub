# 奶块中枢 - publish to GitHub
#
# 2026-12-12 开源后：二进制不进 git（仓库只留源码，docs/nkhub.exe 已 .gitignore），
#                   发版一律走 GitHub Releases。
#
#   推荐：API MODE（上传 Release 资产，latest.json 的 url 指向 release 直链）
#        $env:GITHUB_TOKEN = 'ghp_xxx'      # 只需一次，或用 -Token 传
#        powershell -File tools\publish.ps1 -SetApp http://127.0.0.1:18800
#
#   GIT MODE（-Git）：不再拷 exe、不再写本地 exe 直链，只更新 docs/latest.json
#                    让它指向已有的 Release（需要 Release 已经存在）。
#                    release 资产缺失时会明确报错并中止。
#
#        powershell -File tools\publish.ps1 -Git
#
# Options:
#   -Repo nkhub            repo name (default: nkhub)
#   -Owner <login>         default: parsed from `git remote get-url origin` (git mode) or token owner
#   -Branch main           default: main
#   -Version 3.37          default: parsed from src\NkHub.cs (Online.Version)
#   -Exe <path>            default: ..\build\nkhub.exe
#   -Notes "..."           release notes shown in the update dialog
#   -SetApp <url>          write updateBase into the running app
#   -NoPush                git mode: commit only, do not push
#
# The exe carries no user data (README v3.24), so a public repo is safe.

param(
    [string]$Repo = "nkhub",
    [string]$Owner = "",
    [string]$Branch = "main",
    [string]$Version = "",
    [string]$Exe = "",
    [string]$Token = $env:GITHUB_TOKEN,
    [switch]$Git,
    [switch]$NoPush,
    [string]$ApiBase = "https://api.github.com",
    [string]$UploadBase = "",
    [string]$Notes = "",
    [string]$SetApp = "",
    [string]$FeedbackUrl = "",
    [string]$MirrorGit = "",        # 国内镜像仓库（如 https://gitee.com/你/nkhub.git）
    [string]$MirrorBranch = "main",
    [switch]$SetMirrorAsPrimary,    # 把镜像地址写成程序的更新源（默认仍用 GitHub raw）
    [switch]$Private
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $Exe) { $Exe = Join-Path $root "build\nkhub.exe" }

if (-not (Test-Path $Exe)) {
    Write-Host "[!] exe not found: $Exe (run build\build.bat first)" -ForegroundColor Red
    exit 1
}

if (-not $Version) {
    # v0.21.24 起源码拆成多个文件，版本常量可能不在 NkHub.cs 里，扫全 src
    $m = Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.cs' |
         ForEach-Object { Select-String -LiteralPath $_.FullName -Pattern 'public const string Version = "([0-9.]+)"' } |
         Select-Object -First 1
    if ($m) { $Version = $m.Matches[0].Groups[1].Value } else { $Version = "0.0" }
}
if (-not $Notes) { $Notes = "NkHub v$Version" }

function Write-Utf8NoBom([string]$path, [string]$text) {
    [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($false)))
}

function PushMirror([string]$version) {
    if (-not $MirrorGit) { return "" }
    $work = Join-Path $root ".mirror"
    $oldEap2 = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
    if (-not (Test-Path (Join-Path $work ".git"))) {
        if (Test-Path $work) { Remove-Item $work -Recurse -Force }
        Write-Host "      cloning mirror: $MirrorGit"
        git clone $MirrorGit $work 2>&1 | Out-Null
        if (-not (Test-Path (Join-Path $work ".git"))) {
            git init $work 2>&1 | Out-Null
            git -C $work remote add origin $MirrorGit 2>&1 | Out-Null
        }
    }
    # 空仓库：确认分支名（否则会推到 master）
    $hasHead = git -C $work rev-parse --verify HEAD 2>$null
    if (-not $hasHead) { git -C $work checkout -b $MirrorBranch 2>&1 | Out-Null }
    $mdocs = Join-Path $work "docs"
    New-Item -ItemType Directory -Force -Path $mdocs | Out-Null
    Copy-Item (Join-Path $root "docs\latest.json") $mdocs -Force
    Copy-Item (Join-Path $root "docs\items.json") $mdocs -Force
    # 2026-12-12：exe 不再进任何 git 仓库（含镜像）；latest.json 指向 GitHub Release，
    # 镜像只承担「清单 + 物品库」的分发，不再复制二进制。
    git -C $work add docs 2>&1 | Out-Null
    $st = git -C $work status --porcelain -- docs
    if ($st) { git -C $work -c user.name="nkhub-bot" -c user.email="bot@local" commit -m "release: v$version" 2>&1 | Out-Null }
    $branch = git -C $work rev-parse --abbrev-ref HEAD 2>$null
    if (-not $branch -or $branch -eq "HEAD") { $branch = $MirrorBranch }
    if ($branch -eq "master" -and -not $hasHead) { $branch = $MirrorBranch }
    git -C $work push -u origin $branch 2>&1 | Out-Null
    Write-Host "      mirror pushed: $MirrorGit ($branch)"

    $rawBase2 = ""
    if ($MirrorGit -match 'gitee\.com/([^/]+)/([^/.]+)') {
        $rawBase2 = "https://gitee.com/$($Matches[1])/$($Matches[2])/raw/$branch/docs"
    }
    return $rawBase2
    } finally { $ErrorActionPreference = $oldEap2 }
}

function UpdateApp([string]$updateBase) {
    if (-not $SetApp) { return }
    try {
        $patch = @{ updateBase = $updateBase }
        if ($FeedbackUrl) { $patch["feedbackUrl"] = $FeedbackUrl }
        $r = Invoke-RestMethod -Uri "$SetApp/api/settings/save" -Method Post -ContentType "application/json" `
            -Body ($patch | ConvertTo-Json -Compress) -TimeoutSec 10
        if ($r.ok) {
            Write-Host "  app settings updated: updateBase=$updateBase" -ForegroundColor Green
            if ($FeedbackUrl) { Write-Host "                        feedbackUrl=$FeedbackUrl" -ForegroundColor Green }
        } else {
            Write-Host "  [!] app rejected settings: $($r.message)" -ForegroundColor Yellow
        }
    } catch {
        Write-Host "  [!] could not reach the app at $SetApp : $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

# =====================================================================
# GIT MODE
# =====================================================================
if ($Git) {
    $gitExe = (Get-Command git -ErrorAction SilentlyContinue)
    if (-not $gitExe) { Write-Host "[!] git not found in PATH" -ForegroundColor Red; exit 1 }

    Push-Location $root
    $oldEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'   # git 写 stderr 是常态，Stop 会把它当终止错误
    try {
        $remote = (git remote get-url origin 2>$null)
        if (-not $remote) { Write-Host "[!] no git remote 'origin'" -ForegroundColor Red; exit 1 }
        if ($remote -match 'github\.com[:/]([^/]+)/([^/.]+)') {
            if (-not $Owner) { $Owner = $Matches[1] }
            $Repo = $Matches[2]
        }
        if (-not $Owner) { Write-Host "[!] cannot parse owner from remote: $remote" -ForegroundColor Red; exit 1 }

        Write-Host "[1/4] locate exe + hash..." -ForegroundColor Cyan
        $docs = Join-Path $root "docs"
        New-Item -ItemType Directory -Force -Path $docs | Out-Null
        # 2026-12-12 开源后 exe 不再入库：只读字节算 hash，不写进 docs
        $bytes = [System.IO.File]::ReadAllBytes($Exe)
        $sha = (Get-FileHash -LiteralPath $Exe -Algorithm SHA256).Hash.ToLower()
        Write-Host "      $($bytes.Length) bytes, sha256 $sha" -ForegroundColor DarkGray

        Write-Host "[2/4] write latest.json (release url)..." -ForegroundColor Cyan
        $rawBase = "https://raw.githubusercontent.com/$Owner/$Repo/$Branch/docs"
        $tag = "v$Version"
        $exeUrl = "https://github.com/$Owner/$Repo/releases/download/$tag/nkhub.exe"

        # GIT MODE 只写清单，不传资产：先确认对应 Release 已经存在，
        # 否则写出一个 url 指空的清单，用户点更新会 404（2026-11-29 踩过）。
        $releaseOk = $false
        try {
            $rel = Invoke-RestMethod -Uri "$ApiBase/repos/$Owner/$Repo/releases/tags/$tag" `
                -Headers @{ "User-Agent" = "nkhub-publish"; "Accept" = "application/vnd.github+json" } `
                -TimeoutSec 30 -ErrorAction Stop
            $asset = @($rel.assets) | Where-Object { $_.name -eq "nkhub.exe" } | Select-Object -First 1
            if ($asset) { $releaseOk = $true; Write-Host "      release $tag has nkhub.exe ($($asset.size) bytes)" -ForegroundColor DarkGray }
            else { Write-Host "      [!] release $tag exists but has no nkhub.exe asset" -ForegroundColor Yellow }
        } catch {
            Write-Host "      [!] release $tag not found (or API unreachable): $($_.Exception.Message)" -ForegroundColor Yellow
        }
        if (-not $releaseOk) {
            Write-Host ""
            Write-Host "[!] 中止：先上传 Release 再跑 -Git。" -ForegroundColor Red
            Write-Host "    请改用 API MODE（不带 -Git，设置 GITHUB_TOKEN），它会上传资产并写清单。" -ForegroundColor Red
            exit 1
        }

        $latest = [ordered]@{
            version     = $Version
            notes       = $Notes
            url         = $exeUrl
            sha256      = $sha
            size        = $bytes.Length
            publishedAt = (Get-Date -Format "yyyy-MM-dd")
        }
        Write-Utf8NoBom (Join-Path $docs "latest.json") ($latest | ConvertTo-Json -Depth 5)
        if (-not (Test-Path (Join-Path $docs "items.json"))) {
            Write-Utf8NoBom (Join-Path $docs "items.json") (@{ version = (Get-Date -Format "yyyy-MM-dd"); items = @{} } | ConvertTo-Json -Depth 5)
        }

        Write-Host "[3/4] git commit..." -ForegroundColor Cyan
        git add docs
        $status = (git status --porcelain -- docs)
        if ($status) {
            git commit -m "release: v$Version" | Out-Null
            Write-Host "      committed release: v$Version"
        } else {
            Write-Host "      docs unchanged, nothing to commit"
        }

        if ($NoPush) {
            Write-Host "[4/4] -NoPush: skipped push" -ForegroundColor Yellow
        } else {
            Write-Host "[4/4] git push..." -ForegroundColor Cyan
            git push origin $Branch
        }

        Write-Host ""
        $mirrorBase = ""
        if ($MirrorGit) {
            Write-Host "[mirror] push to domestic mirror..." -ForegroundColor Cyan
            $mirrorBase = PushMirror $Version
        }

        Write-Host "DONE (git mode)" -ForegroundColor Green
        Write-Host "  updateBase : $rawBase"
        Write-Host "  exe url    : $rawBase/nkhub.exe"
        if ($mirrorBase) { Write-Host "  mirror     : $mirrorBase" -ForegroundColor Green }
        Write-Host "  note       : raw.githubusercontent.com caches ~5 min; retry later if 404" -ForegroundColor DarkGray
        if ($SetMirrorAsPrimary -and $mirrorBase) { UpdateApp $mirrorBase }
        else { UpdateApp $rawBase }
    } finally {
        $ErrorActionPreference = $oldEap
        Pop-Location
    }
    exit 0
}

# =====================================================================
# API MODE (needs token)
# =====================================================================
if (-not $Token -and -not $env:GITHUB_TOKEN) {
    Write-Host "[!] No token. Use -Git (no token needed) or set GITHUB_TOKEN." -ForegroundColor Red
    exit 1
}
if (-not $Token) { $Token = $env:GITHUB_TOKEN }

$headers = @{
    Authorization          = "Bearer $Token"
    Accept                 = "application/vnd.github+json"
    "User-Agent"           = "nkhub-publish"
    "X-GitHub-Api-Version" = "2022-11-28"
}
$uploadBase = if ($UploadBase) { $UploadBase } elseif ($ApiBase -eq "https://api.github.com") { "https://uploads.github.com" } else { $ApiBase }

function Api([string]$Method, [string]$Path, $Body = $null) {
    $uri = if ($Path.StartsWith("http")) { $Path } else { "$ApiBase$Path" }
    $p = @{ Uri = $uri; Method = $Method; Headers = $headers; ErrorAction = "Stop" }
    if ($null -ne $Body) {
        $p["Body"] = [System.Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 8 -Compress))
        $p["ContentType"] = "application/json; charset=utf-8"
    }
    try { return Invoke-RestMethod @p }
    catch { throw "$Method $uri -> $($_.Exception.Message)" }
}

function TryApi([string]$Method, [string]$Path) {
    try { return Api $Method $Path } catch { return $null }
}

Write-Host "[1/5] who am I..." -ForegroundColor Cyan
$me = Api "GET" "/user"
if (-not $Owner) { $Owner = $me.login }
Write-Host "      token -> $($me.login), repo -> $Owner/$Repo"

Write-Host "[2/5] ensure repo..." -ForegroundColor Cyan
$repoInfo = TryApi "GET" "/repos/$Owner/$Repo"
if (-not $repoInfo) {
    $repoInfo = Api "POST" "/user/repos" @{
        name        = $Repo
        description = "NkHub - local tool (auto-update / item library / feedback endpoint)"
        private     = [bool]$Private
        auto_init   = $true
    }
    Write-Host "      created: $($repoInfo.html_url)"
    Start-Sleep -Seconds 2
} else {
    Write-Host "      exists: $($repoInfo.html_url)"
}
$gitBranch = $repoInfo.default_branch
if (-not $gitBranch) { $gitBranch = "main" }

$fileHash = (Get-FileHash $Exe -Algorithm SHA256).Hash.ToLower()
$size = (Get-Item $Exe).Length
Write-Host "      exe: $size bytes, sha256 $fileHash"

Write-Host "[3/5] ensure release v$Version..." -ForegroundColor Cyan
$tag = "v$Version"
$rel = TryApi "GET" "/repos/$Owner/$Repo/releases/tags/$tag"
if (-not $rel) {
    $rel = Api "POST" "/repos/$Owner/$Repo/releases" @{
        tag_name   = $tag
        name       = "NkHub $tag"
        body       = $Notes
        draft      = $false
        prerelease = $false
    }
    Write-Host "      release created (id $($rel.id))"
} else {
    Write-Host "      release exists (id $($rel.id))"
}

foreach ($a in @($rel.assets)) {
    if ($a.name -eq "nkhub.exe") {
        Write-Host "      removing old asset $($a.id)"
        Api "DELETE" "/repos/$Owner/$Repo/releases/assets/$($a.id)" | Out-Null
        Start-Sleep -Seconds 1
    }
}

Write-Host "[4/5] upload nkhub.exe..." -ForegroundColor Cyan
$uploadUri = "$uploadBase/repos/$Owner/$Repo/releases/$($rel.id)/assets?name=nkhub.exe"
$bytes = [System.IO.File]::ReadAllBytes($Exe)
Invoke-RestMethod -Method Post -Uri $uploadUri -Headers $headers -Body $bytes `
    -ContentType "application/octet-stream" -TimeoutSec 600 | Out-Null
Write-Host "      uploaded"

$exeUrl = "https://github.com/$Owner/$Repo/releases/download/$tag/nkhub.exe"
$latest = [ordered]@{
    version     = $Version
    notes       = $Notes
    url         = $exeUrl
    sha256      = $fileHash
    size        = $size
    publishedAt = (Get-Date -Format "yyyy-MM-dd")
}
$items = [ordered]@{ version = (Get-Date -Format "yyyy-MM-dd"); items = @{} }

function PutFile([string]$repoPath, [string]$text, [string]$msg) {
    $b64 = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($text))
    $existing = TryApi "GET" "/repos/$Owner/$Repo/contents/$repoPath`?ref=$gitBranch"
    $body = @{ message = $msg; content = $b64; branch = $gitBranch }
    if ($existing -and $existing.sha) { $body["sha"] = $existing.sha }
    Api "PUT" "/repos/$Owner/$Repo/contents/$repoPath" $body | Out-Null
    Write-Host "      wrote $repoPath"
}

Write-Host "[5/5] write docs/*.json..." -ForegroundColor Cyan
PutFile "docs/latest.json" (($latest | ConvertTo-Json -Depth 5)) "chore: release $tag manifest"
if (-not (TryApi "GET" "/repos/$Owner/$Repo/contents/docs/items.json")) {
    PutFile "docs/items.json" (($items | ConvertTo-Json -Depth 5)) "chore: init items.json"
}

$updateBase = "https://raw.githubusercontent.com/$Owner/$Repo/$gitBranch/docs"
Write-Host ""
Write-Host "DONE (api mode)" -ForegroundColor Green
Write-Host "  release : https://github.com/$Owner/$Repo/releases/tag/$tag"
Write-Host "  updateBase : $updateBase"
UpdateApp $updateBase
