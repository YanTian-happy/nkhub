// 前端冒烟测试：抽出 index.html 的 <script>，在模拟 DOM 里跑一遍并触发按钮
// 用法: node tools/ui-check.js
const fs = require('fs');
const path = require('path');

const htmlPath = path.join(__dirname, '..', 'ui', 'index.html');
const html = fs.readFileSync(htmlPath, 'utf8');
const m = html.match(/<script>([\s\S]*?)<\/script>/);
if (!m) { console.error('未找到 <script> 块'); process.exit(1); }
const src = m[1];

// ---- 语法检查 ----
try { new Function(src); console.log('[语法] OK'); }
catch (e) { console.error('[语法] FAIL: ' + e.message); process.exit(1); }

// ---- 模拟 DOM ----
const els = new Map();
function makeEl(sel) {
  return {
    _sel: sel, textContent: '', innerHTML: '',
    value: sel.includes('capPort') ? '4001'
         : sel.includes('capIp') ? '118.196.12.190'
         : sel.includes('thr') ? '4' : '',
    className: '', checked: false, style: {}, dataset: {},
    onclick: null, onchange: null,
    classList: { add(){}, remove(){}, toggle(){}, contains(){ return false; } },
    addEventListener(ev, fn) { this['on' + ev] = fn; },
    removeEventListener() {},
    querySelector() { return null; },
    querySelectorAll() { return []; },
    appendChild() {}, remove() {},
    click() { if (this.onclick) this.onclick({ stopPropagation(){} }); },
    focus() {}, blur() {},
  };
}
function q(sel) { if (!els.has(sel)) els.set(sel, makeEl(sel)); return els.get(sel); }

global.document = {
  querySelector: q, querySelectorAll: () => [], getElementById: (id) => null,
  createElement: () => makeEl('x'), head: makeEl('head'), body: makeEl('body'),
  addEventListener() {}
};
global.window = global;
global.localStorage = { getItem: () => null, setItem: () => {}, removeItem: () => {} };
global.navigator = { clipboard: { writeText: async () => {} } };
global.setInterval = () => 0;
global.clearInterval = () => {};
global.clearTimeout = () => {};
const errors = [];
global.setImmediate = (fn) => { try { fn && fn(); } catch (e) { errors.push('setImmediate: ' + e.message); } return 0; };
global.setTimeout = (fn) => { try { fn && fn(); } catch (e) { errors.push('setTimeout: ' + e.message); } return 0; };
global.fetch = async (url) => {
  const u = String(url);
  let body = {};
  if (u.includes('/api/chat/tail')) body = { ok:true, message:'', added:0, total:{ total:0, filtered:0, uniq:0, servers:0, counts:{pub:0,near:0}, rows:[] } };
  else if (u.includes('/api/chat/')) body = { total:0, filtered:0, uniq:0, servers:0, counts:{pub:0,near:0}, rows:[], message:'' };
  else if (u.includes('/api/chat')) body = { total:0, filtered:0, uniq:0, servers:0, counts:{pub:0,near:0}, rows:[] };
  else if (u.includes('/api/capture/chests')) body = { count:0, chests:[] };
  else if (u.includes('/api/capture/chest/items')) body = [];
  else if (u.includes('/api/capture/status')) body = { running:false, chatOn:false, chestOn:false, packets:0, tcpFrames:0, matched:0, elapsed:0, candidates:[] };
  else if (u.includes('/api/capture/start') || u.includes('/api/capture/stop')) body = { ok:true, message:'ok' };
  else if (u.includes('/api/accounts/groups')) body = ['主号','挂机号','江团号'];
  else if (u.includes('/api/accounts')) body = [];
  else if (u.includes('/api/gem/effects')) body = ['屏障','清醒','铰链'];
  else if (u.includes('/api/app/exit')) body = { ok:true };
  else if (u.includes('/api/overview')) body = { accounts:33, chests:107, items:5046, itemTypes:822, totalCount:1, chats:0, lastSync:'-' };
  else if (u.includes('/api/chests')) body = [];
  else if (u.includes('/api/rank')) body = [];
  return { ok:true, status:200, json: async () => body, text: async () => JSON.stringify(body) };
};
global.Blob = class { constructor(){} };
global.URL = { createObjectURL: () => 'blob:x' };
global.alert = () => {};
global.prompt = () => null;
global.confirm = () => false;

// 执行前端脚本（顶层 let/const 会留在函数作用域内，这里一并执行后续测试）
const EXPORT_NAMES = ['accEditMode','accCache','accGroups',
                      'capState','thrPub','thrNear','gemHi','gemDefs','current'];
let exported = {};
try {
  const wrapper = new Function('__g', src +
    '\n;try{' +
    EXPORT_NAMES.map(n => `__g[${JSON.stringify(n)}]=typeof ${n}!=='undefined'?${n}:undefined;`).join('') +
    '}catch(e){}');
  wrapper(exported);
  console.log('[初始化] OK');
} catch (e) {
  console.error('[初始化] FAIL: ' + e.message);
  process.exit(1);
}
// 把导出值挂到 global，让闭包外也能直接读到
Object.keys(exported).forEach(k => {
  if (exported[k] !== undefined) {
    Object.defineProperty(global, k, { get: () => exported[k], set: v => { exported[k] = v; }, configurable: true });
  }
});

(async () => {
  const targets = ['#btnChestCap','#btnChatCap','#btnGuestRefresh','#btnExportRank','#sideAction',
                   '#btnCapStart','#btnCapStop','#btnCapSave','#btnCapClear','#btnGemHi',
                   '#btnSettings','#btnAccEdit','#btnAccAdd','#btnAccGrp'];
  for (const sel of targets) {
    const el = q(sel);
    if (!el.onclick) { console.log(`[跳过] ${sel} 无绑定`); continue; }
    try {
      el.onclick({ stopPropagation(){} });
      await new Promise(r => setImmediate(r));
      console.log(`[点击] ${sel} OK`);
    } catch (e) {
      console.error(`[点击] ${sel} FAIL: ${e.message}`);
      errors.push(sel + ': ' + e.message);
    }
  }
  for (const sel of ['#thrPub','#thrNear','#chatSource','#accGroup','#chatChannel']) {
    const el = q(sel);
    if (!el.onchange) { console.log(`[跳过] ${sel} 无绑定`); continue; }
    try {
      el.onchange();
      await new Promise(r => setImmediate(r));
      console.log(`[切换] ${sel} OK`);
    } catch (e) {
      console.error(`[切换] ${sel} FAIL: ${e.message}`);
      errors.push(sel + ': ' + e.message);
    }
  }
  console.log(errors.length ? `\n失败 ${errors.length} 项` : '\n全部通过');
  // 页面里的长轮询/定时器会让 Node 不退出，这里直接结束进程
  process.exit(errors.length ? 1 : 0);
})();
