#!/usr/bin/env node
// 伤害引擎「黄金样本」生成器：用原版 engine.js + formulas.js + game-data.js 真实求值，
// 产出 C# 移植版的对照数据。只在开发/校验时跑，不进 exe。
//
// 用法：node tools\damage-golden.mjs [--out tools\golden.json]
import { readFileSync, writeFileSync, existsSync } from 'node:fs';
import { join, dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, '..');
const argv = process.argv.slice(2);
const arg = (k, d) => { const i = argv.indexOf('--' + k); return i >= 0 && argv[i + 1] ? argv[i + 1] : d; };
const OUT = resolve(ROOT, arg('out', 'tools\\golden.json'));

const src = join(ROOT, 'build', '_damage_src');
const read = (f) => readFileSync(join(src, f.replace(/\//g, '_')), 'utf8');

const ctx = vm.createContext({
  console: { log() {}, warn() {}, error() {} },
  window: { GameData: {} },
  document: { getElementById: () => null, querySelector: () => null, querySelectorAll: () => [], addEventListener() {} },
  navigator: { userAgent: 'node' },
  localStorage: { getItem: () => null, setItem() {}, removeItem() {} },
  location: { href: '' }, setTimeout, clearTimeout, fetch: () => Promise.resolve({})
});
for (const f of ['game-data.js', 'boss-data.js', 'pet-data.js', 'formulas.js', 'engine.js',
                 'js/data/spirit-stats.js', 'js/data/class-skills.js', 'js/data/astrologer-data.js',
                 'js/data/astrologer-skills.js']) {
  vm.runInContext(read(f), ctx, { filename: f });
}

const run = (expr) => vm.runInContext(expr, ctx);

// 默认输入来自 INITIAL_VALUES（公式直接读这些格子）
const cases = [
  { name: 'default', inputs: {} },
  // 主手/装备 T 级与属性格（单元格含义来自 formulas.js 的注释）
  { name: 'atk+50', inputs: { '0_H51': 50, '0_I51': 50, '0_J51': 50 } },
  { name: 'def600', inputs: { '0_C51': 100, '0_C52': 100, '0_C53': 100, '0_C54': 100, '0_C55': 100, '0_C56': 100 } },
  { name: 'atk+200', inputs: { '0_H51': 200, '0_I51': 200, '0_J51': 200 } }
];

const CELLS = ['0_C3', '0_C4', '0_C5', '0_C6', '0_C12', '0_C13', '0_C15', '0_C16', '0_C17',
               '0_C65', '0_C67', '0_C71', '0_C73', '0_C75', '0_B67', '0_J90', '0_J92',
               '0_B73', '0_B79', '0_B81'];

const out = { engine: 'v.naikuai.online 奶块计算器 v1.4.0 formulas/engine', cells: CELLS, cases: [] };
for (const c of cases) {
  // 每个 case 重新装载，避免相互污染
  run('reg.clear && reg.clear()');
  for (const [k, v] of Object.entries(c.inputs)) run('reg.set(' + JSON.stringify(k) + ',' + JSON.stringify(v) + ')');
  run('evaluateAllFull(reg)');
  const vals = {};
  for (const cell of CELLS) {
    let v = null;
    try { v = run('reg.get(' + JSON.stringify(cell) + ')'); } catch (e) { v = null; }
    vals[cell] = (typeof v === 'number' && isFinite(v)) ? Math.round(v * 1e6) / 1e6 : v;
  }
  out.cases.push({ name: c.name, inputs: c.inputs, values: vals });
  console.log('[' + c.name + ']', JSON.stringify(vals).slice(0, 260));
}
writeFileSync(OUT, JSON.stringify(out, null, 1), 'utf8');
console.log('写入', OUT);
