/* ==================== 初始化 ==================== */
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

/* ==================== v0.21.2/0.21.5：版本管理（本地备份 + 可选远程清单） ==================== */
function verSize(n) {
  n = Number(n) || 0;
  if (n >= 1024 * 1024 * 1024) return (n / 1024 / 1024 / 1024).toFixed(2) + ' GB';
  if (n >= 1024 * 1024) return (n / 1024 / 1024).toFixed(1) + ' MB';
  if (n >= 1024) return Math.round(n / 1024) + ' KB';
  return n + ' B';
}

function verMsg(t) {
  const el = $('#verMsg');
  if (el) el.textContent = t || '';
}

let verRows = [];
let verSel = '';

function renderVerList() {
  const box = $('#verList'), act = $('#verAct');
  if (!box) return;
  if (!verRows.length) {
    box.innerHTML = '<div class="empty" style="padding:26px"><div class="ic">∅</div>还没有版本<br>' +
      '<span style="font-size:11px;color:var(--text-3)">启动后会自动备份当前版本，也可以点「备份当前版本」</span></div>';
    if (act) { act.disabled = true; act.textContent = '回滚所选版本'; }
    return;
  }
  box.innerHTML = verRows.map(v => {
    const id = v.file || ('remote:' + v.version);
    const on = id === verSel;
    return '<div class="verRow' + (on ? ' on' : '') + '" data-id="' + esc(id) + '" style="display:flex;align-items:center;gap:10px;' +
      'padding:9px 16px;cursor:pointer;border-bottom:1px solid rgba(255,255,255,.05);' +
      (on ? 'background:rgba(120,108,200,.28);' : '') + '">' +
      '<span style="font:600 12px/1.4 Consolas,monospace;color:var(--text)">' +
      (on ? '★ ' : '') + 'v' + esc(v.version || '') + '</span>' +
      (v.current ? '<span class="tag gray" style="font-size:10px">当前</span>' : '') +
      (v.file ? '' : '<span class="tag blue" style="font-size:10px">远程</span>') +
      '<span style="margin-left:auto;font-size:11px;color:var(--text-3)">' + esc(v.time || '') + '</span>' +
      '<span style="width:78px;text-align:right;font-size:11px;color:var(--text-3)">' + (v.size ? verSize(v.size) : '-') + '</span>' +
      '</div>';
  }).join('');
  box.querySelectorAll('.verRow').forEach(el => el.onclick = () => {
    verSel = el.dataset.id;
    renderVerList();
  });
  const sel = verRows.find(v => (v.file || ('remote:' + v.version)) === verSel);
  if (act) {
    act.disabled = !sel;
    act.textContent = sel && !sel.file ? '下载所选版本' : '回滚所选版本';
  }
}

async function loadVersions() {
  if ($('#verList')) $('#verList').innerHTML = '<div class="empty" style="padding:26px">读取中…</div>';
  verRows = [];
  try {
    const r = await api('/api/versions');
    $('#verNow').textContent = '当前 v' + (r.current || '-');
    $('#verDirH').textContent = '本地目录 ' + (r.dir || '');
    (r.rows || []).forEach(v => verRows.push(v));
  } catch (e) { verMsg('读取失败：' + e.message); }
  // 远程清单是可选的：有 versions.json 就合并进来
  try {
    const r2 = await api('/api/versions/remote');
    if (r2 && r2.ok && Array.isArray(r2.rows)) {
      r2.rows.forEach(v => {
        if (!v || !v.version || !v.url) return;
        if (verRows.some(x => x.version === v.version)) return;
        verRows.push({ version: v.version, size: v.size, time: v.time || '', notes: v.notes || '', url: v.url, current: false });
      });
    }
  } catch (e) { }
  verRows.sort((a, b) => verCmp(b.version, a.version));
  renderVerList();
}

function verCmp(a, b) {
  const x = String(a || '').replace(/^v/i, '').split('.').map(Number);
  const y = String(b || '').replace(/^v/i, '').split('.').map(Number);
  const n = Math.max(x.length, y.length);
  for (let i = 0; i < n; i++) {
    const xi = x[i] || 0, yi = y[i] || 0;
    if (xi !== yi) return xi > yi ? 1 : -1;
  }
  return 0;
}

async function verAct() {
  const sel = verRows.find(v => (v.file || ('remote:' + v.version)) === verSel);
  if (!sel) return;
  if (!sel.file) {
    verMsg('正在下载 v' + sel.version + ' …');
    try {
      const r = await post('/api/versions/download', { url: sel.url, version: sel.version });
      verMsg((r && r.message) || '已下载');
      loadVersions();
    } catch (e) { verMsg('下载失败：' + e.message); }
    return;
  }
  if (!(await nkConfirm('回滚到 v' + sel.version + ' ？\n\n程序会退出，用这个备份覆盖当前 exe，然后自动重启。'))) return;
  try {
    const r = await post('/api/versions/restore', { file: sel.file });
    verMsg((r && r.message) || '正在回滚…');
  } catch (e) { verMsg('回滚失败：' + e.message); }
}

async function backupVersion() {
  try {
    const r = await post('/api/versions/backup', {});
    verMsg((r && r.message) || '已备份');
    loadVersions();
  } catch (e) { verMsg('备份失败：' + e.message); }
}

function closeVersions() { $('#verModal').classList.remove('on'); }

function bindVersions() {
  const b = $('#btnVersions');
  if (b) b.onclick = () => { $('#verModal').classList.add('on'); verSel = ''; verMsg(''); loadVersions(); };
  const c = $('#verClose'); if (c) c.onclick = closeVersions;
  const d = $('#verDone'); if (d) d.onclick = closeVersions;
  const r = $('#verRefresh'); if (r) r.onclick = loadVersions;
  const bk = $('#verBackup'); if (bk) bk.onclick = backupVersion;
  const act = $('#verAct'); if (act) act.onclick = verAct;
}

/* ==================== 启动阶段（原生启动画面 → 页面启动画面共用一套说法） ====================
   2026-11-29：启动画面改成「跟着真实初始化走」。
   进度只在 init() 真正走到哪一步时推进；全部完成后才加 .ready 播放揭露动画、收掉画面。
   原生 SplashForm 负责「进程起来到网页首帧」，这里的 #splash 接住「页面初始化到可操作」。 */
const BOOT_STEPS = [
  ['start', '启动'],
  ['gemhi', '载入宝石词条'],
  ['legend', '载入传说装备'],
  ['freq', '读取聊天设置'],
  ['bind', '绑定界面事件'],
  ['online', '检查在线功能'],
  ['gate', '应用聊天屏蔽'],
  ['iconsize', '应用界面设置'],
  ['overview', '载入总览'],
  ['groups', '载入账号分组'],
  ['accounts', '载入账号'],
  ['rank', '统计物品排行'],
  ['chests', '载入箱子'],
  ['chat', '载入聊天记录'],
  ['cap', '读取采集状态'],
  ['side', '渲染侧栏'],
  ['chatdiag', '诊断信息'],
  ['srvstat', '服务器状态'],
  ['route', '恢复上次页面'],
  ['done', '完成']
];
let bootPct = 0;
/** 推进启动阶段：更新 #splash 的百分比与文案，并返回阶段名（init 里的 step 用它记错误点） */
function bootStage(key) {
  const i = BOOT_STEPS.findIndex(s => s[0] === key);
  if (i >= 0) {
    const pct = Math.max(bootPct, Math.round(i * 96 / (BOOT_STEPS.length - 1)));
    bootPct = pct;
    const sp = $('#splash');
    if (sp) {
      const c = sp.querySelector('.spCount');
      if (c) c.textContent = String(pct);
      const st = sp.querySelector('.spStage');
      if (st) st.textContent = BOOT_STEPS[i][1] + (key === 'done' ? '' : '…');
    }
  }
  return key;
}

async function init() {
  // v0.21：浮窗模式只渲染精简页，跳过其它初始化（不拉聊天、不开 SSE）
  if (/[?&]mini=1\b/.test(location.search)) {
    document.documentElement.classList.add('mini');
    try { await miniInit(); } catch (e) { console.error('[mini]', e); }
    return;
  }
  let step = bootStage('start');
  try {
    step = bootStage('gemhi'); loadGemHi();
    step = bootStage('legend'); ensureLegend(); ensureSummon(); ensureJobBase();   // v4.19~4.21：传说装备、戒指技能、魔灵、职业数值
    step = bootStage('freq'); loadFreqSetting(); bindFreqCard();
    step = bootStage('bind');
  bindNotice(); bindAbout(); bindImport(); bindTraySetting(); bindOnlineSettings();
  // v4.25：逐个绑定并各自兜错 —— 之前 bindChestEdit() 抛异常会把后面所有绑定一起带走
  // （编辑按钮、村庄查询按钮全部失效，就是这一条引发的）
  [['chestEdit', bindChestEdit], ['misc', bindMiscSettings], ['modules', bindModules],
   ['update', bindUpdateBanner], ['pluginGate', applyPluginGate], ['phrases', bindPhrases],
   ['village', bindVillageTool], ['events', setupEvents],
   ['versions', bindVersions],
   ['cmdk', bindCmdk], ['uiplugins', bindUiPlugins], ['hotkeys', bindHotkeys]
  ].forEach(([nm, fn]) => { try { fn(); } catch(e) { console.error('[bind] ' + nm + ' 失败', e); } });
  const ba = $('#blkAdd');
  if (ba) ba.onclick = addBlockWord;
  const bi = $('#blkInput');
  if (bi) bi.onkeydown = (e) => { if (e.key === 'Enter') addBlockWord(); };
  const bc = $('#blkClear');
  if (bc) bc.onclick = () => { blockWords = []; saveBlockWords(); };
  loadBlockWords();
  try { bindRadar(); } catch(e) { console.error('[bind] radar 失败', e); }
  const sr = $('#srvRefresh');
  if (sr) sr.onclick = () => loadServerStats();
  const hs = $('#histSearch');
  if (hs) hs.onclick = histSearch;
  const hq = $('#histQ');
  if (hq) hq.onkeydown = (e) => { if (e.key === 'Enter') histSearch(); };
  // loadChatDiag 放到 init 末尾再调，避免打断启动流程
  setInterval(() => { if (current === 'chat') loadChatDiag(); }, 8000);
    step = bootStage('online'); await loadOnlineIntro();
    // 只有配了更新源才检查更新；失败静默（不能因为断网卡启动）
    if (onlineState.autoCheck && onlineState.updateBase) setTimeout(function () { checkUpdate(false); }, 4000);
    step = bootStage('gate'); applyChatGate();
    step = bootStage('iconsize'); applyIconSize(Number(getSetting('iconSize', 40)));
    document.documentElement.style.setProperty('--palpha',
      (Number(getSetting('panelAlpha', 88)) / 100).toFixed(2));
    step = bootStage('overview'); await loadOverview();
    step = bootStage('groups'); await loadAccGroups();
    step = bootStage('accounts'); await loadAccounts();
    step = bootStage('rank'); await loadRank();
    step = bootStage('chests'); await loadChests();
    step = bootStage('chat'); await loadChat();
    step = bootStage('cap'); await pollCap();
    step = bootStage('side'); routeSide();
    step = bootStage('chatdiag'); loadChatDiag();
    step = bootStage('srvstat'); loadServerStats();
    step = bootStage('route'); try { applyLocation(); } catch (e) { console.warn('[route]', e); }
    step = bootStage('done');
  } catch(e) {
    console.error('[init] ' + step, e);
    toast('初始化失败（' + step + '）：' + e.message);
    setSrv(false);
  }
}
// 2026-11-29：init() 的 Promise 交给 boot 用 —— 启动画面等它真的跑完才收
const initReady = init();
/* v0.23.03：版本自愈——后端版本变了，旧页面自动重载一次，
   避免“程序更新了但界面还是旧 JS，看着像不刷新”。只在版本真的变了时 reload，不会循环。 */
(function versionGuard() {
  try {
    fetch('/api/overview').then(r => r.json()).then(o => {
      const v = String((o && o.version) || '');
      if (!v) return;
      let old = '';
      try { old = localStorage.getItem('nk_ui_ver') || ''; } catch (e) {}
      try { localStorage.setItem('nk_ui_ver', v); } catch (e) {}
      if (old && old !== v) { try { location.reload(); } catch (e) {} }
    }).catch(() => {});
  } catch (e) {}
})();
/* 启动：init 真跑完（最多等 8 秒）才收启动画面，再弹公告；
   浮窗模式（?mini=1）没有启动画面，直接跳过。 */
(async function boot() {
  if (/[?&]mini=1\b/.test(location.search)) {
    const s = $('#splash'); if (s) { try { s.remove(); } catch (e) {} }
    return;
  }
  const sp = showSplash();
  const t0 = performance.now();
  await Promise.race([
    initReady.catch(function () {}),
    new Promise(function (r) { setTimeout(r, 8000); })
  ]);
  // 最少展示 550ms，避免一闪而过
  const wait = Math.max(0, 550 - (performance.now() - t0));
  if (wait > 0) await new Promise(r => setTimeout(r, wait));
  sp.finish();
  // 启动画面收完（900ms 揭露 + 320ms 淡出）再弹公告，避免两层遮罩叠在一起
  setTimeout(function () { try { openNotice(false); } catch (e) {} }, sp.skipped ? 300 : 1250);
})();
setInterval(() => {
    if (capState.running) pollCap();
    // v0.14.0：应用内采集不会自己刷新，发完消息看不到自己 → 聊天页每 3 秒拉一次
    try {
      if (current === 'chat' && ($('#chatSource') || {}).value === 'live') loadChatLive();
      if (current === 'chat') pollRadar();
    } catch(e) {}
    // v3.60 兜底：SSE 断了才在箱子页每 3 秒同步一次列表
    // v0.12.5：SSE 在线时不再空转全量重拉（原来 3 秒拉一次 /api/chests + 明细，白白打断增量更新）
    if (current === 'chest' && !liveOn) refreshChestsSoft();
  }, 3000);
// v3.40：抓包开着时，箱子页/已采集箱子页自动刷新（后台挂着也能看到新数据）
setInterval(() => {
  try {
    if (!capState || !capState.running) return;
    if (liveOn) return;                 // v0.12.5：实时通道在线时由 chest_import 增量驱动
    if (current === 'chest') { loadChests(); if (curChest) loadChestItems(); }
    if (current === 'shelf') { loadShelves(); }   // v0.18.0：货架页跟抓包一起刷新
      } catch(e) {}
}, 6000);

/* ==================== 启动画面 ==================== */
const SPLASH_AT_KEY = 'nk_boot_at';
function splashSkipFast() {
  try {
    const last = Number(localStorage.getItem(SPLASH_AT_KEY) || 0);
    localStorage.setItem(SPLASH_AT_KEY, String(Date.now()));
    // v0.23.00：30 分钟内二次启动直接跳过 1.9s 开场，常用场景更快进入
    return last > 0 && (Date.now() - last) < 30 * 60 * 1000;
  } catch (e) { return false; }
}
/* 启动画面：返回 { skipped, finish }。
   - 30 分钟内二次启动直接跳过（和原来一样）
   - finish() 才会播放「黑带揭露 → NKHUB → 扫线 → 淡出」，时长由 CSS 决定（约 940ms）
   - 点画面也能立刻结束 */
function showSplash() {
  const sp = $('#splash');
  if (!sp) return { skipped: true, finish: function () {} };
  if (splashSkipFast()) { try { sp.remove(); } catch (e) {} return { skipped: true, finish: function () {} }; }
  let done = false;
  const finish = function () {
    if (done) return;
    done = true;
    try {
      const c = sp.querySelector('.spCount'); if (c) c.textContent = '100';
      const st = sp.querySelector('.spStage'); if (st) st.textContent = '完成';
      sp.classList.add('ready');
      setTimeout(function () {
        sp.classList.add('hide');
        setTimeout(function () { try { sp.remove(); } catch (e) {} }, 320);
      }, 900);
    } catch (e) {}
  };
  // 点一下也能跳过
  sp.onclick = finish;
  return { skipped: false, finish: finish };
}

/* ==================== 启动公告 ==================== */
const NOTICE_KEY = 'nk_notice_off';
function loadNoticeOff() { try { return localStorage.getItem(NOTICE_KEY) === '1'; } catch(e) { return false; } }
function saveNoticeOff(v) { try { localStorage.setItem(NOTICE_KEY, v ? '1' : '0'); } catch(e) {} }

// v4.37：首次使用必须勾选「已阅读并同意」才能进入；同意状态单独记一个键
const AGREE_KEY = 'nk_notice_agreed';
function loadAgreed() { try { return localStorage.getItem(AGREE_KEY) === '1'; } catch(e) { return false; } }
function saveAgreed(v) { try { localStorage.setItem(AGREE_KEY, v ? '1' : '0'); } catch(e) {} }

function openNotice(force) {
  if (!force && loadNoticeOff()) return false;
  const m = $('#noticeModal');
  if (!m) return false;
  const cb = $('#noticeDontAsk');
  if (cb) cb.checked = loadNoticeOff();
  const ag = $('#noticeAgree');
  if (ag) ag.checked = loadAgreed();
  const ok = $('#noticeOk');
  if (ok) ok.disabled = !(ag && ag.checked);
  m.classList.add('on');
  return true;
}
// v0.10.03：刷新物品字典（读游戏本地化 + 扫描游戏内存，写到 modules\data）
async function refreshItems(full) {
  const msg = full
    ? '【完整重建】\n\n会扫描游戏进程内存枚举全部物品 id，再读 netcraft.mo 取名字。\n' +
      '需要游戏正在运行，约 10-30 秒。\n\n结果写入 modules\\data\\items_meta.json，可随时删除还原。\n\n继续？'
    : '【只刷新名字】\n\n只按现有 id 重读游戏本地化文件 netcraft.mo，不扫内存、不需要游戏运行。\n' +
      '适合游戏更新了翻译的情况。\n\n结果写入 modules\\data\\items_meta.json，可随时删除还原。\n\n继续？';
  if (!(await nkConfirm(msg))) return;
  toast(full ? '正在扫描游戏内存，约需 10-30 秒…' : '正在刷新名字…');
  try {
    const r = await post('/api/items/refresh', { full: !!full });
    showInfo('刷新物品字典', '<pre style="white-space:pre-wrap;font-size:12px;line-height:1.6">' +
      esc(r.message || '(无输出)') + '</pre>');
    if (r.ok) { loadAccounts && loadAccounts(); setTimeout(() => location.reload(), 1200); }
  } catch(e) { toast('刷新失败：' + e.message); }
}

function closeNotice(withSave) {
  const m = $('#noticeModal');
  const cb = $('#noticeDontAsk');
  const ag = $('#noticeAgree');
  if (!(ag && ag.checked) && !loadAgreed()) { toast('请先勾选「我已阅读并同意」'); return false; }
  if (ag && ag.checked) saveAgreed(true);
  if (withSave && cb) saveNoticeOff(cb.checked);
  if (m) m.classList.remove('on');
  return true;
}

function bindNotice() {
  const m = $('#noticeModal');
  if (!m) return;
  const ag = $('#noticeAgree'), ok = $('#noticeOk');
  if (ag && ok) ag.onchange = () => { ok.disabled = !ag.checked; };
  $('#noticeClose').onclick = () => closeNotice(true);
  if (ok) ok.onclick = () => closeNotice(true);
  m.onclick = (e) => { if (e.target === m) closeNotice(true); };
}

/* ==================== 关于 ==================== */
function openAbout() {
  const m = $('#aboutModal');
  if (!m) return;
  const dd = $('#aboutDataDir');
  if (dd) dd.textContent = 'data\\（%APPDATA%\\NkHub\\data）';
  m.classList.add('on');
}
function bindAbout() {
  const m = $('#aboutModal');
  if (!m) return;
  $('#aboutClose').onclick = () => m.classList.remove('on');
  $('#aboutOk').onclick = () => m.classList.remove('on');
  m.onclick = (e) => { if (e.target === m) m.classList.remove('on'); };
}

/* ==================== 通用：复制到剪贴板 ==================== */
function copyText(s, okMsg) {
  try {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(s).then(() => toast(okMsg || '已复制'),
        () => fallbackCopy(s, okMsg));
      return;
    }
  } catch(e) {}
  fallbackCopy(s, okMsg);
}
function fallbackCopy(s, okMsg) {
  try {
    const ta = document.createElement('textarea');
    ta.value = s;
    ta.style.cssText = 'position:fixed;left:-9999px;top:0';
    document.body.appendChild(ta);
    ta.select();
    document.execCommand('copy');
    document.body.removeChild(ta);
    toast(okMsg || '已复制');
  } catch(e) { toast('复制失败，请手动选择文本'); }
}


/* ==================== 导入 Excel ==================== */
let impParsed = null;     // 解析出的账号数组
let impMode = 'append';   // append | replace

function bindImport() {
  const fileInput = document.createElement('input');
  fileInput.type = 'file';
  fileInput.accept = '.xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet';
  fileInput.style.display = 'none';
  document.body.appendChild(fileInput);

  const m = $('#impModal');
  $('#impClose').onclick = closeImport;
  $('#impCancel').onclick = closeImport;
  if (m) m.onclick = (e) => { if (e.target === m) closeImport(); };

  $('#btnAccImport').onclick = () => { fileInput.value = ''; fileInput.click(); };

  fileInput.onchange = async () => {
    const f = fileInput.files && fileInput.files[0];
    if (!f) return;
    if (!/\.xlsx$/i.test(f.name)) { toast('请选择 .xlsx 文件（.xls 不支持）'); return; }
    if (f.size > 20 * 1024 * 1024) { toast('文件太大（上限 20 MB）'); return; }
    await previewImport(f);
  };

  // 导入方式切换
  const seg = $('#impModeSeg');
  if (seg) {
    $$('#impModeSeg button').forEach(b => {
      b.onclick = () => {
        $$('#impModeSeg button').forEach(x => x.classList.remove('on'));
        b.classList.add('on');
        impMode = b.dataset.v;
        const w = $('#impWarn');
        if (w) {
          w.innerHTML = impMode === 'replace'
            ? '<b>替换模式</b>：会先清空当前账号列表，再写入文件里的账号。请确认已经导出过备份。'
            : '追加模式会按「分类 + 登录账号」判重，已存在的会跳过。';
        }
      };
    });
  }

  $('#impOk').onclick = commitImport;
}

function closeImport() {
  const m = $('#impModal');
  if (m) m.classList.remove('on');
  impParsed = null;
}

async function previewImport(file) {
  const m = $('#impModal');
  if (!m) return;
  impParsed = null;
  $('#impSub').textContent = '解析中…';
  $('#impFile').innerHTML = '<span class="ic">📄</span><span class="nm">' + esc(file.name) + '</span>' +
    '<span class="sz">' + (file.size / 1024).toFixed(1) + ' KB</span>';
  $('#impStats').innerHTML = '';
  $('#impGroups').innerHTML = '';
  $('#impWarn').textContent = '';
  $('#impOk').disabled = true;
  m.classList.add('on');

  try {
    const b64 = await fileToBase64(file);
    const r = await post('/api/accounts/import.preview', { data: b64 });
    if (!r.ok) {
      $('#impSub').textContent = '解析失败';
      $('#impStats').innerHTML = '<div class="impErr" style="grid-column:1/-1">' +
        esc(r.message || '未知错误') + '</div>';
      return;
    }
    impParsed = r.accounts || [];
    $('#impSub').textContent = r.message || '';

    $('#impStats').innerHTML =
      '<div class="impStat"><b>' + (r.count || 0) + '</b><span>解析出账号</span></div>' +
      '<div class="impStat"><b>' + (r.groups ? r.groups.length : 0) + '</b><span>分类数</span></div>' +
      '<div class="impStat"><b>' + (r.rows || 0) + '</b><span>表格行数</span></div>';

    $('#impGroups').innerHTML = (r.groups || []).map(g =>
      '<div class="impG">' + esc(g.name) + ' <b>' + g.count + '</b></div>').join('');

    if (!impParsed.length) {
      $('#impStats').innerHTML = '<div class="impErr" style="grid-column:1/-1">没有解析出任何账号，请检查表格里是否有「账号名称」「登录账号」等列名</div>';
      return;
    }
    $('#impOk').disabled = false;
  } catch(e) {
    $('#impSub').textContent = '请求失败';
    $('#impStats').innerHTML = '<div class="impErr" style="grid-column:1/-1">' + esc(e.message) + '</div>';
  }
}

function fileToBase64(file) {
  return new Promise((resolve, reject) => {
    const fr = new FileReader();
    fr.onload = () => resolve(String(fr.result || ''));
    fr.onerror = () => reject(new Error('读取文件失败'));
    fr.readAsDataURL(file);
  });
}

async function commitImport() {
  if (!impParsed || !impParsed.length) { toast('没有可导入的账号'); return; }
  if (impMode === 'replace') {
    if (!(await nkConfirm('替换模式会清空当前全部账号，确定继续？\n（建议先用「导出 Excel」备份）'))) return;
  }
  const btn = $('#impOk');
  btn.disabled = true;
  btn.textContent = '导入中…';
  try {
    const r = await post('/api/accounts/import.commit', { mode: impMode, accounts: impParsed });
    toast(r.message || '导入完成');
    closeImport();
    await loadAccGroups();
    await loadAccounts();
    await loadOverview();
  } catch(e) {
    toast('导入失败：' + e.message);
  } finally {
    btn.disabled = false;
    btn.textContent = '确认导入';
  }
}


