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

/* 剪贴板工具统一在 40-account.js（copyText / fallbackCopy）；这里原先有一份同名副本，
   脚本拼接后后定义覆盖前者，导致账号页复制提示丢了「已复制 + 内容」。2026-11-29 删除。 */


