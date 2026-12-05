// 用网站原引擎算出「标准答案」：多组输入 × 30 个关键格 → tools\engine-check\web.json
import { readFileSync, writeFileSync } from 'node:fs';
import { join, dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, '..', '..');
const SRC = join(ROOT, 'build', '_damage_src');
const OUT = join(HERE, 'web.json');

function makeCtx() {
  const c = vm.createContext({
    console: { log() {}, warn() {}, error() {} },
    window: { GameData: {} },
    document: { getElementById: () => null, querySelector: () => null, querySelectorAll: () => [], addEventListener() {} },
    localStorage: { getItem: () => null, setItem() {} },
    navigator: {}, location: {}
  });
  for (const f of ['game-data.js', 'boss-data.js', 'pet-data.js', 'formulas.js', 'engine.js',
                   'js_data_spirit-stats.js', 'js_data_class-skills.js']) {
    try { vm.runInContext(readFileSync(join(SRC, f), 'utf8'), c, { filename: f }); } catch (e) {}
  }
  return c;
}

const CELLS = ['0_C3','0_C4','0_C5','0_C6','0_C12','0_C13','0_C16','0_C17',
  '0_C65','0_C67','0_C71','0_C73','0_C75','0_B67','0_J90','0_J92',
  '0_B69','0_B71','0_B73','0_B75','0_B77','0_B79','0_B81'];

// 场景：覆盖 默认 / 装备攻击 / 护甲与穿透 / 宝石 / 精灵 / BOSS 技能
const SCENARIOS = [
  { name: 'default', inputs: {} },
  { name: 'atk', inputs: { '0_H65': 300, '0_K65': 20, '0_I65': 150, '0_J65': 100, '0_H51': 10, '0_I51': 10, '0_J51': 10 } },
  { name: 'def-pen', inputs: { '0_C51': 100, '0_C52': 100, '0_C53': 100, '0_C54': 100, '0_C55': 100, '0_C56': 100,
                               '0_E2': '穿透8', '0_K4': '盾墙1' } },
  { name: 'gem', inputs: { '0_E6': '穿刺30', '0_G8': '骑士主', '0_F76': 1.2 } },
  { name: 'boss', inputs: { '0_E2': '穿透8', '0_F2': '尼奥尔德', '0_G2': '尼奥尔德_旋风斩2' } }
];

const out = { cells: CELLS, scenarios: [] };
for (const sc of SCENARIOS) {
  const ctx = makeCtx();                                  // 每个场景全新引擎，杜绝残留
  vm.runInContext('globalThis.__seed = function (o) { for (var k in o) reg.set(k, o[k]); };', ctx);
  const seedFn = vm.runInContext('__seed', ctx);
  seedFn(Object.assign({}, vm.runInContext('INITIAL_VALUES', ctx), sc.inputs));
  vm.runInContext('evaluateAllFull(reg)', ctx);
  const vals = {};
  for (const c of CELLS) {
    let v = null;
    try { v = vm.runInContext('reg.get(' + JSON.stringify(c) + ')', ctx); } catch (e) { v = null; }
    vals[c] = (typeof v === 'number' && isFinite(v)) ? Math.round(v * 1e6) / 1e6 : v;
  }
  out.scenarios.push({ name: sc.name, inputs: sc.inputs, values: vals });
}
writeFileSync(OUT, JSON.stringify(out, null, 1), 'utf8');
console.log('网站基准已生成 ->', OUT, '场景', out.scenarios.length, '格子', CELLS.length);
