#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""模块独立性守卫（2026-11-27）

防止「加一个功能又影响别的功能」：抓包域按职责拆成 5 个文件后，每个文件只允许
服务自己的路径。谁跨界调用，构建就直接失败。

用法：python tools/module-guard.py --src F:\\奶块中枢\\src
"""
import argparse
import os
import re
import sys

# 文件 -> 禁止出现的标识符（正则片段）
RULES = {
    "51-chest-msg.cs": {
        "禁止旧路径/货架/身份判断": [
            r"LooksLikePlayerPanel", r"LegacyIdentityOk", r"EmitLegacyContainer",
            r"ScanStreamItems", r"FlushStream", r"EmitShelf", r"ShelfRaw",
            r"GiftSkipped", r"PlayerPanelSkipped",
        ],
    },
    "52-chest-legacy.cs": {
        "禁止报文级解析/落库入口": [
            r"ScanContainerMessages", r"ParseContainerMessage", r"EmitChestSnapshot",
            r"ParseSlotRecord\b",
        ],
    },
    "53-shelf.cs": {
        "禁止箱子解析/落库": [
            r"ScanContainerMessages", r"ParseContainerMessage", r"EmitChestSnapshot",
            r"ScanStreamItems", r"EmitContainerCore", r"LegacyIdentityOk",
        ],
    },
    "54-emit.cs": {
        "禁止直接解析报文（只负责落库）": [
            r"ScanContainerMessages", r"ScanStreamItems", r"ParseContainerMessage",
        ],
    },
}

# 这些方法只能定义一次（拆错/漏删会在这里被抓到）
UNIQUE_MEMBERS = [
    "ScanContainerMessages", "ParseContainerMessage", "ParseContainerMessageEx",
    "ParseSlotRecord", "ScanElfInItem", "ScanStreamItems", "FlushStream",
    "ParseOneItem", "EmitChestSnapshot", "EmitLegacyContainer", "EmitContainerCore",
    "EmitShelf", "LegacyIdentityOk",
]


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def strip_comments_and_strings(text):
    """粗粒度去掉注释/字符串，避免规则命中说明文字。"""
    text = re.sub(r"/\*.*?\*/", " ", text, flags=re.S)
    text = re.sub(r"//[^\n]*", " ", text)
    text = re.sub(r'"(?:\\.|[^"\\])*"', '""', text)
    return text


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", required=True)
    args = ap.parse_args()
    src = args.src

    problems = []

    for fname, groups in RULES.items():
        path = os.path.join(src, fname)
        if not os.path.exists(path):
            problems.append(f"[缺失] {fname} 不存在")
            continue
        code = strip_comments_and_strings(read(path))
        for why, pats in groups.items():
            for pat in pats:
                if re.search(pat, code):
                    line = None
                    for i, ln in enumerate(read(path).splitlines(), 1):
                        if re.search(pat, strip_comments_and_strings(ln)):
                            line = i
                            break
                    problems.append(f"[越界] {fname}:{line} 出现 {pat}（{why}）")

    # 唯一性：同名成员在所有 src\\*.cs 里只能定义一次
    cs_files = [f for f in os.listdir(src) if f.endswith(".cs")]
    for member in UNIQUE_MEMBERS:
        defs = []
        pat = re.compile(r"^        static .*\b" + member + r"\s*\(")
        for f in cs_files:
            for i, ln in enumerate(read(os.path.join(src, f)).splitlines(), 1):
                if pat.match(ln):
                    defs.append(f"{f}:{i}")
        if len(defs) > 1:
            problems.append(f"[重复] {member} 定义了 {len(defs)} 次: {', '.join(defs)}")

    if problems:
        print("[module-guard] 失败：")
        for p in problems:
            print("  " + p)
        return 1
    print(f"[module-guard] PASS —— 检查 {len(RULES)} 个模块边界 / {len(UNIQUE_MEMBERS)} 个唯一成员")
    return 0


if __name__ == "__main__":
    sys.exit(main())
