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
  initReduceMotion();   // 先应用「减少动效」，避免启动画面/首屏再抖一遍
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

