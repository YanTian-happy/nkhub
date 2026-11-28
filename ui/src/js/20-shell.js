/* ==================== 页签 ==================== */
/* v4.16：手机版（APK/手机浏览器）只保留总览与账号；箱子/聊天/上号在手机上不可用 */
const IS_MOBILE = (function () {
  try {
    return window.matchMedia('(max-width: 860px)').matches ||
           /Android|iPhone|iPad|iPod|Mobile/i.test(navigator.userAgent || '');
  } catch(e) { return false; }
})();
if (IS_MOBILE) document.documentElement.classList.add('mobile');

let current = 'home';
/* v0.23.00：页面注册表 —— 每个页签一个入口，单页异常不再拖垮整条初始化链 */
const PAGES = {
  home:     { title: '本机数据', enter: null },
  acc:      { title: '账号管理', enter: null },          // 由 routeSide 负责
  chest:    { title: '箱子内容', enter: null },          // 由 routeSide 负责
  shelf:    { title: '货架',     enter: function () { if (!pageFresh('shelf')) loadShelves(); } },
  chat:     { title: '聊天分析', enter: null },
  digboost: { title: '风险层',   enter: function () { if (!pageFresh('digboost')) loadDigBoost(); } },
  box:      { title: '百宝箱',   enter: function () { try { closeBoxTool(); } catch (e) {} } },
  mod:      { title: '插件管理', enter: function () { renderBuiltinPlugins(); loadModules(); } }
};
const PAGE_LOAD_AT = {};
function pageFresh(tab) { return (Date.now() - (PAGE_LOAD_AT[tab] || 0)) < 4000; }
let _booted = false;
let _applyingHash = false;
let pendingChest = null;

function setTabHash(tab) {
  if (_applyingHash) return;
  const h = '#/' + tab;
  try {
    if (location.hash === h) return;
    if (history.replaceState) history.replaceState(null, '', h);
    else location.hash = h;
  } catch (e) {}
}
function parseHash() {
  try {
    const raw = String(location.hash || '').replace(/^#\/?/, '');
    if (!raw) return { tab: '', params: new URLSearchParams('') };
    const qi = raw.indexOf('?');
    return {
      tab: qi < 0 ? raw : raw.slice(0, qi),
      params: new URLSearchParams(qi < 0 ? '' : raw.slice(qi + 1))
    };
  } catch (e) { return { tab: '', params: new URLSearchParams('') }; }
}

/** 切到指定页签（供其它地方跳转用） */
function switchTab(tab) { goTab(tab); }

function goTab(tab, opts) {
  opts = opts || {};
  if (!PAGES[tab]) tab = 'home';
  if (IS_MOBILE && (tab === 'chest' || tab === 'chat')) { toast('手机端不开放该功能'); return; }
  current = tab;
  const btn = $$('#nav button').find(x => x.dataset.tab === tab);
  $$('#nav button').forEach(x => x.classList.toggle('on', x === btn));
  $$('.page').forEach(p => p.classList.remove('on'));
  const pg = $('#page-' + tab);
  if (pg) pg.classList.add('on');
  const t = document.querySelector('.shTitle');
  if (t) t.textContent = PAGES[tab].title;
  // 单页入口失败只影响本页（以前一处抛异常会带走后面所有绑定）
  if (PAGES[tab].enter) {
    try { PAGES[tab].enter(); PAGE_LOAD_AT[tab] = Date.now(); }
    catch (e) { console.error('[page] ' + tab, e); toast('「' + PAGES[tab].title + '」加载失败：' + e.message); }
  }
  routeSide();
  moveNavPill();
  if (!opts.noHash) setTabHash(tab);
  if (tab === 'chest') setTimeout(tryOpenPendingChest, 300);
}

/** 从一个坐标打开箱子（命令面板 / 深链 / 浮窗共用） */
function openChestCoord(coord) {
  if (!coord) return;
  pendingChest = { coord: coord, slot: 0 };
  switchTab('chest');
  setTimeout(tryOpenPendingChest, 200);
}
function tryOpenPendingChest() {
  if (!pendingChest || current !== 'chest') return;
  const p = pendingChest;
  let ch = null;
  try { ch = (chestList || []).find(x => x.coord === p.coord); } catch (e) {}
  if (!ch) { setTimeout(tryOpenPendingChest, 500); return; }
  pendingChest = null;
  try {
    curChest = ch;
    switchChestView('one');
    renderChestSide();
    loadChestItems();
    if (p.slot) setTimeout(() => {
      try {
        const el = document.querySelector('[data-slot="' + p.slot + '"]');
        if (el) el.scrollIntoView({ block: 'center' });
      } catch (e) {}
    }, 600);
  } catch (e) { console.warn('[chest] deep link', e); }
}
function applyHashParams(params) {
  if (!params) return;
  const c = params.get('c');
  if (c) { pendingChest = { coord: c, slot: Number(params.get('s') || 0) }; tryOpenPendingChest(); }
}
/** init 结束后调用：按 URL 的 #/tab 定位，没有就留在总览 */
function applyLocation() {
  _booted = true;
  const h = parseHash();
  if (h.tab && PAGES[h.tab] && h.tab !== current) {
    _applyingHash = true;
    try { goTab(h.tab, { noHash: true }); } finally { _applyingHash = false; }
  }
  applyHashParams(h.params);
}

/** 选中药丸跟着页签走：位置用浏览器的 offsetTop，过冲靠 CSS 的 spring 曲线 */
function moveNavPill() {
  const nav = document.getElementById('nav');
  const pill = document.getElementById('navPill');
  if (!nav || !pill) return;
  const btn = nav.querySelector('button.on');
  if (!btn) { pill.style.opacity = '0'; return; }
  pill.style.opacity = '1';
  pill.style.height = btn.offsetHeight + 'px';
  pill.style.transform = 'translateY(' + btn.offsetTop + 'px)';
}

$$('#nav button').forEach(b => {
  const tab = b.dataset.tab;
  // v4.16：手机端把「箱子内容」「聊天分析」置灰不可点（需要电脑抓包）
  if (IS_MOBILE && (tab === 'chest' || tab === 'chat')) {
    b.classList.add('navOff');
    b.title = '手机端不开放：需要电脑端抓包';
    b.onclick = (ev) => { ev.preventDefault(); ev.stopPropagation(); toast('手机端不开放该功能'); };
    return;
  }
  b.onclick = () => goTab(tab);
});

/* v0.23.00：hash 路由（#/chest?c=坐标&s=槽位），刷新、深链、浮窗跳转都能定位 */
if (typeof window !== 'undefined' && window.addEventListener) {
  window.addEventListener('hashchange', function () {
    if (!_booted) return;
    const h = parseHash();
    if (!h.tab || !PAGES[h.tab] || h.tab === current) return;
    _applyingHash = true;
    try { goTab(h.tab, { noHash: true }); applyHashParams(h.params); }
    finally { _applyingHash = false; }
  });
}

/* 选中药丸首次定位：字体/布局稳定后再量一次，窗口变化时跟随
   （Node 里的 UI 自检没有 rAF / window，这里做兜底） */
if (typeof requestAnimationFrame === 'function') {
  requestAnimationFrame(function(){ moveNavPill(); requestAnimationFrame(moveNavPill); });
} else {
  try { moveNavPill(); } catch (e) {}
}
if (typeof window !== 'undefined' && window.addEventListener) {
  window.addEventListener('resize', function(){ moveNavPill(); });
}

/* ==================== 侧栏 ==================== */
let chestList = [];
let curChest = null;
let accGroups = ['主号','挂机号','江团号'];

function routeSide() {
  if (current === 'acc') loadAccounts();
  // v4.58：账号 / 聊天 / 百宝箱页的左侧栏已删除，只有箱子页和插件页保留侧栏
  const showSide = (current === 'chest' || current === 'mod');
  const side = document.querySelector('.side');
  const shell = document.querySelector('.shell');
  if (side) side.style.display = showSide ? '' : 'none';
  if (shell) shell.classList.toggle('noSide', !showSide);
  const cf = $('#chestFilter');
  if (cf) cf.style.display = (current === 'chest') ? '' : 'none';
  const ceb = $('#btnChestEdit');
  if (ceb) ceb.style.display = (current === 'chest') ? '' : 'none';
  if (current !== 'chest' && chestEditMode) { chestEditMode = false; selChests.clear(); }
  const cbar = $('#chestEditBar');
  if (cbar) cbar.style.display = (current === 'chest' && chestEditMode) ? 'flex' : 'none';
  const titles = {chest:'箱子列表', mod:'插件'};
  $('#sideTitle').textContent = titles[current] || '列表';
  if (current === 'mod') {
    const sl = $('#sideList');
    if (sl) sl.innerHTML = '<div class="empty" style="padding:14px;font-size:11px;color:var(--text-3)">插件列表在右侧，可单独启停 / 卸载</div>';
    $('#sideAction').textContent = '刷新插件';
    $('#sideAction').onclick = loadModules;
    return;
  }
  if (current === 'chest') renderChestSide();
}

// v4.23：总览页的「物品分类」侧栏已删除；这个值只给 loadRank 的默认过滤用
let homeRankFilter = 'all';

const selChests = new Set();

let chestEditMode = false;   // v4.25：箱子列表编辑模式（多选靠点整行，不用小复选框）

function renderChestSide() {
  if (current !== 'chest') return;  // 只在箱子页动侧栏（否则会把别人的分类列换掉）
  const kw = ($('#chestFilter').value || '').trim();
  // v4.32：货架在抓包阶段就丢弃，列表里不用再过滤
  const shelfAll = [];
  // v3.57：最近开过的排最上面（后端已按 lastSeen 倒序，这里再兜一次）
  const rows = chestList
    .filter(c => !kw || (c.label || '').indexOf(kw) >= 0 || (c.coord || '').indexOf(kw) >= 0 || dispCoord(c.coord).indexOf(kw) >= 0)
    .sort((a, b) => (b.lastSeenMs || 0) - (a.lastSeenMs || 0));
  const editBtn = $('#btnChestEdit');
  if (editBtn) {
    editBtn.textContent = chestEditMode ? '退出编辑' : '编辑';
    editBtn.classList.toggle('primary', chestEditMode);
  }
  const bar = $('#chestEditBar');
  if (bar) bar.style.display = (chestEditMode && current === 'chest') ? 'flex' : 'none';
  const cnt = $('#selCount');
  const shelfTip = '';
  if (cnt) cnt.textContent = (selChests.size ? ('已选 ' + selChests.size + ' 个 · 点箱子可取消') : '点箱子选中，再点取消') + (shelfTip ? ' · ' + shelfTip : '');

  const filtered = rows;
  const rowHtml = c => {
    const picked = selChests.has(c.coord);
    const cls = 'li' + (picked ? ' selPicked' : (curChest && curChest.coord === c.coord ? ' on' : ''));
    return '<div class="' + cls + '" data-c="' + esc(c.coord) + '">' +
      (picked ? '<span class="liPicked">✓</span>' : '') +
      '<div class="t"><span>' + (c.color ? '<i class="cdot" style="background:' + esc(c.color) + '"></i>' : '') +
      esc(c.label || '（无标签）') + (c.shelf ? '<span class="tag gray" style="font-size:11px;margin-left:4px">货架</span>' : '') +
      '</span><span class="mono">' + c.itemEntries + '</span></div>' +
      '<div class="s">' + esc(dispCoord(c.coord)) + ' · ' + c.slotCount + ' 格 · ' +
        (c.lastSeenMs ? agoText(c.lastSeenMs) : esc(c.lastSeen || '')) + '</div>' +
    '</div>';
  };
  let listHtml = '';
  // v0.23.07：去掉仓库区域分组，平铺全部箱子
  listHtml = filtered.map(rowHtml).join('');
  $('#sideList').innerHTML = listHtml || '<div class="empty"><div class="ic">∅</div>没有箱子</div>';

  $$('#sideList .li').forEach(li => li.onclick = () => {
    const coord = li.dataset.c;
    if (chestEditMode) {
      // 编辑模式：点整行 = 选中 / 再点 = 取消
      if (selChests.has(coord)) selChests.delete(coord); else selChests.add(coord);
      renderChestSide();
      return;
    }
    curChest = chestList.find(c => c.coord === coord);
    $$('#sideList .li').forEach(x => x.classList.remove('on'));
    li.classList.add('on');
    switchChestView('one');
    loadChestItems();
  });
  $('#sideAction').textContent = '刷新箱子';
  $('#sideAction').onclick = loadChests;
  const extra = $('#sideExtra');
  if (extra) extra.innerHTML = '';
}

/** 多选批量：改名 / 标色 / 删除 */
function chestSelList() {
  return Array.from(selChests);
}

async function chestBatch(fn, label) {
  const coords = chestSelList();
  if (!coords.length) { toast('先在左侧点选箱子'); return; }
  try {
    await fn(coords);
    await loadChests();
  } catch(e) { toast(label + '失败：' + e.message); }
}

/* ==================== 总览 ==================== */
async function loadOverview() {
  try {
    const o = await api('/api/overview');
    $('#hAcc').textContent = nf(o.accounts);
    $('#hChest').textContent = nf(o.chests);
    $('#hItem').textContent = nf(o.items);
    $('#hChat').textContent = nf(o.chats);
    $('#aAll').textContent = nf(o.accounts);
    setSrv(true);

    // 统计卡副标题
    const aSub = $('#hAccSub');
    if (aSub) aSub.innerHTML = '<b>' + nf(o.groups || 0) + '</b> 个分组';
    const cSub = $('#hChestSub');
    if (cSub) cSub.innerHTML = '<b>' + nf(o.totalCount) + '</b> 件物品';
    const iSub = $('#hItemSub');
    if (iSub) iSub.innerHTML = '<b>' + nf(o.itemTypes) + '</b> 种';
    const chSub = $('#hChatSub');
    if (chSub) chSub.innerHTML = nf(o.chats) !== '0' ? '本地日志统计' : '暂无记录';

    renderHomeHero(o);
    await renderGlance();
    return o;
  } catch(e) {
    setSrv(false);
    throw e;
  }
}

/** 欢迎条：本地数据 + 数据时间 */
function renderHomeHero(o) {
  const u = $('#hhUser'), m = $('#hhMeta');
  if (!u || !m) return;
  u.innerHTML = '<span class="hhIcon">🗂</span>本机数据';
  m.innerHTML = '账号保存在本机 · 最近同步 <b>' + esc((o && o.lastSync) || '-') + '</b>';
}

/** 账号概览：按分组统计，点卡片跳到账号管理并筛选 */
async function renderGlance() {
  const grid = $('#glanceGrid');
  if (!grid) return;
  let list = [];
  try { list = await api('/api/accounts?group=all'); } catch(e) { list = []; }
  if (!list || !list.length) {
    grid.innerHTML = '<div class="empty" style="grid-column:1/-1"><div class="ic">◌</div>还没有账号，去「账号管理」添加或导入 Excel</div>';
    return;
  }
  const map = new Map();
  list.forEach(a => {
    const g = a.group || '未分类';
    map.set(g, (map.get(g) || 0) + 1);
  });
  const rows = Array.from(map.entries())
    .map(([name, count]) => ({ name, count }))
    .sort((a, b) => b.count - a.count);

  grid.innerHTML = rows.map(r =>
    '<div class="glanceCard" data-g="' + esc(r.name) + '">' +
      '<div class="glanceName">' + esc(r.name) + '</div>' +
      '<div class="glanceNum">' + nf(r.count) + '<small>个</small></div>' +
      '<div class="glanceSub">点击筛选该组</div>' +
    '</div>').join('');

  $$('#glanceGrid .glanceCard').forEach(c => {
    c.onclick = () => {
      switchTab('acc');
      setTimeout(() => {
        const sel = $('#accGroup');
        if (!sel) return;
        const opt = Array.from(sel.options || []).find(o => o.value === c.dataset.g);
        if (opt) { sel.value = c.dataset.g; sel.dispatchEvent(new Event('change')); }
      }, 150);
    };
  });
  // 回填真实分组数到统计卡（比用户数更贴切）
  const aSub = $('#hAccSub');
  if (aSub) aSub.innerHTML = '<b>' + rows.length + '</b> 个分组';
}
function setSrv(ok) {
  const chip = $('#srvChip');
  if (!chip) return;
  chip.classList.toggle('bad', !ok);
  $('#srvState').textContent = ok ? '本地服务正常' : '服务异常';
}

let rankMode = 'list';
async function loadRank() {
  const kw = '';
  const onlyGems = 0;
  let rows = [];
  // v4.01: 之前 limit=600，装备/箱子类在总数排序里被截断，分类页全空
  try { rows = await api('/api/rank?limit=5000&q=' + encodeURIComponent(kw)); } catch(e) { rows = []; }

  // 分类过滤：以侧栏选中项为准，复选框作为附加条件
  if (homeRankFilter === 'gems') rows = rows.filter(r => r.gems > 0);
  else if (homeRankFilter === 'chest') rows = rows.filter(r => r.isChest);
  else if (onlyGems) rows = rows.filter(r => r.gems > 0);
  const maxTotal = rows.length ? rows[0].total : 1;

  // 标题栏提示当前分类
  const subEl = document.querySelector('#page-home .panel:last-child .ph .sub');
  if (subEl) {
    const label = homeRankFilter === 'gems' ? '含宝石物品'
                : homeRankFilter === 'chest' ? '箱子类物品' : '全部物品';
    subEl.textContent = '按名称汇总 · 当前：' + label + '（' + rows.length + ' 项）';
  }

  const tb = $('#tRank tbody');
  const cards = $('#rankCards');
  if (!tb || !cards) return;      // v4.11：总览已改为全服状态面板
  if (!rows.length) {
    tb.innerHTML = '<tr><td colspan="5"><div class="empty"><div class="ic">∅</div>没有匹配的物品</div></td></tr>';
    cards.innerHTML = '<div class="empty"><div class="ic">∅</div>没有匹配的物品</div>';
    return;
  }
  tb.innerHTML = rows.map(r =>
    '<tr title="' + esc(r.itemId) + '" style="cursor:pointer" data-id="' + esc(r.itemId) + '">' +
      '<td class="cellName">' + ico(r.icon) + esc(r.name) + '</td>' +
      '<td class="num">' + nf(r.total) + '</td>' +
      '<td class="num">' + nf(r.slots) + '</td>' +
      '<td class="num">' + nf(r.chests) + '</td>' +
      '<td class="num">' + (r.gems ? '<span class="tag g">' + r.gems + '</span>' : '-') + '</td>' +
    '</tr>').join('');
  cards.innerHTML = rows.slice(0, 120).map(r => aggCard(Object.assign({}, r, {maxTotal: maxTotal}))).join('');

  tb.querySelectorAll('tr[data-id]').forEach(tr => tr.onclick = () => findItem(tr.dataset.id));
  cards.querySelectorAll('.aggCard').forEach(c => c.onclick = () => findItem(c.dataset.id));
}

/* 点击物品 → 跳到箱子页并检索 */
