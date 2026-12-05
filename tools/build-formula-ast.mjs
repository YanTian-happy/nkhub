#!/usr/bin/env node
// 把 formulas.js 的 474 个公式闭包编译成 JSON AST（exe 内由 C# 自研引擎解释执行）。
// 编译后立刻在 Node 里跟原函数逐个对拍：默认输入 + 随机抖动，全部一致才算通过。
//
// 用法：node tools\build-formula-ast.mjs [--out build\data\damage_formulas.json] [--rounds 6]
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { join, dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, '..');
const argv = process.argv.slice(2);
const arg = (k, d) => { const i = argv.indexOf('--' + k); if (i >= 0 && argv[i + 1]) return argv[i + 1]; const eq = argv.find(a => a.indexOf('--' + k + '=') === 0); return eq ? eq.slice(k.length + 3) : d; };
const OUT = resolve(ROOT, arg('out', 'build\\data\\damage_formulas.json'));
const ROUNDS = Number(arg('rounds', '6'));
const SRC = join(ROOT, 'build', '_damage_src');
const read = (f) => readFileSync(join(SRC, f.replace(/\//g, '_')), 'utf8');

// ---------- 1. 起沙箱，装原引擎 ----------
const ctx = vm.createContext({
  console: { log() {}, warn() {}, error() {} },
  window: { GameData: {} },
  document: { getElementById: () => null, querySelector: () => null, querySelectorAll: () => [], addEventListener() {} },
  navigator: { userAgent: 'node' },
  localStorage: { getItem: () => null, setItem() {}, removeItem() {} },
  location: { href: '' }, setTimeout, clearTimeout, fetch: () => Promise.resolve({})
});
for (const f of ['game-data.js', 'boss-data.js', 'pet-data.js', 'formulas.js', 'engine.js',
                 'js/data/spirit-stats.js', 'js/data/class-skills.js', 'js/data/astrologer-data.js', 'js/data/astrologer-skills.js'])
  vm.runInContext(read(f), ctx, { filename: f });

const INITIAL_VALUES = vm.runInContext('INITIAL_VALUES', ctx);
const FORMULAS = vm.runInContext('FORMULAS', ctx);

// ---------- 2. 词法 ----------
const PUNCT = ['===', '!==', '**=', '=>', '==', '!=', '<=', '>=', '&&', '||', '**', '??',
               '+', '-', '*', '/', '%', '<', '>', '=', '!', '?', ':', '.', ',', '(', ')', '[', ']', '{', '}', ';'];
// 判断当前位置是否允许正则字面量（上一个记号不是值 → 允许）
function regexAllowed(out) {
  const t = out[out.length - 1];
  if (!t) return true;
  if (t.k === 'num' || t.k === 'str' || t.k === 'regex') return false;
  if (t.k === 'id') return false;                       // 标识符后面是除号
  if (t.k === 'p' && (t.v === ')' || t.v === ']')) return false;
  return true;
}

function tokenize(src) {
  const out = [];
  let i = 0;
  while (i < src.length) {
    const c = src[i];
    if (c === ' ' || c === '\n' || c === '\r' || c === '\t') { i++; continue; }
    if (c === '/' && src[i + 1] === '/') { while (i < src.length && src[i] !== '\n') i++; continue; }
    if (c === '/' && regexAllowed(out)) { let j = i + 1, body = ''; while (j < src.length && src[j] !== '/') { if (src[j] === '\\') { body += src[j] + src[j+1]; j += 2; } else body += src[j++]; } let fl = ''; j++; while (j < src.length && /[gimsuy]/.test(src[j])) fl += src[j++]; out.push({ k: 'regex', v: { p: body, f: fl } }); i = j; continue; }
    if (c === '"' || c === "'") {
      const q = c; let j = i + 1, s = '';
      while (j < src.length && src[j] !== q) { if (src[j] === '\\') { s += src[j + 1]; j += 2; } else { s += src[j++]; } }
      out.push({ k: 'str', v: s }); i = j + 1; continue;
    }
    if (/[0-9]/.test(c) || (c === '.' && /[0-9]/.test(src[i + 1]))) {
      let j = i; while (j < src.length && /[0-9._eE+-]/.test(src[j])) { if ((src[j] === '+' || src[j] === '-') && !/[eE]/.test(src[j - 1])) break; j++; }
      out.push({ k: 'num', v: Number(src.slice(i, j)) }); i = j; continue;
    }
    if (/[A-Za-z_$]/.test(c)) {
      let j = i; while (j < src.length && /[A-Za-z0-9_$]/.test(src[j])) j++;
      out.push({ k: 'id', v: src.slice(i, j) }); i = j; continue;
    }
    const p = PUNCT.find((x) => src.startsWith(x, i));
    if (!p) throw new Error('无法识别字符 ' + c + ' @' + i);
    out.push({ k: 'p', v: p }); i += p.length;
  }
  return out;
}

// ---------- 3. 语法（Pratt） ----------
const BIN = { '||': 1, '&&': 2, '==': 3, '!=': 3, '===': 3, '!==': 3, '<': 4, '>': 4, '<=': 4, '>=': 4,
              '+': 5, '-': 5, '*': 6, '/': 6, '%': 6, '**': 7 };
function parse(tokens) {
  let i = 0;
  const peek = () => tokens[i];
  const eat = (v) => { const t = tokens[i]; if (!t || t.v !== v) throw new Error('期望 ' + v + ' 实得 ' + (t ? t.v : 'EOF')); i++; return t; };
  const isP = (v) => peek() && peek().k === 'p' && peek().v === v;

  function primary() {
    const t = peek();
    if (!t) throw new Error('表达式意外结束');
    if (t.k === 'num') { i++; return { t: 'num', v: t.v }; }
    if (t.k === 'str') { i++; return { t: 'str', v: t.v }; }
    if (t.k === 'regex') { i++; return { t: 'regex', p: t.v.p, f: t.v.f }; }
    if (t.k === 'id' && t.v === 'typeof') { i++; return { t: 'un', op: 'typeof', a: primary() }; }
    if (t.k === 'id') {
      i++;
      if (t.v === 'true') return { t: 'bool', v: true };
      if (t.v === 'false') return { t: 'bool', v: false };
      if (t.v === 'null') return { t: 'null' };
      if (t.v === 'undefined') return { t: 'null' };
      if (t.v === 'Math' && isP('.')) { i++; const m = peek(); i++; return memberCall('Math.' + m.v); }
      let node = { t: 'id', n: t.v };
      while (isP('.')) { i++; node = { t: 'member', o: node, p: peek().v, n: tokens[i++].v }; }
      return node;
    }
    if (isP('(')) { i++; const e = expr(); eat(')'); return e; }
    if (isP('[')) { i++; const items = []; while (!isP(']')) { items.push(expr()); if (isP(',')) i++; else break; } eat(']'); return { t: 'arr', items }; }
    if (t.k === 'id' && t.v === 'typeof') { i++; return { t: 'un', op: 'typeof', a: unary() }; }
    if (isP('-') || isP('!') || isP('+')) { i++; return { t: 'un', op: t.v, a: unary() }; }
    throw new Error('意外的记号 ' + JSON.stringify(t));
  }
  function memberCall(name) {
    // Math.xxx(...)
    if (!isP('(')) throw new Error('Math.xxx 后应为 (');
    i++; const args = []; while (!isP(')')) { args.push(expr()); if (isP(',')) i++; else break; } eat(')');
    return { t: 'call', fn: name, args };
  }
  function unary() { return primary(); }
  function postfix(node) {
    for (;;) {
      if (isP('(')) {
        i++; const args = []; while (!isP(')')) { args.push(expr()); if (isP(',')) i++; else break; } eat(')');
        node = { t: 'call', fn: calleeName(node), args, recv: node.t === 'member' ? node.o : null };
      } else if (isP('.')) {
        i++; const p = tokens[i++].v; node = { t: 'member', o: node, p, n: p };
        if (isP('(')) { i++; const args = []; while (!isP(')')) { args.push(expr()); if (isP(',')) i++; else break; } eat(')');
          node = { t: 'call', fn: '.' + p, args, recv: node.o }; }
      } else if (isP('[')) { i++; const idx = expr(); eat(']'); node = { t: 'index', o: node, k: idx }; }
      else return node;
    }
  }
  function calleeName(n) {
    if (n.t === 'id') return n.n;
    if (n.t === 'member') return (n.o.t === 'id' ? n.o.n + '.' : '') + n.p;
    throw new Error('不支持的调用目标');
  }
  function expr(minPrec = 0) {
    let left = postfix(primary());
    for (;;) {
      const t = peek();
      if (!t || t.k !== 'p') break;
      if (t.v === '?' && minPrec === 0) {
        i++; const a = expr(); eat(':'); const b = expr();
        left = { t: 'cond', c: left, a, b }; continue;
      }
      const prec = BIN[t.v];
      if (!prec || prec <= minPrec) break;
      i++;
      const right = expr(prec);
      left = { t: 'bin', op: t.v, a: left, b: right };
    }
    return left;
  }
  const out = expr();
  if (i !== tokens.length) throw new Error('多余记号: ' + tokens.slice(i).map((x) => x.v).join(' '));
  return out;
}

// ---------- 4. 从源码里切出每条公式的函数体并编译 ----------
function compileBody(src) {
  // 特例：精灵技能派生（E11/E12）—— 原式是 for 循环查找，这里换成等价的自定义节点
  if (src.indexOf('for(let i=0') >= 0 && src.indexOf('SPIRIT_SKILL_REGISTRY') >= 0) {
    const prop = src.indexOf('e12Map') >= 0 ? 'e12Map' : 'e11Map';
    return { t: 'call', fn: '__spiritDerive', args: [
      { t: 'call', fn: 'reg.get', args: [{ t: 'str', v: '0_E7' }] },
      { t: 'call', fn: 'reg.get', args: [{ t: 'str', v: '0_E13' }] },
      { t: 'str', v: prop }
    ] };
  }
  const toks = tokenize(src);
  if (!(toks[0] && toks[0].v === 'reg')) throw new Error('参数不是 reg');
  let i = 1;
  if (!(toks[i] && toks[i].v === '=>')) throw new Error('缺少 =>');
  i++;
  if (!(toks[i] && toks[i].v === '{')) return parse(toks.slice(i));

  i++; // 吃掉 {
  const eatSemi = () => { if (toks[i] && toks[i].v === ';') i++; };
  function collectUntil(stopSet) {
    const out = []; let depth = 0;
    while (i < toks.length) {
      const v = toks[i].v;
      if (depth === 0 && stopSet.indexOf(v) >= 0) break;
      if (v === '(' || v === '[' || v === '{') depth++;
      else if (v === ')' || v === ']' || v === '}') depth--;
      out.push(toks[i++]);
    }
    return out;
  }
  function collectParen() {
    if (toks[i].v !== '(') throw new Error('缺少 (');
    i++; const out = []; let depth = 0;
    while (i < toks.length) {
      const v = toks[i].v;
      if (v === ')' && depth === 0) { i++; break; }
      if (v === '(') depth++;
      if (v === ')') depth--;
      out.push(toks[i++]);
    }
    return out;
  }
  function parseStatements() {
    const list = [];
    while (i < toks.length && toks[i].v !== '}') {
      const v = toks[i].v;
      if (v === 'const' || v === 'let' || v === 'var') {
        i++; const name = toks[i++].v;
        if (toks[i].v !== '=') throw new Error('局部变量缺少 =');
        i++;
        const sub = collectUntil([';', '}']);
        eatSemi();
        list.push({ t: 'let', n: name, v: parse(sub) });
        continue;
      }
      if (v === 'return') {
        i++;
        const sub = collectUntil([';', '}']);
        eatSemi();
        list.push({ t: 'ret', v: parse(sub) });
        continue;
      }
      if (v === 'if') {
        i++;
        const cond = collectParen();
        let then = [];
        if (toks[i].v === '{') { i++; then = parseStatements(); }
        else {
          const sub = collectUntil([';', '}']); eatSemi();
          if (sub[0] && sub[0].v === 'return') then = [{ t: 'ret', v: parse(sub.slice(1)) }];
          else if (sub.length) then = [{ t: 'expr', v: parse(sub) }];
        }
        let els = null;
        if (toks[i] && toks[i].v === 'else') {
          i++;
          if (toks[i].v === '{') { i++; els = parseStatements(); }
          else {
            const sub = collectUntil([';', '}']); eatSemi();
            els = (sub[0] && sub[0].v === 'return') ? [{ t: 'ret', v: parse(sub.slice(1)) }] : (sub.length ? [{ t: 'expr', v: parse(sub) }] : null);
          }
        }
        list.push({ t: 'if', c: parse(cond), then, else: els });
        continue;
      }
      if (v === 'for' || v === 'while') throw new Error('不支持循环语句');
      throw new Error('不支持的语句: ' + v);
    }
    if (toks[i] && toks[i].v === '}') i++;
    return list;
  }
  const body = parseStatements();
  if (i !== toks.length) throw new Error('函数体后有多余记号');
  return { t: 'block', body };
}

// ---------- 5. Parser：从 formulas.js 抓 (sheet, cell, arrow) ----------
const srcText = read('formulas.js');
const lines = srcText.split(/\r?\n/);
const jobs = [];
for (let line of lines) {
  const cut = line.lastIndexOf('//');            // 去掉行尾注释（里面有括号会破坏解析）
  if (cut > 0) line = line.slice(0, cut);
  const m = line.match(/^F\((\d+),"([A-Z]+\d+)",(.*)\)\s*;?\s*$/);
  if (!m) continue;
  jobs.push({ sheet: Number(m[1]), cell: m[2], arrow: m[3] });
}
console.log('抓取公式:', jobs.length);
const DEBUG = arg('debug', '');
if (DEBUG) {
  const job = jobs.find(j => (j.sheet + '_' + j.cell) === DEBUG);
  if (!job) { console.log('找不到', DEBUG); process.exit(1); }
  console.log('--- 源码 ---'); console.log(job.arrow);
  let tree;
  try { tree = compileBody(job.arrow); console.log('--- AST ---'); console.log(JSON.stringify(tree)); }
  catch (e) { console.log('编译失败:', e.message); process.exit(1); }
  const reg = { get: (k) => (INITIAL_VALUES[k] === undefined ? null : INITIAL_VALUES[k]) };
  const orig = cellsBySheet[job.sheet][job.cell];
  try { console.log('原函数 =', orig.eval(reg)); } catch (e) { console.log('原函数异常:', e.message); }
  try { console.log('我的 AST =', evalAst(tree, reg, {})); } catch (e) { console.log('AST 异常:', e.message, e.stack.split('\n')[1]); }
  process.exit(0);
}

// ---------- 6. 编译 + 对拍 ----------
const ast = {};
const failed = [];
const cellsBySheet = { 0: {}, 1: {}, 3: {} };
for (const f of [...FORMULAS.sheet0, ...FORMULAS.sheet1, ...FORMULAS.sheet3]) cellsBySheet[f.sheet][f.cell] = f;

function evalAst(node, reg, locals) {
  switch (node.t) {
    case 'num': return node.v;
    case 'str': return node.v;
    case 'bool': return node.v;
    case 'null': return null;
    case 'arr': return node.items.map((x) => evalAst(x, reg, locals));
    case 'id': {
      const n = node.n;
      if (n in locals) return locals[n];
      let v;
      try { v = vm.runInContext('typeof ' + n + ' !== "undefined" ? ' + n + ' : undefined', ctx); }
      catch (e) { throw new Error('未知标识符 ' + n); }
      if (v === undefined) throw new Error('未知标识符 ' + n);
      return v;
    }
    case 'member': {
      const o = node.o.t === 'id' ? node.o.n : '';
      if (o === 'Math') return { __math: node.p };
      const base = evalAst(node.o, reg, locals);   // 支持 f(x).prop / obj.prop
      if (base && typeof base === 'object') return base[node.p];
      return undefined;
    }
    case 'index': {
      const obj = evalAst(node.o, reg, locals);
      const key = evalAst(node.k, reg, locals);
      if (obj === null || obj === undefined) return undefined;
      try { return obj[key]; } catch (e) { return undefined; }
    }
    case 'un': {
      const v = evalAst(node.a, reg, locals);
      if (node.op === 'typeof') return typeof v;
      return node.op === '-' ? -v : node.op === '!' ? !v : +v;
    }
    case 'cond': return evalAst(node.c, reg, locals) ? evalAst(node.a, reg, locals) : evalAst(node.b, reg, locals);
    case 'bin': {
      const op = node.op;
      if (op === '&&') { const a = evalAst(node.a, reg, locals); return a ? evalAst(node.b, reg, locals) : a; }
      if (op === '||') { const a = evalAst(node.a, reg, locals); return a ? a : evalAst(node.b, reg, locals); }
      const a = evalAst(node.a, reg, locals), b = evalAst(node.b, reg, locals);
      switch (op) {
        case '+': return a + b; case '-': return a - b; case '*': return a * b;
        case '/': return a / b; case '%': return a % b; case '**': return Math.pow(a, b);
        case '<': return a < b; case '>': return a > b; case '<=': return a <= b; case '>=': return a >= b;
        case '==': case '===': return a === b; case '!=': case '!==': return a !== b;
        default: throw new Error('未知运算符 ' + op);
      }
    }
    case 'call': {
      const fn = node.fn;
      const args = node.args.map((x) => evalAst(x, reg, locals));
      if (fn === '__spiritDerive') {
        const spirit = String(args[0] || '');
        const skill = String(args[1] || '').trim();
        const prop = args[2];
        let reg2;
        try { reg2 = vm.runInContext('typeof SPIRIT_SKILL_REGISTRY !== "undefined" ? SPIRIT_SKILL_REGISTRY : null', ctx); } catch (e) { reg2 = null; }
        const list = (reg2 && reg2[spirit]) || [];
        for (const item of list) if (item && item.name === skill) return item[prop] || '';
        return '';
      }
      if (node.recv && fn !== 'reg.get') {   // obj.method(...) —— 统一按方法名分派
        const base = evalAst(node.recv, reg, locals);
        const m = String(fn).split('.').pop();
        if (m === 'indexOf') return String(base).indexOf(args[0]);
        if (m === 'includes') return Array.isArray(base) ? base.includes(args[0]) : String(base).includes(args[0]);
        if (m === 'trim') return String(base).trim();
        if (m === 'toString') return String(base);
        if (m === 'match') { const r = args[0] || {}; return String(base).match(new RegExp(r.__re || '', r.__flags || '')); }
        throw new Error('不支持的方法 ' + fn);
      }
      if (fn === '.match' && node.recv) { const base = evalAst(node.recv, reg, locals); const r = args[0] || {}; return String(base).match(new RegExp(r.__re || '', r.__flags || '')); }
      if (fn === '.indexOf' && node.recv) { return String(evalAst(node.recv, reg, locals)).indexOf(args[0]); }
      if (fn === '.includes' && node.recv) { const b = evalAst(node.recv, reg, locals); return Array.isArray(b) ? b.includes(args[0]) : String(b).includes(args[0]); }
      if (fn === '.trim' && node.recv) { return String(evalAst(node.recv, reg, locals)).trim(); }
      if (fn === 'reg.get') return reg.get(args[0]);
      if (fn.startsWith('Math.')) {
        const k = fn.slice(5);
        if (k === 'floor') return Math.floor(args[0]);
        if (k === 'ceil') return Math.ceil(args[0]);
        if (k === 'round') return Math.round(args[0]);
        if (k === 'abs') return Math.abs(args[0]);
        if (k === 'max') return Math.max.apply(null, args);
        if (k === 'min') return Math.min.apply(null, args);
        if (k === 'pow') return Math.pow(args[0], args[1]);
        throw new Error('不支持 Math.' + k);
      }
      const g = vm.runInContext('typeof ' + fn + ' === "function" ? ' + fn + ' : null', ctx);
      if (!g) throw new Error('未知函数 ' + fn);
      return g.apply(null, args);
    }
    case 'regex': return { __re: node.p, __flags: node.f };
    case 'if': { if (evalAst(node.c, reg, locals)) { for (const st of node.then) { if (st.t === 'ret') return evalAst(st.v, reg, locals); } } return undefined; }
    case 'block': {
      const loc = Object.create(locals);
      const run = (stmts) => {
        for (const st of (stmts || [])) {
          if (st.t === 'let') { loc[st.n] = evalAst(st.v, reg, loc); continue; }
          if (st.t === 'ret') return { done: true, v: evalAst(st.v, reg, loc) };
          if (st.t === 'if') {
            const r2 = evalAst(st.c, reg, loc) ? run(st.then) : (st.else ? run(st.else) : null);
            if (r2 && r2.done) return r2;
          }
        }
        return null;
      };
      const r = run(node.body);
      return r && r.done ? r.v : null;
    }
    default: throw new Error('未知节点 ' + node.t);
  }
}

// 自己的 registry（避免动原引擎状态）
class Reg { constructor(v) { this.v = Object.assign({}, v); } get(k) { const x = this.v[k]; return x === undefined ? null : x; } }

const baseReg = new Reg(INITIAL_VALUES);
let ok = 0;
for (const job of jobs) {
  const orig = cellsBySheet[job.sheet][job.cell];
  if (!orig) { failed.push([job.sheet + '_' + job.cell, '原函数缺失']); continue; }
  let tree;
  try { tree = compileBody(job.arrow); }
  catch (e) { failed.push([job.sheet + '_' + job.cell, '编译失败: ' + e.message]); continue; }
  // 对拍：默认 + 随机抖动
  let bad = null;
  try {
    for (let r = 0; r < ROUNDS; r++) {
      const reg = new Reg(r === 0 ? INITIAL_VALUES : jitter(INITIAL_VALUES, r));
      let a, b;
      try { a = orig.eval(reg); } catch (e) { a = 'ERR'; }
      try { b = evalAst(tree, reg, {}); } catch (e) { b = 'ERR'; }
      if (a === 'ERR' && b === 'ERR') continue;
      const an = typeof a === 'number' ? Math.round(a * 1e6) / 1e6 : a;
      const bn = typeof b === 'number' ? Math.round(b * 1e6) / 1e6 : b;
      if (String(an) !== String(bn)) { bad = { round: r, orig: a, mine: b }; break; }
    }
  } catch (e) { bad = { err: e.message }; }
  if (bad) { failed.push([job.sheet + '_' + job.cell, JSON.stringify(bad).slice(0, 160)]); continue; }
  ok++;
  ast[job.sheet + '_' + job.cell] = tree;
}

function jitter(base, seed) {
  let s = seed * 9301 + 49297;
  const rand = () => { s = (s * 9301 + 49297) % 233280; return s / 233280; };
  const out = Object.assign({}, base);
  const keys = Object.keys(out);
  for (const k of keys) {
    const v = out[k];
    if (typeof v === 'number' && rand() < 0.25) out[k] = Math.round(v * (0.5 + rand()) + (rand() < 0.5 ? rand() * 10 : -rand() * 10));
    else if (typeof v === 'string' && rand() < 0.1) out[k] = v;
  }
  return out;
}

if (arg('probe', '')) {
  const reg2 = new Reg(INITIAL_VALUES);
  const cells = ['0_C3','0_C4','0_C5','0_B67','0_C67'];
  console.log('--- 我方注册表直读 INITIAL_VALUES ---');
  for (const c of cells) console.log(c, '=', reg2.get(c), typeof reg2.get(c));
  console.log('--- 我方 AST 求值 ---');
  for (const job of jobs) {
    const id = job.sheet + '_' + job.cell;
    if (cells.indexOf(id) < 0) continue;
    let tree; try { tree = compileBody(job.arrow); } catch (e) { console.log(id, '编译失败', e.message); continue; }
    try { console.log(id, '=', evalAst(tree, reg2, {})); } catch (e) { console.log(id, '异常', e.message); }
  }
  process.exit(0);
}
console.log('通过:', ok, '/', jobs.length, ' 失败:', failed.length);
if (failed.length) console.log(failed.slice(0, 12).map((x) => '  ' + x[0] + ' → ' + x[1]).join('\n'));

mkdirSync(dirname(OUT), { recursive: true });
writeFileSync(OUT, JSON.stringify({
  source: 'v.naikuai.online 奶块计算器 v1.4.0 formulas.js',
  total: jobs.length, compiled: ok, failed: failed.map((x) => x[0]),
  ast
}), 'utf8');
console.log('写入', OUT);
