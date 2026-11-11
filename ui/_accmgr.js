/* ---------- 账号管理：编辑模式 / 增删改 / 复制 ---------- */
let accEditMode = false;
let accCache = [];
let accGroups = [];

function accGroupOptions(sel){
  const el = $('#accGroup');
  if (!el) return;
  el.innerHTML = `<option value="all">全部分类</option>` +
    accGroups.map(g => `<option value="${esc(g)}">${esc(g)}</option>`).join('');
  if (sel) el.value = sel;
}

async function loadAccGroups(){
  try { accGroups = await api('/api/accounts/groups'); } catch(e){ accGroups = ['主号','挂机号','江团号']; }
  if (!Array.isArray(accGroups)) accGroups = ['主号','挂机号','江团号'];
}

function setAccEditMode(on){
  accEditMode = on;
  const b = $('#btnAccEdit');
  if (b){
    b.textContent = on ? '完成编辑' : '编辑模式';
    b.className = 'btn ' + (on ? 'primary' : '');
  }
  const add = $('#btnAccAdd'), grp = $('#btnAccGrp');
  if (add) add.style.display = on ? '' : 'none';
  if (grp) grp.style.display = on ? '' : 'none';
  document.querySelectorAll('.editcol').forEach(x => x.style.display = on ? '' : 'none');
  const hint = $('#accModeHint');
  if (hint) hint.textContent = on ? '编辑模式：可添加、修改、删除账号和分组' : '点击「登录账号」或「密码」一键复制';
  loadAccounts();
}

function copyText(text, label){
  if (!text){ toast('没有内容可复制'); return; }
  const done = () => toast('已复制' + (label ? ' ' + label : '') + '：' + text);
  if (navigator.clipboard && navigator.clipboard.writeText){
    navigator.clipboard.writeText(text).then(done).catch(() => fallbackCopy(text, done));
  } else fallbackCopy(text, done);
}
function fallbackCopy(text, done){
  try {
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.select();
    document.execCommand('copy');
    document.body.removeChild(ta);
    done();
  } catch(e){ toast('复制失败，请手动选择'); }
}

/* 账号编辑弹窗 */
function openAccEditor(acc){
  const isNew = !acc;
  acc = acc || { group: accGroups[0] || '主号', name: '', account: '', password: '',
                 secondPwd: '', roleName: '', job: '', level: '', mount: '', farmSpot: '', note: '' };
  $('#accEditorTitle').textContent = isNew ? '添加账号' : '编辑账号';
  const gsel = $('#edGroup');
  gsel.innerHTML = accGroups.map(g =>
    `<option value="${esc(g)}"${g === acc.group ? ' selected' : ''}>${esc(g)}</option>`).join('');
  const f = { edName:'name', edAccount:'account', edPassword:'password', edSecond:'secondPwd',
              edRole:'roleName', edJob:'job', edLevel:'level', edMount:'mount',
              edFarm:'farmSpot', edNote:'note' };
  Object.keys(f).forEach(id => { const el = $('#' + id); if (el) el.value = acc[f[id]] || ''; });
  $('#accEditor').dataset.origName = isNew ? '' : acc.name;
  $('#accEditor').dataset.origGroup = isNew ? '' : acc.group;
  $('#accEditor').classList.add('on');
  setTimeout(() => { try { $('#edName').focus(); } catch(e){} }, 80);
}
function closeAccEditor(){ $('#accEditor').classList.remove('on'); }

async function saveAccEditor(){
  const body = {
    group: $('#edGroup').value,
    name: $('#edName').value.trim(),
    account: $('#edAccount').value.trim(),
    password: $('#edPassword').value,
    secondPwd: $('#edSecond').value,
    roleName: $('#edRole').value.trim(),
    job: $('#edJob').value.trim(),
    level: $('#edLevel').value.trim(),
    mount: $('#edMount').value.trim(),
    farmSpot: $('#edFarm').value.trim(),
    note: $('#edNote').value.trim(),
    origName: $('#accEditor').dataset.origName || '',
    origGroup: $('#accEditor').dataset.origGroup || ''
  };
  if (!body.name){ toast('名称不能为空'); return; }
  try {
    const r = await api('/api/accounts/save', {
      method:'POST', headers:{'Content-Type':'application/json'}, body: JSON.stringify(body)
    });
    toast(r.message);
    closeAccEditor();
    await loadAccGroups();
    await loadAccounts();
  } catch(e){ toast('保存失败：' + e.message); }
}

/* 分组管理弹窗 */
function openGroupMgr(){
  const box = $('#grpList');
  const counts = {};
  accCache.forEach(a => { counts[a.group] = (counts[a.group] || 0) + 1; });
  box.innerHTML = accGroups.map(g => `
    <div class="grow">
      <input type="text" value="${esc(g)}" data-orig="${esc(g)}" class="grpname">
      <span class="gcnt2">${counts[g] || 0} 个账号</span>
      <button class="btn mini" data-act="rename">改名</button>
      <button class="btn mini danger" data-act="del">删除</button>
    </div>`).join('') || '<div style="color:var(--text-3);padding:8px">还没有分组</div>';
  box.querySelectorAll('.grow').forEach(row => {
    const inp = row.querySelector('.grpname');
    const orig = inp.dataset.orig;
    row.querySelector('[data-act=rename]').onclick = async () => {
      const to = inp.value.trim();
      if (!to || to === orig){ toast('请输入新名称'); return; }
      try {
        const r = await api('/api/accounts/group/rename', {
          method:'POST', headers:{'Content-Type':'application/json'},
          body: JSON.stringify({ from: orig, to })
        });
        toast(r.message);
        await loadAccGroups(); await loadAccounts(); openGroupMgr();
      } catch(e){ toast('失败：' + e.message); }
    };
    row.querySelector('[data-act=del]').onclick = async () => {
      const has = (counts[orig] || 0) > 0;
      let withAcc = false;
      if (has){
        const t = prompt(`分组「${orig}」下有 ${counts[orig]} 个账号。\n输入 1 = 连同账号一起删除\n输入 2 = 账号移到「未分组」\n其它 = 取消`, '2');
        if (t === '1') withAcc = true;
        else if (t !== '2') return;
      }
      try {
        const r = await api('/api/accounts/group/delete', {
          method:'POST', headers:{'Content-Type':'application/json'},
          body: JSON.stringify({ group: orig, withAccounts: withAcc })
        });
        toast(r.message);
        await loadAccGroups(); await loadAccounts(); openGroupMgr();
      } catch(e){ toast('失败：' + e.message); }
    };
  });
  $('#grpModal').classList.add('on');
}
function closeGroupMgr(){ $('#grpModal').classList.remove('on'); }

/* 新增分组 */
async function addGroup(){
  const name = ($('#newGroupName').value || '').trim();
  if (!name){ toast('请输入分组名'); return; }
  if (accGroups.includes(name)){ toast('分组已存在'); return; }
  // 后端没有空分组的存储，用重命名技巧：从临时空组改名不行，改为直接记到 localStorage + 提示
  accGroups.push(name);
  try { localStorage.setItem('nk_acc_groups', JSON.stringify(accGroups)); } catch(e){}
  $('#newGroupName').value = '';
  accGroupOptions();
  openGroupMgr();
  toast('已添加分组「' + name + '」（添加账号时可选）');
}

function restoreExtraGroups(){
  try {
    const s = JSON.parse(localStorage.getItem('nk_acc_groups') || '[]');
    if (Array.isArray(s)) s.forEach(g => { if (!accGroups.includes(g)) accGroups.push(g); });
  } catch(e){}
}
