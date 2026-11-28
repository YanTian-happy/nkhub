/* ==================== 设置 ==================== */
async function loadTraySetting() {
  const cb = $('#setTray');
  if (!cb) return;
  try {
    const s = await api('/api/settings');
    cb.checked = !(s && s.minimizeToTray === false);
  } catch(e) {
    cb.checked = true;
  }
}

function bindTraySetting() {
  const cb = $('#setTray');
  if (!cb) return;
  cb.onchange = async () => {
    try {
      const r = await post('/api/settings/save', { minimizeToTray: cb.checked });
      toast(r.message || '已保存');
    } catch(e) { toast('保存失败：' + e.message); }
  };
}

/* ==================== v0.27：全局快捷键设置 ==================== */
let hkState = { hkMini:'Ctrl+Shift+S', hkSearch:'Ctrl+Shift+C', hkPalette:'Shift+Tab' };

async function loadHotkeys() {
  try {
    const s = await api('/api/settings');
    if (s) {
      hkState.hkMini = s.hkMini || '';
      hkState.hkSearch = s.hkSearch || '';
      hkState.hkPalette = s.hkPalette || '';
    }
  } catch(e) {}
  renderHotkeys();
}

function renderHotkeys() {
  const set = (id, v) => { const el = $(id); if (el) el.value = v || ''; };
  set('#hkMini', hkState.hkMini);
  set('#hkSearch', hkState.hkSearch);
  set('#hkPalette', hkState.hkPalette);
}

function hkCombo(ev) {
  const mods = [];
  if (ev.ctrlKey) mods.push('Ctrl');
  if (ev.altKey) mods.push('Alt');
  if (ev.shiftKey) mods.push('Shift');
  if (ev.metaKey) mods.push('Win');
  let k = ev.key;
  if (k === 'Control' || k === 'Alt' || k === 'Shift' || k === 'Meta') return '';
  const map = {
    ' ': 'Space', 'Spacebar': 'Space', 'Escape': 'Esc', 'Tab': 'Tab', 'Enter': 'Enter',
    'Backspace': 'Backspace', 'Delete': 'Delete', 'Insert': 'Insert',
    'ArrowUp': 'Up', 'ArrowDown': 'Down', 'ArrowLeft': 'Left', 'ArrowRight': 'Right',
    'PageUp': 'PageUp', 'PageDown': 'PageDown', 'Home': 'Home', 'End': 'End'
  };
  if (map[k]) k = map[k];
  else if (k.length === 1) k = k.toUpperCase();
  if (!mods.length && !/^F\d{1,2}$/.test(k)) return '';   // 必须带修饰键（F 键除外）
  return mods.concat([k]).join('+');
}

function saveHotkeys() {
  post('/api/settings/save', {
    hkMini: hkState.hkMini, hkSearch: hkState.hkSearch, hkPalette: hkState.hkPalette
  }).then(r => { if (r && r.message) toast(r.message); }).catch(e => toast('保存失败：' + e.message));
}

function bindHotkeys() {
  const bindOne = (sel, key) => {
    const el = $(sel);
    if (!el) return;
    el.onfocus = () => { el.value = ''; el.placeholder = '按下组合键…'; };
    el.onblur = () => {
      el.placeholder = '点这里再按组合键';
      if (!el.value) el.value = hkState[key] || '';
    };
    el.onkeydown = (ev) => {
      ev.preventDefault();
      if (ev.key === 'Escape') { el.value = hkState[key] || ''; el.blur(); return; }
      if (ev.key === 'Backspace' || ev.key === 'Delete') {
        hkState[key] = ''; el.value = ''; el.blur(); saveHotkeys(); return;
      }
      const combo = hkCombo(ev);
      if (!combo) return;             // 只按了修饰键，继续等
      hkState[key] = combo;
      el.value = combo;
      el.blur();
      saveHotkeys();
    };
  };
  bindOne('#hkPalette', 'hkPalette');
  bindOne('#hkMini', 'hkMini');
  bindOne('#hkSearch', 'hkSearch');
  const rs = $('#hkReset');
  if (rs) rs.onclick = () => {
    hkState = { hkMini: 'Ctrl+Shift+S', hkSearch: 'Ctrl+Shift+C', hkPalette: 'Shift+Tab' };
    renderHotkeys();
    saveHotkeys();
  };
  loadHotkeys();
}

/* ==================== 在线功能（v3.35）：更新 / 物品库 / 反馈回传 ==================== */
// 全部可选：地址留空即完全不联网；出站只允许 https（本机 127.0.0.1 用于联调）
let onlineState = { version: '3.35', updateBase: '', feedbackUrl: '', pending: 0, autoCheck: true };

async function loadOnlineIntro() {
  try {
    const s = await api('/api/online/status');
    if (s && s.ok) onlineState = Object.assign(onlineState, s);
  } catch(e) {}
  const v = $('#setVersion');
  if (v) v.textContent = 'v' + (onlineState.version || '3.35');
  const av = $('#aboutVer');
  if (av) av.textContent = 'v' + (onlineState.version || '3.35');
  const nv = $('#noticeVer');
  if (nv) nv.textContent = 'v' + (onlineState.version || '3.35');
  // v0.21.5：更新源入口已移除（只用本地版本库）
}

async function saveOnlineField(patch) {
  try {
    const r = await post('/api/settings/save', patch);
    if (!r.ok) { toast(r.message || '保存失败'); await loadOnlineIntro(); return false; }
    await loadOnlineIntro();
    return true;
  } catch(e) { toast('保存失败：' + e.message); return false; }
}

let pendingUpdate = null;

async function checkUpdate(manual) {
  // v0.21.5：更新源入口已移除，这里只在旧配置里还有地址时才走（保留了自动更新横幅的能力）
  if (!onlineState.updateBase) { if (manual) toast('更新源已移除，请用「版本管理」里的本地备份回滚'); return; }
  try {
    const r = await post('/api/online/check', {});
    if (!r.ok) { if (manual) toast(r.message); return; }
    if (!r.hasUpdate) { if (manual) toast(r.message); return; }
    if (!manual) { showUpdateBanner(r); return; }   // 后台检查：只挂横幅，不打断
    const go = await nkConfirm('发现新版本 v' + r.latest + '（当前 v' + r.current + '）\n\n' +
      (r.notes || '') + '\n\n现在自动更新？\n下载 → 校验 → 重启替换，大约 1 分钟。');
    if (!go) return;
    await doUpdate(r);
  } catch(e) { if (manual) toast('检查失败：' + e.message); }
}

function showUpdateBanner(r) {
  pendingUpdate = r;
  const b = $('#updBanner'), v = $('#updVer');
  if (v) v.textContent = 'v' + r.latest;
  if (b) { b.style.display = 'flex'; }
}

async function doUpdate(r) {
  if (!r) r = pendingUpdate;
  if (!r) return;
  const b = $('#updBanner');
  if (b) b.style.display = 'none';
  toast('正在下载新版本…（约 6.7 MB，慢的话要 1-2 分钟）');
  const d = await post('/api/online/download', {});
  if (!d.ok) { toast(d.message || '下载失败'); if (b) b.style.display = 'flex'; return; }
  const a = await post('/api/update/apply', {});
  if (!a.ok) { toast(a.message || '启动替换失败'); return; }
  toast('下载完成，正在重启…');
  setTimeout(() => {
    document.body.innerHTML = '<div style="padding:80px;text-align:center;color:#c6bfae;font-size:14px;line-height:2">' +
      '正在替换为新版本 v' + r.latest + '…<br><span style="font-size:12px;color:#8a8274">界面会自动重新打开；如果没反应，手动运行 %APPDATA%\\NkHub\\update\\apply-update.bat</span></div>';
  }, 600);
}

function bindUpdateBanner() {
  const go = $('#updGo'), later = $('#updLater');
  if (go) go.onclick = () => doUpdate(pendingUpdate);
  if (later) later.onclick = () => { const b = $('#updBanner'); if (b) b.style.display = 'none'; };
}

async function pushFeedback() {
  try { const r = await post('/api/online/feedback', {}); toast(r.message || '已处理'); }
  catch(e) { toast('上传失败：' + e.message); }
  await loadOnlineIntro();
}

function bindOnlineSettings() {  loadOnlineIntro();
  // v0.21.5：更新源 / 检查更新 入口已移除
  // 方案 D：自定义背景图 / 列表不透明度 已下线（界面只有纯色底），
  // 更换背景图 / 恢复默认 / 不透明度滑块 / 提示文字 四个控件一并移除
  const dg = $('#btnDiagnose');
  if (dg) dg.onclick = async () => {
    dg.disabled = true; dg.textContent = '生成中…';
    try {
      const r = await post('/api/diagnose', {});
      toast(r.message || (r.ok ? '已生成' : '失败'));
      if (r.ok && r.file) showInfo('诊断包', '<div class="hint">已生成：<br><span class="mono">' + esc(r.file) +
        '</span><br><br>里面是抓包日志、captured.json、chests.json 和一份 info.txt，不含账号密码。把整个 zip 发给我即可。</div>');
    } catch(e) { toast('生成失败：' + e.message); }
    finally { dg.disabled = false; dg.textContent = '导出诊断包'; }
  };
}

function renderSettings() {
  loadTraySetting();
  const seg = $('#setIconSeg');
  if (!seg) return;
  const cur = Number(getSetting('iconSize', 40));
  let idx = SIZE_STEPS.findIndex(s => s.px === cur);
  if (idx < 0) idx = 0;
  seg.innerHTML = SIZE_STEPS.map((s, i) =>
    '<button data-px="' + s.px + '" class="' + (i === idx ? 'on' : '') + '">' + s.label + '</button>').join('');
  seg.querySelectorAll('button').forEach(b => b.onclick = () => {
    setSetting('iconSize', Number(b.dataset.px));
    applyIconSize(Number(b.dataset.px));
    renderSettings();
  });
  // 减少动效（2026-11-29）：勾选即生效并记住；没手动设过时默认跟随系统
  const rm = $('#setReduceMotion');
  if (rm) {
    rm.checked = !!reduceMotion;
    rm.onchange = () => applyReduceMotion(rm.checked, true);
  }
}
function openSettings() { renderSettings(); $('#setModal').classList.add('on'); }
function closeSettings() { $('#setModal').classList.remove('on'); }

/* ==================== v4.14 屏蔽词 ==================== */
let blockWords = [];

function renderBlockWords() {
  const box = $('#blkList');
  const sub = $('#blkSub');
  if (sub) sub.textContent = blockWords.length + ' 个';
  if (!box) return;
  box.innerHTML = blockWords.length
    ? blockWords.map((w, i) =>
        '<span class="tag" style="cursor:pointer" data-bw="' + i + '" title="点击删除">' +
        esc(w) + ' <span style="opacity:.6">×</span></span>').join('')
    : '<span class="hint" style="font-size:11px">还没有屏蔽词</span>';
  box.querySelectorAll('[data-bw]').forEach(el => {
    el.onclick = () => {
      blockWords.splice(Number(el.dataset.bw), 1);
      saveBlockWords();
    };
  });
}

async function loadBlockWords() {
  try {
    const r = await api('/api/chat/blockwords');
    blockWords = Array.isArray(r) ? r : [];
  } catch(e) { blockWords = []; }
  renderBlockWords();
}

function saveBlockWords() {
  renderBlockWords();
  post('/api/chat/blockwords/save', { list: blockWords }).catch(() => {});
  loadChat();       // 立刻按新规则重刷列表
}

function addBlockWord() {
  const el = $('#blkInput');
  if (!el) return;
  const w = (el.value || '').trim();
  if (!w) return;
  if (!blockWords.includes(w)) blockWords.push(w);
  el.value = '';
  saveBlockWords();
}

/** 判断一条聊天是否被屏蔽 */
function isBlocked(row) {
  if (!blockWords.length) return false;
  const txt = ((row.nick || '') + ' ' + (row.content || ''));
  return blockWords.some(w => w && txt.includes(w));
}

/* ==================== v4.11 全服实时状态 ==================== */
async function loadServerStats() {
  const box = $('#srvRows');
  if (!box) return;
  const head = box.querySelector('#srvHead');
  const empty = (msg) => {
    box.innerHTML = '';
    if (head) box.appendChild(head);
    const tip = document.createElement('div');
    tip.className = 'srvEmpty';
    tip.textContent = msg;
    box.appendChild(tip);
  };
  if (!box.dataset.ready) empty('正在获取各服在线人数…');
  let d = null;
  try { d = await api('/api/servers/status'); } catch(e) { d = null; }
  if (!d || !d.ok) { empty('本次没有取到区服数据，稍后重试'); return; }
  const rows = (d.rows || []).filter(x => x.name && x.name !== '区服0');
  const max = rows.reduce((m, r) => Math.max(m, r.online || 0), 1);
  const upd = $('#srvUpd');
  if (upd) upd.textContent = '更新于 ' + (d.updated || '-') + '，共 ' + rows.length + ' 个区服';
  box.dataset.ready = '1';
  if (!rows.length) { empty('本次没有区服数据'); return; }
  box.innerHTML = '';
  if (head) box.appendChild(head);
  const list = document.createElement('div');
  list.className = 'srvList';
  list.innerHTML = rows.map((r, i) => {
    const online = r.online || 0;
    const pct = Math.max(1.5, Math.round(online * 100 / max));
    const share = max > 0 ? (online * 100 / max) : 0;
    const on = r.onlineFlag;
    const idx = String(i + 1).padStart(2, '0');
    return '<div class="srvRow"' + (on ? '' : ' data-off="1"') + '>' +
      '<span class="srvIdx">' + idx + '</span>' +
      '<span class="seal ' + (on ? 'on' : 'off') + '"><span class="dt"></span>' + (on ? 'online' : 'offline') + '</span>' +
      '<div class="srvName" title="' + esc(r.name) + '">' + esc(r.name) + '</div>' +
      '<div class="srvBar"><i style="width:' + pct + '%"' + (on ? '' : ' class="off"') + '></i></div>' +
      '<span class="srvPct">' + share.toFixed(1) + '%</span>' +
      '<div class="srvNum">' + nf(online) + '</div>' +
    '</div>';
  }).join('');
  box.appendChild(list);
}

/* ==================== v4.10 聊天右侧栏 ==================== */
async function loadChatDiag() {
  let d = null;
  try { d = await api('/api/chat/diag'); } catch(e) { return; }
  if (!d || !d.ok) return;
  const dg = $('#chatDiag');
  if (dg) {
    const cc = d.chCounts || [];
    const names = { '4': '公屏', '3': '附近', '7': '公会', '6': '队伍', '5': '私聊', '-100': 'XMPP', '-1': '未识别', '-2': '无正文' };
    const ccTxt = cc.length
      ? cc.map(x => (names[String(x.ch)] || ('ch' + x.ch)) + '×' + x.count).join('  ')
      : '—';
    dg.innerHTML =
      '<div>\u72b6\u6001\uff1a<span class="' + (d.running ? 'srvOn' : 'srvOff') + '">' + esc(d.status || '') + '</span></div>' +
      '<div>\u8fdc\u7aef\uff1a<span class="mono">' + esc(d.remote || '-') + '</span></div>' +
      '<div>\u6536\u5305\uff1a' + nf(d.packets) + ' / \u5e27 ' + nf(d.frames) + '</div>' +
      '<div>\u5df2\u6293\u804a\u5929\uff1a' + nf(d.chats) + ' \u6761</div>' +
      '<div style="word-break:break-all">\u89e3\u6790\u9891\u9053\uff1a' + esc(ccTxt) + '</div>' +
      '<div>\u6570\u636e\u76ee\u5f55\uff1a<span class="mono" style="font-size:11px;word-break:break-all">' + esc(d.dataDir || '') + '</span></div>';
  }
}

async function histSearch() {
  const q = ($('#histQ').value || '').trim();
  const box = $('#histResult');
  if (!box) return;
  box.innerHTML = '<span class="hint">搜索中…</span>';
  try {
    const r = await api('/api/chat/history?q=' + encodeURIComponent(q) + '&limit=40');
    if (!r || !r.ok) { box.textContent = '搜索失败'; return; }
    if (!r.rows.length) { box.innerHTML = '没有匹配记录（共 ' + nf(r.total) + ' 条）'; return; }
    box.innerHTML =
      '<div style="display:flex;align-items:center;gap:8px">' +
        '<span>共 ' + nf(r.total) + ' 条，命中 ' + nf(r.matched) + ' 条</span>' +
        '<span id="histClose" style="margin-left:auto;cursor:pointer;color:var(--gold)">收起</span>' +
      '</div>' +
      '<div style="max-height:118px;overflow:auto;margin-top:6px">' +
        r.rows.map(c => '<div style="padding:3px 0;border-bottom:1px solid rgba(255,255,255,.05)">' +
          '<span style="color:var(--text-3)">' + esc((c.time || '').slice(11, 19)) + '</span> ' +
          '<b style="color:var(--gold)">' + esc(c.nick || '') + '</b> ' + esc(c.content || '') + '</div>').join('') +
      '</div>';
    const cl = document.getElementById('histClose');
    if (cl) cl.onclick = () => { box.innerHTML = ''; };
  } catch(e) { box.textContent = '搜索失败：' + e.message; }
}

