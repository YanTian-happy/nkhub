/* ==================== 更多菜单 ==================== */
function closeMore() { const m = $('#moreMenu'); if (m) m.classList.remove('on'); }

async function exportRank() {
  const rows = await api('/api/rank?limit=2000');
  const csv = ['名称,总数量,占用格,分布箱子,itemId']
    .concat(rows.map(r => [r.name, r.total, r.slots, r.chests, r.itemId]
      .map(v => '"' + String(v).replace(/"/g, '""') + '"').join(','))).join('\r\n');
  const blob = new Blob(['\ufeff' + csv], { type:'text/csv;charset=utf-8' });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = '奶块物品排行.csv';
  a.click();
  toast('已导出 CSV');
}

function showInfo(title, html) {
  $('#infoTitle').textContent = title;
  $('#infoBody').innerHTML = html;
  $('#infoModal').classList.add('on');
}

/* ==================== 事件绑定 ==================== */
/** v3.92：先关掉所有弹窗，避免残留遮罩把顶栏按钮吃掉 */
function closeAllModals() {
  $$('.modal').forEach(m => m.classList.remove('on'));
}

$('#btnSettings').onclick = (e) => {
  e.stopPropagation();
  closeMore();
  closeAllModals();
  openSettings();
};

$('#btnMore').onclick = (e) => {
  e.stopPropagation();
  closeAllModals();
  const m = $('#moreMenu');
  m.classList.toggle('on');
};
document.addEventListener('click', () => closeMore());
$('#moreMenu').addEventListener('click', async (e) => {
  const mi = e.target.closest('.mi');
  if (!mi) return;
  closeMore();
  const act = mi.dataset.act;
  if (act === 'notice') {
    openNotice(true);
  } else if (act === 'envcheck') {
    openEnvCheck();
  } else if (act === 'plugins') {
    switchTab('mod');
  } else if (act === 'doc') {
    showInfo('使用说明',
      '<div class="hint">' +
      '<b>总览</b>：账号/箱子/物品/聊天统计，可切换列表或卡片视图。<br><br>' +
      '<b>账号管理</b>：点「编辑模式」后可添加、修改、删除账号和分组；关闭编辑模式时，点「登录账号」或「密码」列即可复制。<br><br>' +
      '<b>箱子内容</b>：<br>· 全仓聚合 — 卡片视图，点卡片查看物品在哪些箱子<br>· 单箱视图 — 左侧选箱子，看槽位明细<br><br>' +
      '<b>聊天分析</b>：支持日志实时跟踪 / 日志一次性 / 应用内采集三种来源。<br><br>' +
      '<b>数据采集</b>：需管理员权限，填服务器 IP 与端口后开始采集。' +
      '</div>');
  } else if (act === 'refreshnames') {
    refreshItems(false);
  } else if (act === 'refreshitems') {
    refreshItems(true);
  } else if (act === 'dumptables') {
    showInfo('从游戏数据表重建名字库',
      '<div class="hint">原理：仓库管理中枢(v2.2/v2.5) 运行时会加载奶块的原始数据表，' +
      '本功能直接读它的内存，抽出「物品表 / 词条表 / 数字 id 表」并重建字典。<br><br>' +
      '<b>前提</b>：<br>· 先打开 仓库管理中枢 v2.2 或 v2.5，等它界面出来、能显示数据<br>' +
      '· 奶块中枢建议用管理员身份运行（否则读不到别的进程）<br><br>' +
      '抽完写入 modules\data，立刻生效，之后不需要它也能识别。</div>', '知道了');
    toast('正在读内存，约需 10-30 秒…');
    try {
      const r = await post('/api/tables/dump', {});
      if (r.ok) {
        showInfo('抽取完成',
          '<div class="hint">进程：<span class="mono">' + esc(r.process) + '</span>（' + r.memMB + ' MB）<br>' +
          '物品：<b>' + nf(r.items) + '</b><br>词条：<b>' + nf(r.effects) + '</b><br>' +
          '宝石：<b>' + nf(r.gems) + '</b><br>数字映射：<b>' + nf(r.numbers) + '</b><br>' +
          '新增物品：' + nf(r.addedItems) + '<br><br>已写入：<br><span class="mono">' + esc(r.dir) + '</span></div>', '知道了');
        setTimeout(() => location.reload(), 1200);
      } else {
        showInfo('抽取失败', '<div class="hint">' + esc(r.message) + '</div>', '知道了');
      }
    } catch(e) { toast('失败：' + e.message); }
    return;
  } else if (act === 'export') {
    exportRank();
  } else if (act === 'paths') {
    showInfo('数据目录',
      '<div class="hint">用户数据在 <b>%APPDATA%\\NkHub\\data\\</b>（不在 exe 旁边）：<br><br>' +
      '<span class="mono">accounts.json</span> — 账号数据（密码 AES 加密）<br>' +
      '<span class="mono">chests.json</span> — 箱子快照<br>' +
      '<span class="mono">captured.json</span> — 采集结果<br>' +
      '<span class="mono">feedback.json</span> — 反馈记录<br>' +
      '<span class="mono">dump\\</span> — 抓包原始日志<br><br>' +
      '程序资源（图标、物品表）已内置在 exe 里，不会落盘。<br>' +
      '换电脑只需拷贝上面这个 data 目录。' +
      '</div>');
  } else if (act === 'reload') {
    location.reload();
  } else if (act === 'devtools') {
    const o = await api('/api/overview').catch(() => null);
    showInfo('开发者信息',
      '<div class="hint mono" style="line-height:2">' +
      '前端：内置 HTML + CSS + JS<br>' +
      '宿主：WebView2（Edge Chromium）<br>' +
      '后端：C# HttpListener（.NET Framework 4.8）<br>' +
      '数据：' + (o ? (o.accounts + ' 账号 / ' + o.chests + ' 箱子 / ' + o.items + ' 物品') : '读取失败') + '<br><br>' +
      '<span style="color:var(--text-2)">作者：哔哩哔哩 <b>院长不睡觉</b> · QQ <b>3334039139</b></span>' +
      '</div>');
  } else if (act === 'about') {
    openAbout();
  }
});

$('#sideAction').onclick = () => {};
/* v4.24：各页搜索框各自独立，不再共用一个 #q */
$('#chestFilter').addEventListener('input', () => {
  if (current === 'chest') renderChestSide();
});
$('#accQ').addEventListener('input', () => {
  if (current === 'acc') loadAccounts();
});
$('#accQ').addEventListener('keydown', (e) => {
  if (e && e.key === 'Enter' && current === 'acc') loadAccounts();
});
$('#chatQ').addEventListener('input', () => {
  if (current === 'chat') loadChat();
});
$('#chatQ').addEventListener('keydown', (e) => {
  if (e && e.key === 'Enter' && current === 'chat') loadChat();
});
$('#accGroup').addEventListener('change', loadAccounts);
/* v4.23：箱子内容搜索（防抖 320ms + 回车立即搜） */
let isTimer = null;
const isqEl = $('#isQ');
if (isqEl) {
  isqEl.oninput = () => {
    clearTimeout(isTimer);
    isTimer = setTimeout(() => itemSearch(isqEl.value), 320);
  };
  isqEl.onkeydown = (e) => {
    if (e && e.key === 'Enter') { clearTimeout(isTimer); itemSearch(isqEl.value); }
  };
}
const iscEl = $('#isClear');
if (iscEl) iscEl.onclick = () => {
  const q = $('#isQ');
  if (q) q.value = '';
  itemSearch('');
};
$('#chatChannel').addEventListener('change', loadChat);
$('#chatServer').addEventListener('change', loadChat);
$('#chatSource').addEventListener('change', loadChat);

$('#btnAccEdit').onclick = () => setAccEditMode(!accEditMode);
$('#hhGoAcc').onclick = () => switchTab('acc');
$('#hhGoChest').onclick = () => switchTab('chest');
const _gm = $('#glanceMore');
if (_gm) _gm.onclick = () => switchTab('acc');
$('#hhRefresh').onclick = async () => {
  toast('正在刷新…');
  try {
    await loadOverview();
    await loadRank();
    // 只在「箱子内容」页才拉箱子列表：loadChests 会重建侧栏，
    // 在总览页调用会把「物品分类」换成箱子列表（之前的 BUG）
    if (current === 'chest') await loadChests();
    routeSide();          // 恢复当前页侧栏与选中态
    toast('已刷新');
  } catch(e) { toast('刷新失败：' + e.message); }
};
$('#btnAccAdd').onclick = () => openAccEditor(null);

/* 导出账号为 Excel（服务端生成真 xlsx） */
$('#btnAccXlsx').onclick = async () => {
  try {
    const r = await fetch('/api/accounts/export.xlsx');
    if (!r.ok) {
      const t = await r.text();
      toast(r.status === 200 ? t : ('导出失败：' + (t || r.status)));
      return;
    }
    const blob = await r.blob();
    const cd = r.headers.get('Content-Disposition') || '';
    let name = '奶块账号数据.xlsx';
    const m = /filename\*=UTF-8''([^;]+)/.exec(cd);
    if (m) { try { name = decodeURIComponent(m[1]); } catch(e) {} }
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = name;
    document.body.appendChild(a);
    a.click();
    setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 1500);
    toast('已导出 ' + name);
  } catch(e) { toast('导出失败：' + e.message); }
};
$('#btnAccGrp').onclick = openGroupMgr;
$('#edClose').onclick = closeAccEditor;
$('#edCancel').onclick = closeAccEditor;
$('#edSave').onclick = saveAccEditor;
$('#grpClose').onclick = closeGroupMgr;
$('#grpDone').onclick = closeGroupMgr;
$('#btnAddGroup').onclick = addGroup;
$('#setClose').onclick = closeSettings;
$('#setDone').onclick = closeSettings;
$('#infoClose').onclick = () => $('#infoModal').classList.remove('on');
$('#infoDone').onclick = () => $('#infoModal').classList.remove('on');
$('#gemHiClose').onclick = () => $('#gemHiModal').classList.remove('on');
$('#gemHiFilter').onchange = renderGemHiList;
$('#gemHiClear').onclick = () => { gemHi = {}; saveGemHi(); renderGemHiList(); toast('已清除全部高亮'); };
$('#btnGemHi').onclick = openGemHi;
document.addEventListener('click', (e) => {
  const p = $('#gemPicker');
  if (p && p.style.display && p.style.display !== 'none' && !p.contains(e.target)) {
    p.style.display = 'none'; p.classList.remove('wide');
  }
});
$('#gemHiDone').onclick = () => $('#gemHiModal').classList.remove('on');

$$('#chestTabs button').forEach(b => b.onclick = () => switchChestView(b.dataset.v));

/* 百宝箱 */
$$('.toolCard').forEach(c => c.onclick = () => openBoxTool(c.dataset.tool));
$('#boxBack').onclick = () => { closeBoxTool(); };
$('#giSave').onclick = saveGemInlay;
$('#giPickClose').onclick = closeGiPicker;
$('#giPickCancel').onclick = closeGiPicker;
$('#giPickClear').onclick = clearGiPick;
$('#giClearProd').onclick = clearGiProd;
$('#giClearMat').onclick = clearGiMat;
$('#giAddMat').onclick = addGiMat;
$('#gcSave').onclick = saveGemCalc;
$('#gcReset').onclick = resetGemCalc;
$('#gcExport').onclick = exportGemCalc;

if ($('#setIconSeg')) applyIconSize(Number(getSetting('iconSize', 40)));

/* ==================== 风险层（v0.21.22）：全秒补丁 ==================== */
let dbPoll = null, dbAgreed = false;

async function dbRefreshStatus() {
  try {
    const s = await api('/api/digboost/status');
    if (!s || !s.ok) return;
    const on = !!s.enabled;
    $('#dbState').textContent = on ? '全秒中' : '未开启';
    $('#dbState').style.color = on ? '#7fd18b' : '';
    $('#dbStateSub').textContent = on ? '补丁已写入游戏进程' : '按「开启全秒」启动';
    $('#dbPid').textContent = s.pid ? ('#' + s.pid) : '—';
    $('#dbPidSub').textContent = s.windowTitle || s.message || '未找到奶块窗口';
    const sites = s.sites || [];
    const n = sites.filter(function (x) { return x.fast; }).length;
    $('#dbSites').textContent = n + '/' + sites.length;
    $('#dbSitesSub').textContent = (sites.length && n === sites.length) ? '全部生效' : '未全部生效';
    $('#dbList').innerHTML = sites.length
      ? sites.map(function (x) {
          return (x.fast ? '✔ ' : '✘ ') + esc(x.name) + '：' + esc(x.value);
        }).join('<br>')
      : '—';
    if (s.message) $('#dbTip').textContent = s.message;
  } catch (e) {}
}

function dbPollStart() {
  if (dbPoll) return;
  dbPoll = setInterval(async function () {
    if (current !== 'digboost') { clearInterval(dbPoll); dbPoll = null; return; }
    await dbRefreshStatus();
  }, 1500);
}

/** v0.21.23：每次点开「风险层」都重新走一遍风险确认 */
async function loadDigBoost() {
  dbAgreed = false;
  if (dbPoll) { clearInterval(dbPoll); dbPoll = null; }
  const agree = $('#dbAgree'), go = $('#dbContinue');
  if (agree) agree.checked = false;
  if (go) go.disabled = true;
  $('#dbGate').style.display = '';
  $('#dbMain').style.display = 'none';
}

async function dbSet(on) {
  try {
    const r = await post(on ? '/api/digboost/enable' : '/api/digboost/disable', {});
    if (!r || !r.ok) { toast((r && r.message) || '操作失败'); return; }
    toast(on ? '已开启全秒' : '已还原原版');
    await dbRefreshStatus();
  } catch (e) {
    toast('操作失败：' + e.message);
  }
}

(function () {
  const agree = $('#dbAgree'), go = $('#dbContinue');
  if (!agree || !go) return;
  agree.addEventListener('change', function () { go.disabled = !agree.checked; });
  go.addEventListener('click', function () {
    dbAgreed = true;
    $('#dbGate').style.display = 'none';
    $('#dbMain').style.display = '';
    dbRefreshStatus();
    dbPollStart();
  });
  $('#dbCancel').addEventListener('click', function () {
    dbAgreed = false;
    $('#dbGate').style.display = '';
    $('#dbMain').style.display = 'none';
    try { switchTab('home'); } catch (e) {}
  });
  $('#dbOn').addEventListener('click', function () { dbSet(true); });
  $('#dbOff').addEventListener('click', function () { dbSet(false); });
  $('#dbRefresh').addEventListener('click', dbRefreshStatus);
})();

/* ==================== 方案 D：黑白底 + 擦除 ==================== */
(function () {
  const KEY = 'nk_theme';
  let cur = 'light';
  function read() { try { return localStorage.getItem(KEY) === 'dark' ? 'dark' : 'light'; } catch (e) { return 'light'; } }
  function segPaint(t) {
    const s = document.getElementById('nkThemeSeg');
    if (!s) return;
    Array.prototype.forEach.call(s.children, b => b.classList.toggle('on', b.getAttribute('data-th') === t));
  }
  function apply(t) {
    const de = document.documentElement;
    if (de && de.dataset) de.dataset.theme = t;
    cur = t; segPaint(t);
    try { localStorage.setItem(KEY, t); } catch (e) {}
  }
  function swap(t) {
    if (t === cur) return;
    const w = document.getElementById('nkWipe');
    if (!w) { apply(t); return; }
    w.style.transition = 'none';
    w.classList.remove('in', 'out');
    w.style.background = t === 'dark' ? '#0E0E0E' : '#FFFFFF';
    w.style.transform = 'translateX(101%)';
    void w.offsetWidth;
    w.style.transition = 'transform .18s cubic-bezier(.7,0,.3,1)';
    w.style.transform = 'translateX(0)';
    setTimeout(() => {
      apply(t);
      w.style.transform = 'translateX(-101%)';
      setTimeout(() => { w.style.transition = 'none'; w.style.transform = 'translateX(101%)'; }, 200);
    }, 185);
  }
  apply(read());
  document.addEventListener('click', e => {
    const b = e.target.closest('#nkThemeSeg button');
    if (b) swap(b.getAttribute('data-th'));
  });
  // 「更多 → 界面 → 宝石高亮」转给页头那个按钮
  document.addEventListener('click', e => {
    const mi = e.target.closest('#moreMenu .mi[data-act="gemhi"]');
    if (!mi) return;
    const h = document.getElementById('btnGemHi');
    if (h) h.click();
  });
})();

/* ==================== 自绘对话框：替代 prompt / confirm ==================== */
let _nkAskResolve = null, _nkAskInput = false;
function nkFinish(val) {
  const m = document.getElementById('nkAsk');
  if (m) m.classList.remove('on');
  const r = _nkAskResolve;
  _nkAskResolve = null;
  if (r) r(val);
}
function nkAsk(opts) {
  return new Promise(resolve => {
    const m = document.getElementById('nkAsk');
    if (!m) { resolve(opts.input ? null : false); return; }
    _nkAskResolve = resolve;
    _nkAskInput = !!opts.input;
    document.getElementById('nkAskTitle').textContent = opts.title || '提示';
    document.getElementById('nkAskMsg').textContent = opts.msg || '';
    const inp = document.getElementById('nkAskInput');
    if (opts.input) { inp.style.display = ''; inp.value = opts.value || ''; }
    else { inp.style.display = 'none'; inp.value = ''; }
    document.getElementById('nkAskOk').textContent = opts.ok || '确定';
    m.classList.add('on');
    if (opts.input) setTimeout(() => { try { inp.focus(); inp.select(); } catch (e) {} }, 40);
  });
}
function nkPrompt(msg, def) { return nkAsk({ title: '输入', msg: msg, input: true, value: def }); }
function nkConfirm(msg, okText) { return nkAsk({ title: '确认', msg: msg, input: false, ok: okText || '确定' }); }
document.addEventListener('DOMContentLoaded', () => {
  const ok = document.getElementById('nkAskOk');
  const no = document.getElementById('nkAskCancel');
  const x = document.getElementById('nkAskClose');
  const inp = document.getElementById('nkAskInput');
  if (ok) ok.onclick = () => nkFinish(_nkAskInput ? inp.value : true);
  if (no) no.onclick = () => nkFinish(_nkAskInput ? null : false);
  if (x) x.onclick = () => nkFinish(_nkAskInput ? null : false);
  if (inp) inp.addEventListener('keydown', e => {
    if (e.key === 'Enter') { e.preventDefault(); nkFinish(inp.value); }
  });
  document.addEventListener('keydown', e => {
    const m = document.getElementById('nkAsk');
    if (!m || !m.classList.contains('on')) return;
    if (e.key === 'Escape') nkFinish(_nkAskInput ? null : false);
  });
});
