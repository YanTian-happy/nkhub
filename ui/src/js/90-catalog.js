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

