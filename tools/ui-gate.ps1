# 前端自检门禁：Node 事件绑定检查 + Python 静态检查，任一失败则阻止构建
# 注意：不能用 $ErrorActionPreference='Stop'——原生命令（node/python）往 stderr 写东西时
# 会被当成终止错误，导致脚本提前退出、后续检查被静默跳过（这个 BUG 曾让 Python 检查长期不生效）。
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$failed = $false
$ranNode = $false
$ranPy = $false

# 0) 前端源码一致性：ui\src 必须能拼出当前的 ui\index.html（改源码忘了生成会在这里拦下）
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\build-ui.ps1') -Root $root -Check
if ($LASTEXITCODE -ne 0) {
    Write-Host '  [x] ui\src 与 ui\index.html 不一致：跑 tools\build-ui.ps1 重新生成'
    $failed = $true
}

# 1) Node 检查（能测真实事件绑定）
$nodeCandidates = @()
$cmd = Get-Command node -ErrorAction SilentlyContinue
if ($cmd) { $nodeCandidates += $cmd.Source }
$nodeCandidates += @(
  'C:\Program Files\nodejs\node.exe',
  'C:\Program Files (x86)\nodejs\node.exe',
  (Join-Path $env:LOCALAPPDATA 'Programs\nodejs\node.exe')
)
$dshNode = 'C:\Users\Administrator\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\node\bin\node.exe'
if (Test-Path $dshNode) { $nodeCandidates += $dshNode }
$node = $nodeCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

if ($node) {
    $ranNode = $true
    Write-Host "  Node: $node"
    & $node (Join-Path $root 'tools\ui-check.js') 2>&1 | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) {
        Write-Host "  [x] Node 检查失败 (exit $LASTEXITCODE)"
        $failed = $true
    }
} else {
    Write-Host '  Node 未找到，跳过事件绑定检查'
}

# 2) Python 静态检查（必备函数与 id 清单）
# DSH 的 Python 优先级最高；系统里的 python.exe 可能是 Windows Store 的 0 字节别名（执行返回 9009）
$pyCandidates = @(
  'C:\Users\Administrator\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe'
)
$pc = Get-Command python -ErrorAction SilentlyContinue
if ($pc -and $pc.Source -notlike '*WindowsApps*') { $pyCandidates += $pc.Source }
$py = $pyCandidates | Where-Object {
    $_ -and (Test-Path $_) -and ((Get-Item $_).Length -gt 1000)   # 排除 0 字节别名
} | Select-Object -First 1

if ($py) {
    $ranPy = $true
    $env:PYTHONIOENCODING = 'utf-8'
    & $py (Join-Path $root 'tools\ui-lint.py') 2>&1 | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) {
        Write-Host "  [x] Python 静态检查失败 (exit $LASTEXITCODE)"
        $failed = $true
    }
} else {
    Write-Host '  [!] 找不到 Python，跳过静态检查'
}

# 3) 两项检查都必须真的跑过，否则视为门禁失效
if (-not $ranPy) {
    Write-Host '  [!] 静态检查未执行，视为失败（避免门禁静默失效）'
    $failed = $true
}

if ($failed) {
    Write-Host '  UI gate: FAIL'
    exit 1
}
Write-Host '  UI gate: PASS'
exit 0
