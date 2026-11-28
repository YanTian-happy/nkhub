# NkHub .NET 8 双形态发布
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File build\publish.ps1
#   powershell ... -File build\publish.ps1 -SkipGate     # 跳过凭据闸门 / 前端自检（只调构建时用）
#   powershell ... -File build\publish.ps1 -KeepKey      # 复用 src\_BuildKey.cs 的密钥（资源密钥不变）
#   powershell ... -File build\publish.ps1 -Only single  # 只出一种形态：single / folder / both
#   powershell ... -File build\publish.ps1 -WorkRoot D:\build\nkhub   # 中间产物(obj/bin)放别处
#
# 产物（两种形态，都是自包含，用户不用装 .NET 运行时）：
#   dist\nkhub.exe            形态一：单文件版。就一个 exe，双击即用，适合发给玩家
#   dist\portable\nkhub.exe   形态二：目录版。dll 摊在目录里，启动快、可整目录替换、便于排查
#
# 前置步骤和 build\build.bat 完全一致：解锁源码 → 凭据闸门 → 前端自检 → 打包资源
# → AES 加密内嵌资源 → dotnet publish。老的 csc 链没被动过，随时可以回退。

param(
    [string]$Root = (Split-Path $PSScriptRoot -Parent),
    [string]$Configuration = 'Release',
    [ValidateSet('both', 'single', 'folder')]
    [string]$Only = 'both',
    [string]$WorkRoot = '',
    [string]$DotnetRoot = '',
    # 额外 NuGet 源（离线出包：指向一个装满 .nupkg 的本地目录）。
    # 不传就自动找 F:\DSH工作区\nuget-offline（存在就用），都没有则只连 nuget.org。
    [string]$RestoreSource = '',
    [switch]$SkipGate,
    [switch]$KeepKey,
    # 只出 dist\，不回填 build\nkhub.exe（默认回填，好让 tools\publish.ps1 直接发版）
    [switch]$NoReleaseCopy
)

$ErrorActionPreference = 'Stop'
chcp 65001 | Out-Null

$Root = (Resolve-Path -LiteralPath $Root).Path
if (-not $WorkRoot) { $WorkRoot = Join-Path $Root '.build' }
$WorkRoot = [IO.Path]::GetFullPath($WorkRoot)
$proj = Join-Path $Root 'NkHub.csproj'
$dist = Join-Path $Root 'dist'
$py = 'F:\DSH工作区\Python\python\python.exe'
if (-not (Test-Path -LiteralPath $py)) { $py = 'python' }

function Step([string]$msg) { Write-Host "  $msg" -ForegroundColor Cyan }
function Fail([string]$msg) { Write-Host ""; Write-Host "[!] $msg" -ForegroundColor Red; exit 1 }
function Test-Writable([string]$dir) {
    try {
        New-Item -ItemType Directory -Force -Path $dir -ErrorAction Stop | Out-Null
        $p = Join-Path $dir ('.w' + [guid]::NewGuid().ToString('N') + '.tmp')
        [IO.File]::WriteAllText($p, 'x')
        Remove-Item -LiteralPath $p -Force
        return $true
    } catch { return $false }
}
function Test-Readable([string]$dir) {
    try { Get-ChildItem -LiteralPath $dir -ErrorAction Stop | Out-Null; return $true } catch { return $false }
}

# ---------- 0. 准备可写的构建环境 ----------
# 受限账户 / 沙盒下这几个位置经常「探测可写、真写就 Access denied」，
# 所以统一固定到 WorkRoot，普通环境同样能用（只是中间产物不落在仓库里）。
$null = New-Item -ItemType Directory -Force -Path $WorkRoot

# TMP/TEMP：MSBuild 要在 %TEMP%\MSBuildTemp 建目录，写不进去直接 MSB1025
$env:TMP = Join-Path $WorkRoot 'tmp'
$env:TEMP = $env:TMP
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null
Step "TEMP=$($env:TEMP)"

# DOTNET_CLI_HOME：dotnet 首次运行会往这里写 toolpath.sentinel，写不进去整个 publish 报废。
# 优先用工作区里那份（本机已知可写），没有再退回 WorkRoot。
$cliHome = ''
foreach ($c in @($env:DOTNET_CLI_HOME, 'F:\DSH工作区\dotnet8-home', (Join-Path $WorkRoot 'dotnetcli'))) {
    if (-not $c) { continue }
    try {
        New-Item -ItemType Directory -Force -Path $c -ErrorAction Stop | Out-Null
        $probe = Join-Path $c ('.w' + [guid]::NewGuid().ToString('N') + '.tmp')
        [IO.File]::WriteAllText($probe, 'x')
        Remove-Item -LiteralPath $probe -Force
        $cliHome = $c; break
    } catch { }
}
if (-not $cliHome) { Fail "找不到可写的 DOTNET_CLI_HOME（试过 `$env:DOTNET_CLI_HOME、F:\DSH工作区\dotnet8-home、$WorkRoot\dotnetcli）" }
$env:DOTNET_CLI_HOME = $cliHome
New-Item -ItemType Directory -Force -Path (Join-Path $cliHome '.dotnet') | Out-Null
Step "DOTNET_CLI_HOME=$cliHome"
if (-not (Test-Readable (Join-Path $env:APPDATA 'NuGet'))) {
    $env:APPDATA = Join-Path $WorkRoot 'appdata'
    $env:LOCALAPPDATA = Join-Path $WorkRoot 'localappdata'
    Step "APPDATA\NuGet 不可读 → APPDATA=$($env:APPDATA)"
}
# NuGet 包缓存：优先用本机已有的那份，别每次出包都去联网还原。
# 受限网络 / 离线时 dotnet restore 会 NU1301（拉不到 nuget.org 服务索引），
# 而这几个包（WebView2 / ProtectedData）早就缓存在本机了，直接用就行。
$pkgCandidates = @()
if ($env:NUGET_PACKAGES) { $pkgCandidates += $env:NUGET_PACKAGES }
$pkgCandidates += 'F:\DSH工作区\dotnet8-home\nuget'
$pkgCandidates += 'F:\DSH工作区\dotnet8\nuget'
$pkgDir = $null
foreach ($p in $pkgCandidates) {
    if ($p -and (Test-Path -LiteralPath (Join-Path $p 'microsoft.web.webview2'))) { $pkgDir = $p; break }
}
if (-not $pkgDir) {
    $pkgDir = Join-Path $WorkRoot 'nuget'
    Step "本机没有现成的 NuGet 包缓存 → NUGET_PACKAGES=$pkgDir（首次出包需要能连 nuget.org）"
} else {
    Step "NuGet 包缓存：$pkgDir"
}
$env:NUGET_PACKAGES = $pkgDir

# 自包含发布要 3 个 runtime pack（NETCore / WindowsDesktop / AspNetCore 的 .Runtime.win-x64）
# 外加 Microsoft.NET.ILLink.Tasks，这些不在本机 SDK 的 packs\ 里，得从 NuGet 拿。
# 网络受限时用本地 .nupkg 目录当额外源，顺序是「先本地、再 nuget.org」。
if (-not $RestoreSource -and (Test-Path -LiteralPath 'F:\DSH工作区\nuget-offline')) {
    $RestoreSource = 'F:\DSH工作区\nuget-offline'
}
$restoreSources = ''
if ($RestoreSource) {
    if (-not (Test-Path -LiteralPath $RestoreSource)) { Fail "离线 NuGet 源不存在：$RestoreSource" }
    # 用 RestoreAdditionalProjectSources（追加到 NuGet.config 的源后面），
    # 不要用 RestoreSources：它要写成 "a;b" 的形式，分号会被参数解析切碎（MSB1006）。
    $restoreSources = (Resolve-Path -LiteralPath $RestoreSource).Path
    Step "离线 NuGet 源：$restoreSources（nuget.org 仍然保留在后备）"
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

# 中间产物一律放 WorkRoot：不让 obj\ 进仓库目录。
# 原因：受限账户 / 沙盒下「探测可写」经常骗人（探测能写、NuGet 真写就 Access denied），
# 与其赌，不如固定放 WorkRoot，仓库目录里一个临时文件都不留。
$o = Join-Path $WorkRoot 'obj'
$midProps = @(
    "-p:BaseIntermediateOutputPath=$o\",
    "-p:MSBuildProjectExtensionsPath=$o\",
    "-p:BaseOutputPath=$(Join-Path $WorkRoot 'bin')\"
)
Step "中间产物：$o"

# ---------- 1. 找 dotnet 8 SDK ----------
# 注意：解压式 SDK 的 dotnet.exe 在根目录（dotnet8\dotnet.exe），
# 不是 sdk\（sdk\ 里是 8.0.404 这类版本号目录）。两个都试，避免又踩一次。
function Test-Dotnet8([string]$exe) {
    if (-not $exe -or -not (Test-Path -LiteralPath $exe)) { return $false }
    try { return [bool](& $exe --list-sdks 2>$null | Where-Object { $_ -match '^8\.' }) } catch { return $false }
}

$candidates = @()
if ($DotnetRoot) { $candidates += (Join-Path $DotnetRoot 'dotnet.exe') }
if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT 'dotnet.exe') }
$candidates += 'F:\DSH工作区\dotnet8\dotnet.exe'
$candidates += (Join-Path $Root '..\dotnet8\dotnet.exe')
$candidates += 'F:\DSH工作区\dotnet8\sdk\dotnet.exe'
$candidates += (Join-Path $Root '..\dotnet8\sdk\dotnet.exe')

$dotnet = $null
foreach ($c in $candidates) {
    if (Test-Dotnet8 $c) { $dotnet = (Resolve-Path -LiteralPath $c).Path; break }
}
# 最后才看 PATH 上的 dotnet（本机 Program Files 里只有 5.0，必须验版本）
if (-not $dotnet) {
    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($cmd -and (Test-Dotnet8 $cmd.Source)) { $dotnet = $cmd.Source }
}
if (-not $dotnet) {
    Fail @"
没找到带 8.x SDK 的 dotnet.exe。
试过：$($candidates -join '  ')
装法：解压 SDK 到 F:\DSH工作区\dotnet8\（dotnet.exe 在根目录），或给本脚本 -DotnetRoot <目录>。
"@
}
# 解压式 SDK 不走注册表，apphost/dotnet 子进程要靠 DOTNET_ROOT 找运行时
$dotnetRootDir = Split-Path $dotnet -Parent
$env:DOTNET_ROOT = $dotnetRootDir
$env:PATH = "$dotnetRootDir;$env:PATH"

$sdkLine = & $dotnet --list-sdks | Where-Object { $_ -match '^8\.' } | Select-Object -First 1
if (-not $sdkLine) { Fail "这个 dotnet 里没有 8.x SDK：`n$(& $dotnet --list-sdks)" }
Write-Host "[0/7] dotnet: $dotnet" -ForegroundColor Green
Write-Host "      SDK   : $sdkLine"

if (-not (Test-Path -LiteralPath $proj)) { Fail "缺少工程文件 $proj" }

# 版本号以源码为唯一事实来源，注入到 exe 的文件版本里
$verLine = Get-ChildItem -LiteralPath (Join-Path $Root 'src') -Filter '*.cs' |
           ForEach-Object { Select-String -LiteralPath $_.FullName -Pattern 'public const string Version\s*=\s*"([^"]+)"' } |
           Select-Object -First 1
if (-not $verLine) { Fail "没能从 src\*.cs 里读到 Version 常量" }
$ver = $verLine.Matches[0].Groups[1].Value
$fileVer = "$ver.0"

# ---------- 2. 解锁源码 ----------
Write-Host "[1/7] 解锁源码（没锁就跳过）..." -ForegroundColor Green
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'tools\unlock-source.ps1') -Root $Root
if ($LASTEXITCODE -ne 0) { Fail "源码解锁失败（可能是别的 Windows 账户锁的）" }

# ---------- 3. 凭据闸门 ----------
if ($SkipGate) {
    Write-Host "[2/7] 凭据闸门：跳过（-SkipGate）" -ForegroundColor Yellow
} else {
    Write-Host "[2/7] 凭据闸门（拦真实账号密码）..." -ForegroundColor Green
    & $py (Join-Path $Root 'tools\guard-credentials.py') --worktree
    if ($LASTEXITCODE -ne 0) { Fail "凭据闸门拦下了账号密码，未出包" }
}

# ---------- 3.5 模块边界守卫（抓包域拆分后：越界调用直接拦下） ----------
$env:PYTHONIOENCODING = "utf-8"
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
Write-Host "[2.5/7] 模块边界守卫（抓包域）..." -ForegroundColor Green
& $py (Join-Path $Root 'tools\module-guard.py') --src (Join-Path $Root 'src')
if ($LASTEXITCODE -ne 0) { Fail "模块边界被越界调用（见上方 [越界]/[重复]），未出包" }

# ---------- 4. 前端自检 ----------
if ($SkipGate) {
    Write-Host "[3/7] 前端自检：跳过（-SkipGate）" -ForegroundColor Yellow
} else {
    Write-Host "[3/7] 前端自检..." -ForegroundColor Green
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'tools\ui-gate.ps1')
    if ($LASTEXITCODE -ne 0) { Fail "前端自检失败，未出包" }
}

# ---------- 5. 打包 + 加密内嵌资源 ----------
Write-Host "[4/7] 打包数据资源（data.zip）..." -ForegroundColor Green
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'tools\pack-data.ps1')
if ($LASTEXITCODE -ne 0) { Fail "pack-data.ps1 失败" }

Write-Host "[5/7] AES 加密内嵌资源（index.html / data.zip / bg.jpg）..." -ForegroundColor Green
$encArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $Root 'tools\encrypt-resources.ps1'), '-Root', $Root)
if ($KeepKey) { $encArgs += '-KeepKey' }
& powershell @encArgs
if ($LASTEXITCODE -ne 0) { Fail "encrypt-resources.ps1 失败" }

# ---------- 6. 发布两种形态 ----------
function Invoke-Publish([string]$outDir, [string[]]$extra) {
    $a = @(
        'publish', $proj,
        '-c', $Configuration,
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-o', $outDir,
        '-nologo', '-v', 'minimal',
        "-p:Version=$ver",
        "-p:FileVersion=$fileVer",
        "-p:AssemblyVersion=$fileVer",
        "-p:InformationalVersion=$ver",
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-p:PublishTrimmed=false',
        # 包都在本地缓存里时不让一次网络抖动把整个出包流程打断
        '-p:RestoreIgnoreFailedSources=true'
    )
    $a += $midProps
    if ($restoreSources) { $a += "-p:RestoreAdditionalProjectSources=$restoreSources" }
    $a += $extra
    & $dotnet @a
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败：$outDir" }
}

$pub = Join-Path $WorkRoot 'publish'
if (Test-Path -LiteralPath $pub) { Remove-Item -LiteralPath $pub -Recurse -Force }
New-Item -ItemType Directory -Force -Path $pub | Out-Null

if (Test-Path -LiteralPath $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
New-Item -ItemType Directory -Force -Path $dist | Out-Null

$built = @()

if ($Only -eq 'both' -or $Only -eq 'single') {
    Write-Host "[6/7] 发布形态一：单文件自包含..." -ForegroundColor Green
    $tmp = Join-Path $pub '_single'
    Invoke-Publish $tmp @(
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true'
    )
    $exe = Join-Path $tmp 'nkhub.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "单文件发布没产出 nkhub.exe" }
    Copy-Item -LiteralPath $exe -Destination (Join-Path $dist 'nkhub.exe') -Force
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    $built += (Join-Path $dist 'nkhub.exe')
}

if ($Only -eq 'both' -or $Only -eq 'folder') {
    Write-Host "[7/7] 发布形态二：目录自包含..." -ForegroundColor Green
    $out = Join-Path $pub 'portable'
    Invoke-Publish $out @('-p:PublishSingleFile=false')
    $exe = Join-Path $out 'nkhub.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "目录版发布没产出 nkhub.exe" }
    Copy-Item -LiteralPath $out -Destination (Join-Path $dist 'portable') -Recurse -Force
    $built += (Join-Path $dist 'portable\nkhub.exe')
}

# ---------- 7. 报告 ----------
Write-Host ""
Write-Host "BUILD OK  v$ver" -ForegroundColor Green
foreach ($f in $built) {
    $item = Get-Item -LiteralPath $f
    $dir = Split-Path $f -Parent
    $dirBytes = (Get-ChildItem -LiteralPath $dir -Recurse -File | Measure-Object -Property Length -Sum).Sum
    $sha = (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.Substring(0, 16)
    "{0,-26} exe {1,12:N0} 字节   目录 {2,12:N0} 字节   SHA256 {3}..." -f `
        $f.Substring($Root.Length + 1), $item.Length, $dirBytes, $sha | Write-Host
}

# ---------- 8. 回填 build\nkhub.exe（发版脚本只认这个路径）----------
# tools\publish.ps1 的默认 -Exe 是 build\nkhub.exe，两条构建链共用同一个发版出口，
# 所以 dotnet 链也把单文件版放到那里。目录版留在 dist\portable\，给排查用。
if ($NoReleaseCopy) {
    Write-Host "回到 build\nkhub.exe：跳过（-NoReleaseCopy）" -ForegroundColor Yellow
} else {
    $release = Join-Path $Root 'build\nkhub.exe'
    $running = @(Get-Process nkhub -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        Fail ("nkhub.exe 正在运行（PID " + (($running | ForEach-Object { $_.Id }) -join ',') +
              "），先右键托盘退出再出包。覆盖正在运行的 exe 会写坏文件。")
    }
    $single = Join-Path $dist 'nkhub.exe'
    if (-not (Test-Path -LiteralPath $single)) { Fail "dist\nkhub.exe 不存在，没法回填 build\nkhub.exe" }
    $oldLen = if (Test-Path -LiteralPath $release) { (Get-Item -LiteralPath $release).Length } else { 0 }
    New-Item -ItemType Directory -Force -Path (Split-Path $release -Parent) | Out-Null
    Copy-Item -LiteralPath $single -Destination $release -Force
    $newLen = (Get-Item -LiteralPath $release).Length
    Write-Host ("回填 build\nkhub.exe：{0:N0} → {1:N0} 字节" -f $oldLen, $newLen) -ForegroundColor Green
    # v0.23.00：图标去重后 net8 单文件约 98.6MB；csc 旧链约 63.9MB，闸门下调到 80MB
    if ($newLen -lt 83886080) {
        Fail ("build\nkhub.exe 只有 {0:N0} 字节（<80MB），看起来不是 net8 自包含包" -f $newLen)
    }
    Write-Host "下一步发版：powershell -NoProfile -ExecutionPolicy Bypass -File tools\publish.ps1 -Git -Notes `"v$ver`"" -ForegroundColor Green
}
Write-Host ""
