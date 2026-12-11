# 在线功能 · 服务端模板

> **实际用的方案（v3.36 起）**：
> - 更新 / 物品库：GitHub 仓库 <https://github.com/YanTian-happy/nkhub>，更新源 `https://raw.githubusercontent.com/YanTian-happy/nkhub/main/docs`
> - 反馈：**ntfy 主题**（`https://ntfy.sh/<主题>`），不用 Cloudflare
> - 发布：`tools\publish.ps1`（纯 REST，不需要 git/gh）
>
> **为什么放弃 Cloudflare**：这台网络实测 `dash.cloudflare.com` 与 `*.workers.dev` 均 15 s 超时，
> 部署了客户端也连不上。`api.github.com` 0.4 s、`ntfy.sh` 4 s 可用。
> Cloudflare Worker 方案（`worker.js`）保留在这里，换到能访问 CF 的网络时仍可使用。

奶块中枢 v3.35 起支持三件联网的事，**全部可选**：地址留空就完全不联网。

| 功能 | 用到的东西 | 你需要准备 |
|---|---|---|
| 检查更新 / 下载新版本 | 静态文件 `latest.json` + exe | 任意静态托管（GitHub Releases、对象存储、自己的 VPS） |
| 在线补物品库 | 静态文件 `items.json` + `icons/*.png` | 同上 |
| 反馈回传 | 一个能接收 POST 的地址 | Cloudflare Worker（本目录 `worker.js`，免费） |

---

## 一、更新 / 物品库（纯静态）

把这三样传到同一个目录（例如 `https://example.com/nkhub/`）：

```
https://example.com/nkhub/latest.json
https://example.com/nkhub/items.json
https://example.com/nkhub/icons/<图标名>.png
https://example.com/nkhub/nkhub.exe      ← latest.json 里的 url 指向它
```

然后在程序里：**设置 → 在线功能 → 更新源** 填 `https://example.com/nkhub`（不带 `latest.json`）。

### latest.json

```json
{
  "version": "3.36",
  "notes": "1. 新增 N 个物品\n2. 修了某某问题",
  "url": "https://example.com/nkhub/nkhub.exe",
  "sha256": "exe 的 sha256（小写）",
  "size": 6696960,
  "publishedAt": "2026-11-07"
}
```

- `version` 必须能按点分数字比较（`3.35 < 3.36 < 3.100`）
- `sha256` 强烈建议填：程序下载后会校验，不一致直接丢弃
- 程序**不会**静默替换自己：下载到 `%APPDATA%\NkHub\update\`，并生成 `apply-update.bat`，
  由用户手动运行（脚本会杀进程 → 覆盖 → 重启 → 自删）

生成 sha256（PowerShell）：

```powershell
(Get-FileHash .\nkhub.exe -Algorithm SHA256).Hash.ToLower()
```

### items.json

```json
{
  "version": "2026-11-07",
  "items": {
    "12345":  { "name": "新物品名", "icon": "newitem.png" },
    "67890":  { "name": "另一个",   "icon": "other.png" }
  }
}
```

- 合并规则：**覆盖同名 id**，不影响其他既有物品
- 保存到 `%APPDATA%\NkHub\data\items_online.json`，下载后立即生效（重启也保留）
- 图标按需下载到 `%APPDATA%\NkHub\data\icons_online\`，内嵌已有的图标不会重复下载
- 单次最多补 200 个图标，避免同步卡太久

---

## 二、反馈接收

### 方案 A：ntfy（无需注册，当前在用）

把 `feedbackUrl` 设成 `https://ntfy.sh/<主题>`：

- 程序会自动识别 host，把反馈打包成一条推送（POST `https://ntfy.sh`，JSON 里带 `topic`）
- 管理员用浏览器打开 `https://ntfy.sh/<主题>`，或手机装 ntfy App 订阅同名主题
- 想批量导出：`curl "https://ntfy.sh/<主题>/json?poll=1"`（消息约保留 12 小时）
- **主题名等于密码**：知道的人都能读、能发。用随机串，别写进公开文档

### 方案 B：Cloudflare Worker（免费，但当前网络打不开控制台）

1. Cloudflare → Workers & Pages → 新建 Worker，粘贴 `worker.js`
2. 建一个 KV 命名空间，绑定变量名 **FB**
3. 加环境变量 **ADMIN_TOKEN**（一串长随机字符）
4. 部署，得到 `https://xxx.workers.dev`
5. 程序里：**设置 → 在线功能 → 反馈接收** 填这个地址（不带路径）

查看收到什么：浏览器打开

```
https://xxx.workers.dev/admin?token=<ADMIN_TOKEN>
```

收到的结构（只有这些字段，**不含账号/箱子/聊天**）：

```json
{ "version": "3.35", "client": "6d655da3c0b54037",
  "items": [ { "time": "...", "kind": "建议", "text": "...", "contact": "...", "version": "v3.35" } ] }
```

`client` 是程序本地随机生成的 16 位标识，只用于区分是不是同一个人反复提交，不含任何硬件信息。

### 不想用 Worker？

任何能接收 `POST application/json` 并返回 `{"ok":true}` 的地址都行（自己的服务器、云函数、甚至一个转发脚本）。
返回内容里只要出现 `"ok":true` 就算成功。

---

## 三、本地联调

```powershell
python tools\online-templates\serve-mock.py
```

它会在 `127.0.0.1:19001` 起一个假服务端：

- `latest.json` 里版本写的是 **9.99**，所以一定「有更新」
- `items.json` 里带一个假物品 `mock_new_item_001`
- `POST /feedback` 把收到的原文打印出来，并追加到 `_received.jsonl`

然后在程序里填：

- 更新源：`http://127.0.0.1:19001`
- 反馈接收：`http://127.0.0.1:19001/feedback`

> 程序只放行 `https://`，另外**特意放行 `http://127.0.0.1` 和 `localhost`**，专供这种本地联调。
> 联调完记得把两个地址清空，否则「关于」里的检查更新会去打这个端口。

---

## 四、程序端的限制（写在这里免得以后忘了）

- 只允许 `https://`（以及本机 `http://127.0.0.1`），其他 scheme 直接拒绝
- 单个响应体上限：JSON 512 KB、exe 40 MB
- 超时：JSON 8 秒、exe 60 秒
- 下载的 exe 会校验 PE 头和 sha256，校验失败直接丢弃
- 断网 / 源站挂了：所有功能都只是「这次失败」，不影响本地使用；启动时不阻塞
- 账号、箱子、聊天数据**永远不出站**；唯一的上传是用户手写的反馈文本
