/* ==================== 命令面板（v0.23.00）====================
   Ctrl+K / 头部「搜索」打开：页面、物品、箱子、账号一起搜，回车直达。
   依赖：10-core 的 api/esc/$, 20-shell 的 PAGES/switchTab/openChestCoord。 */

const CMDK_PAGES = [
  ['home', '总览'], ['acc', '账号管理'], ['chest', '箱子内容'],
  ['shelf', '货架'], ['chat', '聊天分析'], ['digboost', '风险层'], ['box', '百宝箱'], ['mod', '插件管理']
];

let cmdkOpen = false;
let cmdkItems = [];
let cmdkSel = 0;
let cmdkTimer = 0;
let cmdkSeq = 0;

function cmdkEl() { return document.getElementById('cmdk'); }

function openCmdk() {
  const m = cmdkEl();
  if (!m) return;
  cmdkOpen = true;
  m.classList.add('on');
  const q = document.getElementById('cmdkInput');
  if (q) {
    q.value = '';
    setTimeout(() => { try { q.focus(); } catch (e) {} }, 20);
  }
  cmdkRender(cmdkDefaults());
}

function closeCmdk() {
  cmdkOpen = false;
  const m = cmdkEl();
  if (m) m.classList.remove('on');
}

function toggleCmdk() { if (cmdkOpen) closeCmdk(); else openCmdk(); }

function cmdkDefaults() {
  const out = [];
  CMDK_PAGES.forEach(p => {
    const def = (typeof PAGES !== 'undefined' && PAGES[p[0]]) || null;
    out.push({
      kind: '页面',
      name: (def && def.title) || p[1],
      sub: '切换到该页',
      run: () => { closeCmdk(); switchTab(p[0]); }
    });
  });
  out.push({
    kind: '提示',
    name: '输入关键词搜索物品 / 箱子 / 账号',
    sub: '↑↓ 选择 · Enter 打开',
    run: () => {}
  });
  return out;
}

function cmdkSearch(kw) {
  kw = String(kw || '').trim();
  const seq = ++cmdkSeq;
  if (!kw) { cmdkRender(cmdkDefaults()); return; }
  const low = kw.toLowerCase();
  const out = [];

  CMDK_PAGES.forEach(p => {
    const def = (typeof PAGES !== 'undefined' && PAGES[p[0]]) || null;
    const title = (def && def.title) || p[1];
    if (title.indexOf(kw) >= 0 || p[0].indexOf(low) >= 0) {
      out.push({ kind: '页面', name: title, sub: '切换到该页', run: () => { closeCmdk(); switchTab(p[0]); } });
    }
  });
  try {
    (chestList || []).forEach(c => {
      if (out.length > 40) return;
      const text = ((c.label || '') + ' ' + (c.coord || '') + ' ' + dispCoord(c.coord)).toLowerCase();
      if (text.indexOf(low) >= 0) {
        out.push({
          kind: '箱子', name: c.label || dispCoord(c.coord), sub: dispCoord(c.coord),
          run: () => { closeCmdk(); openChestCoord(c.coord); }
        });
      }
    });
  } catch (e) {}

  Promise.all([
    api('/api/item/search?q=' + encodeURIComponent(kw) + '&limit=6').catch(() => []),
    api('/api/accounts?group=all').catch(() => [])
  ]).then(res => {
    if (seq !== cmdkSeq) return;
    (res[0] || []).forEach(r => out.push({
      kind: '物品',
      name: r.name || r.itemId || '未知物品',
      sub: (r.chestLabel ? r.chestLabel + ' · ' : '') + (r.coord || '') + ' · 槽' + r.slot,
      run: () => { closeCmdk(); openChestCoord(r.coord); }
    }));
    (res[1] || []).filter(a => {
      const t = ((a.name || '') + ' ' + (a.account || '')).toLowerCase();
      return t.indexOf(low) >= 0;
    }).slice(0, 5).forEach(a => out.push({
      kind: '账号', name: a.name || a.account || '未命名',
      sub: (a.group || '未分组') + ' · ' + (a.account || ''),
      run: () => {
        closeCmdk(); switchTab('acc');
        const q = $('#accQ');
        if (q) { q.value = a.name || a.account || ''; loadAccounts(); }
      }
    }));
    cmdkRender(out);
  });
  // 先显示本地命中，接口结果回来再补（避免空列表闪烁）
  if (out.length) cmdkRender(out);
}

function cmdkRender(items) {
  cmdkItems = items || [];
  cmdkSel = 0;
  const box = document.getElementById('cmdkList');
  if (!box) return;
  if (!cmdkItems.length) {
    box.innerHTML = '<div class="ckEmpty">没有匹配项</div>';
    return;
  }
  box.innerHTML = cmdkItems.map((it, i) =>
    '<div class="ck' + (i === 0 ? ' on' : '') + '" data-i="' + i + '">' +
      '<span class="ckL">' + esc(it.kind || '') + '</span>' +
      '<span class="ckN">' + esc(it.name || '') + '</span>' +
      '<span class="ckS">' + esc(it.sub || '') + '</span>' +
    '</div>').join('');
  box.querySelectorAll('.ck').forEach(el => {
    el.onclick = () => cmdkRun(Number(el.dataset.i));
    el.onmousemove = () => cmdkSelect(Number(el.dataset.i));
  });
  cmdkScrollIntoView();
}

function cmdkSelect(i) {
  if (!cmdkItems.length) return;
  cmdkSel = Math.max(0, Math.min(i, cmdkItems.length - 1));
  const box = document.getElementById('cmdkList');
  if (!box) return;
  box.querySelectorAll('.ck').forEach(el => {
    el.classList.toggle('on', Number(el.dataset.i) === cmdkSel);
  });
  cmdkScrollIntoView();
}

function cmdkScrollIntoView() {
  try {
    const box = document.getElementById('cmdkList');
    if (!box) return;
    const el = box.querySelector('.ck.on');
    if (el && el.scrollIntoView) el.scrollIntoView({ block: 'nearest' });
  } catch (e) {}
}

function cmdkRun(i) {
  const it = cmdkItems[i];
  if (!it) return;
  try { it.run(); } catch (e) { toast('打开失败：' + e.message); }
}

function bindCmdk() {
  const btn = document.getElementById('btnCmdk');
  if (btn) btn.onclick = () => toggleCmdk();
  const m = cmdkEl();
  if (m) m.addEventListener('mousedown', e => { if (e.target === m) closeCmdk(); });
  const q = document.getElementById('cmdkInput');
  if (q) {
    q.addEventListener('input', () => {
      const kw = q.value;
      clearTimeout(cmdkTimer);
      cmdkTimer = setTimeout(() => cmdkSearch(kw), 160);
    });
    q.addEventListener('keydown', e => {
      if (e.key === 'ArrowDown') { e.preventDefault(); cmdkSelect(cmdkSel + 1); }
      else if (e.key === 'ArrowUp') { e.preventDefault(); cmdkSelect(cmdkSel - 1); }
      else if (e.key === 'Enter') { e.preventDefault(); cmdkRun(cmdkSel); }
      else if (e.key === 'Escape') { e.preventDefault(); closeCmdk(); }
    });
  }
  document.addEventListener('keydown', function (e) {
    const mod = e.ctrlKey || e.metaKey;
    if (mod && (e.key === 'k' || e.key === 'K')) {
      e.preventDefault();
      toggleCmdk();
      return;
    }
    if (e.key === 'Escape' && cmdkOpen) { closeCmdk(); return; }
    if (cmdkOpen) return;
    // '/' 聚焦当前页的搜索框
    if (e.key === '/' && !mod && !e.altKey) {
      const t = e.target;
      const tag = (t && t.tagName) || '';
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || (t && t.isContentEditable)) return;
      const map = { chest: '#isQ', acc: '#accQ', chat: '#chatQ', box: '#catQ', shelf: '#shelfQ' };
      let el = map[current] ? $(map[current]) : null;
      if (!el) el = document.querySelector('.page.on input[type=text]');
      if (el) {
        e.preventDefault();
        el.focus();
        if (el.select) el.select();
      }
      return;
    }
    // Alt+1~8 快速切页
    if (e.altKey && /^[1-8]$/.test(e.key)) {
      const tabs = ['home', 'acc', 'chest', 'shelf', 'chat', 'digboost', 'box'];
      const tab = tabs[Number(e.key) - 1];
      if (!tab) return;
      if (IS_MOBILE && (tab === 'chest' || tab === 'chat')) return;
      e.preventDefault();
      switchTab(tab);
    }
  });
}
