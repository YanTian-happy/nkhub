/* ==================== 内置插件（v3.47：框架制，总览+账号为本体） ==================== */
const BUILTIN_PLUGINS = [
  { id: 'chest', name: '箱子内容', tab: 'chest', desc: '抓包自动记录的箱子与物品明细', mobileOff: true },
  { id: 'chat',  name: '聊天分析', tab: 'chat',  desc: '公屏/附近聊天汇总、筛选与统计', mobileOff: true },
  { id: 'box',   name: '百宝箱',   tab: 'box',   desc: '宝石点数计算、装备镶嵌数据表、数据总览' },
  // v4.16：一键上号归到「插件」，不再算内置插件
  { id: 'quicklogin', name: '一键上号', tab: '', defaultOff: true, isPlugin: true,
    desc: '账号管理每行加「上号」按钮：复制账号密码并把游戏切到前台', mobileOff: true }
];

function pluginOn(id) {
  // v3.93：getSetting 返回的是字符串，之前用 !== 0 判断永远是 true，
  // 所以点「停用」没有任何效果。
  const p = BUILTIN_PLUGINS.find(x => x.id === id);
  if (IS_MOBILE && p && p.mobileOff) return false;   // v4.16：手机上强制停用
  const def = (p && p.defaultOff) ? 0 : 1;
  return Number(getSetting('plug_' + id, def)) !== 0;
}

function setPluginOn(id, on) {
  setSetting('plug_' + id, on ? 1 : 0);
  applyPluginGate();
  renderBuiltinPlugins();
}

function applyPluginGate() {
  BUILTIN_PLUGINS.forEach(p => {
    if (!p.tab) return;                    // 没有页签的插件（一键上号）只管按钮
    const b = $$('#nav button').find(x => x.dataset.tab === p.tab);
    if (!b) return;
    // v4.16：手机端不隐藏，改成置灰不可点（用户要求「灰色」而不是消失）
    if (IS_MOBILE && p.mobileOff) {
      b.style.display = '';
      b.classList.add('navOff');
      return;
    }
    b.style.display = pluginOn(p.id) ? '' : 'none';
  });
  applyQuickLogin();
  const cur = BUILTIN_PLUGINS.find(p => p.tab === current);
  if (cur && !pluginOn(cur.id)) switchTab('home');
}

function renderBuiltinPlugins() {
  const tb = $('#tBuiltin tbody');
  if (!tb) return;
  tb.innerHTML = BUILTIN_PLUGINS.filter(p => !p.isPlugin).map(p => {
    const on = pluginOn(p.id);
    const st = on ? MOD_STATUS.running : MOD_STATUS.stopped;
    return '<tr>' +
      '<td><b>' + esc(p.name) + '</b><div class="mono" style="font-size:11px;color:var(--text-3)">' + esc(p.id) + '</div></td>' +
      '<td class="mono">内置</td>' +
      '<td><span class="' + st.c + '">' + (on ? '运行中' : '已停用') + '</span></td>' +
      '<td class="mono">-</td>' +
      '<td class="num">0</td>' +
      '<td>' +
        (on
          ? '<button class="btn mini" data-p="' + p.id + '">停用</button>'
          : '<button class="btn mini primary" data-p="' + p.id + '">启用</button>') +
        (p.tab ? '<button class="btn mini" data-open="' + p.tab + '">面板</button>' : '') +
      '</td></tr>';
  }).join('');
  tb.querySelectorAll('button[data-p]').forEach(b => {
    b.onclick = () => setPluginOn(b.dataset.p, !pluginOn(b.dataset.p));
  });
  tb.querySelectorAll('button[data-open]').forEach(b => {
    b.onclick = () => switchTab(b.dataset.open);
  });
}

/** v3.91：环境检测 + 尝试修复（对标 v2.5） */
async function openEnvCheck() {
  let d = null;
  try { d = await api('/api/env/status'); } catch(e) { d = null; }
  const rows = [];
  if (!d || !d.ok) {
    rows.push('<div class="hint" style="color:#e07b7b">读不到运行状态，服务可能没起来</div>');
  } else {
    rows.push('<div class="hint">' +
      '<b>抓包</b>：' + (d.running ? '✅ 运行中' : '⛔ 未运行') + '<br>' +
      '<b>管理员</b>：' + (d.admin ? '✅ 是' : '⛔ 否（抓包必须管理员）') + '<br>' +
      '<b>网卡</b>：' + (d.nics || []).join(', ') + '<br>' +
      '<b>实时通道</b>：' + (d.sseClients > 0 ? '✅ ' + d.sseClients + ' 个界面在线' : '⛔ 没连上') + '<br>' +
      '<b>已收包</b>：' + nf(d.packets) + '<br>' +
      '<b>抓到的箱子</b>：' + nf(d.captured) + ' / 库里 ' + nf(d.storeChests) + '<br>' +
      '<b>最近开箱</b>：' + (d.lastBoxSync || '还没有') + '<br>' +
      '<b>最近导入</b>：' + (d.lastImport || '还没有') +
      '</div>');
    const problems = [];
    if (!d.running) problems.push('抓包没在跑');
    if (!d.admin) problems.push('不是管理员身份，抓不到包');
    if (d.sseClients === 0) problems.push('界面没连上实时通道');
    if (d.running && d.lastBoxSync === '') problems.push('还没开过箱子（开一个试试）');
    rows.push(problems.length
      ? '<div class="hint" style="color:#e0b26a">发现 ' + problems.length + ' 个问题：' + problems.join('；') + '</div>'
      : '<div class="hint" style="color:var(--green-1)">箱子数据已收到并保存。继续打开其他箱子，软件会自动更新记录。</div>');
  }
  rows.push('<div style="display:flex;gap:8px;margin-top:12px">' +
    '<button class="btn primary" id="envRepair">尝试修复</button>' +
    '<button class="btn" id="envRefresh">重新检测</button></div>');
  rows.push('<div class="hint" id="envLog" style="margin-top:10px"></div>');
  showInfo('环境检测', rows.join(''));
  const rp = $('#envRepair');
  if (rp) rp.onclick = async () => {
    rp.disabled = true; rp.textContent = '修复中…';
    const log = $('#envLog');
    try {
      const r = await post('/api/env/repair', {});
      if (log) log.innerHTML = (r.log || []).map(x => '· ' + esc(x)).join('<br>') +
        '<br><b style="color:' + (r.ok ? 'var(--green-1)' : '#e07b7b') + '">' + esc(r.message) + '</b>';
    } catch(e) {
      if (log) log.textContent = '修复失败：' + e.message;
    }
    rp.disabled = false; rp.textContent = '尝试修复';
  };
  const rf = $('#envRefresh');
  if (rf) rf.onclick = () => openEnvCheck();
}

/** v4.57：一键上号——只保留“上号”列；自动上号/标定已由窗口消息方案取代，设置项删掉 */
function applyQuickLogin() {
  const on = pluginOn('quicklogin');
  const th = $('#thLogin');
  if (th) th.style.display = on ? '' : 'none';
  loadAccounts();          // 列数变了，必须重渲染，否则按钮不会出现
}

/** v4.08：背景裁剪（拖动位置 + 滚轮/滑块缩放，所见即所得） */
function openBgCropper(dataUrl) {
  const W = 720, H = 420;
  showInfo('调整背景', '<div class="hint" style="margin-bottom:8px">拖动图片调整位置，滚轮或滑块缩放；框内即最终效果</div>' +
    '<canvas id="bgCanvas" width="' + W + '" height="' + H + '" ' +
      'style="width:100%;max-width:' + W + 'px;border-radius:8px;background:#111;cursor:grab;display:block"></canvas>' +
    '<div style="display:flex;align-items:center;gap:10px;margin-top:10px">' +
      '<span class="hint" style="margin:0">缩放</span>' +
      '<input type="range" id="bgZoom" min="100" max="300" value="100" style="flex:1">' +
      '<button class="btn mini" id="bgCancel" style="width:auto">取消</button>' +
      '<button class="btn mini primary" id="bgConfirm" style="width:auto">使用这张</button>' +
    '</div>');
  const cv = document.getElementById('bgCanvas');
  const ctx = cv.getContext('2d');
  const img = new Image();
  let scale = 1, ox = 0, oy = 0, dragging = false, lastX = 0, lastY = 0;
  const draw = () => {
    ctx.clearRect(0, 0, W, H);
    const dw = img.width * scale, dh = img.height * scale;
    // 初始居中
    ctx.drawImage(img, ox, oy, dw, dh);
  };
  img.onload = () => {
    // 保证至少铺满画布
    const base = Math.max(W / img.width, H / img.height);
    scale = base;
    ox = (W - img.width * scale) / 2;
    oy = (H - img.height * scale) / 2;
    const z = document.getElementById('bgZoom');
    if (z) z.value = 100;
    draw();
  };
  img.src = dataUrl;
  cv.onmousedown = (e) => { dragging = true; lastX = e.offsetX; lastY = e.offsetY; cv.style.cursor = 'grabbing'; };
  window.addEventListener('mouseup', () => { dragging = false; cv.style.cursor = 'grab'; });
  cv.onmousemove = (e) => {
    if (!dragging) return;
    ox += e.offsetX - lastX; oy += e.offsetY - lastY;
    lastX = e.offsetX; lastY = e.offsetY;
    draw();
  };
  cv.onwheel = (e) => {
    e.preventDefault();
    const f = e.deltaY < 0 ? 1.06 : 0.94;
    const nx = e.offsetX - (e.offsetX - ox) * f;
    const ny = e.offsetY - (e.offsetY - oy) * f;
    scale *= f; ox = nx; oy = ny; draw();
  };
  const zr = document.getElementById('bgZoom');
  if (zr) zr.oninput = () => {
    const base = Math.max(W / img.width, H / img.height);
    const target = base * (Number(zr.value) / 100);
    const cx = W / 2, cy = H / 2;
    ox = cx - (cx - ox) * (target / scale);
    oy = cy - (cy - oy) * (target / scale);
    scale = target; draw();
  };
  document.getElementById('bgCancel').onclick = () => {
    const m = document.getElementById('infoModal'); if (m) m.classList.remove('on');
  };
  document.getElementById('bgConfirm').onclick = async () => {
    try {
      // 按画布内容导出 1920 宽
      const outW = 1920, outH = Math.round(H * outW / W);
      const oc = document.createElement('canvas');
      oc.width = outW; oc.height = outH;
      const octx = oc.getContext('2d');
      const k = outW / W;
      octx.drawImage(img, ox * k, oy * k, img.width * scale * k, img.height * scale * k);
      const dataUrl2 = oc.toDataURL('image/jpeg', 0.9);
      const r = await post('/api/bg/save', { dataUrl: dataUrl2 });
      toast(r.message || '已保存');
      if (r.ok) {
        document.body.style.backgroundImage = 'url("/bg?t=' + Date.now() + '")';
        const m = document.getElementById('infoModal'); if (m) m.classList.remove('on');
      }
    } catch(e) { toast('保存失败：' + e.message); }
  };
}

/** v4.08：物品详情（对齐 wiki 数值百科的展示方式） */
function showItemDetail(r) {
  if (!r) return;
  const tierM = String(r.itemId || '').toLowerCase().match(/(?:^|[:_])t(\d+)(?=[:_]|$)/);
  const tier = tierM ? 'T' + tierM[1] : '';
  const head =
    '<div class="hint" style="display:flex;gap:10px;align-items:flex-start;margin-bottom:12px">' +
      ico(r.icon) +
      '<div style="flex:1"><div style="font-size:14px;font-weight:700;color:var(--gold)">' +
        esc(r.name || '未知道具') + (tier ? ' <span class="tag y" style="font-size:11px">' + esc(tier) + '</span>' : '') +
      '</div><div class="mono" style="font-size:11px;color:var(--text-3);margin-top:2px">' +
        esc(r.itemId || '') + '</div></div>' +
    '</div>';

  // 附魔：固 III、隐蔽 III、抗性 V …
  let ench = '';
  // v0.10.13：词条从 field6 正确解析，可以显示了
  if (r.enchants && r.enchants.length) {
    ench = '<div style="margin-bottom:12px"><div style="color:var(--gold);font-size:11px;margin-bottom:4px">附魔</div>' +
      '<div>' + r.enchants.map(e => {
        const nm = e.name || ('附魔' + e.id);
        const tx = e.text || '';
        // v4.18：数值表里的补充说明拆到第二行，避免长句折在标签下面
        const cut = tx.indexOf('；注：');
        const main = cut >= 0 ? tx.slice(0, cut) : tx;
        const note = cut >= 0 ? tx.slice(cut + 3) : '';
        return '<div style="margin:3px 0;cursor:pointer" data-ench="' + esc(nm) + '" data-txt="' + esc(tx) + '">' +
          '<span class="tag" style="margin-right:6px">' + esc(nm) + '</span>' +
          (main ? '<span style="color:var(--text-2)">' + esc(main) + '</span>'
                : '<span style="color:var(--text-3);font-size:11px">未收录数值</span>') +
          (note ? '<div style="color:var(--text-3);font-size:11px;margin:2px 0 0 2px">注：' + esc(note) + '</div>' : '') +
          '</div>';
      }).join('') +
      '</div></div>';
  }

  // 宝石：一颗一行，词条横向铺开（v4.18）
  let gems = '';
  const gs = r.gemList || [];
  if (gs.length) {
    gems = '<div style="margin-bottom:12px"><div style="color:var(--gold);font-size:11px;margin-bottom:4px">' +
      "宝石 <span style='color:var(--text-3);font-weight:400;font-size:11px'>" + gs.length + ' 颗</span></div>' +
      '<div class="gembox">' + gemRowsHtml(gs, { index: false, click: true }) + '</div>' +
      '<div id="gemDetail" class="hint" style="margin-top:8px"></div></div>';
  }

  // v0.10.10：耐久字段尚未在报文里定位（之前把 T 级徽章误当耐久、
  // 又用 65535 反推，显示的数字是错的）。定位前干脆不显示，避免误导。
  let dur = '';

  let elf = '';
  if (r.elfName) {
    elf = '<div style="margin-bottom:12px"><div style="color:var(--gold);font-size:11px;margin-bottom:4px">精灵词条</div>' +
      '<div>' + esc(r.elfName) + (r.elfLevel ? ' Lv' + r.elfLevel : '') + '</div></div>';
  }

  const missing = (!r.enchants || !r.enchants.length) && (!r.gemList || !r.gemList.length)
    ? '<div class="hint">这件物品的报文里没有附魔/宝石字段，所以没有可展示的属性。</div>' : '';

  // v4.19：传说装备阶数表 + 戒指技能入口；v4.20 追加魔灵数据；v4.21 追加职业基础数值
  if (!legend || !summon || !jobBase) Promise.all([ensureLegend(), ensureSummon(), ensureJobBase()]).then(() => {
    const box = document.getElementById('infoBody');
    if (box && box.getAttribute('data-item') === String(r.itemId || '') + '#' + String(r.slot)) showItemDetail(r);
  });
  const lg = legendHtml(r);
  let ringLink = '';
  if (isRingItem(r) && legend && legend.ringSkills) {
    const n = Object.keys(legend.ringSkills).length;
    ringLink = '<div style="margin-bottom:12px"><span class="lgLink" id="ringSkillLink">戒指技能一览（' + n + ' 个）</span>' +
      '<div id="ringSkillBox" style="display:none;margin-top:8px;padding:8px 0 0 2px;border-top:1px dashed rgba(255,255,255,.12)"></div></div>';
  }
  // v4.21：职业基础数值入口
  let jbLink = '';
  if (jobBase && jobBase.jobs && jobBase.jobs.length) {
    jbLink = '<div style="margin-bottom:12px"><span class="lgLink" id="jobBaseLink">职业基础数值（' +
      jobBase.jobs.length + ' 个职业）</span>' +
      '<div id="jobBaseBox" style="display:none;margin-top:8px;padding:8px 0 0 2px;border-top:1px dashed rgba(255,255,255,.12)"></div></div>';
  }

  showInfo('物品详情', head + ench + lg + gems + ringLink + jbLink + dur + elf + missing);
  const bodyEl = document.getElementById('infoBody');
  if (bodyEl) bodyEl.setAttribute('data-item', String(r.itemId || '') + '#' + String(r.slot));

  // 戒指技能一览 → 就地展开
  const rsl = document.getElementById('ringSkillLink');
  if (rsl) rsl.onclick = () => {
    const box = document.getElementById('ringSkillBox');
    if (!box) return;
    if (!box.innerHTML) box.innerHTML = ringSkillHtml();
    const opening = box.style.display !== 'block';
    box.style.display = opening ? 'block' : 'none';
    rsl.textContent = opening ? '戒指技能一览（收起）' : '戒指技能一览（展开）';
  };

  // 职业基础数值 → 就地展开
  const jbl = document.getElementById('jobBaseLink');
  if (jbl) jbl.onclick = () => {
    const box = document.getElementById('jobBaseBox');
    if (!box) return;
    if (!box.innerHTML) box.innerHTML = jobBaseHtml();
    const opening = box.style.display !== 'block';
    box.style.display = opening ? 'block' : 'none';
    jbl.textContent = opening ? '职业基础数值（收起）' : '职业基础数值（展开）';
  };

  // 宝石词条点击 → 显示该词条说明（沿用宝石高亮的颜色）
  document.querySelectorAll('#infoBody .gembox .gchap[data-g]').forEach(el => {
    el.onclick = () => {
      const g = gs[Number(el.dataset.g)] || {};
      const e = (g.effects || [])[Number(el.dataset.e)] || {};
      document.querySelectorAll('#infoBody .gembox .gchap').forEach(x => x.classList.remove('on'));
      el.classList.add('on');
      const box = document.getElementById('gemDetail');
      if (!box) return;
      const show = (defs) => {
        const def = (defs || []).find(d => d && d.name === e.name) || {};
        box.innerHTML = '<b style="color:var(--gold)">' + esc(e.name) + (e.level || '') + '</b>' +
          '<span style="color:var(--text-3)"> · ' + esc(g.name || '') + '</span>' +
          (def.category ? ' <span class="tag gray" style="font-size:11px">' + esc(def.category) + '</span>' : '') +
          '<div style="margin-top:4px">' + esc(def.desc || '本地没有这个词条的说明') + '</div>';
      };
      if (gemDefs && gemDefs.length) show(gemDefs);
      else ensureGemDefs().then(show);
    };
  });
  // 附魔点击 → 提示去 wiki 查（本地没有数值表）
  document.querySelectorAll('#infoBody [data-ench]').forEach(el => {
    el.onclick = () => {
      const nm = el.dataset.ench, tx = el.dataset.txt;
      showInfo('附魔说明',
        '<div class="hint"><b style="color:var(--gold);font-size:14px">' + esc(nm) + '</b><br><br>' +
        (tx ? esc(tx) : '本地数据摘要里没找到这一条，可到 ' +
          '<a href="https://nkwiki.cc/numericalEncyclopedia" target="_blank" style="color:var(--gold)">nkwiki 数值百科</a> 查看。') +
        '</div>');
    };
  });
}

/* ==================== 常用词组（v3.48） ==================== */
const PHRASE_KEY = 'nk_phrases';

let phraseCache = null;
function loadPhrases() {
  // v4.01：改为落盘到 data\phrases.json（localStorage 在个别环境会被清空）
  if (phraseCache) return phraseCache;
  return JSON.parse((() => { try { return localStorage.getItem(PHRASE_KEY) || '[]'; } catch(e) { return '[]'; } })());
}
async function refreshPhrases() {
  try { const r = await api('/api/phrases'); phraseCache = Array.isArray(r) ? r : []; } catch(e) { phraseCache = []; }
  renderPhrases();
}
function savePhrases(list) {
  phraseCache = list.slice();
  try { localStorage.setItem(PHRASE_KEY, JSON.stringify(list)); } catch(e) {}
  post('/api/phrases/save', { list }).catch(() => {});
  renderPhrases();
}

function renderPhrases() {
  const box = $('#phList');
  if (!box) return;
  const list = (phraseCache || loadPhrases());
  if (!list.length) {
    box.innerHTML = '<div class="empty" style="padding:20px"><div class="ic">📝</div>还没有词组，上面输入一句试试</div>';
    return;
  }
  box.innerHTML = list.map((t, i) =>
    '<div style="display:flex;gap:8px;align-items:center;padding:8px 10px;margin-bottom:6px;' +
    'background:rgba(0,0,0,.16);border:1px solid rgba(255,255,255,.08);border-radius:8px">' +
      '<div style="flex:1;font-size:12px;line-height:1.6;word-break:break-all">' + esc(t) + '</div>' +
      '<button class="btn mini primary" data-copy="' + i + '">复制</button>' +
      '<button class="btn mini" data-edit="' + i + '">改</button>' +
      '<button class="btn mini danger" data-del="' + i + '">删</button>' +
    '</div>').join('');
  box.querySelectorAll('button[data-copy]').forEach(b => b.onclick = () => {
    copyText(loadPhrases()[Number(b.dataset.copy)], '词组');
  });
  box.querySelectorAll('button[data-edit]').forEach(b => b.onclick = async () => {
    const list2 = loadPhrases();
    const i = Number(b.dataset.edit);
    const v = await nkAsk({ title: '修改词组', msg: '编辑这一条常用词组', input: true, value: list2[i] || '' });
    if (v === null) return;
    list2[i] = v.trim();
    if (!list2[i]) list2.splice(i, 1);
    savePhrases(list2);
  });
  box.querySelectorAll('button[data-del]').forEach(b => b.onclick = () => {
    const list2 = loadPhrases();
    list2.splice(Number(b.dataset.del), 1);
    savePhrases(list2);
  });
}

function bindPhrases() {
  const add = $('#phAdd'), inp = $('#phInput');
  if (!inp) return;
  const doAdd = () => {
    const v = (inp.value || '').trim();
    if (!v) return;
    const list = loadPhrases();
    list.push(v);
    inp.value = '';
    savePhrases(list);
    toast('已添加');
  };
  if (add) add.onclick = doAdd;
  inp.onkeydown = (e) => { if (e.key === 'Enter') doAdd(); };
}

/* ==================== 插件模块（v3.46，独立进程） ==================== */
const MOD_STATUS = {
  running: { t: '运行中', c: 'tag g' },
  stopped: { t: '已停止', c: 'tag' },
  error:   { t: '异常',   c: 'tag y' }
};

/** v4.16：内置来源的插件（一键上号）显示在插件页，而不是内置插件表 */
function renderBuiltinInPluginPage(tb, list) {
  const p = BUILTIN_PLUGINS.find(x => x.id === 'quicklogin');
  if (!p) return;
  const on = pluginOn('quicklogin');
  const row = document.createElement('tr');
  row.innerHTML =
    '<td><b style="color:var(--gold)">' + esc(p.name) + '</b>' +
      '<div class="hint" style="font-size:11px">内置 · ' + esc(p.desc) + '</div></td>' +
    '<td class="mono">内置</td>' +
    '<td><span class="tag ' + (on ? 'g' : '') + '">' + (on ? '运行中' : '已停用') + '</span></td>' +
    '<td class="mono">—</td>' +
    '<td class="num">0</td>' +
    '<td><button class="btn mini ' + (on ? '' : 'primary') + '" data-plug="quicklogin" ' +
      (IS_MOBILE ? 'disabled title="手机端不可用"' : '') + '>' +
      (on ? '停用' : '启用') + '</button></td>';
  tb.appendChild(row);
  const btn = row.querySelector('[data-plug="quicklogin"]');
  if (btn) btn.onclick = () => { setPluginOn('quicklogin', !on); loadModules(); };
}

async function loadModules() {
  const tb = $('#tMod tbody');
  if (!tb) return;
  const dirEl = $('#modDir');
  if (dirEl) dirEl.textContent = 'modules\\（程序目录旁，或 %APPDATA%\\NkHub\\modules）';
  let list = [];
  try { list = await api('/api/modules'); } catch(e) { list = []; }
  if (!Array.isArray(list)) list = [];
  if (!list.length) {
    tb.innerHTML = '';
    renderBuiltinInPluginPage(tb, list);
    tb.insertAdjacentHTML('beforeend',
      '<tr><td colspan="6"><div class="empty"><div class="ic">🧩</div>还没有安装第三方插件<br>' +
      '<span style="font-size:11px">把插件文件夹放到 modules\\ 下，重启程序即可</span></div></td></tr>');
    return;
  }
  tb.innerHTML = '';
  renderBuiltinInPluginPage(tb, list);
  tb.insertAdjacentHTML('beforeend', list.map(m => {
    const st = MOD_STATUS[m.status] || MOD_STATUS.stopped;
    // v3.94：只保留一个「启动/停止」，自启用单独的小开关，避免两个"启动"
    const act = m.running
      ? '<button class="btn mini" data-act="restart" data-id="' + esc(m.id) + '">重启</button>' +
        '<button class="btn mini" data-act="stop" data-id="' + esc(m.id) + '">停止</button>'
      : '<button class="btn mini primary" data-act="start" data-id="' + esc(m.id) + '">启动</button>';
    const panel = m.hasPanel ? '<button class="btn mini" data-act="panel" data-id="' + esc(m.id) + '">面板</button>' : '';
    const autoBtn = '<button class="btn mini' + (m.autoStart ? ' primary' : '') + '" data-act="' +
      (m.autoStart ? 'disable' : 'enable') + '" data-id="' +
      esc(m.id) + '" title="开机自启：点击切换" style="width:auto">自启:' + (m.autoStart ? '开' : '关') + '</button>';
    const un = '<button class="btn mini danger" data-act="uninstall" data-id="' + esc(m.id) + '">卸载</button>';
    return '<tr>' +
      '<td>' + esc(m.name || m.id) + '<div class="mono" style="font-size:11px;color:var(--text-3)">' + esc(m.id) + '</div></td>' +
      '<td class="mono">v' + esc(m.version || '') + '</td>' +
      '<td><span class="' + st.c + '">' + st.t + '</span>' +
        (!m.running && m.lastError ? '<div style="font-size:11px;color:#e8a0a0">' + esc(m.lastError) + '</div>' : '') + '</td>' +
      '<td class="mono">' + (m.port ? ':' + m.port : '-') + '</td>' +
      '<td class="num">' + (m.restarts || 0) + '</td>' +
      '<td>' + act + autoBtn + panel + un + '</td>' +
    '</tr>';
  }).join(''));

  tb.querySelectorAll('button[data-act]').forEach(b => {
    b.onclick = async () => {
      const id = b.dataset.id, act = b.dataset.act;
      if (act === 'panel') { openModulePanel(id); return; }
      if (act === 'uninstall' && !(await nkConfirm('卸载插件「' + id + '」？会删除它的整个文件夹。'))) return;
      b.disabled = true;
      try {
        const r = await post('/api/modules/' + encodeURIComponent(id) + '/' + act, {});
        toast(r.message || '已处理');
      } catch(e) { toast('操作失败：' + e.message); }
      await loadModules();
    };
  });
}

function openModulePanel(id) {
  const wrap = $('#modPanelWrap'), f = $('#modPanel');
  if (!f || !wrap) return;
  wrap.style.display = '';
  const t = $('#modPanelTitle');
  if (t) t.textContent = '插件面板 · ' + id;
  f.src = '/api/m/' + encodeURIComponent(id) + '/panel.html';
  wrap.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
}

function bindModules() {
  const rf = $('#btnModRefresh');
  if (rf) rf.onclick = loadModules;
  const cl = $('#btnModPanelClose');
  if (cl) cl.onclick = () => { const w = $('#modPanelWrap'); if (w) w.style.display = 'none'; };
  // v0.23.00：zip 安装（module.json + entry exe）
  const inst = $('#btnModInstall'), file = $('#modZipFile');
  if (inst && file) {
    inst.onclick = () => file.click();
    file.onchange = async () => {
      const f = file.files && file.files[0];
      file.value = '';
      if (!f) return;
      try {
        const data = await fileToBase64(f);
        const r = await post('/api/modules/install', { name: f.name, data: data });
        toast((r && r.message) || '已处理');
        loadModules();
      } catch (e) { toast('安装失败：' + e.message); }
    };
  }
}

/* ==================== v0.23.00：界面插件（JS 沙箱） ==================== */
// 面板跑在 sandbox iframe（没有 allow-same-origin），只能通过 postMessage 要数据；
// 宿主只放行下面这些只读接口，账号/密码类接口永远不给。
const UI_PLUGIN_ALLOW = [
  '/api/overview', '/api/rank', '/api/chests', '/api/chest/items',
  '/api/item/search', '/api/shelves', '/api/worldmap', '/api/capture/status'
];
let uiPlugRows = [];
let uiPlugBridge = false;

async function loadUiPlugins() {
  try {
    const r = await api('/api/plugins/ui');
    uiPlugRows = (r && r.rows) || [];
  } catch (e) { uiPlugRows = []; }
  renderUiPlugins();
}

function renderUiPlugins() {
  const tb = $('#tUiPlug tbody');
  if (!tb) return;
  if (!uiPlugRows.length) {
    tb.innerHTML = '<tr><td colspan="4"><div class="empty" style="padding:18px 0">还没有界面插件<br>' +
      '<span style="font-size:11px;color:var(--text-3)">点「安装插件包」选一个 zip，或把文件夹放进 plugins\\&lt;id&gt;</span></div></td></tr>';
    return;
  }
  tb.innerHTML = uiPlugRows.map(p => '<tr>' +
    '<td><b>' + esc(p.name || p.id) + '</b><div class="mono" style="font-size:11px;color:var(--text-3)">' + esc(p.id) + '</div></td>' +
    '<td class="mono">' + esc(p.version || '-') + '</td>' +
    '<td>' + esc(p.description || '') + '</td>' +
    '<td>' + (p.hasPanel
      ? '<button class="btn mini primary" data-uip="' + esc(p.id) + '">打开面板</button>'
      : '<span class="hint">缺少 panel.html</span>') + '</td></tr>').join('');
  tb.querySelectorAll('button[data-uip]').forEach(b => b.onclick = () => openUiPlugin(b.dataset.uip));
}

function openUiPlugin(id) {
  const p = uiPlugRows.find(x => x.id === id);
  const m = $('#uiPlugModal');
  if (!m) return;
  const t = $('#uiPlugTitle');
  if (t) t.textContent = '界面插件 · ' + ((p && p.name) || id);
  const f = $('#uiPlugFrame');
  if (f) f.src = '/api/plugins/ui/' + encodeURIComponent(id) + '/panel.html';
  m.classList.add('on');
}

async function installUiPlugin(file) {
  if (!file) return;
  try {
    const data = await fileToBase64(file);
    const r = await post('/api/plugins/ui/install', { name: file.name, data: data });
    toast((r && r.message) || '已处理');
    loadUiPlugins();
  } catch (e) { toast('安装失败：' + e.message); }
}

function uiPlugAllowed(url) {
  if (!url) return false;
  const u = String(url);
  return UI_PLUGIN_ALLOW.some(p => u === p || u.indexOf(p + '?') === 0);
}

function setupUiPluginBridge() {
  if (uiPlugBridge) return;
  uiPlugBridge = true;
  window.addEventListener('message', function (e) {
    const d = e.data;
    if (!d || d.__nk !== 1) return;
    const f = document.getElementById('uiPlugFrame');
    if (!f || e.source !== f.contentWindow) return;
    if (d.type !== 'get') return;
    const reply = (obj) => { try { f.contentWindow.postMessage(obj, '*'); } catch (err) {} };
    if (!uiPlugAllowed(d.url)) { reply({ __nk: 1, id: d.id, ok: false, error: '接口不在白名单' }); return; }
    fetch(d.url).then(r => r.json()).then(data => {
      reply({ __nk: 1, id: d.id, ok: true, data: data });
    }).catch(err => {
      reply({ __nk: 1, id: d.id, ok: false, error: String((err && err.message) || err) });
    });
  });
}

function bindUiPlugins() {
  setupUiPluginBridge();
  const inst = $('#btnUiPlugInstall'), file = $('#uiPlugFile');
  if (inst && file) {
    inst.onclick = () => file.click();
    file.onchange = () => {
      const f = file.files && file.files[0];
      file.value = '';
      installUiPlugin(f);
    };
  }
  const rf = $('#btnUiPlugRefresh');
  if (rf) rf.onclick = loadUiPlugins;
  const od = $('#btnUiPlugOpenDir');
  if (od) od.onclick = () => {
    post('/api/plugins/ui/open', {}).then(r => toast((r && r.message) || '已打开目录'))
      .catch(e => toast('打开失败：' + e.message));
  };
  const cl = $('#uiPlugClose');
  if (cl) cl.onclick = () => {
    const m = $('#uiPlugModal');
    if (m) m.classList.remove('on');
    const f = $('#uiPlugFrame');
    if (f) f.src = 'about:blank';
  };
  loadUiPlugins();
}

