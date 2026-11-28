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

