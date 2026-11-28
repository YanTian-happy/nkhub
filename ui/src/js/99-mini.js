/* ==================== v0.21：浮窗精简页（D 项） ====================
   ?mini=1 时只渲染 #miniRoot：一个搜索框 + 结果列表。主程序用置顶无边框窗加载这个地址，
   全局热键 Ctrl+Shift+S 开/关、Ctrl+Shift+C 聚焦。条目点击通过 WebView2 消息通知主程序跳转。 */
async function miniInit() {
  const q = $('#miniQ'), list = $('#miniList'), dot = $('#miniDot'), cnt = $('#miniCount');
  if (!q || !list) return;
  let seq = 0, timer = 0;

  async function run() {
    const kw = String(q.value || '').trim();
    if (!kw) { loadAll(); return; }
    const mine = ++seq;
    list.innerHTML = '<div class="miniEmpty">搜索中…</div>';
    let rows = [];
    try {
      rows = await api('/api/item/search?q=' + encodeURIComponent(kw) + '&limit=80');
    } catch (e) {
      if (mine === seq) list.innerHTML = '<div class="miniEmpty">搜索失败：' + esc(e.message) + '</div>';
      return;
    }
    if (mine !== seq) return;
    if (!Array.isArray(rows)) rows = [];
    if (cnt) cnt.textContent = rows.length ? (rows.length + ' 条') : '';
    if (!rows.length) {
      list.innerHTML = '<div class="miniEmpty">没有匹配「' + esc(kw) + '」</div>';
      return;
    }
    list.innerHTML = rows.map((r, i) =>
      '<div class="miniRow" data-i="' + i + '">' +
        '<div><div class="nm">' + esc(r.name || r.itemId || '未知道具') + '</div>' +
        '<div class="wh">' + esc(r.chestLabel || '（无标签）') + ' · ' + esc(dispCoord(r.coord)) +
        ' · 槽' + r.slot + ' · ×' + nf(r.count) + '</div></div>' +
      '</div>').join('');
    list.querySelectorAll('.miniRow').forEach(el => {
      el.onclick = () => {
        const r = rows[Number(el.dataset.i)];
        if (!r) return;
        try {
          window.chrome.webview.postMessage(JSON.stringify({ type: 'jump', coord: r.coord, slot: r.slot }));
        } catch (e) { /* 普通浏览器里打开时没有宿主，忽略 */ }
      };
    });
  }

  q.oninput = () => { clearTimeout(timer); timer = setTimeout(run, 280); };
  q.onkeydown = e => {
    if (e.key === 'Enter') { clearTimeout(timer); run(); }
    else if (e.key === 'Escape') {
      try { window.chrome.webview.postMessage(JSON.stringify({ type: 'hide' })); } catch (err) { }
    }
  };


  async function status() {
    try {
      const s = await api('/api/capture/status');
      if (dot) dot.classList.toggle('on', !!(s && s.running));
    } catch (e) { }
  }
  // v0.21.5：没有关键词时列出「全部物品」（按数量排序），点条目回主窗口检索
  async function loadAll() {
    const mine = ++seq;
    if (cnt) cnt.textContent = '';
    list.innerHTML = '<div class="miniEmpty">加载全部物品…</div>';
    let rows = [];
    try { rows = await api('/api/rank?limit=150'); } catch (e) {
      if (mine === seq) list.innerHTML = '<div class="miniEmpty">读取失败：' + esc(e.message) + '</div>';
      return;
    }
    if (mine !== seq) return;
    if (!Array.isArray(rows) || !rows.length) {
      list.innerHTML = '<div class="miniEmpty">还没有箱子数据<br>先去抓包开几个箱子</div>';
      return;
    }
    if (cnt) cnt.textContent = rows.length + ' 种';
    list.innerHTML = rows.map(r =>
      '<div class="miniRow" data-id="' + esc(r.itemId) + '">' +
        ico(r.icon, 22) +
        '<div><div class="nm">' + esc(r.name || r.itemId) + '</div>' +
        '<div class="wh">×' + nf(r.total) + ' · ' + r.chests + ' 个箱子 · ' + r.slots + ' 格</div></div>' +
      '</div>').join('');
    list.querySelectorAll('.miniRow').forEach(el => {
      el.onclick = () => {
        try { window.chrome.webview.postMessage(JSON.stringify({ type: 'item', itemId: el.dataset.id })); }
        catch (e) { }
      };
    });
  }

  setInterval(status, 5000);
  status();
  try { q.focus(); } catch (e) { }
  // v0.21：支持 ?q=关键词 预填（深链 / 排查用）
  try {
    const pre = new URLSearchParams(location.search).get('q');
    if (pre) q.value = pre;
  } catch (e) { }
  run();
}

