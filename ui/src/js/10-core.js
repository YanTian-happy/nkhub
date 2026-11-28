/* ==================== 基础工具 ==================== */
const $ = s => document.querySelector(s);
const $$ = s => Array.from(document.querySelectorAll(s));
const nf = n => (n == null ? 0 : Number(n)).toLocaleString();
/* v0.23.05：把毫秒时间戳格式化成侧栏用的「MM-dd HH:mm」 */
const fmtSeen = ms => {
  const d = new Date(Number(ms));
  if (isNaN(d.getTime())) return '';
  const p = n => String(n).padStart(2, '0');
  return p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' + p(d.getHours()) + ':' + p(d.getMinutes());
};

/* v0.27：私域原点换算已移除（设置项与 localStorage 键一并删除），坐标一律按报文原值显示。 */
function dispCoord(coord) { return coord || ''; }
const esc = s => String(s == null ? '' : s).replace(/[&<>"]/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));

async function api(path, opt) {
  const r = await fetch(path, opt);
  if (!r.ok) throw new Error('HTTP ' + r.status);
  const t = await r.text();
  try { return JSON.parse(t); } catch(e) { return t; }
}
function post(path, body) {
  return api(path, { method:'POST', headers:{'Content-Type':'application/json'}, body: JSON.stringify(body || {}) });
}

let toastTimer = null;
function toast(msg) {
  const t = $('#toast');
  if (!t) return;
  t.textContent = msg;
  t.classList.add('on');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove('on'), 2400);
}

// 图标 URL 的缓存键：WebView2 会把占位图按 24h 缓存住，图标修好后同 URL 仍拿旧的空槽，
// 所以 URL 上带一个键；以后替换图标资源时 bump 这个值即可强制刷新。
const ICON_CACHE_KEY = '20261113a';
function ico(name, size) {
  const src = '/icon/' + encodeURIComponent(name || 'no_icon.png') + '?k=' + ICON_CACHE_KEY;
  // 注意：不传 size 时不能写 inline width/height，否则会盖掉 applyIconSize 设置的 CSS 变量，
  // 导致「设置 → 图标大小」完全无效（这是之前的 BUG）。
  const st = size ? (' style="width:' + size + 'px;height:' + size + 'px"') : '';
  return '<img class="it"' + st + ' src="' + src +
         '" onerror="this.onerror=null;this.src=\'/icon/no_icon.png\'" alt="">';
}

/* ==================== 图标尺寸 ==================== */
const SIZE_STEPS = [{px:40,label:'小 40px'},{px:56,label:'中 56px'},{px:72,label:'大 72px'}];
function getSetting(k, d) {
  try { const v = localStorage.getItem('nk_set_' + k); return v === null ? d : v; }
  catch(e) { return d; }
}
function setSetting(k, v) {
  try { localStorage.setItem('nk_set_' + k, String(v)); } catch(e) {}
}
function applyIconSize(px) {
  const v = Number(px) > 0 ? Number(px) : 40;
  // 用 CSS 变量控制，所有 .it 图标统一生效；显式传 size 的 ico() 仍用 inline style 覆盖
  try {
    const root = document.documentElement;
    if (root && root.style && root.style.setProperty) {
      root.style.setProperty('--isz', v + 'px');
    }
  } catch(e) {}
  // 清理旧版遗留的 style 标签（老实现会残留，覆盖变量）
  const oldEl = document.getElementById('nkIconSize');
  if (oldEl && oldEl.remove) oldEl.remove();
}

/* ==================== 减少动效 / 后台暂停（2026-11-29） ====================
   低配机 / 远程桌面里 96 处 box-shadow、18 处 backdrop-filter、6 个无限动画会拖帧。
   设置里勾「减少动效」→ html.nk-rm（CSS 把过渡与循环动画压到瞬时）；
   窗口切走 / 最小化 → html.nk-hidden（animation-play-state:paused）。
   没手动设置过时，跟随系统的 prefers-reduced-motion。 */
let reduceMotion = false;
function applyReduceMotion(on, save) {
  reduceMotion = !!on;
  try { document.documentElement.classList.toggle('nk-rm', reduceMotion); } catch (e) {}
  if (save) setSetting('reduceMotion', reduceMotion ? '1' : '0');
}
function initReduceMotion() {
  let saved = '';
  try { saved = getSetting('reduceMotion', ''); } catch (e) {}
  if (saved === '1' || saved === '0') { applyReduceMotion(saved === '1', false); return; }
  let sys = false;
  try { sys = !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches); } catch (e) {}
  applyReduceMotion(sys, false);
}
try {
  document.addEventListener('visibilitychange', function () {
    try { document.documentElement.classList.toggle('nk-hidden', document.hidden); } catch (e) {}
  });
} catch (e) {}

/* ==================== 宝石高亮 ==================== */
const GEM_PALETTE = [{hex:'#e9c97c',name:'金'},{hex:'#c792ea',name:'紫'},{hex:'#7cb3ff',name:'蓝'},{hex:'',name:'无'}];
let gemHi = {};
let gemDefs = [];
const JOB_ORDER = ['骑士','弓箭手','魔导师','召唤师','龙骑士','影刃','猎魔人','占星师'];

function loadGemHi() {
  try { gemHi = JSON.parse(localStorage.getItem('nk_gem_hi') || '{}') || {}; }
  catch(e) { gemHi = {}; }
}
function saveGemHi() {
  try { localStorage.setItem('nk_gem_hi', JSON.stringify(gemHi)); } catch(e) {}
}
function gemChipStyle(name) {
  const c = gemHi[name];
  return c ? ' style="background:' + c + '2e;border-color:' + c + ';color:' + c + '"' : '';
}

/** v4.19：传说装备阶数表 + 戒指技能表（只拉一次） */
let legend = null;
let legendLoading = null;
function ensureLegend() {
  if (legend) return Promise.resolve(legend);
  if (legendLoading) return legendLoading;
  legendLoading = api('/api/legendary').then(d => {
    legend = (d && typeof d === 'object') ? d : {};
    return legend;
  }).catch(() => { legendLoading = null; return null; });
  return legendLoading;
}
/** v4.21：职业基础数值（只拉一次） */
let jobBase = null;
let jobBaseLoading = null;
function ensureJobBase() {
  if (jobBase) return Promise.resolve(jobBase);
  if (jobBaseLoading) return jobBaseLoading;
  jobBaseLoading = api('/api/jobbase').then(d => {
    jobBase = (d && typeof d === 'object') ? d : {};
    return jobBase;
  }).catch(() => { jobBaseLoading = null; return null; });
  return jobBaseLoading;
}
/** 六个职业的倍率 / 免伤 / 卡槽表 */
function jobBaseHtml() {
  if (!jobBase || !jobBase.jobs) return '';
  return jobBase.jobs.map(j =>
    '<div style="margin-bottom:12px"><div class="lgSkillName">' + esc(j.job) + '</div>' +
    (j.note ? '<div style="color:var(--text-3);font-size:11px;margin-bottom:3px">' + esc(j.note) + '</div>' : '') +
    (j.groups || []).map(g =>
      '<div style="color:var(--text-2);font-size:11px;margin:6px 0 2px">' + esc(g.title) + '</div>' +
      '<table class="lgTable"><tbody>' + (g.rows || []).map(r =>
        '<tr><td style="width:38%">' + esc(r.label) + '</td><td>' + esc(r.value) + '</td></tr>').join('') +
      '</tbody></table>').join('') +
    '</div>').join('');
}
/** v4.20：魔灵/召唤物数据（只拉一次） */
let summon = null;
let summonLoading = null;
function ensureSummon() {
  if (summon) return Promise.resolve(summon);
  if (summonLoading) return summonLoading;
  summonLoading = api('/api/summon').then(d => {
    summon = (d && typeof d === 'object') ? d : {};
    return summon;
  }).catch(() => { summonLoading = null; return null; });
  return summonLoading;
}
function legendBase(name) {
  return String(name || '').replace(/[ⅠⅡⅢⅣⅤ]阶(\/[ⅠⅡⅢⅣⅤ]阶)?$/, '').trim();
}
function legendStageOf(name) {
  const m = String(name || '').match(/([ⅠⅡⅢⅣⅤ])阶(\/[ⅠⅡⅢⅣⅤ]阶)?$/);
  return m ? m[1] : '';
}
function isRingItem(r) {
  const s = String((r && r.itemId) || '').toLowerCase();
  return s.indexOf('ring') >= 0 || /戒指|指环/.test(String((r && r.name) || ''));
}
/** 传说装备：阶 / 基础属性 / 固定附魔 + Ⅳ-Ⅴ阶专属技能 */
function legendHtml(r) {
  if (!legend || !r) return '';
  const base = legendBase(r.name);
  const st = legendStageOf(r.name);
  const rows = (legend.stages || {})[base];
  const sk = (legend.skills || {})[base];
  if (!rows && !sk) return '';
  let h = '';
  if (rows) {
    h += '<div style="color:var(--gold);font-size:11px;margin-bottom:4px">传说装备' +
      (st ? ' · ' + st + '阶' : ' · Ⅰ~Ⅴ阶') + '</div>' +
      '<table class="lgTable"><thead><tr><th style="width:44px">阶</th><th>基础属性</th><th>固定附魔</th></tr></thead><tbody>' +
      rows.map(x => '<tr' + (st && x.stage === st ? ' class="cur"' : '') + '>' +
        '<td class="lgStage">' + esc(x.stage + '阶') + '</td>' +
        '<td>' + esc(x.baseStats || '') + '</td>' +
        '<td class="lgEnch">' + esc((x.enchants || []).join(' ')) + '</td></tr>').join('') +
      '</tbody></table>';
    if (!st) h += '<div class="hint" style="margin-top:4px">报文里没带阶，以上为 Ⅰ~Ⅴ 阶全表。</div>';
  }
  if (sk) {
    h += '<div style="margin-top:8px"><span class="lgSkillName">' + esc(sk.skill) + '</span>' +
      (sk.stages ? '<span class="lgSkillNote">' + esc(sk.stages) + '</span>' : '') +
      (sk.note ? '<span class="lgSkillNote">' + esc(sk.note) + '</span>' : '') +
      '<div class="hint" style="margin-top:2px">' + esc(sk.desc || '') + '</div>';
    // v4.20：召唤类专属技能的召唤物倍率
    const sl = (summon && summon.legends) ? summon.legends[sk.skill] : null;
    if (sl) {
      h += '<div style="color:var(--text-3);font-size:11px;margin-top:6px">召唤物 · ' + esc(sl.note || '') + '</div>' +
        '<table class="lgTable"><tbody>' + (sl.rows || []).map(x =>
          '<tr><td>' + esc(x.name || '') + '</td>' +
          '<td>' + esc(x.dmg || '') + '</td>' +
          '<td class="lgStage">' + esc(x.mult ? x.mult + '倍' : '') + '</td>' +
          '<td>' + (x.infusion ? '<span class="tag y" style="font-size:11px">灵能灌注' +
            (x.infusionPct ? ' +' + esc(x.infusionPct) : '') + '</span>' : '') + '</td></tr>').join('') +
        '</tbody></table>';
      if (summon.infusion) h += '<div class="hint" style="margin-top:3px">' + esc(summon.infusion) + '</div>';
    }
    h += '</div>';
  }
  return h ? '<div style="margin-bottom:12px">' + h + '</div>' : '';
}
/** 戒指技能一览（就地展开，不替换物品详情） */
function ringSkillHtml() {
  if (!legend || !legend.ringSkills) return '';
  return Object.keys(legend.ringSkills).map(k =>
    '<div style="margin-bottom:10px"><div class="lgSkillName">' + esc(k) + '</div>' +
    (legend.ringSkills[k] || []).map(x =>
      '<div style="margin:2px 0"><span class="tag" style="margin-right:6px">' + esc(x.lv) + '</span>' +
      '<span style="color:var(--text-2)">' + esc(x.desc || '') + '</span>' +
      (x.cd ? ' <span class="tag y" style="font-size:11px">' + esc(x.cd) + '</span>' : '') + '</div>').join('') +
    '</div>').join('');
}
/** v4.18：词条定义（名称/职业/说明）只拉一次，物品详情与高亮面板共用 */
let gemDefsLoading = null;
function ensureGemDefs() {
  if (gemDefs.length) return Promise.resolve(gemDefs);
  if (gemDefsLoading) return gemDefsLoading;
  gemDefsLoading = api('/api/gem/effects').then(d => {
    if (Array.isArray(d)) gemDefs = d.map(x => (typeof x === 'string') ? { name: x, job: '通用' } : x);
    return gemDefs;
  }).catch(() => {
    gemDefsLoading = null;
    return gemDefs;
  });
  return gemDefsLoading;
}

/* 宝石高亮面板（v4.59：分组/外观对齐「选择宝石属性」选择器） */
let gemHiCats = null;          // /api/gem/inlay/meta 的分类：物理输出/法师输出/骑士/治疗/其他
let gemHiCatsLoading = null;
let gemHiCatsError = false;
function ensureGemHiCats() {
  if (gemHiCats && gemHiCats.length) return Promise.resolve(gemHiCats);
  if (giMeta && Array.isArray(giMeta.categories) && giMeta.categories.length) {
    gemHiCats = giMeta.categories;       // 百宝箱里已经拉过就直接复用
    return Promise.resolve(gemHiCats);
  }
  if (gemHiCatsLoading) return gemHiCatsLoading;
  gemHiCatsError = false;
  gemHiCatsLoading = api('/api/gem/inlay/meta').then(d => {
    gemHiCats = (d && Array.isArray(d.categories)) ? d.categories : [];
    if (!gemHiCats.length) { gemHiCatsLoading = null; gemHiCatsError = true; }
    return gemHiCats;
  }).catch(() => { gemHiCatsLoading = null; gemHiCatsError = true; return []; });
  return gemHiCatsLoading;
}

function openGemHi() {
  ensureGemDefs().catch(() => {});
  ensureGemHiCats().then(() => { renderGemHiFilter(); renderGemHiList(); }).catch(() => {});
  renderGemHiFilter();
  renderGemHiList();
  $('#gemHiModal').classList.add('on');
}

function renderGemHiFilter() {
  const sel = $('#gemHiFilter');
  if (!sel) return;
  const cur = sel.value || 'all';
  sel.innerHTML = '<option value="all">全部属性</option>' +
    (gemHiCats || []).map(c => '<option value="' + esc(c.name) + '">' + esc(c.name) + '</option>').join('');
  sel.value = (gemHiCats || []).some(c => c.name === cur) ? cur : 'all';
}

function gemHiChipHtml(name) {
  const c = gemHi[name] || '';
  return '<span class="giChip gemHiChip' + (c ? ' on' : '') + '" data-n="' + esc(name) + '"' +
    (c ? ' style="border-color:' + c + ';color:' + c + ';background:' + c + '26"' : '') +
    '>' + esc(name) + '</span>';
}

function renderGemHiList() {
  const box = $('#gemHiBody');
  if (!box) return;
  const cats = gemHiCats || [];
  const cat = ($('#gemHiFilter') || {}).value || 'all';
  if (!cats.length) {
    box.innerHTML = '<div class="hint" style="padding:16px;text-align:center">' +
      (gemHiCatsError ? '分类表没读到（gem_inlay.json），稍后重试' : '正在读取分类…') + '</div>';
    return;
  }
  const known = {};
  cats.forEach(c => (c.gems || []).forEach(g => { known[g] = 1; }));
  let h = '';
  cats.forEach(c => {
    if (cat !== 'all' && cat !== c.name) return;
    const gems = c.gems || [];
    if (!gems.length) return;
    h += '<div class="giCat"><div class="giCatHd gemHiCatHd">' + esc(c.name) +
      '<span class="gemHiCnt">' + gems.length + ' 个</span></div><div class="giCatChips">' +
      gems.map(gemHiChipHtml).join('') + '</div></div>';
  });
  // 兜底：词条表里有、分类表没收录的（正常情况下 0 条）
  const extra = gemDefs.map(d => d.name).filter(n => n && !known[n]);
  if (extra.length && cat === 'all') {
    h += '<div class="giCat"><div class="giCatHd gemHiCatHd">未分类' +
      '<span class="gemHiCnt">' + extra.length + ' 个</span></div><div class="giCatChips">' +
      extra.map(gemHiChipHtml).join('') + '</div></div>';
  }
  h += '<div class="gemHiTip">点词条选颜色：' +
    '<b style="color:#e9c97c">金</b> / <b style="color:#c792ea">紫</b> / ' +
    '<b style="color:#7cb3ff">蓝</b> / 无。设置后箱子页和宝石属性选择器里的同一词条都按这个颜色高亮。</div>';
  box.innerHTML = h;
  $$('#gemHiBody .gemHiChip').forEach(chip => chip.onclick = (ev) => {
    ev.stopPropagation();          // 不冒泡到 document，否则下面的“点外面收起”会立刻关掉选色板
    showGemPicker(ev, chip.dataset.n);
  });
}

function showGemPicker(ev, name) {
  const p = $('#gemPicker');
  p.innerHTML = GEM_PALETTE.map(c =>
    '<span class="gpick' + ((gemHi[name] || '') === c.hex ? ' on' : '') + '" data-hex="' + c.hex + '"' +
    (c.hex ? ' style="background:' + c.hex + '2e;border-color:' + c.hex + ';color:' + c.hex + '"' : '') +
    '>' + c.name + '</span>').join('');
  p.style.display = 'flex';
  const r = ev.target.getBoundingClientRect();
  const ph = p.offsetHeight || 44;
  p.style.left = Math.min(window.innerWidth - 210, Math.max(8, r.left)) + 'px';
  p.style.top = ((r.bottom + 6 + ph > window.innerHeight - 8)
    ? Math.max(8, r.top - ph - 6) : (r.bottom + 6)) + 'px';
  p.querySelectorAll('.gpick').forEach(g => g.onclick = (e2) => {
    e2.stopPropagation();
    const hex = g.dataset.hex;
    if (hex) gemHi[name] = hex; else delete gemHi[name];
    saveGemHi();
    p.style.display = 'none';
    renderGemHiList();
  });
}

/* ==================== 物品渲染 ==================== */
/* v0.15.3：单箱视图的主行把附魔放到物品列中部（原来挤在名字下面，右侧一大片空区没人用）
   v0.15.4：不再显示「附魔」二字，属性拆成独立 span（窄窗按每行两条排，见 .enlist 媒体查询） */
function enchantBlockHtml(r) {
  if (!r.enchants || !r.enchants.length) return '';
  return '<div class="encol"><div class="enlist">' +
    r.enchants.map(e => '<span>' + esc(e.name) + '</span>').join('') + '</div></div>';
}
function itemMeta(r, skipEnchant) {
  let h = '';
  // v0.10.13：词条已从 field6（重复）正确解析，名字取自 enchant_map（带等级，如 坚固Ⅲ）
  // v0.15.3：单箱视图主行传 skipEnchant=true，附魔改由 enchantBlockHtml() 渲染到物品列中部
  // v0.15.4：去掉「附魔」二字，只留属性本身
  if (!skipEnchant && r.enchants && r.enchants.length)
    h += '<div class="meta en">' + r.enchants.map(e => esc(e.name)).join(' ') + '</div>';
  // v0.10.13：耐久按 v2.2 显示原值（数字越大越破），后面跟一条「剩余」进度条
  if (r.durableWorn > 0) {
    const left = Math.max(0, 65535 - r.durableWorn);
    const pct = Math.max(0, Math.min(100, Math.round(left * 100 / 65535)));
    let cls = pct <= 10 ? 'dur low' : (pct <= 30 ? 'dur mid' : 'dur');
    h += '<div class="meta ' + cls + '" title="65535 - 已损耗值 = 剩余">' +
         '耐久 ' + nf(r.durableWorn) +
         ' <span class="durbar"><i style="width:' + pct + '%"></i></span> ' + pct + '%</div>';
  } else if (r.equip && r.equip.needAppraise) {
    h += '<div class="meta needap">需要在附魔台鉴定（无附魔）</div>';
  } else if (r.equip && r.equip.baseAttr) {
    h += '<div class="meta base">' + esc(r.equip.baseAttr) + '</div>';
  }
  return h;
}
function itemCell(r) {
  const unknown = !r.name || r.name === r.itemId;
  return '<td class="cellName"><div class="icell">' + ico(r.icon) +
         '<div class="namewrap"><div class="nm">' + esc(unknown ? '未知道具' : r.name) + '</div>' +
         (unknown ? '<div class="meta" style="opacity:.65">' + esc(r.itemId || '') + '</div>' : '') +
         itemMeta(r, true) + '</div>' + enchantBlockHtml(r) + '</div></td>';
}
/* v4.18：宝石行渲染（列表列与物品详情共用） */
function gemRowsHtml(gemList, opts) {
  const o = opts || {};
  let h = '';
  (gemList || []).forEach((g, i) => {
    const eff = g.effects || [];
    const chips = eff.length
      ? eff.map((e, k) => {
          // v0.10.15：没有名字映射时显示 #id LvN，避免出现「6 3」这种裸数字
          const lbl = e.name ? (e.name + (e.level || '')) : ('#' + e.id + (e.level ? ' Lv' + e.level : ''));
          return '<span class="gchap"' + gemChipStyle(e.name) +
            (o.click ? ' data-g="' + i + '" data-e="' + k + '"' : '') + '>' + esc(lbl) + '</span>';
        }).join('')
      : '<span class="gchap" style="opacity:.6">未记录词条</span>';
    h += '<div class="gemline">' +
         (o.index === false ? '' : '<span class="gemindex">' + (i + 1) + '</span>') +
         '<span class="gemname">' + esc(g.name || ('宝石 #' + g.gem_id)) + '</span>' + chips + '</div>';
  });
  return h;
}
function gemCell(r) {
  const gs = (r && r.gemList) || [];
  if (!gs.length) return '<td class="gemcell">-</td>';
  return '<td class="gemcell">' + gemRowsHtml(gs) + '</td>';
}

/* ==================== 物品聚合卡片 ==================== */
/** v3.51：把数量拆成「组.余数」，例 16318 -> 164.82（每组 99） */
const STACK_SIZE = 99;
// v3.53：装备/武器/工具/戒指/宝石不可堆叠
// v0.10.08：ring 改成 _ring_/_ring$，避免误伤 ring_base_material_03（蓝塔菲石，是材料可堆叠）
const NO_STACK_PAT = /weaponry:|armory:|tool_|_tool|_ring_|_ring$|necklace|hairdress|gemstone|jewel|trinket|cloak|belt|_armor|armor_|_sword|_bow|_staff|_axe|_pickaxe|_shovel/;
function isStackable(itemId, count) {
  if (!itemId) return false;
  if (NO_STACK_PAT.test(String(itemId).toLowerCase())) return false;
  // v0.10.08：去掉 count<=1 的判断。材料只有 1 个时也应该和同名物品合并成一行，
  // 否则一格一个蓝塔菲石会显示成十几行「1 格」。
  return true;
}
function stackBreakdown(total, slots) {
  const n = Number(total) || 0;
  if (!n) return '';
  const groups = n / STACK_SIZE;
  const whole = Math.floor(groups);
  const frac = Math.round((groups - whole) * 100) / 100;
  const txt = whole + (frac > 0 ? '.' + String(Math.round((groups - whole) * 100)).padStart(2, '0') : '.00');
  return txt + ' 组' + (slots ? ' / ' + nf(slots) + ' 格' : '');
}

let expandedGroups = new Set();

/* v3.58：SSE 实时推送——抓到箱子立即刷新，不用等轮询 */
let evtSrc = null;
let liveOn = false;        // v0.12.5：实时通道是否在线；轮询只作为断线兜底
function setLive(on) {
  liveOn = !!on;
  const chip = $('#liveChip'), txt = $('#liveState');
  if (txt) txt.textContent = on ? '实时·已连接' : '实时·断开';
  if (chip) { chip.style.opacity = on ? '1' : '.55'; }
}
function setupEvents() {
  if (!window.EventSource) return;
  try { if (evtSrc) evtSrc.close(); } catch(e) {}
  evtSrc = new EventSource('/api/events');
  evtSrc.onopen = () => setLive(true);
  evtSrc.onerror = () => setLive(false);
  // v0.12.5：两类事件分开处理，不再统一「等 400ms 再全量重拉」
  //   box_sync     抓包线程刚看到箱子内容 —— 这时还没导入，只能先置顶 + 闪一下
  //   chest_import 导入已经完成 —— 事件里直接带着「哪些箱子变了」，只刷变了的那个
  const onBoxSync = (ev) => {
    try {
      const d = JSON.parse(ev.data || '{}');
      if (d.cx === undefined) return;
      bumpChest(d.cx + ',' + d.cy + ',' + d.cz);
    } catch(e) {}
  };
  const onChestImport = (ev) => {
    try { applyChestImport(JSON.parse(ev.data || '{}')); } catch(e) {}
  };
  evtSrc.addEventListener('box_sync', onBoxSync);
  evtSrc.addEventListener('chest_import', onChestImport);
  // v0.20：货架落库立刻刷新（和箱子一样走 SSE，不等 6 秒轮询）
  evtSrc.addEventListener('shelf_sync', () => {
    try { if (current === 'shelf') loadShelves(); } catch(e) {}
  });
}

/** v0.12.5：chest_import 增量落地
 *  服务端事件带 changed（完整摘要，通常 1 个）+ seen（坐标+时间，用于重排）。
 *  有 changed 就完全不发 GET /api/chests；只有老服务端 / 删除箱子才走兜底软刷新。
 */
let _importFallbackTimer = null;
function applyChestImport(d) {
  if (!d || typeof d !== 'object') return;
  const changed = Array.isArray(d.changed) ? d.changed : null;
  if (!changed) {
    // 兜底：删除箱子等事件没有增量数据，120ms 后再对齐（原来是固定 400ms）
    clearTimeout(_importFallbackTimer);
    _importFallbackTimer = setTimeout(() => {
      if (current === 'chest' || current === 'home') refreshChestsSoft('');
    }, 120);
    return;
  }
  const seen = Array.isArray(d.seen) ? d.seen : [];
  let dirty = false;
  changed.forEach(c => { if (mergeChestSummary(c)) dirty = true; });
  // seen 只改「最近开过」的时间，用来重排侧栏，不碰明细
  if (seen.length) {
    seen.forEach(s => {
      if (!s || !s.coord) return;
      const c = chestList.find(x => x.coord === s.coord);
      if (c && Number(s.t) > (c.lastSeenMs || 0)) {
        c.lastSeenMs = Number(s.t);
        c.lastSeen = fmtSeen(s.t);   // v0.23.05：别再清空，否则侧栏时间变成空白
      }
    });
    dirty = true;
  }
  if (dirty) { renderChestSide(); renderChestStats(); }
  // 2026-11-29：半包事件（抓包数据比游戏渲染快，槽位还在陆续到）只更新侧栏计数，
  // 不重拉明细；等半包稳定 / 整条收齐后的最终事件再刷新一次，避免「先 43 格、再满箱」闪两次。
  if (d.partial) return;
  if (!curChest) return;
  // v0.23.05：即使这次只是「又开了一次」（seen、内容没变），正在看这个箱子也要重拉一次明细，
  // 否则用户会觉得「开了箱但界面不动」
  const seenCur = seen.some(s => s && curChest && s.coord === curChest.coord);
  if (changed.some(c => c && c.coord === curChest.coord) || seenCur) {
    // 正在看的箱子就是这次变了的 → 立刻拉明细（导入已完成，不会读到旧数据）
    if (chestView === 'one' || current === 'home') requestChestItems();
    else { renderChestChange(); if (current === 'chest') loadAggCards(); }
  } else {
    renderChestChange();
  }
}

/** 把事件里的箱子摘要并进 chestList（整体替换，字段以服务端为准） */
function mergeChestSummary(c) {
  if (!c || !c.coord) return false;
  const i = chestList.findIndex(x => x.coord === c.coord);
  if (i < 0) chestList.push(c);
  else chestList[i] = c;
  if (curChest && curChest.coord === c.coord) curChest = c;
  return true;
}

/** v3.74：抓到箱子时立刻在侧栏置顶并闪一下（不用等网络） */
function bumpChest(coord) {
  const box = $('#sideList');
  if (!box) return;
  const li = box.querySelector('.li[data-c="' + coord + '"]');
  if (!li) return;                       // 新箱子等 400ms 后的正式刷新
  const scroll = box.scrollTop;
  const first = box.querySelector('.li');
  if (first && first !== li) box.insertBefore(li, first);
  box.scrollTop = scroll;                 // 不因置顶而跳动
  const sub = li.querySelector('.s');
  if (sub) {
    const parts = (sub.textContent || '').split(' · ');
    if (parts.length >= 3) { parts[parts.length - 1] = '刚刚'; sub.textContent = parts.join(' · '); }
  }
  li.classList.remove('flash');
  void li.offsetWidth;
  li.classList.add('flash');
}

/** 轻量刷新：保持当前选中的箱子，不闪 */
async function refreshChestsSoft(coord) {
  const box = $('#sideList');
  const scroll = box ? box.scrollTop : 0;
  try { chestList = await api('/api/chests'); } catch(e) { return; }
  if (!Array.isArray(chestList)) chestList = [];
  // v3.78：只刷新数据，不切换用户正在看的箱子
  if (curChest) {
    const same = chestList.find(c => c.coord === curChest.coord);
    if (same) curChest = same;
  }
  if (!curChest && chestList.length) curChest = chestList[0];
  const cc = $('#chCount');
  if (cc) cc.textContent = nf(chestList.length);
  renderChestSide();
  renderChestStats();
  if (box) box.scrollTop = scroll;
  if (current === 'chest') {
    // 只有「正在看的箱子」被更新时才重载明细，否则保持原样
    const viewing = curChest && coord && curChest.coord === coord;
    if (chestView === 'one') { if (viewing || !coord) loadChestItems(); else renderChestChange(); }
    else loadAggCards();
  }
}


/** v3.57：把时间戳转成「几秒前 / 几分钟前 / 几小时前」 */
function agoText(ms) {
  if (!ms || ms <= 0) return '';
  const d = Math.max(0, Date.now() - Number(ms)) / 1000;
  if (d < 60) return '刚刚';
  if (d < 3600) return Math.floor(d / 60) + ' 分钟前';
  if (d < 86400) return Math.floor(d / 3600) + ' 小时前';
  if (d < 86400 * 30) return Math.floor(d / 86400) + ' 天前';
  return Math.floor(d / (86400 * 30)) + ' 个月前';
}

/** 只显示组数，保留两位小数（16318 -> 164.82） */
function groupText(total) {
  const n = Number(total) || 0;
  const g = n / STACK_SIZE;
  return g.toFixed(2) + ' 组';
}

/** 展开/收起某组的子行 */
function applyGroupOpen(tb, key, open) {
  tb.querySelectorAll('tr.grpKid[data-k="' + key + '"]').forEach(k => {
    k.style.display = open ? '' : 'none';
  });
}

function aggCard(r) {
  const pct = r.total > 0 ? Math.min(100, Math.round(r.total * 100 / (r.maxTotal || r.total))) : 0;
  return '<div class="aggCard" data-id="' + esc(r.itemId) + '">' +
      '<div class="acTop">' + ico(r.icon) + '</div>' +   // v4.10：跟随图标大小设置
      '<div class="acName">' + esc(r.name) + '</div>' +
      (r.stackable ? '<div class="acStacks">' + groupText(r.total) + '</div>' : '') +
      '<div class="acNum">' + nf(r.total) + '</div>' +
      '' +  // v4.10：去掉黄色进度条（视觉噪音）
      '<div class="acSub">' + r.chests + ' 个箱子 · ' + r.slots + ' 格' +
        (r.stackable && r.total >= 99 ? ' · <span style="color:var(--gold)">' + Math.floor(r.total/99) + '/组</span>' : '') +
        (r.gems ? ' · 宝石 ' + r.gems : '') + '</div>' +
    '</div>';
}

