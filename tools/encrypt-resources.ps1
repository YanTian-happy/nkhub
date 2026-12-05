# 构建期内嵌资源加密
# 用法：powershell -ExecutionPolicy Bypass -File tools\encrypt-resources.ps1 [-Root F:\奶块中枢] [-KeepKey] [-Plain]
#   -KeepKey  复用 src\_BuildKey.cs 里已有的密钥（默认每次构建换新密钥）
#   -Plain    只生成密钥并把明文拷到 build\_enc（开发排查用）
# 产物：build\_enc\index.html、build\_enc\data.zip、build\_enc\bg.jpg
# 运行时由 src\PackCrypto.cs 解密；格式 'NKP1' + IV(16) + AES-256-CBC(PKCS7)
param(
    [string]$Root = 'F:\奶块中枢',
    [switch]$KeepKey,
    [switch]$Plain
)
$ErrorActionPreference = 'Stop'

$srcDir = Join-Path $Root 'src'
$encDir = Join-Path $Root 'build\_enc'
$seedFile = Join-Path $srcDir '_BuildKey.cs'
New-Item -ItemType Directory -Force -Path $encDir | Out-Null

# ---------- 1. 密钥 ----------
function Get-ExistingSeed {
    if (-not (Test-Path -LiteralPath $seedFile)) { return $null }
    $txt = [IO.File]::ReadAllText($seedFile)
    $ms = [regex]::Matches($txt, '0x([0-9A-Fa-f]{2})')
    if ($ms.Count -lt 16) { return $null }
    $b = New-Object byte[] $ms.Count
    for ($i = 0; $i -lt $ms.Count; $i++) { $b[$i] = [Convert]::ToByte($ms[$i].Groups[1].Value, 16) }
    return $b
}

$seed = $null
if ($KeepKey) { $seed = Get-ExistingSeed }
if ($null -eq $seed) {
    $seed = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($seed)
    $rng.Dispose()
    $hex = ($seed | ForEach-Object { '0x{0:X2}' -f $_ }) -join ', '
    $cs = @"
// 构建期自动生成 · tools\encrypt-resources.ps1 · 请勿手改
namespace NkHub
{
    internal static class BuildKey
    {
        internal static readonly byte[] Seed = new byte[] { $hex };
    }
}
"@
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText($seedFile, ($cs -replace "`r?`n", "`r`n"), $utf8)
    Write-Host "  [key] 生成新密钥 → src\_BuildKey.cs（32 字节）"
} else {
    Write-Host "  [key] 复用 src\_BuildKey.cs 已有密钥"
}

# ---------- 2. 派生密钥（与 PackCrypto.cs 一致）----------
$salt = [Text.Encoding]::ASCII.GetBytes('NkHub.pack.v1')
$buf = New-Object byte[] ($seed.Length + $salt.Length)
[Array]::Copy($seed, 0, $buf, 0, $seed.Length)
[Array]::Copy($salt, 0, $buf, $seed.Length, $salt.Length)
$sha = [System.Security.Cryptography.SHA256]::Create()
$key = $sha.ComputeHash($buf)
$sha.Dispose()

function Protect-File([string]$InFile, [string]$OutFile) {
    $data = [IO.File]::ReadAllBytes($InFile)
    $aes = [System.Security.Cryptography.Aes]::Create()
    $aes.KeySize = 256
    $aes.Mode = [System.Security.Cryptography.CipherMode]::CBC
    $aes.Padding = [System.Security.Cryptography.PaddingMode]::PKCS7
    $aes.Key = $key
    $aes.GenerateIV()
    $enc = $aes.CreateEncryptor()
    $ct = $enc.TransformFinalBlock($data, 0, $data.Length)
    $ms = New-Object IO.MemoryStream
    $magic = [byte[]](0x4E, 0x4B, 0x50, 0x31)
    $ms.Write($magic, 0, 4)
    $ms.Write($aes.IV, 0, 16)
    $ms.Write($ct, 0, $ct.Length)
    [IO.File]::WriteAllBytes($OutFile, $ms.ToArray())
    $enc.Dispose(); $aes.Dispose()
    $plain = $data.Length; $cipher = $ms.Length
    Write-Host ("  [enc] {0}  {1:N0} -> {2:N0} 字节" -f (Split-Path $InFile -Leaf), $plain, $cipher)
}

function Copy-Plain([string]$InFile, [string]$OutFile) {
    Copy-Item -LiteralPath $InFile -Destination $OutFile -Force
    Write-Host ("  [raw] {0}  {1:N0} 字节" -f (Split-Path $InFile -Leaf), (Get-Item $OutFile).Length)
}

$jobs = @(
    @{ In = (Join-Path $Root 'build\_data.zip');      Out = (Join-Path $encDir 'data.zip')   },
    @{ In = (Join-Path $Root 'src\app_bg.jpg');       Out = (Join-Path $encDir 'bg.jpg')     }
)
foreach ($j in $jobs) {
    if (-not (Test-Path -LiteralPath $j.In)) {
        Write-Host ("  [skip] 缺文件 {0}" -f $j.In) -ForegroundColor Yellow
        continue
    }
    if ($Plain) { Copy-Plain $j.In $j.Out } else { Protect-File $j.In $j.Out }
}

Write-Host "  [ok] 资源就绪：$encDir"
