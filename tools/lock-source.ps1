# 源码锁存：用 DPAPI（当前 Windows 账户）把 src 下的 .cs 加密成 .dpapi 并删除明文
# 用法：powershell -ExecutionPolicy Bypass -File tools\lock-source.ps1 [-Root F:\奶块中枢]
# 依赖：同一 Windows 账户才能解锁；换机器/换用户将无法解密（这是设计，不是缺陷）
param([string]$Root = 'F:\奶块中枢')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

$src = Join-Path $Root 'src'
# 只锁真正的源码；_BuildKey.cs 是构建产物，不入锁
# 源码拆成多个文件后改为自动收集；_BuildKey.cs 是构建产物，不入锁
$targets = Get-ChildItem -LiteralPath $src -Filter '*.cs' -File | Where-Object { $_.Name -ne '_BuildKey.cs' } | ForEach-Object { $_.Name }
$entropy = [Text.Encoding]::UTF8.GetBytes('NkHub.source.lock.v1')

foreach ($name in $targets) {
    $plain = Join-Path $src $name
    $blob = "$plain.dpapi"
    $hashFile = "$plain.sha256"
    if (-not (Test-Path -LiteralPath $plain)) {
        if (Test-Path -LiteralPath $blob) { Write-Host "  [skip] $name 已锁定" }
        else { Write-Host "  [warn] $name 不存在" -ForegroundColor Yellow }
        continue
    }
    $bytes = [IO.File]::ReadAllBytes($plain)
    $prot = [System.Security.Cryptography.ProtectedData]::Protect(
        $bytes, $entropy, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $hex = ([BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant()
    $sha.Dispose()
    [IO.File]::WriteAllBytes($blob, $prot)
    [IO.File]::WriteAllText($hashFile, $hex, (New-Object System.Text.UTF8Encoding($false)))
    Remove-Item -LiteralPath $plain -Force
    Write-Host ("  [lock] {0}  {1:N0} 字节 -> {2:N0} 字节密文" -f $name, $bytes.Length, $prot.Length)
}
Write-Host "  完成。解锁：tools\unlock-source.ps1（构建脚本会自动调用）"
