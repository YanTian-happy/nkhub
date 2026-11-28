# NkHub 扩展开发（v0.23.00）

NkHub 现在有两种扩展：

| 类型 | 语言 | 隔离方式 | 适合 |
|---|---|---|---|
| **进程模块** | 任意（exe） | 独立进程 + 反向代理 | 需要读写本机、长跑、复杂逻辑 |
| **界面插件** | HTML / JS | sandbox iframe + 白名单只读 API | 加一个面板、统计卡、小工具 |

两者都可以直接在「插件管理」页点「安装插件包」选 zip 安装，不用重启程序。

---

## 一、进程模块

### 目录与 manifest

```
%APPDATA%\NkHub\modules\<id>\
  module.json
  <entry>.exe          ← 自己监听 --port 传入的端口
  panel.html           ← 可选，设置界面
```

`module.json`：

```json
{
  "id": "demo",
  "name": "示例模块",
  "version": "1.0.0",
  "entry": "demo.exe",
  "panel": "panel.html",
  "health": "/health",
  "autoStart": false,
  "permissions": ["events"]
}
```

- `id`：`^[a-z0-9][a-z0-9._-]{0,40}$`，安装时校验
- `entry`：相对模块目录的 exe；启动时主程序传 `--port <空闲端口>`
- `health`：健康检查路径，默认 `/health`
- `permissions`：目前只有 `events` 生效——声明后，主程序会把界面事件转发到模块的 `POST /events`

### 事件转发

主程序在每次 SSE 广播时，另发一份 JSON 到模块：

```http
POST http://127.0.0.1:<port>/events
Content-Type: application/json

{ "event": "chest_import", "at": "2026-11-26T04:00:00.0000000+08:00", "data": { ... } }
```

`event` 取值：`box_sync` / `chest_import` / `shelf_sync`。

- 队列在后台线程，2 秒超时；连续失败 5 次会自动摘掉 `events` 权限并在插件页显示原因
- 不声明 `events` 的模块收不到任何推送

### 安装 / 卸载

- 安装：插件页「安装插件包」选 zip，包内任意层级有 `module.json` 即可
- 包大小上限 20MB；解包有路径穿越校验
- 卸载会删除整个模块目录（先停进程）

---

## 二、界面插件（JS 沙箱）

### 目录

```
%APPDATA%\NkHub\plugins\<id>\
  plugin.json
  panel.html           ← 必填
  ...css/js/png 均可
```

```json
{
  "id": "hello",
  "name": "你好面板",
  "version": "1.0.0",
  "description": "一个最小示例"
}
```

### 安全模型

- 面板在 `<iframe sandbox="allow-scripts allow-forms allow-popups">` 里运行
- **没有** `allow-same-origin`：拿不到宿主的 DOM、localStorage、cookie
- 不能直接 `fetch('/api/...')`——会被跨域拦住；统一走 postMessage 桥
- 宿主只放行这些只读接口（前缀匹配，可带 query）：
  - `/api/overview`
  - `/api/rank`
  - `/api/chests`
  - `/api/chest/items`
  - `/api/item/search`
  - `/api/shelves`
  - `/api/worldmap`
  - `/api/capture/status`

账号、设置、写入类接口永远不给。

### postMessage 协议

请求（iframe → 宿主）：

```js
parent.postMessage({ __nk: 1, id: 1, type: 'get', url: '/api/rank?limit=50' }, '*');
```

响应（宿主 → iframe）：

```js
{ __nk: 1, id: 1, ok: true, data: [ ... ] }
{ __nk: 1, id: 1, ok: false, error: '接口不在白名单' }
```

`id` 由插件自己生成，用来配对请求与响应。

### 最小 panel.html

```html
<!doctype html>
<meta charset="utf-8">
<style>
  body{font:13px/1.6 "Segoe UI","Microsoft YaHei UI",sans-serif;margin:16px;color:#111}
  .n{font-size:28px;font-weight:700}
</style>
<h2 id="t">读取中…</h2>
<div>箱子 <b class="n" id="chests">-</b> 个 · 物品 <b class="n" id="items">-</b> 条</div>
<script>
  let seq = 0;
  const waiting = {};
  function get(url) {
    return new Promise((resolve, reject) => {
      const id = ++seq;
      waiting[id] = { resolve, reject };
      parent.postMessage({ __nk: 1, id, type: 'get', url }, '*');
    });
  }
  addEventListener('message', e => {
    const d = e.data;
    if (!d || d.__nk !== 1 || !waiting[d.id]) return;
    const w = waiting[d.id]; delete waiting[d.id];
    if (d.ok) w.resolve(d.data); else w.reject(new Error(d.error || '请求失败'));
  });
  get('/api/overview').then(o => {
    document.getElementById('t').textContent = 'NkHub v' + (o.version || '?');
    document.getElementById('chests').textContent = o.chests ?? '-';
    document.getElementById('items').textContent = o.items ?? '-';
  }).catch(err => { document.getElementById('t').textContent = '读取失败：' + err.message; });
</script>
```

示例工程在 `docs/examples/hello-plugin/`，直接压成 zip 就能从插件页安装。

### 界面插件安装

- 插件页「安装插件包」选 zip，包内任意层级有 `plugin.json` + `panel.html`
- 上限 10MB
- 删除：直接删 `%APPDATA%\NkHub\plugins\<id>\`，刷新列表即可

---

## 三、接口清单

122 个本地接口与 SSE 事件见 [`API.md`](API.md)。重新生成：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\gen-api-doc.ps1
```
