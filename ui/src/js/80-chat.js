/* ==================== 聊天刷新频率（滑块 = 开关 + 频率） ==================== */
/* v3.48：按「累计 N 条」刷新（关 / 20条 / 10条 / 5条 / 1条），默认 1 条 */
const CHAT_STEPS = [
  { label: '关',   need: 0  },
  { label: '20条', need: 20 },
  { label: '10条', need: 10 },
  { label: '5条',  need: 5  },
  { label: '1条',  need: 1  }
];
let chatFreqIdx = 4;
let chatPollTimer = null;
let chatLastRefresh = 0;

function loadFreqSetting() {
  chatFreqIdx = Math.max(0, Math.min(4, Number(getSetting('chatFreq', 4)) || 0));
  paintFreqCard();
}

function paintFreqCard() {
  const st = CHAT_STEPS[chatFreqIdx] || CHAT_STEPS[4];
  const sl = $('#thrPub');
  if (sl) { sl.value = chatFreqIdx; sl.classList.toggle('off', chatFreqIdx === 0); }
  const now = $('#freqNow');
  if (now) { now.textContent = st.label; now.classList.toggle('off', chatFreqIdx === 0); }
  $$('#freqTicks span').forEach(sp => sp.classList.toggle('on', Number(sp.dataset.v) === chatFreqIdx));
  const sub = $('#freqSub');
  if (sub) {
    sub.textContent = chatFreqIdx === 0
      ? '已关闭自动刷新，只能手动点「刷新」'
      : ('每累计 ' + st.need + ' 条新消息刷新一次');
  }
}

function applyChatGate() {
  if (chatPollTimer) { clearTimeout(chatPollTimer); chatPollTimer = null; }
  if (!CHAT_STEPS[chatFreqIdx] || CHAT_STEPS[chatFreqIdx].need === 0) return;
  chatPollLoop();
}

async function chatPollLoop() {
  const st = CHAT_STEPS[chatFreqIdx];
  if (!st || st.need === 0) return;
  try {
    const r = await api('/api/chat/poll?after=' + (chatLastRefresh || 0) + '&need=' + st.need + '&timeout=20');
    if (r && r.ok && r.changed) {
      chatLastRefresh = r.latest || chatLastRefresh;
      if (current === 'chat' && !document.hidden) await loadChat();
    }
  } catch(e) { }
  if (!CHAT_STEPS[chatFreqIdx] || CHAT_STEPS[chatFreqIdx].need === 0) return;
  chatPollTimer = setTimeout(chatPollLoop, 400);
}

function bindFreqCard() {
  const sl = $('#thrPub');
  if (!sl) return;
  sl.oninput = () => {
    chatFreqIdx = Number(sl.value);
    setSetting('chatFreq', chatFreqIdx);
    paintFreqCard();
    applyChatGate();
  };
  $$('#freqTicks span').forEach(sp => sp.onclick = () => {
    const v = Number(sp.dataset.v);
    const sl2 = $('#thrPub');
    if (sl2) { sl2.value = v; sl2.oninput(); }
  });
}

/* ==================== 聊天 ==================== */
async function loadChat() {
  const src = ($('#chatSource') || {}).value || 'tail';
  try {
    if (src === 'live') return await loadChatLive();
    if (src === 'log') return await loadChatLog();
    return await loadChatTail();
  } catch(e) { toast('读取失败：' + e.message); }
}

function chatQuery() {
  const kw = (($('#chatQ') || {}).value || '').trim();
  const ch = ($('#chatChannel') || {}).value || 'all';
  const sv = ($('#chatServer') || {}).value || 'all';
  return 'limit=1500&q=' + encodeURIComponent(kw) +
    '&channel=' + encodeURIComponent(ch) +
    '&server=' + encodeURIComponent(sv);
}

async function loadChatTail() {
  let d;
  try { d = await api('/api/chat/tail?' + chatQuery()); } catch(e) { d = null; }
  renderChat(d && d.total ? d.total : { total:0, filtered:0, uniq:0, servers:0, rows:[] },
             d ? d.message : '日志跟踪失败');
}

async function loadChatLog() {
  let d;
  try { d = await api('/api/chat?' + chatQuery()); } catch(e) { d = null; }
  renderChat(d || { total:0, filtered:0, uniq:0, servers:0, rows:[] }, d ? '日志文件' : '读取失败');
}

async function loadChatLive() {
  const kw = (($('#chatQ') || {}).value || '').trim();
  const ch = ($('#chatChannel') || {}).value || 'all';
  const sv = ($('#chatServer') || {}).value || 'all';
  let d;
  try { d = await api('/api/chat/live?limit=1500&q=' + encodeURIComponent(kw) +
                       '&channel=' + encodeURIComponent(ch) + '&server=' + encodeURIComponent(sv)); } catch(e) { d = null; }
  renderChat(d || { total:0, filtered:0, uniq:0, servers:0, rows:[] }, d ? '应用内采集' : '读取失败');
}

/** 频道配色 */
function chatChTag(ch) {
  const map = {
    '公屏': 'tag g',
    '附近': 'tag blue',
    '私聊': 'tag purple',
    '队伍': 'tag blue',
    '公会': 'tag purple',
    '系统': 'tag gray'
  };
  return map[ch] || 'tag gray';
}

/** 频道正文配色：公屏用游戏里的世界绿，附近用世界蓝，其余按频道区分 */
function chatChCls(ch) {
  const map = {
    '公屏': 'ch-pub',
    '附近': 'ch-near',
    '私聊': 'ch-priv',
    '队伍': 'ch-team',
    '公会': 'ch-guild',
    '系统': 'ch-sys'
  };
  return map[ch] || 'ch-sys';
}

/** 会员标记：游戏里会员名字是金色。报文里没有 VIP 字段，
 *  这里只认名字自带的标记（★☆❖♛👑 / “会员” / _VIP），不做模糊匹配，避免误伤。 */
const CHAT_VIP_RE = /^[★☆❖♛👑]|会员|[_\-]?VIP/i;
function isChatMember(r) {
  return !!r && CHAT_VIP_RE.test(String(r.nick || ''));
}

/** v3.85：聊天提示条已移除，保留空函数避免调用点报错 */
function refreshChatTip() { }

function renderChat(d, sub) {
  $('#cTotalMsg').textContent = nf(d.total);
  $('#cFiltered').textContent = nf(d.filtered);
  $('#cUniq').textContent = nf(d.uniq);
  $('#chatSub').textContent = sub || '';

  // 服务器下拉：按出现次数排序
  const sel = $('#chatServer');
  if (sel) {
    const cur = sel.value || 'all';
    const servers = d.serverList || [];
    sel.innerHTML = '<option value="all">全部服务器</option>' +
      servers.map(s => '<option value="' + esc(s.name) + '">' + esc(s.name) +
        '（' + s.count + '）</option>').join('');
    if (cur && (cur === 'all' || servers.some(s => s.name === cur))) sel.value = cur;
  }

  const tb = $('#tChat tbody');
  let rows = d.rows || [];
  // v4.14：按屏蔽词过滤
  const before = rows.length;
  if (blockWords.length) rows = rows.filter(r => !isBlocked(r));
  if (rows.length !== before) {
    const sub = $('#chatSub');
    if (sub && sub.textContent) sub.textContent += ' · 屏蔽 ' + (before - rows.length) + ' 条';
  }
  if (!rows.length) {
    tb.innerHTML = '<tr><td colspan="6"><div class="empty"><div class="ic">◌</div>没有消息</div></td></tr>';
    return;
  }
  tb.innerHTML = rows.map(r => {
    const tagCls = chatChTag(r.ch);
    const txtCls = chatChCls(r.ch);
    const nameCls = 'chatName' + (isChatMember(r) ? ' vip' : '');
    return '<tr><td class="mono">' + esc(r.t) + '</td>' +
      '<td><span class="' + tagCls + '">' + esc(r.ch) + '</span></td>' +
      '<td class="' + nameCls + '">' + esc(r.nick || '-') + '</td>' +
      '<td class="mono">' + esc(r.uid || '-') + '</td>' +
      '<td>' + (r.server ? esc(r.server) : '<span style="color:var(--text-3)">未知</span>') + '</td>' +
      '<td class="chatTxt ' + txtCls + '">' + esc(r.content) + '</td></tr>';
  }).join('');
}

/* ==================== 采集 ==================== */
let capState = { running:false, chatOn:false, chestOn:false };

/* ==================== v0.27：聊天雷达 ==================== */
let radarRules = [];
let radarTopic = '';
let radarLastSeq = 0;
let radarRecent = [];

const RADAR_KIND_LABEL = { kw:'词', re:'正则', player:'玩家' };

async function loadRadar() {
  try {
    const d = await api('/api/chat/radar?after=0');
    radarRules = (d && Array.isArray(d.rules)) ? d.rules : [];
    radarTopic = (d && d.topic) || '';
    radarLastSeq = Number(d && d.seq) || 0;
    radarRecent = (d && Array.isArray(d.hits)) ? d.hits.slice(-6).reverse() : [];
  } catch(e) { radarRules = []; }
  const tp = $('#radarTopic');
  if (tp) tp.value = radarTopic;
  renderRadar();
  renderRadarHits();
}

function radarBtn(id, act, txt, on) {
  return '<span data-rk="' + act + '" data-id="' + esc(id) + '" style="cursor:pointer;padding:0 3px;opacity:' +
    (on ? 1 : .3) + '" title="' + (act === 'sound' ? '提示音' : act === 'voice' ? '语音播报' : '推送到手机') + '">' + txt + '</span>';
}

function renderRadar() {
  const sub = $('#radarSub');
  if (sub) sub.textContent = radarRules.length + ' 条规则';
  const box = $('#radarList');
  if (!box) return;
  if (!radarRules.length) {
    box.innerHTML = '<span class="hint" style="font-size:11px">还没有规则，加一个词试试（比如「唤潮奶3」）</span>';
    return;
  }
  box.innerHTML = radarRules.map(r => {
    const on = r.enabled !== false;
    return '<div style="display:flex;align-items:center;gap:6px;font-size:11px;opacity:' + (on ? 1 : .45) + '">' +
      '<span class="tag" data-rk="toggle" data-id="' + esc(r.id) + '" style="cursor:pointer" title="点击启用/停用">' +
        esc(RADAR_KIND_LABEL[r.kind] || '词') + '·' + esc(r.pattern) + '</span>' +
      '<span style="margin-left:auto;display:flex;gap:2px">' +
        radarBtn(r.id, 'sound', '🔊', r.sound !== false) +
        radarBtn(r.id, 'voice', '🗣', !!r.voice) +
        radarBtn(r.id, 'push', '📲', !!r.push) +
        '<span data-rk="del" data-id="' + esc(r.id) + '" style="cursor:pointer;padding:0 4px;color:var(--text-3)" title="删除">✕</span>' +
      '</span></div>';
  }).join('');
  box.querySelectorAll('[data-rk]').forEach(el => {
    el.onclick = () => {
      const id = el.dataset.id;
      const r = radarRules.find(x => x.id === id);
      if (!r) return;
      const act = el.dataset.rk;
      if (act === 'del') radarRules = radarRules.filter(x => x.id !== id);
      else if (act === 'toggle') r.enabled = r.enabled === false;
      else if (act === 'sound') r.sound = r.sound === false;
      else if (act === 'voice') r.voice = !r.voice;
      else if (act === 'push') r.push = !r.push;
      saveRadar();
    };
  });
}

function renderRadarHits() {
  const box = $('#radarHits');
  if (!box) return;
  if (!radarRecent.length) { box.textContent = '还没有命中'; return; }
  box.innerHTML = radarRecent.map((h, i) =>
    '<div data-hit="' + i + '" title="点击搜索这条" style="cursor:pointer;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">' +
    esc(h.t) + ' ' + esc(h.channel || '') + ' ' + esc(h.nick || '') + '：' + esc(h.content || '') + '</div>').join('');
  box.querySelectorAll('[data-hit]').forEach(el => {
    el.onclick = () => {
      const h = radarRecent[Number(el.dataset.hit)];
      if (!h) return;
      const rule = radarRules.find(r => r.id === h.rule);
      const q = (rule && rule.kind === 'player') ? (h.nick || '') : (h.pattern || '');
      const inp = $('#chatQ');
      if (inp) inp.value = q;
      const ch = $('#chatChannel');
      if (ch) ch.value = 'all';
      loadChat();
    };
  });
}

function saveRadar() {
  renderRadar();
  post('/api/chat/radar/save', { topic: radarTopic, rules: radarRules })
    .then(d => { if (d && d.message) toast(d.message); })
    .catch(e => toast('雷达保存失败：' + e.message));
}

function addRadar() {
  const el = $('#radarInput');
  const kind = ($('#radarKind') || {}).value || 'kw';
  if (!el) return;
  const p = (el.value || '').trim();
  if (!p) return;
  if (radarRules.some(r => r.kind === kind && r.pattern === p)) { el.value = ''; return; }
  radarRules.push({ id: 'r' + Date.now().toString(36), kind: kind, pattern: p, note: '',
                    enabled: true, sound: true, voice: false, push: false, cooldown: 30 });
  el.value = '';
  saveRadar();
}

async function pollRadar() {
  try {
    const d = await api('/api/chat/radar?after=' + (radarLastSeq || 0));
    if (!d || !Array.isArray(d.hits) || !d.hits.length) return;
    d.hits.forEach(h => radarRecent.unshift(h));
    radarRecent = radarRecent.slice(0, 6);
    radarLastSeq = Number(d.seq) || radarLastSeq;
    renderRadarHits();
    const last = d.hits[d.hits.length - 1];
    if (last) toast('雷达命中：' + (last.nick || '') + ' ' + String(last.content || '').slice(0, 20));
  } catch(e) { }
}

function bindRadar() {
  const add = $('#radarAdd');
  if (add) add.onclick = addRadar;
  const inp = $('#radarInput');
  if (inp) inp.onkeydown = e => { if (e.key === 'Enter') addRadar(); };
  const ts = $('#radarTopicSave');
  if (ts) ts.onclick = () => {
    radarTopic = (($('#radarTopic') || {}).value || '').trim();
    saveRadar();
  };
  const tst = $('#radarTest');
  if (tst) tst.onclick = async () => {
    try { const r = await post('/api/chat/radar/test', {}); toast((r && r.message) || '已触发'); }
    catch(e) { toast('测试失败：' + e.message); }
  };
  loadRadar();
}


async function pollCap() {
  try {
    const s = await api('/api/capture/status');
    capState = { running:s.running, chatOn:!!s.chatOn, chestOn:!!s.chestOn };
    refreshChatTip();
  } catch(e) {}
}

