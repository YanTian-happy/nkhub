# 把 build\data 打包成单个 zip，供 csc 嵌入到 exe 里。
#
# 只打包「程序静态资源」：物品图标 + 元数据 json。
# 绝不打包任何用户数据（users\、users.json、accounts.json、chests.json、captured.json、
# feedback.json、gem_calc.json、gem_inlay_state.json）——
# 这些必须留在 %APPDATA%，否则会随 exe 分发给别人，且每次启动把旧用户数据还原出来。
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root  = Split-Path -Parent $PSScriptRoot
$data  = Join-Path $root "build\data"
$tmp   = Join-Path $env:TEMP ("nkhub_pack_" + [Guid]::NewGuid().ToString("N"))
$stage = Join-Path $tmp "data"
$zip   = Join-Path $root "build\_data.zip"

if (-not (Test-Path $data)) { Write-Host "[!] data dir not found"; exit 1 }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

# 允许打包的根级 json（纯静态元数据）
$allowRootJson = @(
    "items_meta.json", "items_manual.json", "items_extra.json", "items_seen.json", "elf_suits.json", "enchant_desc.json", "gem_effects.json",
    "enchant_map.json", "gem_names.json", "gem_effect_names.json", "equip_meta.json", "gem_inlay.json", "enchant_num.json", "enchant_game.json", "databrief_tables.json", "legendary.json", "summon.json",
    "jobbase.json", "catalog_rules.json", "items_zh.json", "world_names.json", "damage_constants.json", "damage_equipment.json", "damage_dungeons.json", "damage_pens.json", "damage_bosses.json", "damage_pets.json", "damage_spirits.json", "damage_skills.json", "damage_lookup.json", "damage_cells.json", "damage_inputs.json", "damage_equip_alias.json", "damage_equip_inject.json", "equip_unobtainable.json", "equip_sets.json", "dungeon_limits.json", "damage_tp_limits.json", "wiki_num.json", "wiki_site.json", "ocr.ps1", "slang.json", "equip_names_memory.json", "damage_formulas.json"
)

$copied = 0
$skipped = 0

# 1) 图标：整个 icons 目录都要；内容完全相同的只存一份，
#    另写 _icon_dedup.json（别名 → 正本文件名），运行时按映射找。
$iconsSrc = Join-Path $data "icons"
$iconCount = 0
$dupCount = 0
if (Test-Path $iconsSrc) {
    $stageIcons = Join-Path $stage "icons"
    New-Item -ItemType Directory -Path $stageIcons -Force | Out-Null
    $byHash = @{}
    $dedup = @{}
    foreach ($f in Get-ChildItem $iconsSrc -File) {
        $hash = (Get-FileHash $f.FullName -Algorithm SHA256).Hash
        if ($byHash.ContainsKey($hash)) {
            $dedup[$f.Name] = $byHash[$hash]
            $dupCount++
        } else {
            $byHash[$hash] = $f.Name
            Copy-Item $f.FullName (Join-Path $stageIcons $f.Name) -Force
            $iconCount++
        }
    }
    if ($dedup.Count -gt 0) {
        $json = ConvertTo-Json $dedup -Compress
        [System.IO.File]::WriteAllText((Join-Path $stage "_icon_dedup.json"), $json,
            (New-Object System.Text.UTF8Encoding $false))
    }
    $copied += $iconCount
    if ($dupCount -gt 0) {
        Write-Host ("  icons dedup: {0} unique / {1} duplicate" -f $iconCount, $dupCount)
    }
}

# 2) 根级静态 json：白名单
foreach ($name in $allowRootJson) {
    $src = Join-Path $data $name
    if (Test-Path $src) {
        Copy-Item $src (Join-Path $stage $name) -Force
        $copied++
    }
}

# 3) 明确统计被排除的项（便于日志核对）
$excluded = @()
foreach ($item in (Get-ChildItem $data -Force)) {
    if ($item.Name -eq "icons") { continue }
    if ($allowRootJson -contains $item.Name) { continue }
    $excluded += $item.Name
}

# 4) 校验：绝不能有用户数据混进包
$forbidden = @("users.json", "accounts.json", "chests.json", "captured.json",
               "feedback.json", "gem_calc.json", "gem_inlay_state.json")
$leaked = @()
foreach ($f in $forbidden) {
    if (Test-Path (Join-Path $stage $f)) { $leaked += $f }
}
if (Test-Path (Join-Path $stage "users")) { $leaked += "users\" }
if ($leaked.Count -gt 0) {
    Write-Host ("[!] 用户数据泄漏进包: " + ($leaked -join ", ") + "，中止")
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    exit 1
}

if ($copied -eq 0) {
    Write-Host "[!] staged data is empty, aborting"
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    exit 1
}

# 5) 打包
if (Test-Path $zip) { Remove-Item $zip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $tmp, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$mb = [math]::Round((Get-Item $zip).Length / 1MB, 2)
Write-Host ("  packed {0} files -> {1} MB" -f $copied, $mb)
if ($excluded.Count -gt 0) {
    Write-Host ("  excluded (user data): " + ($excluded -join ", "))
}

Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
exit 0
