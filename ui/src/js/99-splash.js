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
      }, reduceMotion ? 120 : 900);
    } catch (e) {}
  };
  // 点一下也能跳过
  sp.onclick = finish;
  return { skipped: false, finish: finish };
}

