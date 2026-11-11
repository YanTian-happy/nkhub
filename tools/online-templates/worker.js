/**
 * 奶块中枢 · 反馈接收端（Cloudflare Worker）
 *
 * 部署步骤（免费额度足够）：
 *   1. Cloudflare 控制台 → Workers & Pages → 创建 Worker，把本文件内容粘进去
 *   2. 新建 KV 命名空间，例如 nkhub-feedback，绑定变量名 FB
 *   3. 设置环境变量 ADMIN_TOKEN（随便一串长随机串）
 *   4. 部署后地址形如 https://nkhub-feedback.xxx.workers.dev
 *   5. 程序「设置 → 在线功能 → 反馈接收」填这个地址（不加路径）
 *
 * 查看收到的反馈：浏览器打开 https://<你的地址>/admin?token=<ADMIN_TOKEN>
 *
 * 安全性：
 *   - 只接受程序发来的 { version, client, items[] }
 *   - 不读取、不存储任何账号/箱子/聊天数据（程序也不会发）
 *   - /admin 需要 token，没 token 一律 403
 */

const PREFIX = 'fb:';
const MAX_LIST = 300;

function json(obj, status = 200) {
  return new Response(JSON.stringify(obj), {
    status,
    headers: { 'Content-Type': 'application/json; charset=utf-8' },
  });
}

function esc(s) {
  return String(s == null ? '' : s)
    .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

export default {
  async fetch(req, env) {
    const url = new URL(req.url);

    // ---------- 接收 ----------
    if (req.method === 'POST') {
      let body;
      try {
        body = await req.json();
      } catch (e) {
        return json({ ok: false, error: 'bad json' }, 400);
      }
      const items = Array.isArray(body.items) ? body.items : [];
      if (!items.length) return json({ ok: true, stored: 0 });

      const ts = Date.now();
      let stored = 0;
      for (let i = 0; i < items.length && i < 50; i++) {
        const it = items[i] || {};
        const key = PREFIX + ts + ':' + i + ':' + Math.random().toString(36).slice(2, 8);
        await env.FB.put(key, JSON.stringify({
          time: it.time || new Date(ts).toISOString(),
          kind: it.kind || '',
          text: String(it.text || '').slice(0, 2000),
          contact: String(it.contact || '').slice(0, 200),
          version: it.version || body.version || '',
          client: body.client || '',
          ip: req.headers.get('CF-Connecting-IP') || '',
          gotAt: new Date(ts).toISOString(),
        }));
        stored++;
      }
      return json({ ok: true, stored });
    }

    // ---------- 管理页 ----------
    if (url.pathname === '/admin') {
      if (!env.ADMIN_TOKEN || url.searchParams.get('token') !== env.ADMIN_TOKEN) {
        return new Response('forbidden', { status: 403 });
      }
      const list = await env.FB.list({ prefix: PREFIX, limit: MAX_LIST });
      const keys = list.keys.map((k) => k.name).sort().reverse();
      const rows = [];
      for (const k of keys) {
        const v = await env.FB.get(k);
        let o = {};
        try { o = JSON.parse(v); } catch (e) {}
        rows.push(`<tr>
          <td>${esc(o.gotAt || '')}</td>
          <td>${esc(o.kind)}</td>
          <td class="t">${esc(o.text)}</td>
          <td>${esc(o.contact)}</td>
          <td>${esc(o.version)}</td>
          <td>${esc(o.client)}</td>
        </tr>`);
      }
      const html = `<!doctype html><meta charset="utf-8"><title>奶块中枢 · 反馈</title>
<style>
body{font:13px/1.6 system-ui,"Microsoft YaHei";background:#1b1f27;color:#e8e4da;padding:20px}
h1{font-size:16px;color:#e9c97c}
table{border-collapse:collapse;width:100%}
th,td{border-bottom:1px solid #333a47;padding:7px 8px;vertical-align:top;text-align:left}
th{color:#8a8274;font-weight:600;font-size:12px}
td.t{max-width:520px;white-space:pre-wrap}
</style>
<h1>奶块中枢 · 收到 ${rows.length} 条反馈</h1>
<table><thead><tr><th>收到时间</th><th>类型</th><th>内容</th><th>联系方式</th><th>程序版本</th><th>客户端</th></tr></thead>
<tbody>${rows.join('') || '<tr><td colspan="6">还没有反馈</td></tr>'}</tbody></table>`;
      return new Response(html, { headers: { 'Content-Type': 'text/html; charset=utf-8' } });
    }

    return new Response('nkhub feedback endpoint', { status: 200 });
  },
};
