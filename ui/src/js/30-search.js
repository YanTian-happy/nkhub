/* ==================== v4.23：跨箱子搜索（物品 / 宝石 / 附魔） ==================== */
let isSeq = 0;
async function itemSearch(kw) {
  const box = $('#isResults');
  if (!box) return;
  kw = String(kw || '').trim();
  const clr = $('#isClear');
  if (clr) clr.style.display = kw ? '' : 'none';
  const hint = $('#isHint');
  if (!kw) {
    box.innerHTML = '';
    if (hint) hint.textContent = '物品名、宝石名或附魔名都行，结果显示所在箱子';
    return;
  }
  const mine = ++isSeq;
  box.innerHTML = '<div class="hint">搜索中…</div>';
  let rows = [];
  try {
    rows = await api('/api/item/search?q=' + encodeURIComponent(kw) + '&limit=200');
  } catch(e) {
    if (mine === isSeq) box.innerHTML = '<div class="hint">搜索失败：' + esc(e.message) + '</div>';
    return;
  }
  if (mine !== isSeq) return;
  if (!Array.isArray(rows)) rows = [];
  // v4.24：无论有没有命中都切到「检索结果」页签，空态也在那里显示
  window.__searchRows = rows;
  const tabBtn = $$('#chestTabs button').find(b => b.dataset.v === 'search');
  if (tabBtn) tabBtn.textContent = rows.length ? ('检索结果 (' + rows.length + ')') : '检索结果';
  if (hint) hint.textContent = rows.length ? ('命中 ' + rows.length + ' 条') : '没有匹配';
  switchChestView('search');
  if (!rows.length) {
    box.innerHTML = '<div class="empty" style="padding:18px"><div class="ic">∅</div>没有匹配「' + esc(kw) + '」</div>';
    return;
  }
  box.innerHTML = rows.map((r, i) => {
    const tag = r.match === 'gem'
      ? '<span class="tag blue" style="font-size:11px">宝石</span>'
      : r.match === 'enchant'
        ? '<span class="tag purple" style="font-size:11px">附魔</span>'
        : '<span class="tag gray" style="font-size:11px">名称</span>';
    const why = r.match === 'gem' ? (r.gemText || '')
              : r.match === 'enchant' ? (r.enchText || '') : '';
    return '<div class="isRow" data-i="' + i + '">' + ico(r.icon, 26) +
      '<div class="isMain"><div class="isName">' + esc(r.name || r.itemId || '未知道具') + ' ' + tag + '</div>' +
      (why ? '<div class="isWhy">' + esc(why) + '</div>' : '') +
      '<div class="isWhere">' + esc(r.chestLabel || '（无标签）') + ' @ <span class="mono">' +
        esc(dispCoord(r.coord)) + '</span> · 槽 ' + r.slot + ' · ×' + nf(r.count) + '</div></div>' +
      '<span class="isGo">查看 ›</span></div>';
  }).join('');
  box.querySelectorAll('.isRow').forEach(el => {
    el.onclick = () => jumpToItem(rows[Number(el.dataset.i)]);
  });
}

async function jumpToItem(r) {
  if (!r) return;
  if (!chestList.length) { try { await loadChests(); } catch(e) {} }
  const c = chestList.find(x => x.coord === r.coord);
  if (!c) { toast('箱子里没有 ' + r.coord); return; }
  curChest = c;
  switchChestView('one');
  renderChestSide();
  await loadChestItems();
  const tb = $('#tChest tbody');
  if (!tb) return;
  let hit = false;
  tb.querySelectorAll('tr.grpKid').forEach(tr => {
    const slotTd = tr.querySelector('td');
    if (!slotTd || Number(String(slotTd.textContent).trim()) !== Number(r.slot)) return;
    const head = tb.querySelector('tr.grpRow[data-g="' + tr.dataset.p + '"]');
    if (head && head.dataset.open !== '1') head.click();
    tr.scrollIntoView({ block: 'center' });
    tr.style.outline = '2px solid var(--gold)';
    setTimeout(() => { tr.style.outline = ''; }, 2400);
    hit = true;
  });
  // v0.15.4：1 格的物品没有子行，直接高亮主行（以前这里会找不到目标、什么都不标）
  if (!hit) {
    const groups = window.__chestGroups || [];
    tb.querySelectorAll('tr.grpRow').forEach(tr => {
      if (hit) return;
      const g = groups[Number(tr.dataset.g)];
      if (!g || !g.slots || g.slots.length !== 1) return;
      if (Number(g.slots[0].slot) !== Number(r.slot)) return;
      tr.scrollIntoView({ block: 'center' });
      tr.style.outline = '2px solid var(--gold)';
      setTimeout(() => { tr.style.outline = ''; }, 2400);
      hit = true;
    });
  }
}

async function findItem(itemId) {
  // kw 已不在这里使用（v4.24：全局搜索独立）
  try {
    const all = await api('/api/chests');
    const hits = [];
    for (const c of all) {
      const items = await api('/api/chest/items?coord=' + encodeURIComponent(c.coord));
      const matched = items.filter(it => it.itemId === itemId);
      if (matched.length) hits.push({ chest: c, items: matched });
    }
    if (!hits.length) { toast('没有箱子包含该物品'); return; }
    showItemModal(itemId, hits);
  } catch(e) { toast('检索失败：' + e.message); }
}

function showItemModal(itemId, hits) {
  const total = hits.reduce((a, h) => a + h.items.reduce((b, i) => b + i.count, 0), 0);
  const stacks = Math.floor(total / 99);
  const rep = hits[0].items[0] || {};
  const name = (rep.name && rep.name !== itemId) ? rep.name : '未知道具';

  $('#infoTitle').textContent = '物品所在箱子';

  let html = '<div style="display:flex;align-items:center;gap:12px;padding:12px;margin-bottom:12px;' +
    'background:linear-gradient(180deg,rgba(255,255,255,.06),rgba(0,0,0,.18));border:1px solid #4d5466;border-radius:10px">' +
    ico(rep.icon, 44) +
    '<div style="flex:1;min-width:0">' +
      '<div style="font-size:14px;font-weight:700;color:var(--gold)">' + esc(name) + '</div>' +
      '<div class="mono" style="font-size:11px;color:var(--text-3);margin-top:2px">' + esc(itemId) + '</div>' +
    '</div>' +
    '<div style="text-align:right">' +
      '<div style="font-size:18px;font-weight:700">' + nf(total) + '</div>' +
      '<div style="font-size:11px;color:var(--text-3)">共 ' + hits.length + ' 个箱子' +
        (stacks > 0 ? ' · <span style="color:var(--gold)">' + stacks + '/组</span>' : '') + '</div>' +
    '</div></div>';

  html += hits.map((h, ci) => {
    const t = h.items.reduce((a, i) => a + i.count, 0);
    const stk = Math.floor(t / 99);
    const chips = h.items.map(it =>
      '<span style="display:inline-block;padding:2px 7px;margin:3px 4px 0 0;border-radius:5px;' +
      'background:rgba(0,0,0,.25);border:1px solid rgba(255,255,255,.08);font-size:11px;color:var(--text-2)">' +
      '槽 ' + it.slot + ' × ' + nf(it.count) + '</span>').join('');
    return '<div class="cc">' +
      '<div class="ccHead" data-i="' + ci + '" style="display:flex;align-items:center;gap:8px;cursor:pointer;padding:9px 10px;' +
      'background:rgba(0,0,0,.16);border:1px solid rgba(255,255,255,.08);border-radius:8px">' +
        '<span style="flex:1;font-weight:700;color:var(--text)">' + esc(h.chest.label || '（无标签）') + '</span>' +
        '<span class="mono" style="font-size:11px;color:var(--text-3)">' + esc(dispCoord(h.chest.coord)) + '</span>' +
        '<span class="tag">' + h.items.length + ' 格</span>' +
        '<span class="tag g">' + nf(t) + ' 件</span>' +
        (stk > 0 ? '<span class="tag y">' + stk + '/组</span>' : '') +
        '<span style="color:var(--text-3);font-size:11px">▾</span>' +
      '</div>' +
      '<div class="ccBody" data-b="' + ci + '" style="display:none;padding:2px 10px 10px">' + chips + '</div>' +
    '</div>';
  }).join('');

  $('#infoBody').innerHTML = html;
  $('#infoBody').querySelectorAll('.ccHead').forEach(hd => {
    hd.onclick = () => {
      const b = $('#infoBody').querySelector('.ccBody[data-b="' + hd.dataset.i + '"]');
      if (!b) return;
      const show = b.style.display === 'none';
      b.style.display = show ? '' : 'none';
    };
  });
  $('#infoModal').classList.add('on');
}

