#!/usr/bin/env node
// 把「奶块计算器」(v.naikuai.online, 作者：空调房里晒太阳) 的数据抽成 NkHub 自己的 JSON。
//
// 产出（默认 build\data\，会被 pack-data.ps1 打进 exe；也可放 modules\data\ 覆盖）：
//   damage_constants.json   公式常量
//   damage_equipment.json   装备（基础 206 件 + 进阶 35 件）
//   damage_dungeons.json    世界 → 副本 → BOSS/精英/普通怪 + 档位
//   damage_pens.json        破甲表
//   damage_bosses.json      BOSS 技能名、穿透档、攻击/防御/技能易伤
//   damage_pets.json        宠物图鉴 + 收藏/祝福加成
//   damage_spirits.json     精灵技能注册表 + 等级成长曲线 + 心情
//   damage_skills.json      全职业技能（倍率/攻击类型/宝石乘区）+ 附魔法强
//   damage_lookup.json      原始 Excel 查表，留给后续完整公式引擎
//
// 用法：node tools\import-damage-data.mjs [--out build\data] [--src https://v.naikuai.online/]
// 只在导入数据时联网；程序运行时不联网。
import { readFileSync, writeFileSync, mkdirSync, existsSync } from 'node:fs';
import { join, dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, '..');
const argv = process.argv.slice(2);
const arg = (k, d) => { const i = argv.indexOf('--' + k); return i >= 0 && argv[i + 1] ? argv[i + 1] : d; };
const SRC = arg('src', 'https://v.naikuai.online/');
const OUT = resolve(ROOT, arg('out', 'build\\data'));
const FILES = [
  'game-data.js', 'boss-data.js', 'pet-data.js', 'formulas.js', 'js/data/boss-stats.js',
  'js/data/spirit-stats.js', 'js/data/class-skills.js', 'js/data/astrologer-data.js', 'js/data/astrologer-skills.js'
];

const cacheDir = join(ROOT, 'build', '_damage_src');
mkdirSync(cacheDir, { recursive: true });

async function grab(rel) {
  const local = join(cacheDir, rel.replace(/\//g, '_'));
  if (existsSync(local)) return readFileSync(local, 'utf8');
  const r = await fetch(SRC + rel);
  if (!r.ok) throw new Error(rel + ' → HTTP ' + r.status);
  const t = await r.text();
  writeFileSync(local, t);
  return t;
}

console.log('[1/3] 取源文件…');
const code = {};
for (const f of FILES) { code[f] = await grab(f); console.log('   ', f, (code[f].length / 1024).toFixed(1) + ' KB'); }

console.log('[2/3] 在沙箱里求值…');
const ctx = vm.createContext({
  console: { log() {}, warn() {}, error() {} },
  window: { GameData: {} },
  document: {}, navigator: { userAgent: 'node' },
  localStorage: { getItem: () => null, setItem() {}, removeItem() {} },
  location: { href: '' }, setTimeout, clearTimeout, fetch: () => Promise.resolve({})
});
for (const f of ['game-data.js', 'boss-data.js', 'pet-data.js', 'formulas.js']) {
  vm.runInContext(code[f], ctx, { filename: f });
}
const pick = (expr) => vm.runInContext('typeof ' + expr + ' !== "undefined" ? ' + expr + ' : null', ctx);

// 领域数据脚本（IIFE，往 window.GameData 上挂）
for (const f of FILES) {
  if (!f.startsWith('js/')) continue;
  try { vm.runInContext(code[f], ctx, { filename: f }); }
  catch (e) { console.log('   [跳过] ' + f + '：' + e.message); }
}
const GD = vm.runInContext('window.GameData || {}', ctx);

const constants = {};
for (const m of code['formulas.js'].matchAll(/^const\s+([A-Z][A-Z0-9_]*)\s*=\s*(-?\d+(?:\.\d+)?)\s*;/gm)) {
  constants[m[1]] = Number(m[2]);
}

const bs = code['js/data/boss-stats.js'];
const obj = (name) => {
  const m = bs.match(new RegExp('var\\s+' + name + '\\s*=\\s*(\\{[\\s\\S]*?\\});'));
  return m ? JSON.parse(m[1]) : {};
};

const data = {
  'damage_constants.json': { source: SRC, importedAt: new Date().toISOString().slice(0, 10), constants },
  'damage_equipment.json': { source: SRC, equipment: pick('EQUIPMENT'), bySlot: pick('EQUIP_BY_SLOT'), tierLevels: pick('TIER_VISIBLE_LEVELS'), advanced: GD.equipment || null },
  'damage_dungeons.json': { source: SRC, dungeons: pick('DUNGEON_DATA'), mobTypeLabel: pick('MOB_TYPE_LABEL') },
  'damage_pens.json': { source: SRC, pens: pick('PEN_TABLE') },
  'damage_bosses.json': {
    source: SRC,
    skills: pick('BOSS_SKILLS'), levels: pick('BOSS_LEVELS'),
    attack: obj('atk'), defense: obj('def'), skillDefMul: obj('skDef')
  },
  'damage_pets.json': {
    source: SRC, compendium: pick('PET_COMPENDIUM'), tiers: pick('PET_TIERS'),
    elements: pick('PET_ELEMENTS'), collection: pick('COLLECTION_BONUSES'), blessing: pick('BLESSING_BONUSES')
  },
  'damage_spirits.json': {
    source: SRC, skills: pick('SPIRIT_SKILL_REGISTRY'),
    stats: GD.spirits || null, moods: GD.spiritMoods || null, equips: GD.spiritEquips || null
  },
  'damage_skills.json': {
    source: SRC, classes: GD.skills || null, astrologer: GD.astrologer || null,
    enchantSpell: GD.enchantSpell || null, penetration: GD.penetration || null
  },
  'damage_lookup.json': { source: SRC, initialValues: pick('INITIAL_VALUES'), lookupTables: pick('LOOKUP_TABLES') }
};

// ---- 公式单元格表：cell → 中文说明（来自 formulas.js 的逐行注释），移植引擎时的对照表 ----
const cellMap = { sheet0: {}, sheet1: {}, sheet3: {} };
{
  const lines = code['formulas.js'].split(/\r?\n/);
  let desc = '';
  for (const line of lines) {
    const c = line.match(/^\s*\/\/\s*([A-Z]+\d+)\s*[:：]\s*(.+)$/);
    if (c) { desc = c[2].trim(); continue; }
    const f = line.match(/^F\((\d),"([A-Z]+\d+)"/);
    if (f) {
      const sheet = 'sheet' + f[1];
      if (cellMap[sheet]) cellMap[sheet][f[2]] = desc;
      desc = '';
    }
  }
}
data['damage_cells.json'] = {
  source: SRC,
  note: '逐条公式的中文说明；v0.28.0 起用于把 Excel 公式链移植到 C# 时的对照表',
  count: Object.values(cellMap).reduce((n, m) => n + Object.keys(m).length, 0),
  cells: cellMap
};

console.log('[3/3] 写盘…');
mkdirSync(OUT, { recursive: true });
for (const [name, payload] of Object.entries(data)) {
  const s = JSON.stringify(payload);
  writeFileSync(join(OUT, name), s, 'utf8');
  console.log('   ', name.padEnd(26), (s.length / 1024).toFixed(1).padStart(8) + ' KB');
}
console.log('完成 →', OUT);
