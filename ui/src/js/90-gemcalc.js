/* ==================== 宝石点数计算 ==================== */
const GC_DEFAULT_COLS = ['穿刺', '扩散', '突刺', '瞄准', '灼热', '会心', '触须'];
const GC_DEFAULT_PARTS = [
  { name:'副手', sockets:2 }, { name:'主手', sockets:3 }, { name:'头', sockets:2 },
  { name:'胸', sockets:3 },   { name:'裤', sockets:3 },   { name:'鞋', sockets:2 },
  { name:'指环', sockets:3 }
];
/* 孔位规则：主手/副手/指环 1~3，胸/裤 固定 3，头/鞋 固定 2 */
function gcRule(name) {
  if (name === '胸' || name === '裤') return { min: 3, max: 3, fix: true };
  if (name === '头' || name === '鞋') return { min: 2, max: 2, fix: true };
  return { min: 1, max: 3, fix: false };
}
let gcCfg = null;

function gcEnsure() {
  if (!gcCfg || typeof gcCfg !== 'object') gcCfg = {};
  if (!Array.isArray(gcCfg.cols) || !gcCfg.cols.length) gcCfg.cols = GC_DEFAULT_COLS.slice();
  if (!gcCfg.targets || typeof gcCfg.targets !== 'object') gcCfg.targets = {};
  gcCfg.cols.forEach(k => { if (gcCfg.targets[k] == null) gcCfg.targets[k] = 30; });
  if (!Array.isArray(gcCfg.parts) || !gcCfg.parts.length)
    gcCfg.parts = GC_DEFAULT_PARTS.map(p => ({ name: p.name, sockets: p.sockets }));
  // 应用孔位规则
  gcCfg.parts.forEach(p => {
    const r = gcRule(p.name);
    if (r.fix) p.sockets = r.min;
    else p.sockets = Math.min(r.max, Math.max(r.min, p.sockets || r.min));
    p.minSockets = r.min; p.maxSockets = r.max;
  });
  if (!Array.isArray(gcCfg.slots)) gcCfg.slots = [];
  return gcCfg;
}

function gcVal(part, idx, kind) {
  const s = gcEnsure().slots.find(x => x.part === part && x.idx === idx && x.gem === kind);
  return s ? (s.points || 0) : 0;
}
function gcSetVal(part, idx, kind, val) {
  gcEnsure();
  const i = gcCfg.slots.findIndex(x => x.part === part && x.idx === idx && x.gem === kind);
  if (!val) { if (i >= 0) gcCfg.slots.splice(i, 1); return; }
  if (i >= 0) gcCfg.slots[i].points = val;
  else gcCfg.slots.push({ part: part, idx: idx, gem: kind, points: val });
}
function gcActual(kind) {
  return gcEnsure().slots.filter(s => s.gem === kind).reduce((a, s) => a + (s.points || 0), 0);
}
function gcRowSum(part, idx) {
  return gcEnsure().slots.filter(s => s.part === part && s.idx === idx)
    .reduce((a, s) => a + (s.points || 0), 0);
}
/** 列头的高亮色（来自宝石高亮系统） */
function gcColColor(name) {
  return gemHi[name] || '';
}
/** 该列格子的底色（列头色的淡版） */
function gcColTint(name) {
  const c = gcColColor(name);
  if (!c) return '';
    return ' style="background:' + c + '4d;box-shadow:inset 0 -2px 0 ' + c + '66"';
}

async function loadGemCalc() {
  try {
    const d = await api('/api/gem/calc');
    if (d && Array.isArray(d.parts)) gcCfg = d;
  } catch(e) {}
  gcEnsure();
  renderGemCalc();
}

function renderGemCalc() {
  gcEnsure();
  const cols = gcCfg.cols;

  // ---------- 表头 ----------
  let head = '<tr class="gcHeadRow"><th class="gcColPart">部位</th>';
  cols.forEach((c, i) => {
    const col = gcColColor(c);
    head += '<th class="gcColGem"' + (col ? ' style="box-shadow:inset 0 -3px 0 ' + col + '"' : '') + '>' +
      '<button class="gcColBtn" data-i="' + i + '" data-n="' + esc(c) + '" title="点击更换宝石">' +
        '<span class="gcColTxt"' + (col ? ' style="color:' + col + '"' : '') + '>' + esc(c) + '</span>' +
        '<span class="gcColCaret">▾</span>' +
      '</button></th>';
  });
  head += '<th class="gcColSum">总值</th><th class="gcColCtl">孔位</th></tr>';

  // 目标行
  head += '<tr class="gcTargetRow"><td class="gcColPart">目标</td>';
  cols.forEach(c => {
    head += '<td' + gcColTint(c) + '><input type="number" min="0" max="9999" class="gcTgtIn" ' +
      'data-k="' + esc(c) + '" value="' + (gcCfg.targets[c] || 0) + '"></td>';
  });
  head += '<td class="gcColSum" id="gcTgtSum">0</td><td class="gcColCtl"></td></tr>';
  $('#gcHead').innerHTML = head;

  // ---------- 主体 ----------
  let body = '';
  let partIdx = 0;
  const COLS = cols.length + 3;
  gcCfg.parts.forEach(p => {
    if (p.sockets <= 0) { partIdx++; return; }
    if (partIdx > 0) body += '<tr class="gcGapRow"><td colspan="' + COLS + '"></td></tr>';
    const rule = gcRule(p.name);
    for (let i = 0; i < p.sockets; i++) {
      const first = i === 0;
      const cls = ['gcPartRow'];
      if (partIdx % 2 === 1) cls.push('alt');
      const rowSum = gcRowSum(p.name, i);
      body += '<tr class="' + cls.join(' ') + '">';
      // 部位名：竖向合并，右侧显示已填/总孔
      if (first) {
        let badge = rule.fix
          ? '固定 ' + p.sockets
          : p.sockets + '/' + rule.max;
        body += '<td class="gcPartName" rowspan="' + p.sockets + '">' +
          '<span>' + esc(p.name) + '</span>' +
          '<span class="gcIdxTag">' + badge + '</span></td>';
      }
      cols.forEach(c => {
        const v = gcVal(p.name, i, c);
        body += '<td' + gcColTint(c) + '><input type="number" min="0" max="999" class="gcCellIn' +
          (v ? ' has-val' : '') + '" data-p="' + esc(p.name) + '" data-i="' + i +
          '" data-k="' + esc(c) + '" value="' + (v || '') + '" placeholder="·"></td>';
      });
      body += '<td class="gcRowSum' + (rowSum ? ' nz' : '') + '">' + (rowSum || 0) + '</td>';
      // 孔位控制：固定的不显示按钮
      if (first) {
        if (rule.fix) {
          body += '<td rowspan="' + p.sockets + '"><div class="gcCtl"><span class="gcFixTag">固定</span></div></td>';
        } else {
          body += '<td rowspan="' + p.sockets + '"><div class="gcCtl">' +
            '<button data-p="' + esc(p.name) + '" data-d="-1"' +
              (p.sockets <= rule.min ? ' disabled' : '') + '>−</button>' +
            '<b>' + p.sockets + '</b>' +
            '<button data-p="' + esc(p.name) + '" data-d="1"' +
              (p.sockets >= rule.max ? ' disabled' : '') + '>＋</button>' +
            '</div></td>';
        }
      }
      body += '</tr>';
    }
    partIdx++;
  });
  $('#gcBody').innerHTML = body;

  // ---------- 表尾 ----------
  let foot = '<tr class="gcSumRow"><td class="gcColPart">综合</td>';
  cols.forEach(c => { foot += '<td class="gcSumCell" data-k="' + esc(c) + '">0</td>'; });
  foot += '<td class="gcColSum" id="gcSumTotal">0</td><td class="gcColCtl"></td></tr>';
  foot += '<tr class="gcDiffRow"><td class="gcColPart">差值</td>';
  cols.forEach(c => { foot += '<td class="gcDiffCell" data-k="' + esc(c) + '"></td>'; });
  foot += '<td class="gcColSum" id="gcDiffTotal">0</td><td class="gcColCtl"></td></tr>';
  $('#gcFoot').innerHTML = foot;

  bindGemCalc();
  renderGcSummary();
}

function bindGemCalc() {
  // 列头：点击选择宝石（含高亮色）
  $$('#gcHead .gcColBtn').forEach(btn => btn.onclick = (ev) => {
    ev.stopPropagation();
    showGcColPicker(ev, btn.dataset.n);
  });

  // 目标输入
  $$('#gcHead .gcTgtIn').forEach(inp => {
    inp.onchange = () => {
      gcCfg.targets[inp.dataset.k] = Math.max(0, parseInt(inp.value || '0', 10) || 0);
      renderGcSummary();
    };
  });

  // 格子输入
  $$('#gcBody input.gcCellIn').forEach(inp => {
    inp.onchange = () => {
      const v = Math.max(0, parseInt(inp.value || '0', 10) || 0);
      gcSetVal(inp.dataset.p, Number(inp.dataset.i), inp.dataset.k, v);
      inp.value = v ? v : '';
      inp.classList.toggle('has-val', !!v);
      const tr = inp.closest('tr');
      const rs = tr.querySelector('.gcRowSum');
      const sum = gcRowSum(inp.dataset.p, Number(inp.dataset.i));
      if (rs) { rs.textContent = sum || 0; rs.classList.toggle('nz', !!sum); }
      renderGcSummary();
    };
    inp.onkeydown = (e) => { if (e.key === 'Enter') { e.preventDefault(); inp.blur(); } };
  });

  // 孔位增减
  $$('#gcBody .gcCtl button[data-p]').forEach(b => b.onclick = () => {
    const p = gcCfg.parts.find(x => x.name === b.dataset.p);
    if (!p) return;
    const rule = gcRule(p.name);
    p.sockets = Math.min(rule.max, Math.max(rule.min, p.sockets + Number(b.dataset.d)));
    gcCfg.slots = gcCfg.slots.filter(s => s.part !== p.name || s.idx < p.sockets);
    renderGemCalc();
  });
}

/** 列头选择器：选颜色 + 从宝石库选词条（按通用/职业分组） */
function showGcColPicker(ev, name) {
  const p = $('#gemPicker');
  const cur = gcColColor(name);
  let html = '<div class="gcpColors">' + GEM_PALETTE.map(c =>
    '<span class="gpick' + (cur === c.hex ? ' on' : '') + '" data-hex="' + c.hex + '"' +
    (c.hex ? ' style="background:' + c.hex + '2e;border-color:' + c.hex + ';color:' + c.hex + '"' : '') +
    '>' + c.name + '</span>').join('') + '</div>';

  // 宝石库（按分类分组）
  if (gemDefs.length) {
    const kw = '';
    const byJob = {};
    gemDefs.forEach(d => {
      const j = d.job || '通用';
      (byJob[j] = byJob[j] || []).push(d.name);
    });
    const order = ['通用'].concat(JOB_ORDER);
    html += '<div class="gcpGems">';
    order.forEach(j => {
      const arr = byJob[j];
      if (!arr || !arr.length) return;
      html += '<div class="gcpJob"><span class="' + (j === '通用' ? 'ctag' : 'jtag') + '">' +
        esc(j) + '</span></div>';
      html += '<div class="gcpChips">' + arr.map(n =>
        '<span class="gchip' + (n === name ? ' on' : '') + '" data-n="' + esc(n) + '"' +
        (gemHi[n] ? ' style="background:' + gemHi[n] + '2e;border-color:' + gemHi[n] +
          ';color:' + gemHi[n] + '"' : '') + '>' + esc(n) + '</span>').join('') + '</div>';
    });
    html += '</div>';
  } else {
    html += '<div class="gcpLoading">正在载入宝石库…</div>';
    if (!gemDefs.length) {
      api('/api/gem/effects').then(d => {
        if (Array.isArray(d)) {
          gemDefs = d.map(x => (typeof x === 'string') ? { name: x, job: '通用' } : x);
          showGcColPicker(ev, name);
        }
      }).catch(() => {});
    }
  }

  // 自定义名称入口
  html += '<div class="gcpCustom">' +
    '<input type="text" id="gcpCustomIn" placeholder="或输入自定义名称" maxlength="12">' +
    '</div>';

  p.innerHTML = html;
  p.classList.add('wide');
  p.style.display = 'block';

  const r = ev.target.getBoundingClientRect();
  p.style.left = Math.min(window.innerWidth - 340, Math.max(8, r.left - 120)) + 'px';
  p.style.top = (r.bottom + 6) + 'px';

  // 颜色
  p.querySelectorAll('.gpick').forEach(g => g.onclick = (e2) => {
    e2.stopPropagation();
    const hex = g.dataset.hex;
    if (hex) gemHi[name] = hex; else delete gemHi[name];
    saveGemHi();
    p.style.display = 'none';
    p.classList.remove('wide');
    renderGemCalc();
  });

  // 自定义名称
  const cIn = p.querySelector('#gcpCustomIn');
  if (cIn) cIn.onkeydown = (e2) => {
    if (e2.key !== 'Enter') return;
    e2.preventDefault();
    const nm = (cIn.value || '').trim();
    if (!nm) return;
    if (nm.length > 12) { toast('名称最长 12 字'); return; }
    applyGcColName(name, nm);
    p.style.display = 'none';
    p.classList.remove('wide');
  };

  // 选宝石名（改名 + 套用它已有的高亮色）
  p.querySelectorAll('.gchip').forEach(chip => chip.onclick = (e2) => {
    e2.stopPropagation();
    applyGcColName(name, chip.dataset.n);
    p.style.display = 'none';
    p.classList.remove('wide');
  });
}

/** 改列名：迁移目标值、已填点数、高亮色 */
function applyGcColName(oldName, nm) {
  nm = (nm || '').trim();
  if (!nm) { toast('名称不能为空'); return false; }
  if (nm.length > 12) { toast('名称最长 12 字'); return false; }
  const i = gcCfg.cols.indexOf(oldName);
  if (i < 0) return false;
  if (nm === oldName) return true;
  if (gcCfg.cols.some((c, j) => j !== i && c === nm)) { toast('该宝石已在其他列'); return false; }

  gcCfg.cols[i] = nm;
  if (gcCfg.targets[oldName] != null) {
    gcCfg.targets[nm] = gcCfg.targets[oldName];
    delete gcCfg.targets[oldName];
  } else if (gcCfg.targets[nm] == null) gcCfg.targets[nm] = 30;
  gcCfg.slots.forEach(s => { if (s.gem === oldName) s.gem = nm; });
  if (gemHi[oldName]) { gemHi[nm] = gemHi[oldName]; delete gemHi[oldName]; saveGemHi(); }
  renderGemCalc();
  return true;
}

function renderGcSummary() {
  gcEnsure();
  const cols = gcCfg.cols;

  $$('#gcFoot .gcSumCell').forEach(td => {
    const v = gcActual(td.dataset.k);
    td.textContent = v ? nf(v) : '0';
    td.style.color = v ? 'var(--gold)' : 'var(--text-3)';
  });
  $$('#gcFoot .gcDiffCell').forEach(td => {
    const tgt = gcCfg.targets[td.dataset.k] || 0;
    const act = gcActual(td.dataset.k);
    const diff = Math.max(0, tgt - act);
    const cls = diff === 0 ? (act > 0 ? 'ok' : 'zero') : 'short';
    const txt = diff === 0 ? (act > 0 ? '达标' : '—') : '差 ' + diff;
    td.innerHTML = '<span class="gcDiffVal ' + cls + '">' + txt + '</span>';
  });

  const totalSockets = gcCfg.parts.reduce((a, p) => a + p.sockets, 0);
  const used = gcCfg.slots.length;
  const totalPts = gcCfg.slots.reduce((a, s) => a + (s.points || 0), 0);
  let needTotal = 0, tgtTotal = 0;
  cols.forEach(k => {
    needTotal += Math.max(0, (gcCfg.targets[k] || 0) - gcActual(k));
    tgtTotal += (gcCfg.targets[k] || 0);
  });

  if ($('#gcSockets')) $('#gcSockets').textContent = nf(totalSockets);
  if ($('#gcUsed')) $('#gcUsed').textContent = nf(used);
  if ($('#gcTotal')) $('#gcTotal').textContent = nf(totalPts);
  if ($('#gcNeed')) $('#gcNeed').textContent = nf(needTotal);
  if ($('#gcTgtSum')) $('#gcTgtSum').textContent = nf(tgtTotal);
  if ($('#gcSumTotal')) $('#gcSumTotal').textContent = nf(totalPts);
  if ($('#gcDiffTotal')) $('#gcDiffTotal').textContent = nf(needTotal);
}

async function saveGemCalc() {
  gcEnsure();
  try {
    const r = await post('/api/gem/calc/save', gcCfg);
    toast(r.message || '已保存');
  } catch(e) { toast('保存失败：' + e.message); }
}

async function resetGemCalc() {
  if (!(await nkConfirm('清空所有已填的宝石点数？（列名与目标值保留）'))) return;
  gcEnsure();
  gcCfg.slots = [];
  renderGemCalc();
  toast('点数已清空');
}

function exportGemCalc() {
  const a = document.createElement('a');
  a.href = '/api/gem/calc/csv';
  a.download = '宝石点数计算.csv';
  a.click();
  toast('已导出 CSV');
}

