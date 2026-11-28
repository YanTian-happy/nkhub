/* ==================== 账号 ==================== */
let accEditMode = false;
let accCache = [];

async function loadAccGroups() {
  try {
    const r = await api('/api/accounts/groups');
    if (Array.isArray(r) && r.length) accGroups = r;
  } catch(e) {}
  const sel = $('#accGroup');
  if (sel) {
    const cur = sel.value;
    sel.innerHTML = '<option value="all">全部分类</option>' +
      accGroups.map(g => '<option value="' + esc(g) + '">' + esc(g) + '</option>').join('');
    if (cur) sel.value = cur;
  }
}

function setAccEditMode(on) {
  accEditMode = on;
  const b = $('#btnAccEdit');
  if (b) { b.textContent = on ? '完成编辑' : '编辑模式'; b.className = 'btn' + (on ? ' primary' : ''); }
  const add = $('#btnAccAdd'), grp = $('#btnAccGrp');
  if (add) add.style.display = on ? '' : 'none';
  if (grp) grp.style.display = on ? '' : 'none';
  $$('.editcol').forEach(x => x.classList.toggle('no-edit', !on));
  const hint = $('#accHint');
  if (hint) hint.textContent = on ? '编辑模式：可添加、修改、删除账号和分组' : '点击「登录账号」或「密码」一键复制';
  loadAccounts();
}

function copyText(text, label) {
  if (!text) { toast('没有可复制的内容'); return; }
  const ok = () => toast('已复制' + (label ? ' ' + label : '') + '：' + text);
  if (navigator.clipboard && navigator.clipboard.writeText) {
    navigator.clipboard.writeText(text).then(ok).catch(() => fallbackCopy(text, ok));
  } else fallbackCopy(text, ok);
}
function fallbackCopy(text, ok) {
  try {
    const ta = document.createElement('textarea');
    ta.value = text; ta.style.position = 'fixed'; ta.style.opacity = '0';
    document.body.appendChild(ta); ta.select();
    document.execCommand('copy');
    document.body.removeChild(ta); ok();
  } catch(e) { toast('复制失败'); }
}

async function loadAccounts() {
  const gEl = $('#accGroup');
  const g = gEl ? gEl.value : 'all';
  const kw = (($('#accQ') || {}).value || '').trim();
  let rows = [];
  try {
    rows = await api('/api/accounts?group=' + encodeURIComponent(g) + '&q=' + encodeURIComponent(kw));
  } catch(e) { rows = []; }
  accCache = Array.isArray(rows) ? rows : [];
  const cnt = {};
  accCache.forEach(r => { cnt[r.group] = (cnt[r.group] || 0) + 1; });
  if ($('#aMain')) $('#aMain').textContent = cnt['主号'] || 0;
  if ($('#aFarm')) $('#aFarm').textContent = cnt['挂机号'] || 0;
  if ($('#aJt')) $('#aJt').textContent = cnt['江团号'] || 0;
  if ($('#aAll')) $('#aAll').textContent = accCache.length;

  const tb = $('#tAcc tbody');
  const cols = accEditMode ? 10 : 9;
  if (!accCache.length) {
    tb.innerHTML = '<tr><td colspan="' + cols + '"><div class="empty"><div class="ic">∅</div>没有匹配的账号</div></td></tr>';
    return;
  }
  tb.innerHTML = accCache.map((r, i) => {
    const tagCls = r.group === '主号' ? 'tag g' : r.group === '挂机号' ? 'tag y' : 'tag';
    const accCell = r.account
      ? '<td class="mono copycol" data-copy="acc" data-val="' + esc(r.account) + '" style="cursor:pointer">' + esc(r.account) + '</td>'
      : '<td class="mono">-</td>';
    // v0.10.02：明文密码不再下发到页面，点一下才按需取（/api/accounts/secret）
  const pwdCell = r.hasPwd
      ? '<td class="mono copycol" data-copy="pwd" data-acc="' + esc(r.account) + '" style="cursor:pointer">••••••</td>'
      : '<td class="mono">-</td>';
    const loginOn = typeof pluginOn === 'function' && pluginOn('quicklogin');
    const loginCell = loginOn
      ? '<td class="loginCell"><button class="btn mini primary" data-act="login" style="width:auto">上号</button></td>'
      : '';
    const ops = accEditMode
      ? '<td class="editcol"><button class="btn mini" data-act="edit">编辑</button><button class="btn mini danger" data-act="del">删除</button></td>'
      : '<td class="editcol no-edit"></td>';
    return '<tr data-idx="' + i + '">' +
      '<td><span class="' + tagCls + '">' + esc(r.group) + '</span></td>' +
      '<td>' + esc(r.name) + '</td>' + accCell + pwdCell +
      '<td class="mono">' + (r.secondPwd ? '••••' : '-') + '</td>' +
      '<td>' + esc(r.job) + '</td>' +
      '<td>' + esc(r.mount) + '</td>' +
      '<td>' + esc(r.farmSpot) + '</td>' +
      '<td class="mono">' + esc(r.note) + '</td>' + loginCell + ops + '</tr>';
  }).join('');

  tb.querySelectorAll('button[data-act=login]').forEach(b => b.onclick = async (ev) => {
    ev.stopPropagation();
    const acc = accCache[Number(b.closest('tr').dataset.idx)];
    b.disabled = true;
    try {
      // v4.57：上号一律走“窗口消息全自动”流程（原来的“自动上号”勾选框已删）
      const auto = true;
      // v0.10.02：密码不在页面里，上号时按需取
      let pwd = acc.password || '';
      if (!pwd || pwd.indexOf('••') >= 0) {
        try {
          const sec = await api('/api/accounts/secret?account=' + encodeURIComponent(acc.account || ''));
          if (sec && sec.ok) pwd = sec.password || '';
        } catch(e) {}
      }
      const r = await post('/api/login/prep', { account: acc.account, password: pwd, name: acc.name, auto });
      toast(r.message || '已就绪');
      if (!r.ok) b.textContent = '失败';
    } catch(e) { toast('上号失败：' + e.message); }
    setTimeout(() => { b.disabled = false; }, 800);
  });
  tb.querySelectorAll('td[data-copy]').forEach(td => td.onclick = async (ev) => {
    ev.stopPropagation();
    let val = td.dataset.val || '';
    if (td.dataset.copy === 'pwd') {
      // v0.10.02：按需取明文
      try {
        const r = await api('/api/accounts/secret?account=' + encodeURIComponent(td.dataset.acc || ''));
        if (!r || !r.ok) { toast((r && r.message) || '取密码失败'); return; }
        val = r.password || '';
      } catch(e) { toast('取密码失败：' + e.message); return; }
      if (!val) { toast('这个账号没有密码'); return; }
    }
    copyText(val, td.dataset.copy === 'acc' ? '登录账号' : '密码');
    td.classList.add('copied');
    setTimeout(() => td.classList.remove('copied'), 420);
  });
  tb.querySelectorAll('tr[data-idx]').forEach(tr => {
    const acc = accCache[Number(tr.dataset.idx)];
    const be = tr.querySelector('[data-act=edit]'), bd = tr.querySelector('[data-act=del]');
    if (be) be.onclick = () => openAccEditor(acc);
    if (bd) bd.onclick = async () => {
      if (!(await nkConfirm('删除账号「' + acc.name + '」？'))) return;
      try {
        const r = await post('/api/accounts/delete', { name: acc.name, group: acc.group });
        toast(r.message); loadAccounts();
      } catch(e) { toast('删除失败：' + e.message); }
    };
  });
}

function openAccEditor(acc) {
  const isNew = !acc;
  acc = acc || { group: accGroups[0] || '主号', name:'', account:'', password:'', secondPwd:'', job:'', mount:'', farmSpot:'', note:'' };
  $('#accEditorTitle').textContent = isNew ? '添加账号' : '编辑账号';
  $('#edGroup').innerHTML = accGroups.map(g =>
    '<option value="' + esc(g) + '"' + (g === acc.group ? ' selected' : '') + '>' + esc(g) + '</option>').join('');
  const map = { edName:'name', edAccount:'account', edPassword:'password', edSecond:'secondPwd',
                edJob:'job', edMount:'mount', edFarm:'farmSpot', edNote:'note' };
  Object.keys(map).forEach(id => { const el = $('#' + id); if (el) el.value = acc[map[id]] || ''; });
  const box = $('#accEditor');
  box.dataset.origName = isNew ? '' : acc.name;
  box.dataset.origGroup = isNew ? '' : acc.group;
  box.classList.add('on');
}
function closeAccEditor() { $('#accEditor').classList.remove('on'); }

async function saveAccEditor() {
  const body = {
    group: $('#edGroup').value,
    name: ($('#edName').value || '').trim(),
    account: ($('#edAccount').value || '').trim(),
    password: $('#edPassword').value || '',
    secondPwd: $('#edSecond').value || '',
    job: ($('#edJob').value || '').trim(),
    mount: ($('#edMount').value || '').trim(),
    farmSpot: ($('#edFarm').value || '').trim(),
    note: ($('#edNote').value || '').trim(),
    origName: $('#accEditor').dataset.origName || '',
    origGroup: $('#accEditor').dataset.origGroup || ''
  };
  if (!body.name) { toast('名称不能为空'); return; }
  try {
    const r = await post('/api/accounts/save', body);
    toast(r.message);
    closeAccEditor();
    await loadAccGroups();
    await loadAccounts();
  } catch(e) { toast('保存失败：' + e.message); }
}

function openGroupMgr() {
  const box = $('#grpList');
  const counts = {};
  accCache.forEach(a => { counts[a.group] = (counts[a.group] || 0) + 1; });
  box.innerHTML = accGroups.map(g =>
    '<div class="grow">' +
      '<input type="text" value="' + esc(g) + '" data-orig="' + esc(g) + '" class="grpname">' +
      '<span class="gcnt2">' + (counts[g] || 0) + ' 账号</span>' +
      '<button class="btn mini" data-act="rename">改名</button>' +
      '<button class="btn mini danger" data-act="del">删除</button>' +
    '</div>').join('') || '<div class="hint">还没有分组</div>';
  box.querySelectorAll('.grow').forEach(row => {
    const inp = row.querySelector('.grpname');
    const orig = inp.dataset.orig;
    row.querySelector('[data-act=rename]').onclick = async () => {
      const to = (inp.value || '').trim();
      if (!to || to === orig) { toast('请输入新名称'); return; }
      try {
        const r = await post('/api/accounts/group/rename', { from: orig, to: to });
        toast(r.message);
        await loadAccGroups(); await loadAccounts(); openGroupMgr();
      } catch(e) { toast('失败：' + e.message); }
    };
    row.querySelector('[data-act=del]').onclick = async () => {
      const n = counts[orig] || 0;
      let withAcc = false;
      if (n > 0) {
        const t = await nkAsk({
          title: '删除分组',
          msg: '分组「' + orig + '」有 ' + n + ' 个账号。\n输入 1 = 连账号一起删；2 = 移到未分组；其它 = 取消',
          input: true, value: '2'
        });
        if (t == null) return;
        const v = String(t).trim();
        if (v === '1') withAcc = true;
        else if (v !== '2') return;
      }
      try {
        const r = await post('/api/accounts/group/delete', { group: orig, withAccounts: withAcc });
        toast(r.message);
        await loadAccGroups(); await loadAccounts(); openGroupMgr();
      } catch(e) { toast('失败：' + e.message); }
    };
  });
  $('#grpModal').classList.add('on');
}
function closeGroupMgr() { $('#grpModal').classList.remove('on'); }

async function addGroup() {
  const el = $('#newGroupName');
  const name = ((el && el.value) || '').trim();
  if (!name) { toast('请输入分组名'); return; }
  if (accGroups.indexOf(name) >= 0) { toast('分组已存在'); return; }
  accGroups.push(name);
  await loadAccGroups();
  el.value = '';
  openGroupMgr();
  toast('已添加分组「' + name + '」');
}

