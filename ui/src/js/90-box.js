/* ==================== 百宝箱 ==================== */
let boxTool = null;

const TOOL_META = {
  phrases:  { title: '常用词组', hint: '点复制直接进剪贴板' },
  gemcalc:  { title: '宝石点数计算', hint: '按孔位记录宝石与点数，对照目标算差值' },
  geminlay: { title: '装备镶嵌数据表', hint: '填成品与垫子属性，判断哪些垫子必吞' },
  gemsim:   { title: '装备模拟', hint: '模拟宝石镶嵌：随机生成或自定义宝石，看它顶掉哪一颗、还是随机替换' },
  village:  { title: '玩家村庄查询', hint: '输入玩家 UID 与区服，查他在哪些村庄有贡献' },
  catalog:  { title: '奶块数据总览', hint: '建材 / 装备 / 炼金 / 植物……全物品按类浏览，点条目看详情' },
};

/* ==================== 玩家村庄查询（v4.25，搬自 naikuai_chat_monitor） ==================== */
let vlZonesReady = false;
// 官方 serverlist 拉不到时的兜底（zone_id 就是 nkg 编号，2026-11-09 核对过）
const VL_FALLBACK_ZONES = [
  ['应许之地', 1], ['拉普达', 3], ['生命之树', 6], ['遗忘之境', 7], ['无尽之海', 8], ['缥缈之峰', 9],
  ['绽放之花', 10], ['铭心之界', 11], ['旷野之原', 12], ['参天之林', 13], ['暗涌之泉', 14], ['轻云之月', 17]
];

function vlFillZones(list, fromServer) {
  const sel = $('#vlZone');
  if (!sel) return;
  const old = sel.value;
  sel.innerHTML = '<option value="">选择区服…</option>' + list.map(([nm, z]) =>
    '<option value="' + z + '">' + esc(nm) + '（nkg' + z + '）</option>').join('');
  if (old) sel.value = old;
  if (!sel.value && list.length) sel.value = String(list[0][1]);   // 默认选第一个，免得空着点查询没反应
  const hint = $('#vlHint');
  if (hint) hint.textContent = fromServer
    ? '区服编号取自官方 serverlist（nkg 对应 zone_id）'
    : '官方区服列表没拉到，已用内置的 12 个正式区服表';
}

async function initVillageTool() {
  if (vlZonesReady) return;
  try {
    const d = await api('/api/servers/status');
    const rows = ((d && d.rows) || []).filter(r => r && Number(r.zoneId) > 0);
    if (rows.length) {
      vlFillZones(rows.map(r => [r.name || '', Number(r.zoneId)]), true);
      vlZonesReady = true;
      return;
    }
  } catch(e) { /* 落到兜底 */ }
  vlFillZones(VL_FALLBACK_ZONES, false);
  vlZonesReady = true;
}

async function villageQuery() {
  const uidEl = $('#vlUid'), zoneEl = $('#vlZone');
  const uid = ((uidEl || {}).value || '').trim();
  const zone = ((zoneEl || {}).value || '').trim();
  const st = $('#vlState');
  const tb = $('#tVillage tbody');
  if (!tb) return;
  if (!/^\d{1,15}$/.test(uid)) {
    if (st) st.textContent = 'UID 只填数字';
    toast('玩家 UID 只接受纯数字');
    return;
  }
  if (!zone) {
    if (st) st.textContent = '请先选区服';
    toast('请先选择区服');
    return;
  }
  if (st) { st.textContent = '查询中…'; st.style.color = ''; }
  tb.innerHTML = '<tr><td colspan="5"><div class="hint" style="padding:10px">查询中…</div></td></tr>';
  let r = null;
  try {
    r = await api('/api/village?uid=' + encodeURIComponent(uid) + '&zone=' + encodeURIComponent(zone));
  } catch(e) {
    r = { ok: false, message: e.message };
  }
  if (!r || !r.ok) {
    const msg = (r && r.message) || '查询失败';
    tb.innerHTML = '<tr><td colspan="5"><div class="hint" style="padding:10px">' + esc(msg) + '</div></td></tr>';
    if (st) { st.textContent = '没查到'; st.style.color = '#e07b7b'; }
    toast('村庄查询失败：' + msg);
    return;
  }
  const rows = Array.isArray(r.rows) ? r.rows : [];
  if (!rows.length) {
    tb.innerHTML = '<tr><td colspan="5"><div class="hint" style="padding:10px">该玩家在这个区服没有村庄贡献记录</div></td></tr>';
    if (st) { st.textContent = '0 条'; st.style.color = ''; }
    return;
  }
  tb.innerHTML = rows.map(x => '<tr>' +
    '<td class="num">' + esc(String(x.rank != null ? x.rank : '-')) + '</td>' +
    '<td>' + esc(x.name || '') + '</td>' +
    '<td class="num">' + esc(String(x.worldid != null ? x.worldid : '-')) + '</td>' +
    '<td class="mono">' + esc(x.position || '') + '</td>' +
    '<td class="num">' + nf(x.contribution || 0) + '</td></tr>').join('');
  if (st) { st.textContent = rows.length + ' 条 · UID ' + uid; st.style.color = ''; }
}

function bindVillageTool() {
  const q = $('#btnVlQuery');
  if (q) q.onclick = villageQuery;
  const inp = $('#vlUid');
  if (inp) inp.onkeydown = (e) => { if (e && e.key === 'Enter') villageQuery(); };
  const back = $('#btnVlBack');
  if (back) back.onclick = () => closeBoxTool();
}


/* ==================== 货架（v0.18.0 / v0.20 平铺卡片）==================== */
let SF_BOUND = false;
let SF_ROWS = [];      // 最近一次接口返回的 rows；切「全部/在售/已售出」只本地重渲染，不再请求
let SF_SEG = '';       // '' | 'sale' | 'sold'
const SF_PIN = '<svg width="11" height="11" viewBox="0 0 24 24" fill="none" stroke="#8a8274" stroke-width="2">' +
  '<path d="M12 21s7-6.2 7-11a7 7 0 1 0-14 0c0 4.8 7 11 7 11z"/>' +
  '<circle cx="12" cy="10" r="2.4"/></svg>';

function sfSetSeg(k) {
  SF_SEG = (k === 'sale' || k === 'sold') ? k : '';
  $$('#sfSeg b').forEach(b => b.classList.toggle('on', (b.dataset.sfseg || '') === SF_SEG));
  sfRenderCards();   // 本地过滤，不重新请求
}

function sfBindOnce() {
  if (SF_BOUND) return;
  SF_BOUND = true;
  const q = $('#sfQ');
  if (q) q.onkeydown = e => { if (e.key === 'Enter') loadShelves(); };
  const rl = $('#sfReload');
  if (rl) rl.onclick = () => loadShelves();
  $$('#sfSeg b').forEach(b => { b.onclick = () => sfSetSeg(b.dataset.sfseg); });
}

function sfStats(s) {
  const set = (id, v) => { const el = $(id); if (el) el.textContent = v; };
  set('#sfCount', nf(s.shelves || 0));
  set('#sfItems', nf(s.items || 0));
  set('#sfSale', nf(s.sale || 0));
  set('#sfSold', nf(s.sold || 0));
}

function sfRows(rows) {
  SF_ROWS = Array.isArray(rows) ? rows : [];
  sfRenderCards();
}

/* 世界显示：报文里只有内部世界 ID；登记值优先，其次候选名表推测（v0.21） */
function sfWorldHtml(s) {
  const wno = Number(s.worldNo) || 0;
  const wid = Number(s.world) || 0;
  const src = s.worldNoSrc || '';
  const gname = String(s.worldName || '').trim();
  if (wno > 0 && src === 'guess') {
    /* 候选表推测：显示世界名，标一个虚线「表」，点它可核对/改成自己登记的值 */
    return '<b>' + esc(gname || ('世界' + wno)) + '</b>' +
      '<span class="sfWguess" data-sfworld="' + wid + '" data-sfguess="' + wno + '"' +
      ' title="世界名表推测（ID ' + wid + ' → ' + esc(gname || ('世界' + wno)) + '）；和游戏里不一致就点这里改成正确世界号">表</span>';
  }
  if (wno > 0) return '<b>世界' + esc(String(wno)) + '</b>';
  if (wid > 0 && gname) {
    /* 私域 / 试炼这类没有世界号的世界：只显示推测名，仍可登记 */
    return '<b>' + esc(gname) + '</b>' +
      '<span class="sfWguess" data-sfworld="' + wid + '" data-sfguess="0"' +
      ' title="世界名表推测名；这类世界没有显示号，可只核对名称">表</span>' +
      '<span class="sfWset" data-sfworld="' + wid +
      '" title="报文里只有内部世界ID，点这里登记游戏里显示的世界号">登记世界号</span>';
  }
  if (wid > 0) {
    return '<b>世界ID ' + esc(String(wid)) + '</b>' +
      '<span class="sfWset" data-sfworld="' + wid +
      '" title="报文里只有内部世界ID，点这里登记游戏里显示的世界号">登记世界号</span>';
  }
  return '<b>世界未知</b>';
}

function sfPromptWorld(wid, guessNo) {
  const g = Number(guessNo) || 0;
  nkAsk({
    title: '登记世界号',
    msg: '这个货架在游戏里显示的世界号是几？\n（报文里只有内部世界ID ' + wid +
      (g > 0 ? '，世界名表推测是 ' + g + ' 号，核对后再确认' : '') + '）',
    input: true,
    value: g > 0 ? String(g) : ''
  }).then(v => {
    if (v == null) return;
    const num = Number(String(v).replace(/[^\d]/g, ''));
    if (!(num >= 1 && num <= 999)) { toast('世界号要填 1~999 的数字'); return; }
    post('/api/worldmap/set', { worldId: Number(wid), number: num })
      .then(r => { toast((r && r.message) || '已保存'); loadShelves(); })
      .catch(e => toast('保存失败：' + e.message));
  });
}

/* v0.20：具体属性（附魔 / 耐久 / 宝石），有就显示一行 */
function sfAttrHtml(it) {
  const out = [];
  (it.enchants || []).forEach(e => {
    if (!e || !e.name) return;
    out.push('<span class="en"' + (e.text ? ' title="' + esc(e.text) + '"' : '') + '>' + esc(e.name) + '</span>');
  });
  if (it.hasDurability) {
    out.push('<span>耐久 ' + nf(it.durableWorn) +
      (Number(it.durableMax) > 0 ? ' / ' + nf(it.durableMax) : '') + '</span>');
  }
  // v0.20.2：宝石把「词条 + 点数」也显示出来（之前只显示宝石名，看不出会心/迅疾这些具体属性）
  (it.gemList || []).forEach(g => {
    if (!g) return;
    const eff = (g.effects || []).map(x => (x && x.name ? x.name + (x.level || '') : '')).filter(Boolean);
    if (g.name) out.push('<span class="gem">' + esc(g.name) + '</span>');
    eff.forEach(t => out.push('<span class="gemEff">' + esc(t) + '</span>'));
  });
  return out.length ? '<div class="sfAttr">' + out.join('') + '</div>' : '';
}

/* 卡片平铺渲染：每个商品一张；「在售/已售出」在前端本地过滤 */
function sfRenderCards() {
  const box = $('#sfCards');
  if (!box) return;
  if (!SF_ROWS.length) {
    box.innerHTML = '<div class="sfEmpty">还没有货架记录：开着「百宝箱 → 数据采集 -> 抓包」去开一次杂货架，这里就会出现商品与售价</div>';
    return;
  }
  const list = [];
  SF_ROWS.forEach(s => {
    (s.items || []).slice().sort((a, b) => Number(a.slot) - Number(b.slot)).forEach(it => {
      if (SF_SEG === 'sale' && it.sold === true) return;
      if (SF_SEG === 'sold' && it.sold !== true) return;
      list.push({ s: s, it: it });
    });
  });
  if (!list.length) {
    box.innerHTML = '<div class="sfEmpty">这个筛选下没有商品，切回 <b>全部</b> 看看</div>';
    return;
  }
  const top = box.scrollTop;   // 抓包时会自动刷新，别把人滚走的视线拽回顶部
  box.innerHTML = '<div class="sfLedger"><div class="sfHead">' +
      '<span>物品</span><span>商品</span><span class="h3">位置</span>' +
      '<span class="h4">售价</span><span class="h5">状态</span>' +
      '<span class="h6">属性</span><span class="h7">更新</span>' +
    '</div>' + list.map(x => sfCardHtml(x.s, x.it)).join('') + '</div>';
  box.querySelectorAll('[data-sfdel]').forEach(b => {
    b.onclick = () => sfDeleteShelf(b.dataset.sfdel);
  });
  box.querySelectorAll('[data-sfworld]').forEach(b => {
    b.onclick = (ev) => {
      ev.stopPropagation();
      sfPromptWorld(b.dataset.sfworld, b.dataset.sfguess);
    };
  });
  try { box.scrollTop = top; } catch (e) {}
}

function sfCardHtml(s, it) {
  const sold = it.sold === true;          // 字段缺失按 false（在售）处理
  const nm = it.name || it.itemId || '未知商品';
  const cnt = Number(it.count) || 0;
  const pcount = Number(it.priceCount) || 0;
  const pname = it.priceName || it.priceItem || '';
  const slot = (it.slot == null) ? '-' : String(it.slot);
  const price = pcount > 0
    ? '<span class="sfPrice">' + ico(it.priceIcon || 'items_diamond.png', 14) +
      '<span>' + nf(pcount) + '</span><span style="color:var(--ink-3)">' + esc(pname) + '</span></span>'
    : '<span class="sfPrice muted">价格未知</span>';
  const loc = '<div class="sfLoc">' + SF_PIN + '<span class="sfTxt">' +
    sfWorldHtml(s) + ' · ' + esc(s.coord || '') + ' · 槽' + esc(slot) + '</span></div>';
  return '<div class="sfRow' + (sold ? ' sold' : '') + '">' +
      '<span class="sfTile">' + ico(it.icon || 'no_icon.png', 32) +
        '<span class="sfCnt">' + nf(cnt) + '</span></span>' +
      '<div class="sfName" title="' + esc(nm) + '">' + esc(nm) + '</div>' +
      loc + price +
      '<span class="seal ' + (sold ? 'bad' : 'on') + '"><span class="dt"></span>' +
        (sold ? 'sold' : 'sale') + '</span>' +
      sfAttrHtml(it) +
      '<div class="sfFoot"><span title="' + (sold ? '售出于 ' : '更新于 ') + esc(s.lastText || '-') + '">' +
        esc(s.lastText || '-') + '</span>' +
        '<button data-sfdel="' + esc(s.coord || '') + '" title="删除这个摊位的货架记录">删除</button>' +
    '</div></div>';
}

async function loadShelves() {
  sfBindOnce();
  const qEl = $('#sfQ');
  const q = (qEl && qEl.value ? qEl.value : '').trim();
  let d = null;
  try {
    d = await api('/api/shelves?q=' + encodeURIComponent(q));
  } catch(e) {
    toast('读取货架失败：' + e.message);
    return;
  }
  if (!d || !d.ok) { toast('读取货架失败'); return; }
  sfStats(d.stats || {});
  sfRows(d.rows || []);
}

async function sfDeleteShelf(coord) {
  if (!coord) return;
  try {
    const r = await post('/api/shelves/delete', { coord: coord });
    toast((r && r.message) || '已删除');
    loadShelves();
  } catch(e) { toast('删除失败：' + e.message); }
}

/* ==================== 奶块数据总览（v0.14.0）==================== */
const CAT_STATE = { cat: 'all', q: '', page: 1, size: 120, total: 0, pages: 1, cats: [], rows: [], bound: false };

function renderCatalogChips() {
  const box = $('#catChips');
  if (!box) return;
  const cats = CAT_STATE.cats || [];
  const all = cats.reduce((a, c) => a + Number(c.count || 0), 0);
  let html = '<div class="catChip' + (CAT_STATE.cat === 'all' ? ' on' : '') + '" data-cat="all">全部<i>' + nf(all) + '</i></div>';
  html += cats.map(c => '<div class="catChip' + (CAT_STATE.cat === c.key ? ' on' : '') + '" data-cat="' +
    esc(c.key) + '">' + esc(c.name) + '<i>' + nf(c.count) + '</i></div>').join('');
  box.innerHTML = html;
  box.querySelectorAll('.catChip').forEach(el => {
    el.onclick = () => { CAT_STATE.cat = el.dataset.cat; CAT_STATE.page = 1; loadCatalog(); };
  });
}

function renderCatalogRows(rows) {
  const g = $('#catGrid');
  if (!g) return;
  if (!rows || !rows.length) {
    g.innerHTML = '<div class="hint" style="padding:18px">没有符合条件的物品</div>';
    return;
  }
  g.innerHTML = rows.map(r => {
    const raw = r.name || r.itemId;
    const idLike = /^[A-Za-z0-9_]+:[A-Za-z0-9_]+$/.test(raw);
    const nm = idLike ? '未收录名称' : raw;
    const en = idLike
      ? ' <span class="tag y" style="font-size:11px;padding:0 4px;vertical-align:1px">无译名</span>'
      : (/^[\x00-\x7f]+$/.test(nm) ? ' <span class="tag y" style="font-size:11px;padding:0 4px;vertical-align:1px">未翻译</span>' : '');
    const ic = r.noIcon
      ? '<div class="catIc catIcTxt">' + esc((nm || '?').slice(0, 1)) + '</div>'
      : '<img class="catIc" src="/icon/' + esc(r.icon) + '" loading="lazy" alt="" ' +
        'onerror="this.onerror=null;this.src=\'/icon/no_icon.png\'">';
    const badge = (r.variants && r.variants > 1)
      ? ' <span class="tag y" style="font-size:11px;padding:0 4px;vertical-align:1px">×' + r.variants + '</span>'
      : '';
    return '<div class="catItem" data-id="' + esc(r.itemId) + '" data-nm="' + esc(nm) + '" data-ic="' + esc(r.icon) + '">' + ic +
      '<div style="min-width:0;flex:1">' +
        '<div class="catNm">' + esc(nm) + badge + en + '</div>' +
        '<div class="catSub mono">' + esc(r.catName || '') + ' · ' + esc(r.itemId) + '</div>' +
      '</div></div>';
  }).join('');
  g.querySelectorAll('.catItem').forEach(el => {
    const id = el.dataset.id;
    el.onclick = () => {
      const rec = (CAT_STATE.rows || []).find(x => x.itemId === id);
      if (rec && rec.variants > 1) { showCatVariants(rec); return; }
      showItemDetail({ itemId: id, name: el.dataset.nm, icon: el.dataset.ic, slot: 0 });
    };
  });
  g.scrollTop = 0;
}

function showCatVariants(rec) {
  const ids = rec.vids || [rec.itemId];
  const nms = rec.vnames || [rec.name];
  const rows = ids.map((id, i) =>
    '<div class="varRow" data-id="' + esc(id) + '" data-nm="' + esc(nms[i] || id) + '">' +
      '<span class="mono" style="color:var(--text-3);width:26px;flex:none">' + (i + 1) + '</span>' +
      '<div style="flex:1;min-width:0">' +
        '<div style="font-size:12px;color:var(--text)">' + esc(nms[i] || id) + '</div>' +
        '<div class="mono" style="font-size:11px;color:var(--text-3)">' + esc(id) + '</div>' +
      '</div><span class="tag">查看</span></div>').join('');
  showInfo('同类变体 · ' + esc(rec.name),
    '<div class="hint" style="margin-bottom:8px">共 ' + ids.length + ' 个变体（' +
    (rec.variants > ids.length ? '仅列前 ' + ids.length + ' 个，' : '') + '点一个看详情）</div>' + rows);
  document.querySelectorAll('#infoBody .varRow').forEach(el => {
    el.onclick = () => showItemDetail({ itemId: el.dataset.id, name: el.dataset.nm, icon: rec.icon, slot: 0 });
  });
}

function renderCatalogPager() {
  const p = $('#catPager');
  if (!p) return;
  const st = CAT_STATE;
  p.innerHTML =
    '<button class="btn mini" data-p="prev"' + (st.page <= 1 ? ' disabled' : '') + ' style="width:auto">上一页</button>' +
    '<span class="catPageInfo">第 ' + st.page + ' / ' + st.pages + ' 页 · 共 ' + nf(st.total) + ' 条</span>' +
    '<button class="btn mini" data-p="next"' + (st.page >= st.pages ? ' disabled' : '') + ' style="width:auto">下一页</button>';
  p.querySelectorAll('button[data-p]').forEach(b => {
    b.onclick = () => {
      if (b.disabled) return;
      st.page += (b.dataset.p === 'next' ? 1 : -1);
      loadCatalog();
    };
  });
}

function renderCatalogStats(res) {
  if ($('#catTotal')) $('#catTotal').textContent = nf(res.allCount || 0);
  if ($('#catShown')) $('#catShown').textContent = nf(res.total || 0);
  if ($('#catShownSub')) {
    const raw = Number(res.items || res.total || 0);
    $('#catShownSub').textContent = raw > Number(res.total || 0)
      ? '原始 ' + nf(raw) + ' 条 · 已合并变体' : '分类 / 搜索后';
  }
  if ($('#catCats')) $('#catCats').textContent = String((res.cats || []).length);
  if ($('#catNoIcon')) $('#catNoIcon').textContent = nf(res.noIconCount || 0);
}

async function loadCatalog() {
  const st = CAT_STATE;
  if ($('#catGrid')) $('#catGrid').innerHTML = '<div class="hint" style="padding:18px">加载中…</div>';
  try {
    const r = await api('/api/catalog?cat=' + encodeURIComponent(st.cat) + '&q=' + encodeURIComponent(st.q) +
      '&page=' + st.page + '&size=' + st.size);
    st.cats = r.cats || []; st.total = r.total || 0; st.pages = r.pages || 1; st.page = r.page || 1;
    st.rows = r.rows || [];
    renderCatalogStats(r);
    renderCatalogChips();
    renderCatalogRows(r.rows);
    renderCatalogPager();
  } catch (e) {
    if ($('#catGrid')) $('#catGrid').innerHTML = '<div class="hint" style="padding:18px">加载失败：' + esc(e.message) + '</div>';
    toast('图鉴加载失败：' + e.message);
  }
}

function bindCatalogTool() {
  if (CAT_STATE.bound) return;
  CAT_STATE.bound = true;
  const q = $('#catQ');
  if (q) {
    let tmr = null;
    q.oninput = () => {
      clearTimeout(tmr);
      tmr = setTimeout(() => { CAT_STATE.q = q.value.trim(); CAT_STATE.page = 1; loadCatalog(); }, 280);
    };
    q.onkeydown = (e) => {
      if (e && e.key === 'Enter') { CAT_STATE.q = q.value.trim(); CAT_STATE.page = 1; loadCatalog(); }
    };
  }
  const c = $('#catQClear');
  if (c) c.onclick = () => {
    const i = $('#catQ');
    if (i) i.value = '';
    CAT_STATE.q = ''; CAT_STATE.page = 1; loadCatalog();
  };
}

function openBoxTool(name) {
  if (name === 'coming') { toast('该功能正在规划中'); return; }
  if (!TOOL_META[name]) return;
  boxTool = name;
  $('#boxHome').style.display = 'none';
  $('#boxSub').style.display = '';
  $('#boxSubTitle').textContent = TOOL_META[name].title;
  $('#boxSubHint').textContent = TOOL_META[name].hint;
  $$('#boxSub > div[id^="tool-"]').forEach(d => d.style.display = 'none');
  const el = $('#tool-' + name);
  if (el) el.style.display = '';
  if (name === 'phrases') { refreshPhrases(); }
  if (name === 'gemcalc') { loadGemCalc(); }
  if (name === 'geminlay') { loadGemInlay(); }
  if (name === 'gemsim') { loadGemSim(); }
  if (name === 'village') { initVillageTool(); }
  if (name === 'catalog') { bindCatalogTool(); loadCatalog(); }
}

function closeBoxTool() {
  boxTool = null;
  $('#boxHome').style.display = '';
  $('#boxSub').style.display = 'none';
  $$('#boxSub > div[id^="tool-"]').forEach(d => d.style.display = 'none');
}

/* ==================== 宝石点数计算 ==================== */
const GC_DEFAULT_COLS = ['穿刺', '扩散', '突刺', '瞄准', '灼热', '会心', '触须'];
const GC_DEFAULT_PARTS = [
  { name:'副手', sockets:2 }, { name:'主手', sockets:3 }, { name:'头', sockets:2 },
  { name:'胸', sockets:3 },   { name:'裤', sockets:3 },   { name:'鞋', sockets:2 },
  { name:'指环', sockets:3 }
];
/* 孔位规则：主手/副手/指环 1~3，胸/裤 固定 3，头/鞋 固定 2 */
function gcRule(name) {
  if (name === '胸' || name === '裤') return { min: 3, max: 3, fix: true };
  if (name === '头' || name === '鞋') return { min: 2, max: 2, fix: true };
  return { min: 1, max: 3, fix: false };
}
let gcCfg = null;

function gcEnsure() {
  if (!gcCfg || typeof gcCfg !== 'object') gcCfg = {};
  if (!Array.isArray(gcCfg.cols) || !gcCfg.cols.length) gcCfg.cols = GC_DEFAULT_COLS.slice();
  if (!gcCfg.targets || typeof gcCfg.targets !== 'object') gcCfg.targets = {};
  gcCfg.cols.forEach(k => { if (gcCfg.targets[k] == null) gcCfg.targets[k] = 30; });
  if (!Array.isArray(gcCfg.parts) || !gcCfg.parts.length)
    gcCfg.parts = GC_DEFAULT_PARTS.map(p => ({ name: p.name, sockets: p.sockets }));
  // 应用孔位规则
  gcCfg.parts.forEach(p => {
    const r = gcRule(p.name);
    if (r.fix) p.sockets = r.min;
    else p.sockets = Math.min(r.max, Math.max(r.min, p.sockets || r.min));
    p.minSockets = r.min; p.maxSockets = r.max;
  });
  if (!Array.isArray(gcCfg.slots)) gcCfg.slots = [];
  return gcCfg;
}

function gcVal(part, idx, kind) {
  const s = gcEnsure().slots.find(x => x.part === part && x.idx === idx && x.gem === kind);
  return s ? (s.points || 0) : 0;
}
function gcSetVal(part, idx, kind, val) {
  gcEnsure();
  const i = gcCfg.slots.findIndex(x => x.part === part && x.idx === idx && x.gem === kind);
  if (!val) { if (i >= 0) gcCfg.slots.splice(i, 1); return; }
  if (i >= 0) gcCfg.slots[i].points = val;
  else gcCfg.slots.push({ part: part, idx: idx, gem: kind, points: val });
}
function gcActual(kind) {
  return gcEnsure().slots.filter(s => s.gem === kind).reduce((a, s) => a + (s.points || 0), 0);
}
function gcRowSum(part, idx) {
  return gcEnsure().slots.filter(s => s.part === part && s.idx === idx)
    .reduce((a, s) => a + (s.points || 0), 0);
}
/** 列头的高亮色（来自宝石高亮系统） */
function gcColColor(name) {
  return gemHi[name] || '';
}
/** 该列格子的底色（列头色的淡版） */
function gcColTint(name) {
  const c = gcColColor(name);
  if (!c) return '';
    return ' style="background:' + c + '4d;box-shadow:inset 0 -2px 0 ' + c + '66"';
}

async function loadGemCalc() {
  try {
    const d = await api('/api/gem/calc');
    if (d && Array.isArray(d.parts)) gcCfg = d;
  } catch(e) {}
  gcEnsure();
  renderGemCalc();
}

function renderGemCalc() {
  gcEnsure();
  const cols = gcCfg.cols;

  // ---------- 表头 ----------
  let head = '<tr class="gcHeadRow"><th class="gcColPart">部位</th>';
  cols.forEach((c, i) => {
    const col = gcColColor(c);
    head += '<th class="gcColGem"' + (col ? ' style="box-shadow:inset 0 -3px 0 ' + col + '"' : '') + '>' +
      '<button class="gcColBtn" data-i="' + i + '" data-n="' + esc(c) + '" title="点击更换宝石">' +
        '<span class="gcColTxt"' + (col ? ' style="color:' + col + '"' : '') + '>' + esc(c) + '</span>' +
        '<span class="gcColCaret">▾</span>' +
      '</button></th>';
  });
  head += '<th class="gcColSum">总值</th><th class="gcColCtl">孔位</th></tr>';

  // 目标行
  head += '<tr class="gcTargetRow"><td class="gcColPart">目标</td>';
  cols.forEach(c => {
    head += '<td' + gcColTint(c) + '><input type="number" min="0" max="9999" class="gcTgtIn" ' +
      'data-k="' + esc(c) + '" value="' + (gcCfg.targets[c] || 0) + '"></td>';
  });
  head += '<td class="gcColSum" id="gcTgtSum">0</td><td class="gcColCtl"></td></tr>';
  $('#gcHead').innerHTML = head;

  // ---------- 主体 ----------
  let body = '';
  let partIdx = 0;
  const COLS = cols.length + 3;
  gcCfg.parts.forEach(p => {
    if (p.sockets <= 0) { partIdx++; return; }
    if (partIdx > 0) body += '<tr class="gcGapRow"><td colspan="' + COLS + '"></td></tr>';
    const rule = gcRule(p.name);
    for (let i = 0; i < p.sockets; i++) {
      const first = i === 0;
      const cls = ['gcPartRow'];
      if (partIdx % 2 === 1) cls.push('alt');
      const rowSum = gcRowSum(p.name, i);
      body += '<tr class="' + cls.join(' ') + '">';
      // 部位名：竖向合并，右侧显示已填/总孔
      if (first) {
        let badge = rule.fix
          ? '固定 ' + p.sockets
          : p.sockets + '/' + rule.max;
        body += '<td class="gcPartName" rowspan="' + p.sockets + '">' +
          '<span>' + esc(p.name) + '</span>' +
          '<span class="gcIdxTag">' + badge + '</span></td>';
      }
      cols.forEach(c => {
        const v = gcVal(p.name, i, c);
        body += '<td' + gcColTint(c) + '><input type="number" min="0" max="999" class="gcCellIn' +
          (v ? ' has-val' : '') + '" data-p="' + esc(p.name) + '" data-i="' + i +
          '" data-k="' + esc(c) + '" value="' + (v || '') + '" placeholder="·"></td>';
      });
      body += '<td class="gcRowSum' + (rowSum ? ' nz' : '') + '">' + (rowSum || 0) + '</td>';
      // 孔位控制：固定的不显示按钮
      if (first) {
        if (rule.fix) {
          body += '<td rowspan="' + p.sockets + '"><div class="gcCtl"><span class="gcFixTag">固定</span></div></td>';
        } else {
          body += '<td rowspan="' + p.sockets + '"><div class="gcCtl">' +
            '<button data-p="' + esc(p.name) + '" data-d="-1"' +
              (p.sockets <= rule.min ? ' disabled' : '') + '>−</button>' +
            '<b>' + p.sockets + '</b>' +
            '<button data-p="' + esc(p.name) + '" data-d="1"' +
              (p.sockets >= rule.max ? ' disabled' : '') + '>＋</button>' +
            '</div></td>';
        }
      }
      body += '</tr>';
    }
    partIdx++;
  });
  $('#gcBody').innerHTML = body;

  // ---------- 表尾 ----------
  let foot = '<tr class="gcSumRow"><td class="gcColPart">综合</td>';
  cols.forEach(c => { foot += '<td class="gcSumCell" data-k="' + esc(c) + '">0</td>'; });
  foot += '<td class="gcColSum" id="gcSumTotal">0</td><td class="gcColCtl"></td></tr>';
  foot += '<tr class="gcDiffRow"><td class="gcColPart">差值</td>';
  cols.forEach(c => { foot += '<td class="gcDiffCell" data-k="' + esc(c) + '"></td>'; });
  foot += '<td class="gcColSum" id="gcDiffTotal">0</td><td class="gcColCtl"></td></tr>';
  $('#gcFoot').innerHTML = foot;

  bindGemCalc();
  renderGcSummary();
}

function bindGemCalc() {
  // 列头：点击选择宝石（含高亮色）
  $$('#gcHead .gcColBtn').forEach(btn => btn.onclick = (ev) => {
    ev.stopPropagation();
    showGcColPicker(ev, btn.dataset.n);
  });

  // 目标输入
  $$('#gcHead .gcTgtIn').forEach(inp => {
    inp.onchange = () => {
      gcCfg.targets[inp.dataset.k] = Math.max(0, parseInt(inp.value || '0', 10) || 0);
      renderGcSummary();
    };
  });

  // 格子输入
  $$('#gcBody input.gcCellIn').forEach(inp => {
    inp.onchange = () => {
      const v = Math.max(0, parseInt(inp.value || '0', 10) || 0);
      gcSetVal(inp.dataset.p, Number(inp.dataset.i), inp.dataset.k, v);
      inp.value = v ? v : '';
      inp.classList.toggle('has-val', !!v);
      const tr = inp.closest('tr');
      const rs = tr.querySelector('.gcRowSum');
      const sum = gcRowSum(inp.dataset.p, Number(inp.dataset.i));
      if (rs) { rs.textContent = sum || 0; rs.classList.toggle('nz', !!sum); }
      renderGcSummary();
    };
    inp.onkeydown = (e) => { if (e.key === 'Enter') { e.preventDefault(); inp.blur(); } };
  });

  // 孔位增减
  $$('#gcBody .gcCtl button[data-p]').forEach(b => b.onclick = () => {
    const p = gcCfg.parts.find(x => x.name === b.dataset.p);
    if (!p) return;
    const rule = gcRule(p.name);
    p.sockets = Math.min(rule.max, Math.max(rule.min, p.sockets + Number(b.dataset.d)));
    gcCfg.slots = gcCfg.slots.filter(s => s.part !== p.name || s.idx < p.sockets);
    renderGemCalc();
  });
}

/** 列头选择器：选颜色 + 从宝石库选词条（按通用/职业分组） */
function showGcColPicker(ev, name) {
  const p = $('#gemPicker');
  const cur = gcColColor(name);
  let html = '<div class="gcpColors">' + GEM_PALETTE.map(c =>
    '<span class="gpick' + (cur === c.hex ? ' on' : '') + '" data-hex="' + c.hex + '"' +
    (c.hex ? ' style="background:' + c.hex + '2e;border-color:' + c.hex + ';color:' + c.hex + '"' : '') +
    '>' + c.name + '</span>').join('') + '</div>';

  // 宝石库（按分类分组）
  if (gemDefs.length) {
    const kw = '';
    const byJob = {};
    gemDefs.forEach(d => {
      const j = d.job || '通用';
      (byJob[j] = byJob[j] || []).push(d.name);
    });
    const order = ['通用'].concat(JOB_ORDER);
    html += '<div class="gcpGems">';
    order.forEach(j => {
      const arr = byJob[j];
      if (!arr || !arr.length) return;
      html += '<div class="gcpJob"><span class="' + (j === '通用' ? 'ctag' : 'jtag') + '">' +
        esc(j) + '</span></div>';
      html += '<div class="gcpChips">' + arr.map(n =>
        '<span class="gchip' + (n === name ? ' on' : '') + '" data-n="' + esc(n) + '"' +
        (gemHi[n] ? ' style="background:' + gemHi[n] + '2e;border-color:' + gemHi[n] +
          ';color:' + gemHi[n] + '"' : '') + '>' + esc(n) + '</span>').join('') + '</div>';
    });
    html += '</div>';
  } else {
    html += '<div class="gcpLoading">正在载入宝石库…</div>';
    if (!gemDefs.length) {
      api('/api/gem/effects').then(d => {
        if (Array.isArray(d)) {
          gemDefs = d.map(x => (typeof x === 'string') ? { name: x, job: '通用' } : x);
          showGcColPicker(ev, name);
        }
      }).catch(() => {});
    }
  }

  // 自定义名称入口
  html += '<div class="gcpCustom">' +
    '<input type="text" id="gcpCustomIn" placeholder="或输入自定义名称" maxlength="12">' +
    '</div>';

  p.innerHTML = html;
  p.classList.add('wide');
  p.style.display = 'block';

  const r = ev.target.getBoundingClientRect();
  p.style.left = Math.min(window.innerWidth - 340, Math.max(8, r.left - 120)) + 'px';
  p.style.top = (r.bottom + 6) + 'px';

  // 颜色
  p.querySelectorAll('.gpick').forEach(g => g.onclick = (e2) => {
    e2.stopPropagation();
    const hex = g.dataset.hex;
    if (hex) gemHi[name] = hex; else delete gemHi[name];
    saveGemHi();
    p.style.display = 'none';
    p.classList.remove('wide');
    renderGemCalc();
  });

  // 自定义名称
  const cIn = p.querySelector('#gcpCustomIn');
  if (cIn) cIn.onkeydown = (e2) => {
    if (e2.key !== 'Enter') return;
    e2.preventDefault();
    const nm = (cIn.value || '').trim();
    if (!nm) return;
    if (nm.length > 12) { toast('名称最长 12 字'); return; }
    applyGcColName(name, nm);
    p.style.display = 'none';
    p.classList.remove('wide');
  };

  // 选宝石名（改名 + 套用它已有的高亮色）
  p.querySelectorAll('.gchip').forEach(chip => chip.onclick = (e2) => {
    e2.stopPropagation();
    applyGcColName(name, chip.dataset.n);
    p.style.display = 'none';
    p.classList.remove('wide');
  });
}

/** 改列名：迁移目标值、已填点数、高亮色 */
function applyGcColName(oldName, nm) {
  nm = (nm || '').trim();
  if (!nm) { toast('名称不能为空'); return false; }
  if (nm.length > 12) { toast('名称最长 12 字'); return false; }
  const i = gcCfg.cols.indexOf(oldName);
  if (i < 0) return false;
  if (nm === oldName) return true;
  if (gcCfg.cols.some((c, j) => j !== i && c === nm)) { toast('该宝石已在其他列'); return false; }

  gcCfg.cols[i] = nm;
  if (gcCfg.targets[oldName] != null) {
    gcCfg.targets[nm] = gcCfg.targets[oldName];
    delete gcCfg.targets[oldName];
  } else if (gcCfg.targets[nm] == null) gcCfg.targets[nm] = 30;
  gcCfg.slots.forEach(s => { if (s.gem === oldName) s.gem = nm; });
  if (gemHi[oldName]) { gemHi[nm] = gemHi[oldName]; delete gemHi[oldName]; saveGemHi(); }
  renderGemCalc();
  return true;
}

function renderGcSummary() {
  gcEnsure();
  const cols = gcCfg.cols;

  $$('#gcFoot .gcSumCell').forEach(td => {
    const v = gcActual(td.dataset.k);
    td.textContent = v ? nf(v) : '0';
    td.style.color = v ? 'var(--gold)' : 'var(--text-3)';
  });
  $$('#gcFoot .gcDiffCell').forEach(td => {
    const tgt = gcCfg.targets[td.dataset.k] || 0;
    const act = gcActual(td.dataset.k);
    const diff = Math.max(0, tgt - act);
    const cls = diff === 0 ? (act > 0 ? 'ok' : 'zero') : 'short';
    const txt = diff === 0 ? (act > 0 ? '达标' : '—') : '差 ' + diff;
    td.innerHTML = '<span class="gcDiffVal ' + cls + '">' + txt + '</span>';
  });

  const totalSockets = gcCfg.parts.reduce((a, p) => a + p.sockets, 0);
  const used = gcCfg.slots.length;
  const totalPts = gcCfg.slots.reduce((a, s) => a + (s.points || 0), 0);
  let needTotal = 0, tgtTotal = 0;
  cols.forEach(k => {
    needTotal += Math.max(0, (gcCfg.targets[k] || 0) - gcActual(k));
    tgtTotal += (gcCfg.targets[k] || 0);
  });

  if ($('#gcSockets')) $('#gcSockets').textContent = nf(totalSockets);
  if ($('#gcUsed')) $('#gcUsed').textContent = nf(used);
  if ($('#gcTotal')) $('#gcTotal').textContent = nf(totalPts);
  if ($('#gcNeed')) $('#gcNeed').textContent = nf(needTotal);
  if ($('#gcTgtSum')) $('#gcTgtSum').textContent = nf(tgtTotal);
  if ($('#gcSumTotal')) $('#gcSumTotal').textContent = nf(totalPts);
  if ($('#gcDiffTotal')) $('#gcDiffTotal').textContent = nf(needTotal);
}

async function saveGemCalc() {
  gcEnsure();
  try {
    const r = await post('/api/gem/calc/save', gcCfg);
    toast(r.message || '已保存');
  } catch(e) { toast('保存失败：' + e.message); }
}

async function resetGemCalc() {
  if (!(await nkConfirm('清空所有已填的宝石点数？（列名与目标值保留）'))) return;
  gcEnsure();
  gcCfg.slots = [];
  renderGemCalc();
  toast('点数已清空');
}

function exportGemCalc() {
  const a = document.createElement('a');
  a.href = '/api/gem/calc/csv';
  a.download = '宝石点数计算.csv';
  a.click();
  toast('已导出 CSV');
}

/* ==================== 装备镶嵌数据表 ==================== */
const GI_MAX_POINTS = 12;
let giState = null;       // { product:[{attributes:[{name,points}]}], mats:[...], swallow: -1 }
let giMeta = null;        // gem_inlay.json 分类数据
let giPickTarget = null;  // { kind:'product'|'mat', i, k }
let giPickCat = 'all';

function giEmptyGem() {
  return { attributes: [ { name:'', points:0 }, { name:'', points:0 }, { name:'', points:0 } ] };
}

function giEnsure() {
  if (!giState || typeof giState !== 'object') giState = {};
  if (!Array.isArray(giState.product) || !giState.product.length) giState.product = [giEmptyGem()];
  giState.product.length = 1;
  if (!Array.isArray(giState.mats) || !giState.mats.length) giState.mats = [giEmptyGem(), giEmptyGem(), giEmptyGem()];
  if (typeof giState.swallow !== 'number') giState.swallow = -1;
  [giState.product, giState.mats].forEach(list => list.forEach(g => {
    if (!Array.isArray(g.attributes)) g.attributes = [];
    while (g.attributes.length < 3) g.attributes.push({ name:'', points:0 });
    if (g.attributes.length > 3) g.attributes.length = 3;
    g.attributes.forEach(a => {
      if (a.name == null) a.name = '';
      a.points = Math.max(0, Math.min(GI_MAX_POINTS, Number(a.points) || 0));
    });
  }));
  return giState;
}

async function loadGemInlay() {
  if (!giMeta) {
    try { giMeta = await api('/api/gem/inlay/meta'); } catch(e) { giMeta = null; }
  }
  try {
    const d = await api('/api/gem/inlay');
    if (d && Array.isArray(d.product)) giState = d;
  } catch(e) {}
  giEnsure();
  renderGemInlay();
}

function giCats() {
  return (giMeta && Array.isArray(giMeta.categories)) ? giMeta.categories : [];
}

function giCatOf(name) {
  const c = giCats().find(c => (c.gems || []).indexOf(name) >= 0);
  return c ? c.name : '';
}

/* ---------------- 渲染 ---------------- */
function renderGemInlay() {
  giEnsure();

  // 成品
  const prod = giState.product[0];
  let h = '<div class="giCard giCardProd"><div class="giCardHd">' +
    '<span class="giCardName">成品</span>' +
    '<span class="giCardSum' + (giProdTotal() ? ' nz' : '') + '">' + giProdTotal() + ' 点</span></div>';
  prod.attributes.forEach((a, k) => {
    h += giRowHtml('product', 0, k, a);
  });
  h += '</div>';
  $('#giProdList').innerHTML = h;

  // 吞并目标按钮
  let sw = '<button class="giSwBtn' + (giState.swallow < 0 ? ' on' : '') + '" data-sw="-1">不指定</button>';
  giState.mats.forEach((m, i) => {
    sw += '<button class="giSwBtn' + (giState.swallow === i ? ' on' : '') + '" data-sw="' + i + '">垫子 ' + (i + 1) + '</button>';
  });
  $('#giSwallowBtns').innerHTML = sw;

  // 垫子一排
  $('#giMatList').innerHTML = giState.mats.map((g, i) => giMatCard(g, i)).join('');

  bindGemInlay();
  renderGiStats();
}

/** 单个属性行 */
function giRowHtml(kind, idx, k, a) {
  const c = a.name ? (gemHi[a.name] || '') : '';
  const btnStyle = c ? ' style="border-color:' + c + ';background:' + c + '1f;color:' + c + '"' : '';
  return '<div class="giRow" data-kind="' + kind + '" data-i="' + idx + '" data-k="' + k + '">' +
    '<span class="giIdx">属性 ' + (k + 1) + '</span>' +
    '<button class="giPickBtn' + (a.name ? '' : ' noattr') + '"' + btnStyle + '>' +
      '<span class="giPickTxt">' + (a.name ? esc(a.name) : '选择属性') + '</span>' +
      '<span class="giPickCaret">▾</span>' +
    '</button>' +
    '<input type="number" class="giPts" min="0" max="12" value="' + (a.name ? (a.points || 0) : 0) + '"' +
      (a.name ? '' : ' disabled') + ' placeholder="0-12">' +
    '<span class="giUnit">点</span>' +
  '</div>';
}

/** 垫子卡片（带概率） */
function giMatCard(gem, idx) {
  const v = giVerdictFor(idx);
  const chosen = giState.swallow === idx;
  const cls = 'giCard ' + (v.percent >= 60 ? 'hit' : (v.percent > 0 ? '' : 'miss')) + (chosen ? ' chosen' : '');
  let h = '<div class="' + cls + '" data-i="' + idx + '">' +
    '<div class="giCardHd clickable" data-sw="' + idx + '" title="点击设为吞并目标">' +
      '<span class="giCardName">垫子 ' + (idx + 1) + '</span>' +
      '<span class="giCardSum' + (v.totalPoints ? ' nz' : '') + '">' + v.totalPoints + ' 点</span>' +
    '</div>';
  gem.attributes.forEach((a, k) => { h += giRowHtml('mat', idx, k, a); });
  // 概率条
  const lvl = v.percent >= 60 ? 'ok' : (v.percent > 0 ? 'warn' : 'bad');
  const col = lvl === 'ok' ? '#8fc150' : (lvl === 'warn' ? '#d8a35a' : '#e06c75');
  h += '<div class="giProb">' +
    '<div class="giProbTop">' +
      '<span class="giProbVal ' + lvl + '">' + (v.canTake ? v.percent + '%' : '—') + '</span>' +
      '<span class="giProbLab">' + v.label + '</span>' +
    '</div>' +
    '<div class="giProbTrack"><i style="width:' + (v.canTake ? v.percent : 0) + '%;background:' + col + '"></i></div>' +
    '<div class="giProbWhy">' + esc(v.reason) + '</div>' +
  '</div>';
  h += '</div>';
  return h;
}

/* ---------------- 概率模型 ---------------- */
/**
 * 判定某垫子能否被成品顶掉，并给出概率。
 * 基础概率沿用游戏的「必吞」判定：
 *   ① 垫子全部属性 ⊆ 成品属性
 *   ② 垫子总点数 < 成品总点数
 * 概率按「点数占比」估算：垫子越小、成品越大 → 越容易被吞。
 */
function giVerdictFor(idx) {
  giEnsure();
  const prod = giState.product[0];
  const mat = giState.mats[idx];
  if (!mat) return { canTake:false, percent:0, label:'不可顶掉', reason:'垫子不存在', totalPoints:0 };

  const used = mat.attributes.filter(a => a.name);
  const totalPts = used.reduce((s, a) => s + (a.points || 0), 0);
  const prodUsed = prod.attributes.filter(a => a.name);
  const prodNames = prodUsed.map(a => a.name);
  const prodTotal = giProdTotal();

  if (!used.length) {
    return { canTake:false, percent:0, label:'不可顶掉', reason:'垫子还没填属性', totalPoints:0 };
  }
  if (!prodTotal) {
    return { canTake:false, percent:0, label:'不可顶掉', reason:'成品还没填属性或点数为 0', totalPoints:totalPts };
  }

  // ① 属性包含检查
  const bad = used.find(a => prodNames.indexOf(a.name) < 0);
  if (bad) {
    return { canTake:false, percent:0, label:'不可顶掉',
             reason:'属性「' + bad.name + '」不在成品中，无法被顶掉', totalPoints:totalPts };
  }
  // ② 点数比较
  if (totalPts >= prodTotal) {
    return { canTake:false, percent:0, label:'不可顶掉',
             reason:'垫子 ' + totalPts + ' 点 ≥ 成品 ' + prodTotal + ' 点，点数不够压制', totalPoints:totalPts };
  }

  // ③ 估算概率：点数差越大越容易被吞
  const diff = prodTotal - totalPts;
  // 以 10 点为一个档位（单颗宝石上限）
  let pct = Math.round(Math.min(95, 35 + diff * 6));
  // 属性完全一致（垫子属性 = 成品属性子集且顺序靠前）再加一点
  const sameSet = used.every(a => {
    const pi = prodUsed.findIndex(p => p.name === a.name);
    return pi >= 0;
  });
  if (sameSet && used.length >= 2) pct = Math.min(95, pct + 5);

  let label;
  if (pct >= 80) label = '大概率顶掉';
  else if (pct >= 60) label = '较可能顶掉';
  else if (pct >= 40) label = '概率一般';
  else label = '概率偏低';

  const reason = '点数差 ' + diff + '（成品 ' + prodTotal + ' − 垫子 ' + totalPts + '），属性全部被成品包含';
  return { canTake:true, percent:pct, label:label, reason:reason, totalPoints:totalPts, diff:diff };
}

/* ---------------- 统计 ---------------- */
function giProdTotal() {
  const g = giEnsure().product[0];
  return g.attributes.reduce((s, a) => s + (a.name ? (a.points || 0) : 0), 0);
}

function renderGiStats() {
  giEnsure();
  const verdicts = giState.mats.map((_, i) => giVerdictFor(i));
  const canTake = verdicts.filter(v => v.canTake);
  const avail = canTake.length;

  if ($('#giProdTotal')) $('#giProdTotal').textContent = nf(giProdTotal());
  if ($('#giAvailable')) {
    $('#giAvailable').textContent = avail + '/' + giState.mats.length;
    $('#giAvailable').parentElement.classList.toggle('giBad', avail === 0);
  }
  // 最优（概率最高）与用户指定
  if ($('#giTop')) {
    if (giState.swallow >= 0 && giState.swallow < verdicts.length) {
      const v = verdicts[giState.swallow];
      $('#giTop').textContent = '垫子 ' + (giState.swallow + 1);
      $('#giBest').textContent = v.canTake ? (v.percent + '%') : '不可';
    } else if (canTake.length) {
      let bi = 0;
      verdicts.forEach((v, i) => { if (v.canTake && v.percent > verdicts[bi].percent) bi = i; });
      $('#giTop').textContent = '垫子 ' + (bi + 1);
      $('#giBest').textContent = verdicts[bi].percent + '%';
    } else {
      $('#giTop').textContent = '-';
      $('#giBest').textContent = '-';
    }
  }

  renderGiResult(verdicts);
}

/* ---------------- 结论 ---------------- */
function renderGiResult(verdictsIn) {
  giEnsure();
  const verdicts = verdictsIn || giState.mats.map((_, i) => giVerdictFor(i));
  const canTake = [];
  verdicts.forEach((v, i) => { if (v.canTake) canTake.push(i); });

  // 用户指定的目标
  let targetIdx = -1;
  if (giState.swallow >= 0 && giState.swallow < verdicts.length && verdicts[giState.swallow].canTake)
    targetIdx = giState.swallow;
  else if (canTake.length) {
    let bi = canTake[0];
    canTake.forEach(i => { if (verdicts[i].percent > verdicts[bi].percent) bi = i; });
    targetIdx = bi;
  }

  $('#giResultSub').textContent = canTake.length
    ? ('共 ' + canTake.length + ' 个垫子可被顶掉')
    : '没有可被顶掉的垫子';

  let h = '';
  if (targetIdx >= 0) {
    const v = verdicts[targetIdx];
    h += '<div class="giVerdict ok">' +
      '✓ 基本可以顶掉 <b>垫子 ' + (targetIdx + 1) + '</b>　成功率约 <b>' + v.percent + '%</b>（' + v.label + '）<br>' +
      '<span style="font-size:11px;color:var(--text-3)">' + esc(v.reason) + '</span>' +
      (giState.swallow >= 0 ? '<br><span style="font-size:11px;color:var(--gold)">已指定吞并目标</span>' : '') +
    '</div>';
  } else {
    h += '<div class="giVerdict no">✗ 没有可被顶掉的垫子<br>' +
      '<span style="font-size:11px;color:var(--text-3)">说明没有必吞项，打宝石基本是随机上，不建议继续</span></div>';
  }

  h += '<div style="padding:0 16px 12px"><table class="giTable"><thead><tr>' +
    '<th>垫子</th><th>属性</th><th class="num">点数</th><th class="num">差</th>' +
    '<th>能否顶掉</th><th class="num">概率</th><th>原因</th></tr></thead><tbody>';
  verdicts.forEach((v, i) => {
    const used = giState.mats[i].attributes.filter(a => a.name);
    const attrs = used.length ? used.map(a => esc(a.name) + ' ' + (a.points || 0)).join('、') : '—';
    const lvl = v.percent >= 60 ? 'ok' : (v.percent > 0 ? 'warn' : 'bad');
    const tag = v.canTake ? '<span class="giTag ' + lvl + '">可顶掉</span>' : '<span class="giTag bad">不可</span>';
    h += '<tr' + (i === targetIdx ? ' style="background:rgba(233,201,124,.1)"' : '') + '>' +
      '<td>' + (i === targetIdx ? '⭐ ' : '') + '垫子 ' + (i + 1) + '</td>' +
      '<td>' + attrs + '</td>' +
      '<td class="num">' + v.totalPoints + '</td>' +
      '<td class="num">' + (v.canTake ? ('−' + v.diff) : '—') + '</td>' +
      '<td>' + tag + '</td>' +
      '<td class="num">' + (v.canTake ? (v.percent + '%') : '—') + '</td>' +
      '<td style="color:var(--text-3);font-size:11px">' + esc(v.reason) + '</td>' +
    '</tr>';
  });
  h += '</tbody></table></div>';

  $('#giResult').innerHTML = h;
}

/* ---------------- 绑定 ---------------- */
function bindGemInlay() {
  // 点属性按钮 → 打开选择器
  $$('#tool-geminlay .giPickBtn').forEach(btn => btn.onclick = () => {
    const row = btn.closest('.giRow');
    giPickTarget = { kind: row.dataset.kind, i: Number(row.dataset.i), k: Number(row.dataset.k) };
    openGiPicker();
  });

  // 点数
  $$('#tool-geminlay .giPts').forEach(inp => {
    inp.onchange = () => {
      const row = inp.closest('.giRow');
      const kind = row.dataset.kind, i = Number(row.dataset.i), k = Number(row.dataset.k);
      const gem = gemAt(kind, i);
      if (!gem) return;
      gem.attributes[k].points = Math.max(0, Math.min(GI_MAX_POINTS, parseInt(inp.value || '0', 10) || 0));
      inp.value = gem.attributes[k].points;
      refreshGiLive();
    };
    inp.onkeydown = (e) => { if (e.key === 'Enter') { e.preventDefault(); inp.blur(); } };
  });

  // 吞并目标按钮
  $$('#giSwallowBtns .giSwBtn').forEach(b => b.onclick = () => {
    giState.swallow = Number(b.dataset.sw);
    renderGemInlay();
  });

  // 点垫子标题设为吞并目标
  $$('#giMatList .giCardHd.clickable').forEach(hd => hd.onclick = () => {
    const idx = Number(hd.parentElement.dataset.i);
    giState.swallow = (giState.swallow === idx ? -1 : idx);
    renderGemInlay();
  });
}

function gemAt(kind, i) {
  giEnsure();
  if (kind === 'product') return giState.product[0];
  return giState.mats[i] || null;
}

/** 轻量刷新：只更新合计与概率，不重建输入框（避免失焦） */
function refreshGiLive() {
  // 更新卡片合计
  $$('#giMatList .giCard').forEach(card => {
    const i = Number(card.dataset.i);
    const gem = giState.mats[i];
    if (!gem) return;
    const total = gem.attributes.reduce((s, a) => s + (a.name ? (a.points || 0) : 0), 0);
    const sumEl = card.querySelector('.giCardSum');
    if (sumEl) { sumEl.textContent = total + ' 点'; sumEl.classList.toggle('nz', !!total); }
  });
  const psum = $('#giProdList .giCardSum');
  if (psum) {
    const t = giProdTotal();
    psum.textContent = t + ' 点';
    psum.classList.toggle('nz', !!t);
  }
  renderGiStats();
}

/* ---------------- 属性选择器 ---------------- */
function openGiPicker() {
  if (!giPickTarget) return;
  giPickCat = 'all';
  // 分类筛选下拉
  const sel = $('#giPickFilter');
  sel.innerHTML = '<option value="all">全部属性</option>' +
    giCats().map(c => '<option value="' + esc(c.name) + '">' + esc(c.name) + '</option>').join('');
  sel.value = 'all';
  sel.onchange = () => { giPickCat = sel.value; renderGiPickBody(); };

  renderGiPickBody();
  $('#giPicker').classList.add('on');
}

function renderGiPickBody() {
  if (!giPickTarget) return;
  const gem = gemAt(giPickTarget.kind, giPickTarget.i);
  const cur = gem ? (gem.attributes[giPickTarget.k] || {}).name : '';
  let h = '';
  giCats().forEach(c => {
    if (giPickCat !== 'all' && giPickCat !== c.name) return;
    const gems = c.gems || [];
    if (!gems.length) return;
    h += '<div class="giCat">' +
      '<div class="giCatHd">' + esc(c.name) + '</div>' +
      '<div class="giCatChips">' +
        gems.map(g => {
          const col = gemHi[g] || '';
          const st = col ? ' style="border-color:' + col + ';color:' + col + ';background:' + col + '26"' : '';
          return '<span class="giChip' + (g === cur ? ' on' : '') + '" data-g="' + esc(g) + '"' + st + '>' + esc(g) + '</span>';
        }).join('') +
      '</div></div>';
  });
  $('#giPickBody').innerHTML = h || '<div class="hint" style="padding:16px;text-align:center">没有匹配的属性</div>';

  $$('#giPickBody .giChip').forEach(chip => chip.onclick = () => {
    applyGiPick(chip.dataset.g);
  });
}

function applyGiPick(name) {
  if (!giPickTarget) return;
  const gem = gemAt(giPickTarget.kind, giPickTarget.i);
  if (!gem) return;
  const a = gem.attributes[giPickTarget.k];
  a.name = name;
  if (name && !a.points) a.points = 0;
  closeGiPicker();
  renderGemInlay();
}

function closeGiPicker() {
  $('#giPicker').classList.remove('on');
  giPickTarget = null;
}

function clearGiPick() {
  if (!giPickTarget) return;
  const gem = gemAt(giPickTarget.kind, giPickTarget.i);
  if (gem) {
    gem.attributes[giPickTarget.k].name = '';
    gem.attributes[giPickTarget.k].points = 0;
  }
  closeGiPicker();
  renderGemInlay();
}

/* ---------------- 操作 ---------------- */
async function saveGemInlay() {
  giEnsure();
  try {
    const r = await post('/api/gem/inlay/save', giState);
    toast(r.message || '已保存');
  } catch(e) { toast('保存失败：' + e.message); }
}

async function clearGiProd() {
  if (!(await nkConfirm('清空成品的 3 个属性位？'))) return;
  giState.product[0] = giEmptyGem();
  giState.swallow = -1;
  renderGemInlay();
}

async function clearGiMat() {
  if (!(await nkConfirm('清空所有垫子？'))) return;
  giState.mats = [giEmptyGem(), giEmptyGem(), giEmptyGem()];
  giState.swallow = -1;
  renderGemInlay();
}

function addGiMat() {
  giEnsure();
  if (giState.mats.length >= 3) { toast('垫子最多 3 个'); return; }
  giState.mats.push(giEmptyGem());
  renderGemInlay();
}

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

