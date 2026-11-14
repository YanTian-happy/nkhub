# 源码解锁：把 src 下的 .dpapi 解密还原为明文，并校验 SHA256
# 用法：powershell -ExecutionPolicy Bypass -File tools\unlock-source.ps1 [-Root F:\奶块中枢] [-Force]
#   无 .dpapi 时静默跳过，可安全地放进构建脚本开头
param([string]$Root = 'F:\奶块中枢', [switch]$Force)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

$src = Join-Path $Root 'src'
$entropy = [Text.Encoding]::UTF8.GetBytes('NkHub.source.lock.v1')
$blobs = Get-ChildItem -LiteralPath $src -Filter '*.cs.dpapi' -File -ErrorAction SilentlyContinue
if (-not $blobs) { Write-Host "  [unlock] 无需解锁（没有 .dpapi）"; return }

foreach ($b in $blobs) {
    $plain = $b.FullName.Substring(0, $b.FullName.Length - 6)   # 去掉 .dpapi
    if ((Test-Path -LiteralPath $plain) -and -not $Force) {
        Write-Host ("  [keep] {0} 已存在明文，跳过" -f (Split-Path $plain -Leaf))
        continue
    }
    try {
        $bytes = [System.Security.Cryptography.ProtectedData]::Unprotect(
            [IO.File]::ReadAllBytes($b.FullName), $entropy,
            [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    } catch {
        Write-Host ("  [fail] {0} 解密失败：不是同一 Windows 账户，或密文损坏" -f $b.Name) -ForegroundColor Red
        exit 1
    }
    [IO.File]::WriteAllBytes($plain, $bytes)

    $hashFile = "$plain.sha256"
    if (Test-Path -LiteralPath $hashFile) {
        $want = ([IO.File]::ReadAllText($hashFile)).Trim().ToLowerInvariant()
        $sha = [System.Security.Cryptography.SHA256]::Create()
        $got = ([BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant()
        $sha.Dispose()
        if ($want -ne $got) {
            Write-Host ("  [fail] {0} SHA256 不匹配，已中止" -f (Split-Path $plain -Leaf)) -ForegroundColor Red
            [IO.File]::Delete($plain)
            exit 1
        }
    }
    Remove-Item -LiteralPath $b.FullName -Force
    Remove-Item -LiteralPath $hashFile -Force -ErrorAction SilentlyContinue
    Write-Host ("  [unlock] {0}  {1:N0} 字节，SHA256 校验通过" -f (Split-Path $plain -Leaf), $bytes.Length)
}
