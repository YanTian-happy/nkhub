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

