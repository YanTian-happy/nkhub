/* ==================== 箱子 ==================== */
let chestView = 'agg';

async function loadChests() {
  try { chestList = await api('/api/chests'); } catch(e) { chestList = []; }
  chestList = Array.isArray(chestList) ? chestList : [];
  $('#chCount').textContent = nf(chestList.length);
  if (!curChest && chestList.length) curChest = chestList[0];
  renderChestSide();
  renderChestStats();
  loadAggCards();
  if (curChest && chestView === 'one') loadChestItems();
}

function renderChestStats() {
  const total = chestList.reduce((a, c) => a + c.itemEntries, 0);
  $('#chTypes').textContent = nf(total);
  $('#chTotal').textContent = nf(chestList.reduce((a, c) => a + (c.slotCount || 0), 0));
}

function switchChestView(v) {
  chestView = v;
  $$('#chestTabs button').forEach(b => b.classList.toggle('on', b.dataset.v === v));
  $('#chestAggView').style.display = v === 'agg' ? '' : 'none';
  $('#chestOneView').style.display = v === 'one' ? '' : 'none';
  const sv = $('#chestSearchView');
  if (sv) sv.style.display = v === 'search' ? '' : 'none';
  const title = $('#chestTitle'), sub = $('#chestSub');
  if (v === 'agg') {
    title.textContent = '全仓物品聚合';
    sub.textContent = '卡片视图 · 点击查看该物品所在箱子';
    loadAggCards();
  } else if (v === 'search') {
    const n = (window.__searchRows || []).length;
    title.textContent = '检索结果';
    sub.textContent = n ? ('共 ' + n + ' 条 · 点条目跳到所在箱子') : '在上方搜索框输入物品 / 宝石 / 附魔名';
  } else {
    title.textContent = '单箱视图';
    sub.textContent = curChest ? ('当前：' + (curChest.label || '') + ' @ ' + dispCoord(curChest.coord)) : '左侧选择箱子';
    if (curChest) loadChestItems();
  }
}

async function loadAggCards() {
  const kw = '';
  let rows = [];
  try { rows = await api('/api/rank?limit=400&q=' + encodeURIComponent(kw)); } catch(e) { rows = []; }
  
  const box = $('#aggCards');
  if (!rows.length) {
    box.innerHTML = '<div class="empty"><div class="ic">∅</div>没有物品数据</div>';
    return;
  }
  const max = rows[0].total || 1;
  box.innerHTML = rows.map(r => aggCard(Object.assign({}, r, { maxTotal: max }))).join('');
  box.querySelectorAll('.aggCard').forEach(c => c.onclick = () => findItem(c.dataset.id));
}

/** v3.90：渲染「最近一次变动」 */
function renderChestChange() {
  const box = $('#chestChange'), line = $('#chestChangeLine');
  if (!box || !line) return;
  const c = curChest || {};
  if (!c.lastKind || !c.lastName) { box.style.display = 'none'; return; }
  const sign = c.lastKind === 'added' ? '+' : c.lastKind === 'removed' ? '−' : '±';
  const color = c.lastKind === 'added' ? 'var(--green-1)'
              : c.lastKind === 'removed' ? '#e07b7b' : 'var(--gold)';
  const cnt = c.lastKind === 'changed'
    ? (c.lastCount > 0 ? '+' + c.lastCount : c.lastCount)
    : c.lastCount;
  line.innerHTML = '<span style="color:' + color + ';font-weight:700">' + sign + ' [' +
    c.lastSlot + '] ' + esc(c.lastName) + ' ×' + nf(cnt) + '</span>' +
    (c.lastAtMs ? ' <span style="color:var(--text-3);font-weight:400;font-size:11px">' + agoText(c.lastAtMs) + '</span>' : '');
  box.style.display = '';
}

let _itemsSeq = 0;
let _itemsBusy = false, _itemsPending = false;

/** v0.12.5：连开几帧时合并刷新——正在拉就不再叠加请求，拉完补一次 */
function requestChestItems() {
  if (_itemsBusy) { _itemsPending = true; return; }
  _itemsBusy = true;
  const done = () => {
    _itemsBusy = false;
    if (_itemsPending) { _itemsPending = false; requestChestItems(); }
  };
  Promise.resolve(loadChestItems()).then(done, done);
}

/** v0.12.5：整表 innerHTML 重建 → 只替换真正变化的行，并保住滚动位置。
 *  150 件的箱子每次自动刷新都重建 200+ 行会让滚动条跳、图片重解码，这里只换变的行。
 */
function setChestRowsHtml(tb, html) {
  if (tb.__html === html) return;                 // 内容一模一样：一个 DOM 操作都不做
  const scroller = (tb.closest && tb.closest('.tablewrap')) || $('#chestOneView');
  const st = scroller ? scroller.scrollTop : 0;
  const tpl = document.createElement('template');
  tpl.innerHTML = html;
  const next = Array.prototype.slice.call(tpl.content.children);
  const prev = Array.prototype.slice.call(tb.children);
  let replaced = 0;
  if (prev.length === next.length) {
    for (let i = 0; i < next.length; i++) {
      if (prev[i].outerHTML === next[i].outerHTML) continue;   // 没变的行保留原节点
      tb.replaceChild(next[i], prev[i]);
      replaced++;
    }
  }
  // 行数变了（增删箱内物品）或行内容有变但节点没换 → 退回整表替换
  if (prev.length !== next.length || (replaced === 0 && tb.__html !== html)) tb.innerHTML = html;
  tb.__html = html;
  if (scroller && scroller.scrollTop !== st) scroller.scrollTop = st;   // 换行会把滚动归零
}

async function loadChestItems() {
  if (!curChest) return;
  const coord = curChest.coord;
  const seq = ++_itemsSeq;
  renderChestChange();
  if ($('#chEditName')) $('#chEditName').textContent = (curChest.label || '（无标签）') + ' @ ' + dispCoord(coord);
  $('#chestSub').textContent = '当前：' + (curChest.label || '') + ' @ ' + dispCoord(coord);
  let rows = [];
  try { rows = await api('/api/chest/items?coord=' + encodeURIComponent(coord)); } catch(e) { rows = []; }
  // 途中换了箱子 / 又发起了更新的加载 → 丢弃这次结果，避免旧数据盖掉新数据
  if (seq !== _itemsSeq || !curChest || curChest.coord !== coord) return;
  // v3.91：精灵装备词条徽标
  const elfBadge = (r) => (r.elfCode && r.elfSuit)
    ? '<span class="tag" style="margin-left:6px;font-size:11px;border-color:rgba(233,201,124,.45);color:var(--gold)">' +
      esc(r.elfName || ('词条 #' + r.elfSuit)) + '</span>'
    : '';
  const tb = $('#tChest tbody');
  if (!rows.length) {
    setChestRowsHtml(tb, '<tr><td colspan="5"><div class="empty"><div class="ic">∅</div>这个箱子没有记录</div></td></tr>');
    return;
  }

  // v3.48：相同物品合并一组，点击展开；满 99 个显示 (N/组)
  const groups = new Map();
  rows.forEach(r => {
    // v3.95：装备/武器/工具/戒指等不可堆叠，一个槽一件，各有各的耐久和附魔，
    // 合并成一行只会显示第一件的属性 → 误导。按槽位单独成组。
    const stackable = isStackable(r.itemId, r.count);
    const k = stackable
      ? (r.itemId || r.name || ('slot' + r.slot))
      : ('eq:' + r.slot);
    let g = groups.get(k);
    if (!g) { g = { rep: r, total: 0, slots: [] }; groups.set(k, g); }
    g.total += Number(r.count) || 0;
    g.slots.push(r);
  });
  const list = Array.from(groups.values()).sort((a, b) => b.total - a.total);
  window.__chestGroups = list;   // v4.07：供「物品详情」取用

  const html = list.map((g, i) => {
    const stackable = isStackable(g.rep.itemId, g.total);
    const stacks = stackable ? Math.floor(g.total / 99) : 0;
    const stackTag = stacks > 0 ? ' <span class="tag y" style="font-size:11px">(' + stacks + '/组)</span>' : '';
    const gem = gemCell(g.slots[0]);
    // v0.15.4：1 格的物品没有可展开的「子行」——展开出来的还是同一件物品的重复信息
    const expandable = g.slots.length > 1;
    const head = '<tr class="grpRow" data-g="' + i + '"' + (expandable ? ' data-exp="1"' : '') +
      ' data-k="' + esc(g.rep.itemId || g.rep.name || ('s' + i)) + '" style="cursor:' + (expandable ? 'pointer' : 'default') + '">' +
      '<td class="num">' + g.slots.length + ' 格</td>' +
      itemCell(g.rep) +
      '<td class="num">' + nf(g.total) + stackTag + '</td>' +
      '<td class="num" style="color:var(--gold);font-size:11px">' +
        (isStackable(g.rep.itemId, g.total) ? groupText(g.total) : '<span style="color:var(--text-3)">—</span>') + '</td>' +
      gem + '</tr>';
    const kids = !expandable ? '' : g.slots.map(r =>
      '<tr class="grpKid" data-p="' + i + '" data-k="' + esc(g.rep.itemId || g.rep.name || ('s' + i)) + '" style="display:none;background:rgba(0,0,0,.18)">' +
        '<td class="num" style="color:var(--text-3)">' + r.slot + '</td>' +
        '<td class="cellName" style="padding-left:26px"><span class="nm" style="font-weight:400">' +
          (r.name && r.name !== r.itemId ? esc(r.name) : '未知道具') + '</span>' + elfBadge(r) +
          ((r.gems && r.gems.length) || (r.enchants && r.enchants.length) ? itemMeta(r) : '') + '</td>' +
        '<td class="num">' + nf(r.count) + '</td>' +
        '<td class="num" style="color:var(--text-3);font-size:11px">' +
          (isStackable(r.itemId, r.count) ? groupText(r.count) : '—') + '</td>' +
        gemCell(r) + '</tr>').join('');
    return head + kids;
  }).join('');
  setChestRowsHtml(tb, html);

  // v3.53：展开状态按「物品 id」记住，自动刷新后不丢
  // v4.07：点物品名看详情
  tb.querySelectorAll('tr.grpRow').forEach(tr => {
    const nameCell = tr.querySelector('.cellName');
    if (nameCell) nameCell.onclick = (ev) => {
      ev.stopPropagation();
      const g = (window.__chestGroups || [])[Number(tr.dataset.g)];
      if (g && g.slots && g.slots[0]) showItemDetail(g.slots[0]);
    };
  });
  // v0.15.4：只有带子行的主行才响应展开，1 格的物品点了不再展开重复行
  tb.querySelectorAll('tr.grpRow[data-exp="1"]').forEach(tr => {
    const key = tr.dataset.k;
    if (expandedGroups.has(key)) {
      tr.dataset.open = '1';
      tr.style.background = 'rgba(143,193,80,.10)';
    }
    tr.onclick = () => {
      const open = tr.dataset.open !== '1';
      tr.dataset.open = open ? '1' : '';
      tr.style.background = open ? 'rgba(143,193,80,.10)' : '';
      if (open) expandedGroups.add(key); else expandedGroups.delete(key);
      applyGroupOpen(tb, key, open);
    };
  });
  tb.querySelectorAll('tr.grpRow[data-exp="1"]').forEach(tr => {
    if (tr.dataset.open === '1') applyGroupOpen(tb, tr.dataset.k, true);
  });
}

/* ==================== 箱子：改名 / 颜色 / 删除（v3.40） ==================== */
const CHEST_COLORS = ['', '#8fc150', '#e9c97c', '#e07b7b', '#7fa8e0', '#b98fe0', '#5fb7a8'];
const CHEST_COLOR_NAMES = ['无', '绿', '金', '红', '蓝', '紫', '青'];

async function chestSet(patch) {
  if (!curChest) return;
  try {
    const r = await post('/api/chest/update', Object.assign({ coord: curChest.coord }, patch));
    toast(r.message || '已保存');
    if (r.ok) {
      if (patch.label !== undefined) curChest.label = patch.label;
      if (patch.color !== undefined) curChest.color = patch.color;
      await loadChests();
      if (curChest) loadChestItems();
    }
  } catch(e) { toast('保存失败：' + e.message); }
}

function bindChestEdit() {
  // v4.25：列表编辑模式（点整行多选，不再用小复选框）
  const eb = $('#btnChestEdit');
  if (eb) eb.onclick = () => {
    chestEditMode = !chestEditMode;
    if (!chestEditMode) selChests.clear();
    renderChestSide();
  };
  const bsa = $('#btnSelAll');
  if (bsa) bsa.onclick = () => {
    // 全选当前可见箱子；已全选则清空
    const visible = (chestList || []).filter(c => !c.shelf);
    const allSel = visible.length > 0 && visible.every(c => selChests.has(c.coord));
    if (allSel) selChests.clear();
    else visible.forEach(c => selChests.add(c.coord));
    renderChestSide();
  };
  const done = $('#btnSelDone');
  if (done) done.onclick = () => {
    chestEditMode = false;
    selChests.clear();
    renderChestSide();
  };
  const srn = $('#btnSelRename');
  if (srn) srn.onclick = async () => {
    const n = selChests.size;
    if (!n) { toast('先在左侧点选箱子'); return; }
    const first = chestList.find(c => c.coord === chestSelList()[0]) || {};
    const v = await nkPrompt('给选中的 ' + n + ' 个箱子改名（留空则清除）\n单箱可单独改：' + (first.label || first.coord || ''), first.label || '');
    if (v === null) return;
    await chestBatch(coords => Promise.all(coords.map(c =>
      post('/api/chest/update', { coord: c, label: String(v).trim() }))), '改名');
    toast('已改名 ' + n + ' 个');
  };
  const scl = $('#btnSelColor');  if (scl) scl.onclick = async () => {
    const n = selChests.size;
    if (!n) { toast('先在左侧点选箱子'); return; }
    const tip = '给选中的 ' + n + ' 个箱子标记颜色，输入序号：\n' +
      CHEST_COLOR_NAMES.map((nm, i) => (i + 1) + ' = ' + nm).join('   ');
    const v = await nkPrompt(tip, '1');
    if (v === null) return;
    const idx = Number(v) - 1;
    if (!(idx >= 0 && idx < CHEST_COLORS.length)) { toast('序号不对'); return; }
    const color = CHEST_COLORS[idx];
    await chestBatch(coords => Promise.all(coords.map(c =>
      post('/api/chest/update', { coord: c, color: color }))), '标色');
    toast('已标记 ' + n + ' 个：' + CHEST_COLOR_NAMES[idx]);
  };
  const sdl = $('#btnSelDelete');
  if (sdl) sdl.onclick = async () => {
    const n = selChests.size;
    if (!n) { toast('先在左侧点选箱子'); return; }
    if (!await nkConfirm('删除选中的 ' + n + ' 个箱子及其物品记录？\n\n（只删箱子内容页的数据，不动抓包缓存）', '删除')) return;
    try {
      const r = await post('/api/chest/delete-batch', { coords: chestSelList() });
      toast(r.message || '已删除');
      selChests.clear();
      await loadChests();
      if (curChest && !chestList.some(c => c.coord === curChest.coord)) curChest = null;
    } catch(e) { toast('删除失败：' + e.message); }
  };
  const del = $('#btnChestDelete');
  if (del) del.onclick = async () => {
    if (!curChest) { toast('先在左侧选一个箱子'); return; }
    if (!await nkConfirm('删除箱子「' + (curChest.label || curChest.coord) + '」及其 ' + curChest.itemEntries + ' 条物品？\n\n（只删箱子内容页的数据，不动抓包缓存）', '删除')) return;
    try {
      const r = await post('/api/chest/delete', { coord: curChest.coord });
      toast(r.message || '已删除');
      if (r.ok) { curChest = null; await loadChests(); await loadOverview(); await loadRank(); }
    } catch(e) { toast('删除失败：' + e.message); }
  };
}

