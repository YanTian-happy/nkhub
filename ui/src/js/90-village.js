/* ==================== 玩家村庄查询（v4.25，搬自 naikuai_chat_monitor） ==================== */
let vlZonesReady = false;
// 官方 serverlist 拉不到时的兜底（zone_id 就是 nkg 编号，2026-11-09 核对过）
const VL_FALLBACK_ZONES = [
  ['应许之地', 1], ['拉普达', 3], ['生命之树', 6], ['遗忘之境', 7], ['无尽之海', 8], ['缥缈之峰', 9],
  ['绽放之花', 10], ['铭心之界', 11], ['旷野之原', 12], ['参天之林', 13], ['暗涌之泉', 14], ['轻云之月', 17]
];

function vlFillZones(list, fromServer) {
  const sel = $('#vlZone');
  if (!sel) return;
  const old = sel.value;
  sel.innerHTML = '<option value="">选择区服…</option>' + list.map(([nm, z]) =>
    '<option value="' + z + '">' + esc(nm) + '（nkg' + z + '）</option>').join('');
  if (old) sel.value = old;
  if (!sel.value && list.length) sel.value = String(list[0][1]);   // 默认选第一个，免得空着点查询没反应
  const hint = $('#vlHint');
  if (hint) hint.textContent = fromServer
    ? '区服编号取自官方 serverlist（nkg 对应 zone_id）'
    : '官方区服列表没拉到，已用内置的 12 个正式区服表';
}

async function initVillageTool() {
  if (vlZonesReady) return;
  try {
    const d = await api('/api/servers/status');
    const rows = ((d && d.rows) || []).filter(r => r && Number(r.zoneId) > 0);
    if (rows.length) {
      vlFillZones(rows.map(r => [r.name || '', Number(r.zoneId)]), true);
      vlZonesReady = true;
      return;
    }
  } catch(e) { /* 落到兜底 */ }
  vlFillZones(VL_FALLBACK_ZONES, false);
  vlZonesReady = true;
}

async function villageQuery() {
  const uidEl = $('#vlUid'), zoneEl = $('#vlZone');
  const uid = ((uidEl || {}).value || '').trim();
  const zone = ((zoneEl || {}).value || '').trim();
  const st = $('#vlState');
  const tb = $('#tVillage tbody');
  if (!tb) return;
  if (!/^\d{1,15}$/.test(uid)) {
    if (st) st.textContent = 'UID 只填数字';
    toast('玩家 UID 只接受纯数字');
    return;
  }
  if (!zone) {
    if (st) st.textContent = '请先选区服';
    toast('请先选择区服');
    return;
  }
  if (st) { st.textContent = '查询中…'; st.style.color = ''; }
  tb.innerHTML = '<tr><td colspan="5"><div class="hint" style="padding:10px">查询中…</div></td></tr>';
  let r = null;
  try {
    r = await api('/api/village?uid=' + encodeURIComponent(uid) + '&zone=' + encodeURIComponent(zone));
  } catch(e) {
    r = { ok: false, message: e.message };
  }
  if (!r || !r.ok) {
    const msg = (r && r.message) || '查询失败';
    tb.innerHTML = '<tr><td colspan="5"><div class="hint" style="padding:10px">' + esc(msg) + '</div></td></tr>';
    if (st) { st.textContent = '没查到'; st.style.color = '#e07b7b'; }
    toast('村庄查询失败：' + msg);
    return;
  }
  const rows = Array.isArray(r.rows) ? r.rows : [];
  if (!rows.length) {
    tb.innerHTML = '<tr><td colspan="5"><div class="hint" style="padding:10px">该玩家在这个区服没有村庄贡献记录</div></td></tr>';
    if (st) { st.textContent = '0 条'; st.style.color = ''; }
    return;
  }
  tb.innerHTML = rows.map(x => '<tr>' +
    '<td class="num">' + esc(String(x.rank != null ? x.rank : '-')) + '</td>' +
    '<td>' + esc(x.name || '') + '</td>' +
    '<td class="num">' + esc(String(x.worldid != null ? x.worldid : '-')) + '</td>' +
    '<td class="mono">' + esc(x.position || '') + '</td>' +
    '<td class="num">' + nf(x.contribution || 0) + '</td></tr>').join('');
  if (st) { st.textContent = rows.length + ' 条 · UID ' + uid; st.style.color = ''; }
}

function bindVillageTool() {
  const q = $('#btnVlQuery');
  if (q) q.onclick = villageQuery;
  const inp = $('#vlUid');
  if (inp) inp.onkeydown = (e) => { if (e && e.key === 'Enter') villageQuery(); };
  const back = $('#btnVlBack');
  if (back) back.onclick = () => closeBoxTool();
}


