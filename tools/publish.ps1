# 奶块中枢 - publish to GitHub
#
# Two modes:
#
#   A) GIT MODE (default now, NO TOKEN NEEDED)
#      把 build\nkhub.exe 拷到 docs\nkhub.exe，重写 docs\latest.json，
#      然后 git commit + push。`git push` 就等于发版。
#      docs/latest.json 里的 url 指向 raw.githubusercontent.com 直链。
#
#        powershell -File tools\publish.ps1 -Git -SetApp http://127.0.0.1:18800
#
#   B) API MODE (needs a token; creates a real GitHub Release asset)
#        powershell -File tools\publish.ps1 -Token ghp_xxx -SetApp http://127.0.0.1:18800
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
    Copy-Item (Join-Path $root "docs\nkhub.exe") $mdocs -Force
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

        Write-Host "[1/4] copy exe into docs..." -ForegroundColor Cyan
        $docs = Join-Path $root "docs"
        New-Item -ItemType Directory -Force -Path $docs | Out-Null
        # 读成字节再写：程序运行时 exe 被占用，Copy-Item 可能失败
        $bytes = [System.IO.File]::ReadAllBytes($Exe)
        [System.IO.File]::WriteAllBytes((Join-Path $docs "nkhub.exe"), $bytes)
        $sha = (Get-FileHash (Join-Path $docs "nkhub.exe") -Algorithm SHA256).Hash.ToLower()
        Write-Host "      $($bytes.Length) bytes, sha256 $sha" -ForegroundColor DarkGray

        Write-Host "[2/4] write latest.json (raw url)..." -ForegroundColor Cyan
        $rawBase = "https://raw.githubusercontent.com/$Owner/$Repo/$Branch/docs"
        $latest = [ordered]@{
            version     = $Version
            notes       = $Notes
            url         = "$rawBase/nkhub.exe"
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
