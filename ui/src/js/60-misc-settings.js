/* ==================== 杂项设置：自动导入 / 当前区服（v3.40） ==================== */
const SERVERS = ['应许之地','魔女小樱','拉普达','怨灵武士','阿努比斯','生命之树','遗忘之境','无尽之海',
                 '缥缈之峰','绽放之花','铭心之界','旷野之原','参天之林','暗涌之泉','轻云之月','流风之雪'];

async function loadMiscSettings() {
  const ca = $('#setChestAuto'), cha = $('#setChatAuto'), sn = $('#setServerName');
  if (!ca && !cha && !sn) return;
  try {
    const s2 = await api('/api/settings');
    if (ca) ca.checked = !(s2 && s2.autoCaptureChest === false);
    if (cha) cha.checked = !(s2 && s2.autoCaptureChat === false);
    if (sn) sn.value = (s2 && s2.serverName) || '';
  } catch(e) { if (ca) ca.checked = true; if (cha) cha.checked = true; }
  const dl = $('#serverNameList');
  if (dl && !dl.innerHTML) dl.innerHTML = SERVERS.map(x => '<option value="' + x + '">').join('');
}

function bindMiscSettings() {
  loadMiscSettings();
  const ca = $('#setChestAuto');
  if (ca) ca.onchange = async () => {
    try {
      // v0.14.0：箱子页的开关同时管「开机自动抓箱子」和「抓到后自动导入」
      const r = await post('/api/settings/save', { autoCaptureChest: ca.checked, autoImportChest: ca.checked });
      // v0.14.0：服务端会立刻切抓包范围，把结果一起提示（例如没管理员权限抓不了包）
      toast(r.ok ? (ca.checked ? '箱子：已接入抓包' : '箱子：已停止收数据') + (r.capture ? '｜' + r.capture : '') : (r.message || '保存失败'));
      pollCap();
    } catch(e) { toast('保存失败：' + e.message); }
  };
  const cha = $('#setChatAuto');
  if (cha) cha.onchange = async () => {
    try {
      const r = await post('/api/settings/save', { autoCaptureChat: cha.checked });
      toast(r.ok ? (cha.checked ? '聊天：已接入抓包' : '聊天：已停止收数据') + (r.capture ? '｜' + r.capture : '') : (r.message || '保存失败'));
      pollCap();
    } catch(e) { toast('保存失败：' + e.message); }
  };
  const sn = $('#setServerName');
  if (sn) sn.onchange = async () => {
    try {
      const r = await post('/api/settings/save', { serverName: sn.value.trim() });
      toast(r.ok ? '区服已设为：' + (sn.value.trim() || '（空）') : (r.message || '保存失败'));
    } catch(e) { toast('保存失败：' + e.message); }
  };
}

