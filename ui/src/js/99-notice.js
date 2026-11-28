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

