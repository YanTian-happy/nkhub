# 清理 Git 历史中的账号密码（已执行 · 存档说明）

## 结论（2026-11-11 更新）

**这个问题已经处理完毕。** 本次采用「重建仓库」方案，历史全部丢弃：

| 项 | 值 |
|---|---|
| 处置时间 | 2026-11-11 |
| 方案 | B —— 删除 `.git` 重建，旧历史全丢 |
| 重建前 | 182 个提交，含明文账号密码 |
| 重建后 | 全新单提交，零敏感数据 |
| 备份位置 | `F:\DSH工作区\backup\nkhub-git-全量-20261111-194025\` |

**为什么要重建而不是改写历史**：GitHub 账号 `YanTian-happy` 已因该问题被停用（suspended），
Gitee 镜像 `YanT114514/nkhub` 的 README 曾公开暴露明文账号密码。
旧历史已无保留价值，重建最彻底。

## 泄露是怎么发生的

1. 某次提交把真实账号密码写进了 `README.md`（「示例」段落里用了真实值）
2. 后续提交做了脱敏，但 **Git 历史里的旧提交仍可还原**
3. 推送到 Gitee 镜像后，任何人可读

**教训**：示例数据永远不要用真实值。「脱敏」只改当前文件，不改历史。

## 如果将来又要清理历史

正确做法是 `git filter-repo`（不是简单的 `git rm`）：

```bash
pip install git-filter-repo
git bundle create ../backup.bundle --all      # 先备份
git filter-repo --replace-text redact.txt --force
git remote add origin <新地址>
git push --force --all
```

`redact.txt` 每行一条：`明文==>***REDACTED***`

**注意**：
- `filter-repo` 会删掉 remote 配置，必须重新 add
- 强推后所有 commit hash 变化，别人已有的 clone 不会自动更新
- 只替换**账号和密码**，不要替换角色名（如「院长呀」）——那会把大量正常文档也改掉

## 当前防护措施（v0.13.0）

| 措施 | 说明 |
|---|---|
| `.gitignore` 加固 | `data/`、`accounts.json`、`users/`、`*.log`、`dist/`、`build/nkhub.exe` 全部排除 |
| 密码加密 | 磁盘上的密码为 DPAPI 密文（`dpapi:`），绑定当前 Windows 账户 |
| 明文副本清除 | 仓库内不再有任何明文账号文件 |
| 发布前扫描 | 提交前扫描待入库文件，命中真实凭据即中止 |
