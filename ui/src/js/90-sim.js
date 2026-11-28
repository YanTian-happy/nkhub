/* ==================== 装备模拟（v0.16.0）==================== */
const GS_KEY = 'nk_gem_sim';
const GS_MAX_POOL = 30;
const GS_MAX_LOG = 40;
const GS_TYPES = {
  /* minPts/maxPts、counts（1/2/3 条属性概率）来自真实抓包 591 颗宝石的统计：
     三角 单条 1–3、四角 2–6、五角 3–6；总值上限 5 / 10 / 12 与游戏一致。 */
  tri:   { name: '三角宝石', icon: 'gemstone_level_1_1.png', maxSum: 5,  minPts: 1, maxPts: 3, counts: [0.08, 0.46, 0.46] },
  quad:  { name: '四角宝石', icon: 'gemstone_level_2_2.png', maxSum: 10, minPts: 2, maxPts: 6, counts: [0.36, 0.27, 0.36] },
  penta: { name: '五角宝石', icon: 'gemstone_level_3_2.png', maxSum: 12, minPts: 3, maxPts: 6, counts: [0.19, 0.54, 0.27] },
};
const GS_TYPE_KEYS = ['tri', 'quad', 'penta'];
const GS_ATTR_FALLBACK = ['警惕','屏障','流血','抗寒','专注','耐热','统御','会心','穿刺','扩散','灼热',
  '炎爆','护盾','祈福','急愈','清醒','虚弱','触须','致伤','守势'];
let gsState = null;
let gsBound = false;
let gsEditor = null;
let gsFlash = -1;

function gsType(key) { return GS_TYPES[key] || GS_TYPES.penta; }

function gsTotal(gem) {
  if (!gem || !Array.isArray(gem.attrs)) return 0;
  let s = 0;
  gem.attrs.forEach(a => { if (a && a.name) s += Number(a.points) || 0; });
  return s;
}
function gsAttrs(gem) {
  return (gem && Array.isArray(gem.attrs)) ? gem.attrs.filter(a => a && a.name) : [];
}
/* 新宝石能否顶掉旧宝石：旧宝石每条属性都被新宝石包含 + 总点数更少（沿用「装备镶嵌数据表」） */
function gsCanEat(newGem, oldGem) {
  const olds = gsAttrs(oldGem), news = gsAttrs(newGem);
  if (!olds.length || !news.length) return false;
  const names = news.map(a => a.name);
  for (let i = 0; i < olds.length; i++) if (names.indexOf(olds[i].name) < 0) return false;
  return gsTotal(oldGem) < gsTotal(newGem);
}
function gsCats() {
  if (giMeta && Array.isArray(giMeta.categories) && giMeta.categories.length) return giMeta.categories;
  return [{ name: '宝石属性', gems: GS_ATTR_FALLBACK }];
}
function gsAttrPool() {
  const seen = {}, out = [];
  gsCats().forEach(c => (c.gems || []).forEach(g => { if (g && !seen[g]) { seen[g] = 1; out.push(g); } }));
  GS_ATTR_FALLBACK.forEach(g => { if (!seen[g]) { seen[g] = 1; out.push(g); } });
  return out;
}
function gsRandInt(a, b) { return a + Math.floor(Math.random() * (b - a + 1)); }
function gsPickAttrs(n) {
  const pool = gsAttrPool().slice();
  for (let i = pool.length - 1; i > 0; i--) {
    const j = Math.floor(Math.random() * (i + 1));
    const t = pool[i]; pool[i] = pool[j]; pool[j] = t;
  }
  return pool.slice(0, n);
}
/* 随机属性组合：按类型上限分配点数（三角总值≤5 / 四角≤10 / 五角单条3–6、总值≤12）
   条数概率按真实宝石统计：三角 8/46/46%，四角 36/27/36%，五角 19/54/27% */
function gsRoll(typeKey, forceCount) {
  const t = gsType(typeKey);
  let n = forceCount || 0;
  if (!n) {
    const r = Math.random();
    const c = t.counts || [0.2, 0.53, 0.27];
    n = r < c[0] ? 1 : (r < c[0] + c[1] ? 2 : 3);
  }
  n = Math.max(1, Math.min(3, n));
  const names = gsPickAttrs(n);
  const attrs = [];
  if (typeKey === 'tri' && n === 1) {
    /* 实测：三角只有 1 条属性时，点数必定是 3 */
    return [{ name: names[0], points: 3 }];
  }
  let left = t.maxSum;
  for (let i = 0; i < n; i++) {
    const minLeft = (n - 1 - i) * t.minPts;
    const maxVal = Math.max(t.minPts, Math.min(t.maxPts, left - minLeft));
    const v = gsRandInt(t.minPts, maxVal);
    attrs.push({ name: names[i], points: v });
    left -= v;
  }
  return attrs;
}
function gsMake(typeKey, attrs) {
  gsState.seq = (Number(gsState.seq) || 0) + 1;
  return { id: gsState.seq, type: typeKey, attrs: attrs.map(a => ({ name: a.name, points: Number(a.points) || 0 })) };
}
function gsNormGem(g) {
  if (!g || typeof g !== 'object') return null;
  const type = GS_TYPES[g.type] ? g.type : 'penta';
  const attrs = [], seen = {};
  (Array.isArray(g.attrs) ? g.attrs : []).forEach(a => {
    if (!a || typeof a.name !== 'string' || !a.name || seen[a.name]) return;
    if (attrs.length >= 3) return;
    seen[a.name] = 1;
    let pts = Math.floor(Number(a.points) || 0);
    if (!(pts > 0)) pts = 1;
    attrs.push({ name: a.name, points: Math.max(1, Math.min(12, pts)) });
  });
  if (!attrs.length) return null;
  return { id: Number(g.id) || 0, type: type, attrs: attrs };
}
function gsDefaultState() {
  gsState = { v: 1, holes: 3, slots: [null, null, null], pool: [], sel: null,
              target: -1, seq: 0, stat: { rolls: 0, eat: 0, rand: 0 }, log: [] };
  for (let i = 0; i < 3; i++) gsState.slots[i] = gsMake('penta', gsRoll('penta', 3));
}
function gsLoad() {
  let d = null;
  try { const raw = localStorage.getItem(GS_KEY); if (raw) d = JSON.parse(raw); } catch(e) { d = null; }
  if (!d || d.v !== 1) { gsDefaultState(); return; }
  gsState = { v: 1, holes: d.holes === 2 ? 2 : 3, slots: [null, null, null], pool: [], sel: null,
              target: -1, seq: Number(d.seq) || 0, stat: { rolls: 0, eat: 0, rand: 0 }, log: [] };
  if (Array.isArray(d.slots)) for (let i = 0; i < 3; i++) gsState.slots[i] = gsNormGem(d.slots[i]);
  if (Array.isArray(d.pool)) gsState.pool = d.pool.map(gsNormGem).filter(Boolean).slice(0, GS_MAX_POOL);
  /* 旧版存档里的 random（右侧随机宝石面板）已废弃：若是宝石就并入存放区 */
  const oldRandom = gsNormGem(d.random);
  if (oldRandom && gsState.pool.length < GS_MAX_POOL) gsState.pool.push(oldRandom);
  if (d.stat) gsState.stat = { rolls: Number(d.stat.rolls) || 0, eat: Number(d.stat.eat) || 0, rand: Number(d.stat.rand) || 0 };
  if (Array.isArray(d.log)) gsState.log = d.log.slice(0, GS_MAX_LOG).filter(x => x && x.html);
  if (gsState.holes === 2) gsState.slots[2] = null;
  gsEnsure();
  gsFixIds();
  if (!gsState.slots.some(Boolean) && !gsState.pool.length) gsDefaultState();
}
function gsFixIds() {
  let max = Number(gsState.seq) || 0;
  const all = [];
  gsState.slots.forEach(g => { if (g) all.push(g); });
  gsState.pool.forEach(g => all.push(g));
  all.forEach(g => { if (g.id > max) max = g.id; });
  all.forEach(g => { if (!g.id) g.id = ++max; });
  gsState.seq = max;
}
function gsEnsure() {
  if (!gsState) gsDefaultState();
  const st = gsState;
  if (st.holes !== 2 && st.holes !== 3) st.holes = 3;
  if (!Array.isArray(st.slots)) st.slots = [null, null, null];
  while (st.slots.length < 3) st.slots.push(null);
  if (st.slots.length > 3) st.slots.length = 3;
  if (st.holes === 2) st.slots[2] = null;
  if (!Array.isArray(st.pool)) st.pool = [];
  if (!Array.isArray(st.log)) st.log = [];
  if (!st.stat) st.stat = { rolls: 0, eat: 0, rand: 0 };
  if (typeof st.target !== 'number') st.target = -1;
  if (!st.sel || typeof st.sel !== 'object') st.sel = null;
  return st;
}
function gsSave() {
  gsEnsure();
  try {
    const slim = g => g ? { id: g.id, type: g.type, attrs: g.attrs } : null;
    localStorage.setItem(GS_KEY, JSON.stringify({
      v: 1, holes: gsState.holes, seq: gsState.seq, stat: gsState.stat,
      slots: gsState.slots.map(slim), pool: gsState.pool.map(slim),
      log: gsState.log.slice(0, GS_MAX_LOG),
    }));
  } catch(e) {}
}
function gsSelGem() {
  gsEnsure();
  const sel = gsState.sel;
  if (!sel || sel.src !== 'pool') return null;
  for (let i = 0; i < gsState.pool.length; i++) if (gsState.pool[i].id === sel.id) return gsState.pool[i];
  return null;
}

/* ---------------- 渲染 ---------------- */
function gsIcon(t) { return '/icon/' + t.icon; }
function gsAttrsHtml(gem) {
  return '<div class="gsAttrs">' + gsAttrs(gem).map(a => {
    const c = gemHi[a.name] || '';
    const st = c ? ' style="border-color:' + esc(c) + ';color:' + esc(c) + '"' : '';
    return '<span class="gsAttr"' + st + '>' + esc(a.name) + '<b>' + (Number(a.points) || 0) + '</b></span>';
  }).join('') + '</div>';
}
function gsGemCardHtml(g) {
  const t = gsType(g.type);
  const sel = gsState.sel && gsState.sel.src === 'pool' && gsState.sel.id === g.id;
  return '<div class="gsGem' + (sel ? ' on' : '') + '" data-gid="' + g.id + '">' +
    '<div class="gsGemIc"><img src="' + gsIcon(t) + '" alt="" ' +
      'onerror="this.onerror=null;this.src=\'/icon/no_icon.png\'"></div>' +
    '<div class="gsGemBody">' +
      '<div class="gsGemTop"><span class="gsGemType">' + t.name + '</span>' +
      '<span class="gsGemPts">' + gsTotal(g) + ' 点</span></div>' +
      gsAttrsHtml(g) +
    '</div>' +
    '<button class="gsGemBtn primary" data-gact="inlay">镶嵌</button>' +
    '<button class="gsGemBtn" data-gact="del" title="删除">✕</button>' +
  '</div>';
}
function gsRenderPool() {
  const box = $('#gsPoolList');
  if (!box) return;
  if (!gsState.pool.length) {
    box.innerHTML = '<div class="gsEmptyHint">存放区是空的<br>用上面的「＋ 三角 / 四角 / 五角 / 随机」生成，或点「自定义」指定属性</div>';
    return;
  }
  box.innerHTML = gsState.pool.map(gsGemCardHtml).join('');
}
function gsRenderEquip() {
  const box = $('#gsSlots');
  if (!box) return;
  const st = gsState, sel = gsSelGem();
  const cand = [];
  if (sel) for (let i = 0; i < st.holes; i++) if (st.slots[i] && gsCanEat(sel, st.slots[i])) cand.push(i);
  let h = '';
  for (let i = 0; i < st.holes; i++) {
    const g = st.slots[i];
    if (!g) {
      h += '<div class="gsSlot empty" data-i="' + i + '">' +
        '<div class="gsSlotHd"><span class="gsSlotNo">孔 ' + (i + 1) + '</span>' +
        '<span class="gsSlotEmpty">空孔 · 待镶嵌</span></div></div>';
      continue;
    }
    const t = gsType(g.type);
    const isCand = cand.indexOf(i) >= 0;
    const isTarget = isCand && st.target === i;
    h += '<div class="gsSlot' + (isCand ? ' eat' : '') + (isTarget ? ' target' : '') +
      (gsFlash === i ? ' hit' : '') + '" data-i="' + i + '">' +
      '<div class="gsSlotHd">' +
        '<span class="gsSlotNo">孔 ' + (i + 1) + '</span>' +
        '<span class="gsSlotType">' + t.name + '</span>' +
        '<span class="gsSlotPts">' + gsTotal(g) + ' 点</span>' +
        (isCand ? '<span class="gsSlotBadge ok">' + (isTarget ? '已指定顶掉' : '可顶掉') + '</span>'
                : (sel ? '<span class="gsSlotBadge no">不可顶掉</span>' : '')) +
      '</div>' + gsAttrsHtml(g) + '</div>';
  }
  box.innerHTML = h;
  gsFlash = -1;
}
function gsRenderPending() {
  const box = $('#gsPending');
  if (!box) return;
  const st = gsState, g = gsSelGem();
  if (!g) {
    box.innerHTML = '<div class="gsPendingEmpty">点左侧存放区的宝石卡片选中，装备孔位会显示「可顶掉 / 不可顶掉」</div>';
    return;
  }
  const t = gsType(g.type);
  const full = st.slots.slice(0, st.holes).every(Boolean);
  const cand = st.slots.slice(0, st.holes).filter(x => x && gsCanEat(g, x)).length;
  let tag;
  if (!full) tag = '<span class="gsPendTag ok">有空孔 → 直接填入</span>';
  else if (cand > 0) tag = '<span class="gsPendTag ok">可顶掉 ' + cand + ' 颗</span>';
  else tag = '<span class="gsPendTag warn">无可顶掉 → 随机镶嵌</span>';
  box.innerHTML = '<div class="gsPendingRow">' +
    '<span class="gsPendingLab">待镶嵌</span>' +
    '<img class="gsPendIc" src="' + gsIcon(t) + '" alt="" onerror="this.onerror=null;this.src=\'/icon/no_icon.png\'">' +
    '<span class="gsPendName">' + t.name + '</span>' + gsAttrsHtml(g) +
    '<span class="gsPendSum">' + gsTotal(g) + ' 点</span>' + tag +
    '<button class="btn mini primary" id="gsInlaySel">镶嵌</button>' +
    '<button class="btn mini" id="gsSelClear">取消</button>' +
  '</div>';
}
function gsGemSummary(g) {
  const t = gsType(g.type);
  return t.name + '（' + gsAttrs(g).map(a => esc(a.name) + ' ' + (Number(a.points) || 0)).join('、') + '）';
}
function gsRenderLog() {
  const box = $('#gsLog');
  if (!box) return;
  const st = gsState;
  if (!st.log.length) {
    box.innerHTML = '<div class="gsEmptyHint" style="padding:18px">还没有镶嵌记录</div>';
    if ($('#gsLogSub')) $('#gsLogSub').textContent = '顶掉 / 随机替换 / 填入空孔都会记在这里';
    return;
  }
  box.innerHTML = st.log.slice(0, 20).map(e => {
    const cls = e.kind === 'eat' ? 'ok' : (e.kind === 'rand' ? 'warn' : 'info');
    return '<div class="gsLogRow"><span class="gsLogT">' + esc(e.t || '') + '</span>' +
      '<span class="gsLogTag ' + cls + '">' + esc(e.kindName || '') + '</span>' +
      '<span class="gsLogX">' + e.html + '</span></div>';
  }).join('');
  if ($('#gsLogSub')) $('#gsLogSub').textContent = '最近 ' + Math.min(st.log.length, 20) + ' 条 · 共 ' + (st.stat.rolls || 0) + ' 次镶嵌';
}
function gsRender() {
  gsEnsure();
  const st = gsState;
  const filled = st.slots.slice(0, st.holes).filter(Boolean).length;
  if ($('#gsHoles')) $('#gsHoles').textContent = String(st.holes);
  if ($('#gsFilled')) $('#gsFilled').textContent = filled + '/' + st.holes;
  if ($('#gsPoolCnt')) $('#gsPoolCnt').textContent = String(st.pool.length);
  if ($('#gsRollCnt')) $('#gsRollCnt').textContent = String(st.stat.rolls || 0);
  if ($('#gsRollSub')) $('#gsRollSub').textContent = '顶掉 ' + (st.stat.eat || 0) + ' · 随机 ' + (st.stat.rand || 0);
  if ($('#gsEquipSub')) $('#gsEquipSub').textContent = '孔位 ' + st.holes + ' · 已镶嵌 ' + filled + '/' + st.holes;
  $$('#gsHoleSeg button').forEach(b => b.classList.toggle('on', Number(b.dataset.holes) === st.holes));
  gsRenderPool();
  gsRenderEquip();
  gsRenderPending();
  gsRenderLog();
  gsBindDynamic();
}

/* ---------------- 操作 ---------------- */
function gsLogPush(kind, kindName, html) {
  const d = new Date();
  const two = n => ('0' + n).slice(-2);
  gsState.log.unshift({ t: two(d.getHours()) + ':' + two(d.getMinutes()) + ':' + two(d.getSeconds()),
                        kind: kind, kindName: kindName, html: html });
  if (gsState.log.length > GS_MAX_LOG) gsState.log.length = GS_MAX_LOG;
}
/* 镶嵌：空孔优先 → 可顶掉（必吞）→ 无可顶掉则随机替换 */
function gsInlay(gem, src) {
  gsEnsure();
  if (!gem) { toast('先点选一颗宝石'); return; }
  const st = gsState;
  const full = st.slots.slice(0, st.holes).every(Boolean);
  let idx = -1, kind = 'fill';
  if (!full) {
    idx = st.slots.slice(0, st.holes).findIndex(x => !x);
    st.slots[idx] = gem;
    gsLogPush('fill', '填入', gsGemSummary(gem) + ' → 填入 <b>孔 ' + (idx + 1) + '</b>（空孔）');
    toast('已填入 孔 ' + (idx + 1));
  } else {
    const cand = [];
    for (let i = 0; i < st.holes; i++) if (st.slots[i] && gsCanEat(gem, st.slots[i])) cand.push(i);
    if (cand.length) {
      idx = (st.target >= 0 && cand.indexOf(st.target) >= 0) ? st.target : cand[0];
      kind = 'eat';
      const old = st.slots[idx];
      st.slots[idx] = gem;
      gsLogPush('eat', '顶掉', gsGemSummary(gem) + ' → 顶掉 <b>孔 ' + (idx + 1) + '</b> 的 ' + gsGemSummary(old));
      toast('已顶掉 孔 ' + (idx + 1));
    } else {
      idx = Math.floor(Math.random() * st.holes);
      kind = 'rand';
      const old = st.slots[idx];
      st.slots[idx] = gem;
      gsLogPush('rand', '随机', gsGemSummary(gem) + ' → 无可顶掉宝石，随机替换 <b>孔 ' + (idx + 1) + '</b> 的 ' + gsGemSummary(old));
      toast('随机镶嵌：孔 ' + (idx + 1) + ' 被替换');
    }
  }
  st.stat.rolls = (st.stat.rolls || 0) + 1;
  if (kind === 'eat') st.stat.eat = (st.stat.eat || 0) + 1;
  else if (kind === 'rand') st.stat.rand = (st.stat.rand || 0) + 1;
  if (src && src.src === 'pool') st.pool = st.pool.filter(g => g.id !== gem.id);
  st.sel = null;
  st.target = -1;
  gsFlash = idx;
  gsSave();
  gsRender();
}
function gsAddRandom(typeKey) {
  gsEnsure();
  if (typeKey !== 'tri' && typeKey !== 'quad' && typeKey !== 'penta') {
    typeKey = GS_TYPE_KEYS[Math.floor(Math.random() * GS_TYPE_KEYS.length)];
  }
  if (gsState.pool.length >= GS_MAX_POOL) { toast('存放区最多 ' + GS_MAX_POOL + ' 颗，先删几颗'); return; }
  const g = gsMake(typeKey, gsRoll(typeKey));
  gsState.pool.push(g);
  gsState.sel = { src: 'pool', id: g.id };
  gsState.target = -1;
  gsSave(); gsRender();
  toast('已生成 ' + gsType(typeKey).name + '：' + gsTotal(g) + ' 点');
}
function gsInlaySel() {
  const g = gsSelGem();
  if (!g) { toast('先点选一颗宝石'); return; }
  gsInlay(g, gsState.sel);
}
function gsRemoveGem(id) {
  gsEnsure();
  gsState.pool = gsState.pool.filter(g => g.id !== id);
  if (gsState.sel && gsState.sel.src === 'pool' && gsState.sel.id === id) gsState.sel = null;
  gsState.target = -1;
  gsSave(); gsRender();
}
async function gsSetHoles(n) {
  gsEnsure();
  if (n !== 2 && n !== 3) return;
  if (n === gsState.holes) return;
  if (n === 2 && gsState.slots[2]) {
    if (!(await nkConfirm('切到 2 孔会把孔 3 的宝石收进存放区（满了则丢弃），继续？'))) return;
    if (gsState.pool.length < GS_MAX_POOL) gsState.pool.push(gsState.slots[2]);
    else toast('存放区已满，孔 3 的宝石已丢弃');
    gsState.slots[2] = null;
  }
  gsState.holes = n;
  gsState.target = -1;
  gsSave(); gsRender();
}
async function gsFillEquip() {
  gsEnsure();
  if (!(await nkConfirm('随机生成 ' + gsState.holes + ' 颗五角宝石覆盖当前装备宝石（原宝石不保留），继续？'))) return;
  gsState.slots = [null, null, null];
  for (let i = 0; i < gsState.holes; i++) gsState.slots[i] = gsMake('penta', gsRoll('penta', 3));
  gsState.sel = null; gsState.target = -1;
  gsSave(); gsRender();
  toast('已随机生成装备宝石');
}
async function gsClearEquip() {
  gsEnsure();
  const n = gsState.slots.filter(Boolean).length;
  if (!n) { toast('装备上没有宝石'); return; }
  if (!(await nkConfirm('清空装备上的 ' + n + ' 颗宝石？会收进存放区（满了则丢弃）'))) return;
  let dropped = 0;
  gsState.slots.forEach(g => {
    if (!g) return;
    if (gsState.pool.length < GS_MAX_POOL) gsState.pool.push(g); else dropped++;
  });
  gsState.slots = [null, null, null];
  gsState.sel = null; gsState.target = -1;
  gsSave(); gsRender();
  toast(dropped ? ('已清空，' + dropped + ' 颗因存放区已满被丢弃') : '已清空装备（宝石收进存放区）');
}

/* ---------------- 自定义宝石 ---------------- */
function gsOpenEditor() {
  gsEnsure();
  gsEditor = { type: 'penta', rows: [{ name: '', points: 0 }, { name: '', points: 0 }, { name: '', points: 0 }] };
  gsRenderEditor();
  const m = $('#gsEditor');
  if (m) m.classList.add('on');
}
function gsEditorTypesHtml() {
  const defs = [['tri', '三角 · 单条 1–3，总值 ≤ 5'], ['quad', '四角 · 单条 2–6，总值 ≤ 10'], ['penta', '五角 · 单条 3–6，总值 ≤ 12']];
  return defs.map(d => '<button data-gt="' + d[0] + '"' + (gsEditor.type === d[0] ? ' class="on"' : '') + '>' + d[1] + '</button>').join('');
}
function gsEditorRowsHtml() {
  const t = gsType(gsEditor.type);
  const cats = gsCats();
  let h = '';
  gsEditor.rows.forEach((r, i) => {
    let opts = '<option value="">— 选择属性 —</option>';
    cats.forEach(c => {
      opts += '<optgroup label="' + esc(c.name) + '">' + (c.gems || []).map(g =>
        '<option value="' + esc(g) + '"' + (g === r.name ? ' selected' : '') + '>' + esc(g) + '</option>').join('') +
        '</optgroup>';
    });
    h += '<div class="gsEdRow">' +
      '<select data-gi="' + i + '">' + opts + '</select>' +
      '<input type="number" data-gi="' + i + '" min="' + t.minPts + '" max="' + t.maxPts + '" value="' + (Number(r.points) || 0) + '">' +
      '<span class="gsEdUnit">点（' + t.minPts + '–' + t.maxPts + '）</span>' +
    '</div>';
  });
  return h;
}
function gsEditorCheck() {
  if (!gsEditor) return { ok: false, err: '' };
  const t = gsType(gsEditor.type);
  const filled = gsEditor.rows.filter(r => r.name);
  const names = filled.map(r => r.name);
  const dup = names.some((n, i) => names.indexOf(n) !== i);
  const sum = filled.reduce((s, r) => s + (Number(r.points) || 0), 0);
  let err = '';
  if (!filled.length) err = '至少选 1 条属性';
  else if (dup) err = '属性不能重复';
  else if (gsEditor.type === 'tri' && filled.length === 1 && Number(filled[0].points) !== 3)
    err = '三角只有 1 条属性时必定是 3 点';
  else if (filled.some(r => !(Number(r.points) >= t.minPts && Number(r.points) <= t.maxPts)))
    err = '每条属性点数需在 ' + t.minPts + '–' + t.maxPts + ' 之间';
  else if (sum > t.maxSum) err = '属性总值 ' + sum + ' 超过上限 ' + t.maxSum;
  return { ok: !err, err: err, filled: filled, sum: sum };
}
function gsRenderEditor() {
  if (!gsEditor) return;
  const t = gsType(gsEditor.type);
  const tp = $('#gsEdType'), rows = $('#gsEdRows'), hint = $('#gsEdHint'), err = $('#gsEdErr'), add = $('#gsEdAdd');
  if (tp) tp.innerHTML = gsEditorTypesHtml();
  if (rows) rows.innerHTML = gsEditorRowsHtml();
  const ck = gsEditorCheck();
  if (hint) hint.innerHTML = '类型「' + t.name + '」· 合计 <b>' + (ck.sum || 0) + '</b> / ' + t.maxSum + ' 点' +
    (ck.filled ? ' · ' + ck.filled.length + ' 条属性' : '');
  if (err) err.textContent = ck.ok ? '' : ck.err;
  if (add) add.disabled = !ck.ok;
  if (tp) $$('#gsEdType button').forEach(b => { b.onclick = () => { gsEditor.type = b.dataset.gt; gsRenderEditor(); }; });
  if (rows) {
    $$('#gsEdRows select').forEach(s => {
      s.onchange = () => {
        const i = Number(s.dataset.gi);
        gsEditor.rows[i].name = s.value;
        if (!gsEditor.rows[i].points) gsEditor.rows[i].points = gsType(gsEditor.type).minPts;
        gsRenderEditor();
      };
    });
    $$('#gsEdRows input').forEach(inp => {
      inp.onchange = () => {
        const i = Number(inp.dataset.gi);
        gsEditor.rows[i].points = Number(inp.value) || 0;
        gsRenderEditor();
      };
    });
  }
}
function gsEditorRandomFill() {
  if (!gsEditor) return;
  const attrs = gsRoll(gsEditor.type);
  gsEditor.rows = [0, 1, 2].map(i => attrs[i] ? { name: attrs[i].name, points: attrs[i].points } : { name: '', points: 0 });
  gsRenderEditor();
}
function gsEditorAdd() {
  if (!gsEditor) return;
  const ck = gsEditorCheck();
  if (!ck.ok) { if ($('#gsEdErr')) $('#gsEdErr').textContent = ck.err || '填完再点'; return; }
  gsEnsure();
  if (gsState.pool.length >= GS_MAX_POOL) { toast('存放区已满（' + GS_MAX_POOL + ' 颗）'); return; }
  const g = gsMake(gsEditor.type, gsEditor.rows.filter(r => r.name));
  gsState.pool.push(g);
  gsState.sel = { src: 'pool', id: g.id };
  gsState.target = -1;
  const m = $('#gsEditor');
  if (m) m.classList.remove('on');
  gsSave(); gsRender();
  toast('已加入存放区：' + gsType(g.type).name + ' ' + gsTotal(g) + ' 点');
}

/* ---------------- 绑定 ---------------- */
function gsBind() {
  if (gsBound) return;
  gsBound = true;
  $$('#tool-gemsim .gsAddRow button[data-gsadd]').forEach(b => { b.onclick = () => gsAddRandom(b.dataset.gsadd); });
  const custom = $('#gsCustom'); if (custom) custom.onclick = gsOpenEditor;
  const fill = $('#gsFillRand'); if (fill) fill.onclick = gsFillEquip;
  const clear = $('#gsClearEquip'); if (clear) clear.onclick = gsClearEquip;
  const clr = $('#gsClearLog');
  if (clr) clr.onclick = async () => {
    if (!gsState.log.length) { toast('还没有记录'); return; }
    if (!(await nkConfirm('清空镶嵌记录？'))) return;
    gsState.log = []; gsSave(); gsRender();
  };
  $$('#gsHoleSeg button').forEach(b => { b.onclick = () => gsSetHoles(Number(b.dataset.holes)); });
  const edClose = $('#gsEdClose'); if (edClose) edClose.onclick = () => $('#gsEditor').classList.remove('on');
  const edCancel = $('#gsEdCancel'); if (edCancel) edCancel.onclick = () => $('#gsEditor').classList.remove('on');
  const edRand = $('#gsEdRand'); if (edRand) edRand.onclick = gsEditorRandomFill;
  const edAdd = $('#gsEdAdd'); if (edAdd) edAdd.onclick = gsEditorAdd;
  const ed = $('#gsEditor');
  if (ed) ed.onclick = (e) => { if (e.target === ed) ed.classList.remove('on'); };
}
function gsBindDynamic() {
  $$('#gsPoolList .gsGem').forEach(el => {
    const id = Number(el.dataset.gid);
    el.onclick = (ev) => {
      const act = ev.target && ev.target.closest ? ev.target.closest('[data-gact]') : null;
      if (act) {
        const gem = gsState.pool.find(g => g.id === id);
        if (!gem) return;
        if (act.dataset.gact === 'del') gsRemoveGem(id);
        else gsInlay(gem, { src: 'pool', id: id });
        return;
      }
      gsState.sel = { src: 'pool', id: id };
      gsState.target = -1;
      gsRender();
    };
  });
  $$('#gsSlots .gsSlot').forEach(el => {
    if (el.classList.contains('empty')) return;
    el.onclick = () => {
      const i = Number(el.dataset.i);
      const g = gsSelGem();
      if (!g) { toast('先点选一颗待镶嵌的宝石'); return; }
      if (!gsState.slots[i] || !gsCanEat(g, gsState.slots[i])) { toast('这颗宝石不可被顶掉'); return; }
      gsState.target = (gsState.target === i ? -1 : i);
      gsRender();
    };
  });
  const inlaySel = $('#gsInlaySel'); if (inlaySel) inlaySel.onclick = gsInlaySel;
  const selClear = $('#gsSelClear');
  if (selClear) selClear.onclick = () => { gsState.sel = null; gsState.target = -1; gsRender(); };
}

async function loadGemSim() {
  if (!giMeta || !Array.isArray(giMeta.categories) || !giMeta.categories.length) {
    try {
      const d = await api('/api/gem/inlay/meta');
      if (d && Array.isArray(d.categories) && d.categories.length) giMeta = d;
    } catch(e) {}
  }
  if (!gsState) gsLoad();
  gsEnsure();
  gsRender();
  gsBind();
}

