#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
NkHub 凭据闸门 —— 拒绝任何真实账号/密码进入本仓库。

用法:
    python tools/guard-credentials.py              # 扫描 git 已跟踪文件
    python tools/guard-credentials.py --staged     # 只扫暂存区（pre-commit 用）
    python tools/guard-credentials.py --worktree   # 扫工作区全部待入库文件（build 门禁用）
    python tools/guard-credentials.py --selftest   # 自检：用样本验证规则有效

退出码: 0=干净  1=发现泄露  2=自身异常

设计原则:
    - 宁可误报，不可漏报；但误报太多会让人直接绕过闸门，所以规则要克制而精确
    - 只打印位置和脱敏片段，绝不打印完整明文（避免扫描器成为新的泄露源）
    - 已知泄露串永远硬拦（防止有人从旧备份/聊天记录贴回来）
"""

import io
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

ALLOWLIST = {"tools/guard-credentials.py"}

SKIP_DIRS = (
    ".git/",
    "build/_apk/",      # Android SDK 资源
    "build/dump/",
)

SKIP_EXT = {
    ".png", ".jpg", ".jpeg", ".gif", ".ico", ".webp", ".bmp",
    ".exe", ".dll", ".apk", ".zip", ".7z", ".rar", ".gz",
    ".mp3", ".wav", ".mp4", ".ttf", ".woff", ".woff2", ".eot",
    ".pdf", ".docx", ".xlsx", ".db", ".mo", ".pak",
}

MAX_BYTES = 8 * 1024 * 1024

# ---------------------------------------------------------------- 规则

# 规则 A：已知历史泄露串。硬拦，永远生效。
KNOWN_LEAKED = [
    "2790702254mc",
    "3118631824",
    "江团001",
    "yantian_dean",
    "yuanzhang1",
    "m5DkB8AA",
    "qaz0.123",
    "3638837981",
    "vid_013759",
    "6231010",
    "Aa123456",
]

# 算法/编码/格式名，不是密码
RE_NOT_SECRET_WORD = re.compile(
    r"""^(?:AES|SHA|MD5|RSA|PBKDF2|base64|Base64|utf-?8|UTF-?8|"""
    r"""enc|dpapi|REDACTED|None|null|undefined)""",
    re.IGNORECASE,
)

# 规则 B：JSON/JS/配置里「密码键 = 真实字面量」
#   只认带引号的非空字面量，且排除函数调用、变量引用、掩码、密文
RE_PWD_LITERAL = re.compile(
    r"""(?:password|passwd|pwd|secondPwd|second_pwd|登录密码|二级密码)"""
    r"""["']?\s*[:=]\s*"""
    r"""(?P<q>["'])(?P<val>(?:\\.|(?!\1).)*)\1""",
    re.IGNORECASE,
)

# 字面量里出现这些 → 不是密码
# 用列表 + fullmatch 判定，避免 ^$ / \s* 在任意位置匹配空串的坑。
NOT_PASSWORD_PATTERNS = [
    re.compile(r"\s*", re.IGNORECASE),                          # 空串
    re.compile(r"[•*·×x\s]+", re.IGNORECASE),                   # 掩码
    re.compile(r"\*+REDACTED\*+", re.IGNORECASE),               # 脱敏标记
    re.compile(r"(?:enc:|dpapi:)[\w+/=]*", re.IGNORECASE),      # 密文
    re.compile(r"(?:true|false|null|undefined|None|0)", re.I),  # 布尔/空
    re.compile(r"\{.*\}|\[.*\]", re.IGNORECASE),                # 结构体
    re.compile(r"<[^>]*>", re.IGNORECASE),                      # HTML/泛型
]
NOT_PASSWORD_CONTAINS = [
    re.compile(r"\.value\b"),                                   # DOM 取值
    re.compile(r"getElementById"),
    re.compile(r"^\$\("),                                       # JS/DOM 取值
]


def is_not_password(v):
    """v 是否是占位/引用而非真实密码"""
    s = v.strip()
    for p in NOT_PASSWORD_PATTERNS:
        if p.fullmatch(s):
            return True
    for p in NOT_PASSWORD_CONTAINS:
        if p.search(s):
            return True
    return False


# 「纯变量/属性名」单独判定：仅当没有任何数字或特殊符号时才算引用。
# a.password / password / cfg.pwd  -> 引用（放过）
# P@ssw0rd2024 / abc1213           -> 真实值（拦下）
RE_PURE_IDENT = re.compile(r"^[A-Za-z_$][A-Za-z_$]*(?:\.[A-Za-z_$][A-Za-z_$]*)*$")


def looks_like_real_secret(val):
    """判断一个值是否像真实密码（而非代码引用/占位）"""
    v = val.strip()
    if not v:
        return False
    if is_not_password(v):
        return False
    if RE_NOT_SECRET_WORD.match(v):
        return False
    # 纯标识符（无数字无特殊符号）→ 视为变量引用
    if RE_PURE_IDENT.match(v):
        return False
    return True


# 规则 C：「账号 + 密码」同现（上次泄露的真实形态）
#   例如:
#     院长呀 / 3118631824 / 2790702254mc / yantian1 / 江团001 / abc1213
#     → 返回 33 个账号，含明文密码 2790702254mc
#     X 院长呀 未找到  X 3118631824 未找到
#   判定：同一行里同时出现「9~11 位数字」和「斜杠/竖线分隔的多个 token」
RE_DIGITS_9_11 = re.compile(r"(?<![\d.])(\d{9,11})(?![\d.])")
RE_SEP_TOKENS = re.compile(r"[A-Za-z0-9_\u4e00-\u9fa5]{2,}\s*[/|、]\s*[A-Za-z0-9_\u4e00-\u9fa5]{2,}")

# 规则 D：「明文密码」四个字 + 紧随的 token（文档里描述泄露内容时的高危写法）
RE_PLAINTEXT_PWD = re.compile(
    r"(?:明文密码|密码[:：]|password\s*[:：])\s*[`'\"\s]*([A-Za-z0-9!@#$%^&*._\-]{5,30})"
)

# 规则 E：形如 user:pass —— 必须带明确的账号语义词，否则不判（避免 JSON "k": "v" 误报）
RE_USER_PASS = re.compile(
    r"""(?:user|username|account|login|账号|用户名|登录名)\s*[:：=]\s*"""
    r"""["']?([A-Za-z0-9_.\-]{3,20})["']?\s*[,，/|\s]+"""
    r"""(?:password|passwd|pwd|密码)\s*[:：=]\s*"""
    r"""["']?([A-Za-z0-9!@#$%^&*._\-]{4,30})["']?""",
    re.IGNORECASE,
)

# 规则 E 排除：URL、时间、路径、代码里的 key: value、密文前缀
RE_NOT_CRED_PAIR = re.compile(
    r"""https?://|\d{2}:\d{2}|[A-Za-z]:\\|[\w-]+:\s*(?:true|false|null|\d+|["'{[])|"""
    r"""\b(?:enc|dpapi|base64|sha256|utf-8|utf8|gbk|https?):|"""
    r"""\.(?:exe|json|py|js|cs|md|bat|ps1|txt|png)\b""",
    re.IGNORECASE,
)

# 行内出现这些 → 视为「代码/配置/说明」，不做 C/E 判定
SAFE_LINE = re.compile(
    r"""itemId|item_id|sha256|timestamp|bytes|size=|port|Port\b|"""
    r"""ItemRefresh|MaxJsonLength|AddSeconds|FromSeconds|ToString|"""
    r"""using |import |#include|///|//\s|<!--|\.png|\.exe|"""
    r"""AES-|SHA-|PBKDF2|base64|MD5|RSA|"""
    r"""Q群|QQ群|交流群|群号|开发者|作者|B站|邮箱|"""
    r"""\d+/\d+""",
    re.IGNORECASE,
)


def read_text(path):
    try:
        if os.path.getsize(path) > MAX_BYTES:
            return None
        with io.open(path, "rb") as f:
            raw = f.read()
    except Exception:
        return None
    for enc in ("utf-8-sig", "utf-8", "gb18030"):
        try:
            return raw.decode(enc)
        except Exception:
            continue
    return None


def hint(s):
    s = s.strip()
    return "*" * len(s) if len(s) <= 4 else s[0] + "*" * (len(s) - 2) + s[-1]


def scan_text(text):
    """返回 [(行号, 规则, 说明)]"""
    hits = []
    lines = text.splitlines()

    def lineno(pos):
        return text.count("\n", 0, pos) + 1

    # A. 已知泄露串
    for secret in KNOWN_LEAKED:
        start = 0
        while True:
            idx = text.find(secret, start)
            if idx < 0:
                break
            hits.append((lineno(idx), "known-leak", "命中历史泄露串 %s" % hint(secret)))
            start = idx + len(secret)

    # B. 密码键 = 真实字面量
    for m in RE_PWD_LITERAL.finditer(text):
        val = m.group("val")
        if not looks_like_real_secret(val):
            continue
        hits.append((lineno(m.start()), "password-literal",
                     "密码字段值为字面量 %s（长度 %d）" % (hint(val), len(val))))

    for i, line in enumerate(lines, 1):
        if SAFE_LINE.search(line):
            continue
        stripped = line.strip()

        # C. 长数字 + 分隔 token 同现
        if RE_DIGITS_9_11.search(line) and RE_SEP_TOKENS.search(line):
            hits.append((i, "account-with-fields",
                         "疑似账号与其他字段并列：%s" % stripped[:60]))

        # D. 明文密码 + token
        for m in RE_PLAINTEXT_PWD.finditer(line):
            tok = m.group(1)
            if not looks_like_real_secret(tok):
                continue
            hits.append((i, "plaintext-password-word",
                         "「明文密码」后跟疑似真值 %s" % hint(tok)))

        # E. user:pass 形式
        if not RE_NOT_CRED_PAIR.search(line):
            for m in RE_USER_PASS.finditer(line):
                user, pwd = m.group(1), m.group(2)
                if not looks_like_real_secret(pwd):
                    continue
                # 要求密码含数字或特殊字符（纯字母多为英文句子）
                if not re.search(r"[\d!@#$%^&*._\-]", pwd):
                    continue
                hits.append((i, "user-pass-pair",
                             "疑似 user:pass（%s）" % hint(pwd)))

    return hits


def iter_worktree():
    for dirpath, dirnames, filenames in os.walk(ROOT):
        rel_dir = os.path.relpath(dirpath, ROOT).replace(os.sep, "/")
        if rel_dir == ".":
            rel_dir = ""
        keep = []
        for d in dirnames:
            relp = (rel_dir + "/" + d) if rel_dir else d
            if any((relp + "/").startswith(s) for s in SKIP_DIRS):
                continue
            keep.append(d)
        dirnames[:] = keep
        for fn in filenames:
            rel = (rel_dir + "/" + fn) if rel_dir else fn
            if any(rel.startswith(s) for s in SKIP_DIRS):
                continue
            if os.path.splitext(fn)[1].lower() in SKIP_EXT:
                continue
            yield rel, os.path.join(dirpath, fn)


def git(*a):
    p = subprocess.run(["git"] + list(a), cwd=ROOT,
                       stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    return p.returncode, p.stdout


def git_lines(*a):
    rc, out = git(*a)
    if rc != 0:
        return []
    return [l.decode("utf-8", "replace").strip().replace("\\", "/")
            for l in out.splitlines() if l.strip()]


def git_files(extra):
    return git_lines("ls-files", *extra)


SELFTEST_BAD = [
    ("bad1.md", "院长呀 / 3118631824 / 2790702254mc / yantian1"),
    ("bad2.md", "→ 返回 33 个账号，含明文密码 2790702254mc"),
    ("bad3.json", '{"account":"3118631824","password":"abc1213"}'),
    ("bad4.md", "登录名 yantian_dean 密码 下午三点"),
    ("bad5.txt", "账号: yantian_dean  密码: P@ssw0rd2024"),
]

SELFTEST_GOOD = [
    ("ok1.js", "password: $('#edPassword').value,"),
    ("ok2.js", "acc = { account: '', password: '', secondPwd: '' };"),
    ("ok3.cs", 'var password = string.IsNullOrEmpty(a.password) ? "" : "••••••";'),
    ("ok4.json", '{"password":"dpapi:AQAAANCMnd8BFdERj=="}'),
    ("ok5.md", "密码字段用 DPAPI 加密，格式 dpapi:base64"),
    ("ok6.md", "lastAtMs = (long)(c.lastAt * 1000);"),
    ("ok7.md", "https://example.com:8080/api/overview"),
    ("ok8.cs", "password = a.password, secondPwd = a.secondPwd,"),
    ("ok9.md", "- 磁盘密码：AES-256-CBC，格式 `enc:base64`，密钥内置"),
    ("ok10.md", "| 开发者 | B站 院长不睡觉 / QQ 3334039139（院长想睡觉） |"),
    ("ok11.md", "联系Q群：1073438550（禁言），通讯作者Q2413493480"),
]


def selftest():
    bad_miss, good_fp = 0, 0
    print("=== 应当命中（漏报检测）===")
    for name, text in SELFTEST_BAD:
        h = scan_text(text)
        if h:
            print("  OK   %-10s -> %s" % (name, h[0][1]))
        else:
            print("  MISS %-10s -> 未命中！" % name)
            bad_miss += 1
    print("\n=== 不应命中（误报检测）===")
    for name, text in SELFTEST_GOOD:
        h = scan_text(text)
        if not h:
            print("  OK   %-10s -> 干净" % name)
        else:
            print("  FP   %-10s -> 误报 %s" % (name, h[0][1:]))
            good_fp += 1
    print("\n漏报 %d / 误报 %d" % (bad_miss, good_fp))
    return 0 if (bad_miss == 0 and good_fp == 0) else 1


def main():
    mode, extra = "tracked", []
    a = sys.argv[1:]
    i = 0
    while i < len(a):
        if a[i] == "--staged":
            mode = "staged"
        elif a[i] == "--worktree":
            mode = "worktree"
        elif a[i] == "--selftest":
            return selftest()
        elif a[i] == "--files":
            mode = "files"
            extra = a[i + 1:]
            break
        elif a[i] in ("-h", "--help"):
            print(__doc__)
            return 0
        else:
            print("未知参数: %s" % a[i])
            return 2
        i += 1

    if mode == "worktree":
        targets = list(iter_worktree())
    elif mode == "staged":
        # 2026-11-14 修：原来走的是 `git ls-files --cached --name-only`，
        # 但 ls-files 没有 --name-only 这个选项 → git 报错 → 返回空列表 →
        # 每次都「扫描 0 个文件」假通过，闸门形同虚设。改用 git diff --cached。
        # 同时：git 自己返回非 0 时绝不当成通过（否则闸门坏了也没人知道）。
        rc, out = git("diff", "--cached", "--name-only", "--diff-filter=ACMR")
        if rc != 0:
            print("[凭据闸门] FAIL —— 取暂存区文件列表失败（git 返回 %d），闸门无法运行" % rc)
            return 2
        staged = [l.decode("utf-8", "replace").strip().replace("\\", "/")
                  for l in out.splitlines() if l.strip()]
        targets = [(r, os.path.join(ROOT, r)) for r in staged]
    elif mode == "files":
        targets = [(p.replace("\\", "/"), os.path.join(ROOT, p)) for p in extra]
    else:
        targets = [(r, os.path.join(ROOT, r)) for r in git_files(())]

    found, scanned = [], 0
    for rel, path in targets:
        if rel in ALLOWLIST:
            continue
        if any(rel.startswith(s) for s in SKIP_DIRS):
            continue
        if os.path.splitext(rel)[1].lower() in SKIP_EXT:
            continue
        if not os.path.isfile(path):
            continue
        text = read_text(path)
        if text is None:
            continue
        scanned += 1
        for ln, rule, msg in scan_text(text):
            found.append((rel, ln, rule, msg))

    if not found:
        print("[凭据闸门] PASS —— 扫描 %d 个文件，未发现真实账号/密码" % scanned)
        return 0

    print("")
    print("=" * 66)
    print("[凭据闸门] FAIL —— 发现 %d 处疑似真实账号/密码" % len(found))
    print("=" * 66)
    cur = None
    for rel, ln, rule, msg in found:
        if rel != cur:
            print("\n  %s" % rel)
            cur = rel
        print("    L%-5d [%-20s] %s" % (ln, rule, msg))
    print("")
    print("-" * 66)
    print("硬规则：NkHub 仓库内不允许出现任何真实账号/密码。")
    print("        账号数据只能存放在 %APPDATA%\\NkHub\\data（仓库之外）。")
    print("")
    print("处理：")
    print("  1) 改成明显占位符（your-account / ***REDACTED***）")
    print("  2) 确认没有把 data\\ 下的文件复制进仓库")
    print("  3) 确属误报 → 调整 tools/guard-credentials.py 规则并跑 --selftest")
    print("-" * 66)
    return 1


if __name__ == "__main__":
    sys.exit(main())
