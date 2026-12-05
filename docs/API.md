# NkHub 本地 API

> 自动生成，勿手改。来源：`src\60-server.cs`（Map(...) + if (path == ...) / path.StartsWith(...)）。
> 重新生成：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\gen-api-doc.ps1`
> 所有接口只监听 `127.0.0.1`，无鉴权；插件/模块请在本机调用。
> v0.26 起：前端（`ui\src\js`）没有调用、内部也没有调用的接口已删除；新增接口请同时更新前端或插件。

共 **106** 个接口。`*` = 不限制请求方法；结尾 `*` = 前缀直通。

## AI 桥接：状态快照 / 动作白名单 / 执行动作（v0.28.0）

| 方法 | 路径 |
|---|---|
| * | `/api/ai/actions` |
| * | `/api/ai/state` |
| POST | `/api/ai/run` |

## AI 助手：配置 / 对话（用户自带 Key，工具调用只读+开关白名单）

| 方法 | 路径 |
|---|---|
| * | `/api/ai/config` |
| * | `/api/ai/local` |
| POST | `/api/ai/chat` |
| POST | `/api/ai/config` |

## T 压（v0.29.0）

| 方法 | 路径 |
|---|---|
| POST | `/api/damage/tpressure` |

## v0.18.0 收尾：旧 else-if 链里最后 16 条接口搬进路由表

| 方法 | 路径 |
|---|---|
| * | `/api/catalog` |
| * | `/api/events` |
| * | `/api/item/search` |
| * | `/api/overview` |
| * | `/api/rank` |
| * | `/api/village` |
| POST | `/api/diagnose` |
| POST | `/api/items/refresh` |
| POST | `/api/login/prep` |
| POST | `/api/tables/dump` |

## v0.20.1：世界 ID → 显示世界号 对照

| 方法 | 路径 |
|---|---|
| * | `/api/worldmap` |
| POST | `/api/worldmap/set` |

## v0.20：货架（商品 + 售价 + 世界/坐标 + 在售状态 + 属性）

| 方法 | 路径 |
|---|---|
| * | `/api/shelves` |
| POST | `/api/shelves/delete` |

## v0.21.3：背包快照（只读）

| 方法 | 路径 |
|---|---|
| * | `/api/versions` |
| * | `/api/versions/remote` |
| POST | `/api/online/feedback` |
| POST | `/api/versions/backup` |
| POST | `/api/versions/download` |
| POST | `/api/versions/restore` |

## v0.23.00：插件安装 / 界面插件

| 方法 | 路径 |
|---|---|
| GET | `/api/plugins/ui` |
| POST | `/api/modules/install` |
| POST | `/api/plugins/ui/install` |
| POST | `/api/plugins/ui/open` |

## v0.27：快速搜索面板（无边框置顶窗加载这一页，Ctrl+Shift+Space 呼出）

| 方法 | 路径 |
|---|---|
| * | `/palette` |

## v0.27：聊天雷达（规则 + 命中）

| 方法 | 路径 |
|---|---|
| * | `/api/chat/radar` |
| POST | `/api/chat/radar/clear` |
| POST | `/api/chat/radar/save` |
| POST | `/api/chat/radar/test` |

## v0.28：游戏栏小窗（kind=radar/status/chests/shelves/chat/accounts/search）

| 方法 | 路径 |
|---|---|
| * | `/widget` |

## v0.30：轻度联网搜索（只发问题文本；账号/箱子/聊天永不出站）

| 方法 | 路径 |
|---|---|
| * | `/api/ai/rules` |
| POST | `/api/ai/ask` |
| POST | `/api/ai/ocr` |
| POST | `/api/ai/websearch` |

## 宝石：效果词条 / 模拟 / 镶嵌

| 方法 | 路径 |
|---|---|
| * | `/api/gem/calc` |
| * | `/api/gem/calc/csv` |
| * | `/api/gem/effects` |
| * | `/api/gem/inlay` |
| * | `/api/gem/inlay/meta` |
| POST | `/api/gem/calc/save` |
| POST | `/api/gem/inlay/save` |

## 风险层：全秒补丁（v0.21.22，取代原连点）

| 方法 | 路径 |
|---|---|
| * | `/api/digboost/status` |
| POST | `/api/digboost/disable` |
| POST | `/api/digboost/enable` |

## 环境检查

| 方法 | 路径 |
|---|---|
| * | `/api/env/status` |
| POST | `/api/env/repair` |

## 界面背景图

| 方法 | 路径 |
|---|---|
| POST | `/api/bg/save` |

## 静态数据：职业数值 / 魔灵 / 传说装备

| 方法 | 路径 |
|---|---|
| * | `/api/jobbase` |
| * | `/api/legendary` |
| * | `/api/summon` |

## 聊天：消息流 / 载入 / 轮询 / 日志跟踪 / 实时

| 方法 | 路径 |
|---|---|
| * | `/api/chat` |
| * | `/api/chat/live` |
| * | `/api/chat/poll` |
| * | `/api/chat/tail` |

## 聊天：诊断 / 历史 / 原始候选

| 方法 | 路径 |
|---|---|
| * | `/api/chat/diag` |
| * | `/api/chat/history` |

## 屏蔽词 / 快捷短语（都是 DataDir 下的小 JSON）

| 方法 | 路径 |
|---|---|
| GET | `/api/chat/blockwords` |
| GET | `/api/phrases` |
| POST | `/api/chat/blockwords/save` |
| POST | `/api/phrases/save` |

## 全服状态

| 方法 | 路径 |
|---|---|
| * | `/api/servers/status` |

## 伤害 / 破甲计算（数据：damage_*.json，可被 modules\data\ 覆盖）

| 方法 | 路径 |
|---|---|
| * | `/api/damage/meta` |
| POST | `/api/damage/calc` |

## 设置

| 方法 | 路径 |
|---|---|
| GET | `/api/settings` |
| POST | `/api/settings/save` |

## 数值百科（v0.29.0）

| 方法 | 路径 |
|---|---|
| * | `/api/wiki/num` |
| * | `/api/wiki/num/article` |
| * | `/api/wiki/num/chapters` |

## 特殊路由（非 Map 注册）

| 方法 | 路径 |
|---|---|
| * | `/api/m/*` |
| * | `/api/modules` |
| * | `/api/modules/*` |
| * | `/api/plugins/ui/*` |

## 箱子：改名/颜色/容量、清抓包缓存、删除、明细

| 方法 | 路径 |
|---|---|
| * | `/api/chest/items` |
| POST | `/api/chest/delete` |
| POST | `/api/chest/update` |

## 箱子：列表 / 批量删 / 仓库导入

| 方法 | 路径 |
|---|---|
| * | `/api/chests` |
| POST | `/api/chest/delete-batch` |

## 游戏本体附魔表（1113 条，客户端解包）

| 方法 | 路径 |
|---|---|
| * | `/api/enchant/game` |
| * | `/api/enchant/game/index` |

## 在线：更新 / 反馈回传

| 方法 | 路径 |
|---|---|
| * | `/api/online/status` |
| POST | `/api/online/check` |
| POST | `/api/online/download` |
| POST | `/api/update/apply` |

## 账号

| 方法 | 路径 |
|---|---|
| * | `/api/accounts` |
| * | `/api/accounts/export.xlsx` |
| * | `/api/accounts/groups` |
| * | `/api/accounts/secret` |
| POST | `/api/accounts/delete` |
| POST | `/api/accounts/group/delete` |
| POST | `/api/accounts/group/rename` |
| POST | `/api/accounts/import.commit` |
| POST | `/api/accounts/import.preview` |
| POST | `/api/accounts/save` |

## 抓包控制

| 方法 | 路径 |
|---|---|
| * | `/api/capture/status` |

## 装备别名表：我方装备名 → 网站查表装备名（让引擎吃得到）

| 方法 | 路径 |
|---|---|
| * | `/api/damage/alias` |

## 装备详情增强：合成材料 + 可出附魔与概率

| 方法 | 路径 |
|---|---|
| * | `/api/equip/extra` |
| * | `/api/equip/observed` |

## 自研公式引擎（473 条 AST，与网站逐值对拍 115/115）

| 方法 | 路径 |
|---|---|
| POST | `/api/damage/engine` |

## SSE 事件（`GET /api/events`）

| 事件 | 触发 | 载荷 |
|---|---|---|
| `box_sync` | 抓到一个箱子 | `{cx,cy,cz}` |
| `chest_import` | 箱子已并入库 | `{added,updated,items,changed,seen}` |
| `shelf_sync` | 货架落库 | `{}`（前端收到后重拉） |

声明了 `events` 权限的进程插件会收到同样的 `{event,at,data}` POST 到自己的 `/events`。

## 扩展目录

| 类型 | 目录 | 入口 |
|---|---|---|
| 进程模块 | `%APPDATA%\NkHub\modules\<id>\` | `module.json` + `entry` |
| 界面插件 | `%APPDATA%\NkHub\plugins\<id>\` | `plugin.json` + `panel.html` |

