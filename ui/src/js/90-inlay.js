/* ==================== 装备镶嵌数据表 ==================== */
const GI_MAX_POINTS = 12;
let giState = null;       // { product:[{attributes:[{name,points}]}], mats:[...], swallow: -1 }
let giMeta = null;        // gem_inlay.json 分类数据
let giPickTarget = null;  // { kind:'product'|'mat', i, k }
let giPickCat = 'all';

function giEmptyGem() {
  return { attributes: [ { name:'', points:0 }, { name:'', points:0 }, { name:'', points:0 } ] };
}

function giEnsure() {
  if (!giState || typeof giState !== 'object') giState = {};
  if (!Array.isArray(giState.product) || !giState.product.length) giState.product = [giEmptyGem()];
  giState.product.length = 1;
  if (!Array.isArray(giState.mats) || !giState.mats.length) giState.mats = [giEmptyGem(), giEmptyGem(), giEmptyGem()];
  if (typeof giState.swallow !== 'number') giState.swallow = -1;
  [giState.product, giState.mats].forEach(list => list.forEach(g => {
    if (!Array.isArray(g.attributes)) g.attributes = [];
    while (g.attributes.length < 3) g.attributes.push({ name:'', points:0 });
    if (g.attributes.length > 3) g.attributes.length = 3;
    g.attributes.forEach(a => {
      if (a.name == null) a.name = '';
      a.points = Math.max(0, Math.min(GI_MAX_POINTS, Number(a.points) || 0));
    });
  }));
  return giState;
}

async function loadGemInlay() {
  if (!giMeta) {
    try { giMeta = await api('/api/gem/inlay/meta'); } catch(e) { giMeta = null; }
  }
  try {
    const d = await api('/api/gem/inlay');
    if (d && Array.isArray(d.product)) giState = d;
  } catch(e) {}
  giEnsure();
  renderGemInlay();
}

function giCats() {
  return (giMeta && Array.isArray(giMeta.categories)) ? giMeta.categories : [];
}

function giCatOf(name) {
  const c = giCats().find(c => (c.gems || []).indexOf(name) >= 0);
  return c ? c.name : '';
}

/* ---------------- 渲染 ---------------- */
function renderGemInlay() {
  giEnsure();

  // 成品
  const prod = giState.product[0];
  let h = '<div class="giCard giCardProd"><div class="giCardHd">' +
    '<span class="giCardName">成品</span>' +
    '<span class="giCardSum' + (giProdTotal() ? ' nz' : '') + '">' + giProdTotal() + ' 点</span></div>';
  prod.attributes.forEach((a, k) => {
    h += giRowHtml('product', 0, k, a);
  });
  h += '</div>';
  $('#giProdList').innerHTML = h;

  // 吞并目标按钮
  let sw = '<button class="giSwBtn' + (giState.swallow < 0 ? ' on' : '') + '" data-sw="-1">不指定</button>';
  giState.mats.forEach((m, i) => {
    sw += '<button class="giSwBtn' + (giState.swallow === i ? ' on' : '') + '" data-sw="' + i + '">垫子 ' + (i + 1) + '</button>';
  });
  $('#giSwallowBtns').innerHTML = sw;

  // 垫子一排
  $('#giMatList').innerHTML = giState.mats.map((g, i) => giMatCard(g, i)).join('');

  bindGemInlay();
  renderGiStats();
}

/** 单个属性行 */
function giRowHtml(kind, idx, k, a) {
  const c = a.name ? (gemHi[a.name] || '') : '';
  const btnStyle = c ? ' style="border-color:' + c + ';background:' + c + '1f;color:' + c + '"' : '';
  return '<div class="giRow" data-kind="' + kind + '" data-i="' + idx + '" data-k="' + k + '">' +
    '<span class="giIdx">属性 ' + (k + 1) + '</span>' +
    '<button class="giPickBtn' + (a.name ? '' : ' noattr') + '"' + btnStyle + '>' +
      '<span class="giPickTxt">' + (a.name ? esc(a.name) : '选择属性') + '</span>' +
      '<span class="giPickCaret">▾</span>' +
    '</button>' +
    '<input type="number" class="giPts" min="0" max="12" value="' + (a.name ? (a.points || 0) : 0) + '"' +
      (a.name ? '' : ' disabled') + ' placeholder="0-12">' +
    '<span class="giUnit">点</span>' +
  '</div>';
}

/** 垫子卡片（带概率） */
function giMatCard(gem, idx) {
  const v = giVerdictFor(idx);
  const chosen = giState.swallow === idx;
  const cls = 'giCard ' + (v.percent >= 60 ? 'hit' : (v.percent > 0 ? '' : 'miss')) + (chosen ? ' chosen' : '');
  let h = '<div class="' + cls + '" data-i="' + idx + '">' +
    '<div class="giCardHd clickable" data-sw="' + idx + '" title="点击设为吞并目标">' +
      '<span class="giCardName">垫子 ' + (idx + 1) + '</span>' +
      '<span class="giCardSum' + (v.totalPoints ? ' nz' : '') + '">' + v.totalPoints + ' 点</span>' +
    '</div>';
  gem.attributes.forEach((a, k) => { h += giRowHtml('mat', idx, k, a); });
  // 概率条
  const lvl = v.percent >= 60 ? 'ok' : (v.percent > 0 ? 'warn' : 'bad');
  const col = lvl === 'ok' ? '#8fc150' : (lvl === 'warn' ? '#d8a35a' : '#e06c75');
  h += '<div class="giProb">' +
    '<div class="giProbTop">' +
      '<span class="giProbVal ' + lvl + '">' + (v.canTake ? v.percent + '%' : '—') + '</span>' +
      '<span class="giProbLab">' + v.label + '</span>' +
    '</div>' +
    '<div class="giProbTrack"><i style="width:' + (v.canTake ? v.percent : 0) + '%;background:' + col + '"></i></div>' +
    '<div class="giProbWhy">' + esc(v.reason) + '</div>' +
  '</div>';
  h += '</div>';
  return h;
}

/* ---------------- 概率模型 ---------------- */
/**
 * 判定某垫子能否被成品顶掉，并给出概率。
 * 基础概率沿用游戏的「必吞」判定：
 *   ① 垫子全部属性 ⊆ 成品属性
 *   ② 垫子总点数 < 成品总点数
 * 概率按「点数占比」估算：垫子越小、成品越大 → 越容易被吞。
 */
function giVerdictFor(idx) {
  giEnsure();
  const prod = giState.product[0];
  const mat = giState.mats[idx];
  if (!mat) return { canTake:false, percent:0, label:'不可顶掉', reason:'垫子不存在', totalPoints:0 };

  const used = mat.attributes.filter(a => a.name);
  const totalPts = used.reduce((s, a) => s + (a.points || 0), 0);
  const prodUsed = prod.attributes.filter(a => a.name);
  const prodNames = prodUsed.map(a => a.name);
  const prodTotal = giProdTotal();

  if (!used.length) {
    return { canTake:false, percent:0, label:'不可顶掉', reason:'垫子还没填属性', totalPoints:0 };
  }
  if (!prodTotal) {
    return { canTake:false, percent:0, label:'不可顶掉', reason:'成品还没填属性或点数为 0', totalPoints:totalPts };
  }

  // ① 属性包含检查
  const bad = used.find(a => prodNames.indexOf(a.name) < 0);
  if (bad) {
    return { canTake:false, percent:0, label:'不可顶掉',
             reason:'属性「' + bad.name + '」不在成品中，无法被顶掉', totalPoints:totalPts };
  }
  // ② 点数比较
  if (totalPts >= prodTotal) {
    return { canTake:false, percent:0, label:'不可顶掉',
             reason:'垫子 ' + totalPts + ' 点 ≥ 成品 ' + prodTotal + ' 点，点数不够压制', totalPoints:totalPts };
  }

  // ③ 估算概率：点数差越大越容易被吞
  const diff = prodTotal - totalPts;
  // 以 10 点为一个档位（单颗宝石上限）
  let pct = Math.round(Math.min(95, 35 + diff * 6));
  // 属性完全一致（垫子属性 = 成品属性子集且顺序靠前）再加一点
  const sameSet = used.every(a => {
    const pi = prodUsed.findIndex(p => p.name === a.name);
    return pi >= 0;
  });
  if (sameSet && used.length >= 2) pct = Math.min(95, pct + 5);

  let label;
  if (pct >= 80) label = '大概率顶掉';
  else if (pct >= 60) label = '较可能顶掉';
  else if (pct >= 40) label = '概率一般';
  else label = '概率偏低';

  const reason = '点数差 ' + diff + '（成品 ' + prodTotal + ' − 垫子 ' + totalPts + '），属性全部被成品包含';
  return { canTake:true, percent:pct, label:label, reason:reason, totalPoints:totalPts, diff:diff };
}

/* ---------------- 统计 ---------------- */
function giProdTotal() {
  const g = giEnsure().product[0];
  return g.attributes.reduce((s, a) => s + (a.name ? (a.points || 0) : 0), 0);
}

function renderGiStats() {
  giEnsure();
  const verdicts = giState.mats.map((_, i) => giVerdictFor(i));
  const canTake = verdicts.filter(v => v.canTake);
  const avail = canTake.length;

  if ($('#giProdTotal')) $('#giProdTotal').textContent = nf(giProdTotal());
  if ($('#giAvailable')) {
    $('#giAvailable').textContent = avail + '/' + giState.mats.length;
    $('#giAvailable').parentElement.classList.toggle('giBad', avail === 0);
  }
  // 最优（概率最高）与用户指定
  if ($('#giTop')) {
    if (giState.swallow >= 0 && giState.swallow < verdicts.length) {
      const v = verdicts[giState.swallow];
      $('#giTop').textContent = '垫子 ' + (giState.swallow + 1);
      $('#giBest').textContent = v.canTake ? (v.percent + '%') : '不可';
    } else if (canTake.length) {
      let bi = 0;
      verdicts.forEach((v, i) => { if (v.canTake && v.percent > verdicts[bi].percent) bi = i; });
      $('#giTop').textContent = '垫子 ' + (bi + 1);
      $('#giBest').textContent = verdicts[bi].percent + '%';
    } else {
      $('#giTop').textContent = '-';
      $('#giBest').textContent = '-';
    }
  }

  renderGiResult(verdicts);
}

/* ---------------- 结论 ---------------- */
function renderGiResult(verdictsIn) {
  giEnsure();
  const verdicts = verdictsIn || giState.mats.map((_, i) => giVerdictFor(i));
  const canTake = [];
  verdicts.forEach((v, i) => { if (v.canTake) canTake.push(i); });

  // 用户指定的目标
  let targetIdx = -1;
  if (giState.swallow >= 0 && giState.swallow < verdicts.length && verdicts[giState.swallow].canTake)
    targetIdx = giState.swallow;
  else if (canTake.length) {
    let bi = canTake[0];
    canTake.forEach(i => { if (verdicts[i].percent > verdicts[bi].percent) bi = i; });
    targetIdx = bi;
  }

  $('#giResultSub').textContent = canTake.length
    ? ('共 ' + canTake.length + ' 个垫子可被顶掉')
    : '没有可被顶掉的垫子';

  let h = '';
  if (targetIdx >= 0) {
    const v = verdicts[targetIdx];
    h += '<div class="giVerdict ok">' +
      '✓ 基本可以顶掉 <b>垫子 ' + (targetIdx + 1) + '</b>　成功率约 <b>' + v.percent + '%</b>（' + v.label + '）<br>' +
      '<span style="font-size:11px;color:var(--text-3)">' + esc(v.reason) + '</span>' +
      (giState.swallow >= 0 ? '<br><span style="font-size:11px;color:var(--gold)">已指定吞并目标</span>' : '') +
    '</div>';
  } else {
    h += '<div class="giVerdict no">✗ 没有可被顶掉的垫子<br>' +
      '<span style="font-size:11px;color:var(--text-3)">说明没有必吞项，打宝石基本是随机上，不建议继续</span></div>';
  }

  h += '<div style="padding:0 16px 12px"><table class="giTable"><thead><tr>' +
    '<th>垫子</th><th>属性</th><th class="num">点数</th><th class="num">差</th>' +
    '<th>能否顶掉</th><th class="num">概率</th><th>原因</th></tr></thead><tbody>';
  verdicts.forEach((v, i) => {
    const used = giState.mats[i].attributes.filter(a => a.name);
    const attrs = used.length ? used.map(a => esc(a.name) + ' ' + (a.points || 0)).join('、') : '—';
    const lvl = v.percent >= 60 ? 'ok' : (v.percent > 0 ? 'warn' : 'bad');
    const tag = v.canTake ? '<span class="giTag ' + lvl + '">可顶掉</span>' : '<span class="giTag bad">不可</span>';
    h += '<tr' + (i === targetIdx ? ' style="background:rgba(233,201,124,.1)"' : '') + '>' +
      '<td>' + (i === targetIdx ? '⭐ ' : '') + '垫子 ' + (i + 1) + '</td>' +
      '<td>' + attrs + '</td>' +
      '<td class="num">' + v.totalPoints + '</td>' +
      '<td class="num">' + (v.canTake ? ('−' + v.diff) : '—') + '</td>' +
      '<td>' + tag + '</td>' +
      '<td class="num">' + (v.canTake ? (v.percent + '%') : '—') + '</td>' +
      '<td style="color:var(--text-3);font-size:11px">' + esc(v.reason) + '</td>' +
    '</tr>';
  });
  h += '</tbody></table></div>';

  $('#giResult').innerHTML = h;
}

/* ---------------- 绑定 ---------------- */
function bindGemInlay() {
  // 点属性按钮 → 打开选择器
  $$('#tool-geminlay .giPickBtn').forEach(btn => btn.onclick = () => {
    const row = btn.closest('.giRow');
    giPickTarget = { kind: row.dataset.kind, i: Number(row.dataset.i), k: Number(row.dataset.k) };
    openGiPicker();
  });

  // 点数
  $$('#tool-geminlay .giPts').forEach(inp => {
    inp.onchange = () => {
      const row = inp.closest('.giRow');
      const kind = row.dataset.kind, i = Number(row.dataset.i), k = Number(row.dataset.k);
      const gem = gemAt(kind, i);
      if (!gem) return;
      gem.attributes[k].points = Math.max(0, Math.min(GI_MAX_POINTS, parseInt(inp.value || '0', 10) || 0));
      inp.value = gem.attributes[k].points;
      refreshGiLive();
    };
    inp.onkeydown = (e) => { if (e.key === 'Enter') { e.preventDefault(); inp.blur(); } };
  });

  // 吞并目标按钮
  $$('#giSwallowBtns .giSwBtn').forEach(b => b.onclick = () => {
    giState.swallow = Number(b.dataset.sw);
    renderGemInlay();
  });

  // 点垫子标题设为吞并目标
  $$('#giMatList .giCardHd.clickable').forEach(hd => hd.onclick = () => {
    const idx = Number(hd.parentElement.dataset.i);
    giState.swallow = (giState.swallow === idx ? -1 : idx);
    renderGemInlay();
  });
}

function gemAt(kind, i) {
  giEnsure();
  if (kind === 'product') return giState.product[0];
  return giState.mats[i] || null;
}

/** 轻量刷新：只更新合计与概率，不重建输入框（避免失焦） */
function refreshGiLive() {
  // 更新卡片合计
  $$('#giMatList .giCard').forEach(card => {
    const i = Number(card.dataset.i);
    const gem = giState.mats[i];
    if (!gem) return;
    const total = gem.attributes.reduce((s, a) => s + (a.name ? (a.points || 0) : 0), 0);
    const sumEl = card.querySelector('.giCardSum');
    if (sumEl) { sumEl.textContent = total + ' 点'; sumEl.classList.toggle('nz', !!total); }
  });
  const psum = $('#giProdList .giCardSum');
  if (psum) {
    const t = giProdTotal();
    psum.textContent = t + ' 点';
    psum.classList.toggle('nz', !!t);
  }
  renderGiStats();
}

/* ---------------- 属性选择器 ---------------- */
function openGiPicker() {
  if (!giPickTarget) return;
  giPickCat = 'all';
  // 分类筛选下拉
  const sel = $('#giPickFilter');
  sel.innerHTML = '<option value="all">全部属性</option>' +
    giCats().map(c => '<option value="' + esc(c.name) + '">' + esc(c.name) + '</option>').join('');
  sel.value = 'all';
  sel.onchange = () => { giPickCat = sel.value; renderGiPickBody(); };

  renderGiPickBody();
  $('#giPicker').classList.add('on');
}

function renderGiPickBody() {
  if (!giPickTarget) return;
  const gem = gemAt(giPickTarget.kind, giPickTarget.i);
  const cur = gem ? (gem.attributes[giPickTarget.k] || {}).name : '';
  let h = '';
  giCats().forEach(c => {
    if (giPickCat !== 'all' && giPickCat !== c.name) return;
    const gems = c.gems || [];
    if (!gems.length) return;
    h += '<div class="giCat">' +
      '<div class="giCatHd">' + esc(c.name) + '</div>' +
      '<div class="giCatChips">' +
        gems.map(g => {
          const col = gemHi[g] || '';
          const st = col ? ' style="border-color:' + col + ';color:' + col + ';background:' + col + '26"' : '';
          return '<span class="giChip' + (g === cur ? ' on' : '') + '" data-g="' + esc(g) + '"' + st + '>' + esc(g) + '</span>';
        }).join('') +
      '</div></div>';
  });
  $('#giPickBody').innerHTML = h || '<div class="hint" style="padding:16px;text-align:center">没有匹配的属性</div>';

  $$('#giPickBody .giChip').forEach(chip => chip.onclick = () => {
    applyGiPick(chip.dataset.g);
  });
}

function applyGiPick(name) {
  if (!giPickTarget) return;
  const gem = gemAt(giPickTarget.kind, giPickTarget.i);
  if (!gem) return;
  const a = gem.attributes[giPickTarget.k];
  a.name = name;
  if (name && !a.points) a.points = 0;
  closeGiPicker();
  renderGemInlay();
}

function closeGiPicker() {
  $('#giPicker').classList.remove('on');
  giPickTarget = null;
}

function clearGiPick() {
  if (!giPickTarget) return;
  const gem = gemAt(giPickTarget.kind, giPickTarget.i);
  if (gem) {
    gem.attributes[giPickTarget.k].name = '';
    gem.attributes[giPickTarget.k].points = 0;
  }
  closeGiPicker();
  renderGemInlay();
}

/* ---------------- 操作 ---------------- */
async function saveGemInlay() {
  giEnsure();
  try {
    const r = await post('/api/gem/inlay/save', giState);
    toast(r.message || '已保存');
  } catch(e) { toast('保存失败：' + e.message); }
}

async function clearGiProd() {
  if (!(await nkConfirm('清空成品的 3 个属性位？'))) return;
  giState.product[0] = giEmptyGem();
  giState.swallow = -1;
  renderGemInlay();
}

async function clearGiMat() {
  if (!(await nkConfirm('清空所有垫子？'))) return;
  giState.mats = [giEmptyGem(), giEmptyGem(), giEmptyGem()];
  giState.swallow = -1;
  renderGemInlay();
}

function addGiMat() {
  giEnsure();
  if (giState.mats.length >= 3) { toast('垫子最多 3 个'); return; }
  giState.mats.push(giEmptyGem());
  renderGemInlay();
}

