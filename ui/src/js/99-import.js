/* ==================== 导入 Excel ==================== */
let impParsed = null;     // 解析出的账号数组
let impMode = 'append';   // append | replace

function bindImport() {
  const fileInput = document.createElement('input');
  fileInput.type = 'file';
  fileInput.accept = '.xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet';
  fileInput.style.display = 'none';
  document.body.appendChild(fileInput);

  const m = $('#impModal');
  $('#impClose').onclick = closeImport;
  $('#impCancel').onclick = closeImport;
  if (m) m.onclick = (e) => { if (e.target === m) closeImport(); };

  $('#btnAccImport').onclick = () => { fileInput.value = ''; fileInput.click(); };

  fileInput.onchange = async () => {
    const f = fileInput.files && fileInput.files[0];
    if (!f) return;
    if (!/\.xlsx$/i.test(f.name)) { toast('请选择 .xlsx 文件（.xls 不支持）'); return; }
    if (f.size > 20 * 1024 * 1024) { toast('文件太大（上限 20 MB）'); return; }
    await previewImport(f);
  };

  // 导入方式切换
  const seg = $('#impModeSeg');
  if (seg) {
    $$('#impModeSeg button').forEach(b => {
      b.onclick = () => {
        $$('#impModeSeg button').forEach(x => x.classList.remove('on'));
        b.classList.add('on');
        impMode = b.dataset.v;
        const w = $('#impWarn');
        if (w) {
          w.innerHTML = impMode === 'replace'
            ? '<b>替换模式</b>：会先清空当前账号列表，再写入文件里的账号。请确认已经导出过备份。'
            : '追加模式会按「分类 + 登录账号」判重，已存在的会跳过。';
        }
      };
    });
  }

  $('#impOk').onclick = commitImport;
}

function closeImport() {
  const m = $('#impModal');
  if (m) m.classList.remove('on');
  impParsed = null;
}

async function previewImport(file) {
  const m = $('#impModal');
  if (!m) return;
  impParsed = null;
  $('#impSub').textContent = '解析中…';
  $('#impFile').innerHTML = '<span class="ic">📄</span><span class="nm">' + esc(file.name) + '</span>' +
    '<span class="sz">' + (file.size / 1024).toFixed(1) + ' KB</span>';
  $('#impStats').innerHTML = '';
  $('#impGroups').innerHTML = '';
  $('#impWarn').textContent = '';
  $('#impOk').disabled = true;
  m.classList.add('on');

  try {
    const b64 = await fileToBase64(file);
    const r = await post('/api/accounts/import.preview', { data: b64 });
    if (!r.ok) {
      $('#impSub').textContent = '解析失败';
      $('#impStats').innerHTML = '<div class="impErr" style="grid-column:1/-1">' +
        esc(r.message || '未知错误') + '</div>';
      return;
    }
    impParsed = r.accounts || [];
    $('#impSub').textContent = r.message || '';

    $('#impStats').innerHTML =
      '<div class="impStat"><b>' + (r.count || 0) + '</b><span>解析出账号</span></div>' +
      '<div class="impStat"><b>' + (r.groups ? r.groups.length : 0) + '</b><span>分类数</span></div>' +
      '<div class="impStat"><b>' + (r.rows || 0) + '</b><span>表格行数</span></div>';

    $('#impGroups').innerHTML = (r.groups || []).map(g =>
      '<div class="impG">' + esc(g.name) + ' <b>' + g.count + '</b></div>').join('');

    if (!impParsed.length) {
      $('#impStats').innerHTML = '<div class="impErr" style="grid-column:1/-1">没有解析出任何账号，请检查表格里是否有「账号名称」「登录账号」等列名</div>';
      return;
    }
    $('#impOk').disabled = false;
  } catch(e) {
    $('#impSub').textContent = '请求失败';
    $('#impStats').innerHTML = '<div class="impErr" style="grid-column:1/-1">' + esc(e.message) + '</div>';
  }
}

function fileToBase64(file) {
  return new Promise((resolve, reject) => {
    const fr = new FileReader();
    fr.onload = () => resolve(String(fr.result || ''));
    fr.onerror = () => reject(new Error('读取文件失败'));
    fr.readAsDataURL(file);
  });
}

async function commitImport() {
  if (!impParsed || !impParsed.length) { toast('没有可导入的账号'); return; }
  if (impMode === 'replace') {
    if (!(await nkConfirm('替换模式会清空当前全部账号，确定继续？\n（建议先用「导出 Excel」备份）'))) return;
  }
  const btn = $('#impOk');
  btn.disabled = true;
  btn.textContent = '导入中…';
  try {
    const r = await post('/api/accounts/import.commit', { mode: impMode, accounts: impParsed });
    toast(r.message || '导入完成');
    closeImport();
    await loadAccGroups();
    await loadAccounts();
    await loadOverview();
  } catch(e) {
    toast('导入失败：' + e.message);
  } finally {
    btn.disabled = false;
    btn.textContent = '确认导入';
  }
}


