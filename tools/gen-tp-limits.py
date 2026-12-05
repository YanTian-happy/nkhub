# -*- coding: utf-8 -*-
r"""从《数据摘要》4.0.4.1 副本限制 + 4.0.4.2 副本防御 还原 T 压表。

背景：databrief_tables.json 里这两张表是 4 列、带合并单元格的：
    行 [副本名, 副本名]            → 左列/右列换副本
    行 [首领, 值, 首领, 值]        → 左右各一条
    行 [首领, 值, 副本名]          → 左一条 + 右列换副本
    行 [副本名, 首领, 值]          → 左列换副本 + 右一条
    行 ["", 首领, 值]              → 只有右一条
直接按「行首当副本名」会错位（build\data\dungeon_limits.json 就是这么错的，17/33 条归属错）。
本脚本按单元格位置还原，并用 damage_dungeons.json 的 (副本, 首领) 组合做校验。

用法：Python\python\python.exe tools\gen-tp-limits.py
产出：build\data\damage_tp_limits.json
"""
import io
import json
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DATA = os.path.join(ROOT, "build", "data")

DUNGEONS = ["暮色森林", "米德加德", "炽热大陆", "极寒之境", "遗忘之境",
            "无界之地", "艾芙海姆", "尼伯龙根", "无尽之海", "群星之界"]


def load(name):
    with io.open(os.path.join(DATA, name), encoding="utf-8") as f:
        return json.load(f)


def write(path, txt):
    with io.open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(txt)


def table(root, number):
    for t in root["tables"]:
        if t.get("number") == number:
            return t
    raise SystemExit("找不到表 " + number)


def parse_cells(rows):
    """返回 [(dungeon, boss, value)]，未识别单元格直接报错，不静默丢数据。"""
    out = []
    left, right = "", ""
    for r in rows:
        c = [(x or "").strip() for x in r]
        # 补齐到 4 列便于按位置判断
        while len(c) < 4:
            c.append("")

        if not c[0] and not c[1] and not c[2]:
            raise SystemExit("空行无法解析：" + repr(r))

        # 表头：[左副本, 右副本]
        if c[0] in DUNGEONS and c[1] in DUNGEONS:
            left, right = c[0], c[1]
            continue

        # 左侧换副本、本条落在右列：[副本名, 右首领, 右值]
        if c[0] in DUNGEONS:
            left = c[0]
            if c[1]:
                out.append((right, c[1], c[2]))
            continue

        # 右侧换副本后只剩右一条：["", 首领, 值]
        if not c[0]:
            if c[1]:
                out.append((right, c[1], c[2]))
            continue

        # 左一条；再看右侧是「换副本」还是「另一条」
        if c[1]:
            out.append((left, c[0], c[1]))
        if c[2] in DUNGEONS and not c[3]:
            right = c[2]
        elif c[2] and c[3]:
            out.append((right, c[2], c[3]))
        elif c[2] and not c[3]:
            raise SystemExit("右侧只有首领没有值：" + repr(r))

    return out


def main():
    brief = load("databrief_tables.json")
    lim_rows = parse_cells(table(brief, "4.0.4.1")["data"])
    def_rows = parse_cells(table(brief, "4.0.4.2")["data"])

    limits = {}
    for d, b, v in lim_rows:
        if not d:
            raise SystemExit("副本名缺失：" + b)
        if not v.endswith("T"):
            raise SystemExit("限制值格式异常：" + repr(v))
        limits[(d, b)] = int(v[:-1])
    defs = {}
    for d, b, v in def_rows:
        if not d:
            raise SystemExit("防御档副本名缺失：" + b)
        defs[(d, b)] = v

    if set(limits) != set(defs):
        raise SystemExit("两张表的首领集合不一致：\n限 %s\n防 %s" %
                         (sorted(set(limits) - set(defs)), sorted(set(defs) - set(limits))))

    dun = load("damage_dungeons.json")["dungeons"]
    mob = {}
    for k, v in dun.items():
        for m in v:
            mob[(k, m["name"])] = m

    rows, bad = [], []
    for (d, b) in sorted(limits, key=lambda x: (DUNGEONS.index(x[0]), x[1])):
        if (d, b) not in mob:
            bad.append((d, b))
            m = {}
        else:
            m = mob[(d, b)]
        rows.append({
            "dungeon": d, "boss": b, "limitT": limits[(d, b)], "defTier": defs[(d, b)],
            "tier": m.get("tier", ""), "mobType": m.get("mobType", ""),
        })

    if bad:
        print("[!] damage_dungeons.json 里没有这些 (副本,首领)：" + repr(bad))
        print("    这些行 tier/mobType 留空，运行时会标「未收录」，不会瞎填。")

    lines = ['{"source": "《数据摘要》4.0.4.1 副本限制 + 4.0.4.2 副本防御（合并单元格按位置还原）",',
             ' "count": %d,' % len(rows),
             ' "rows": [']
    body = []
    for r in rows:
        body.append("  " + json.dumps(r, ensure_ascii=False, sort_keys=False))
    lines.append(",\n".join(body))
    lines.append(" ]}")
    txt = "\n".join(lines) + "\n"

    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(DATA, "damage_tp_limits.json")
    try:
        write(out, txt)
    except PermissionError:
        # 受限环境写不进 F:\奶块中枢 时，用参数指定工作区路径，再拷回去（见 HANDOFF 环境坑）
        raise SystemExit("[!] 写不进 %s；请换一个可写目录，例如：\n"
                         "    python tools\\gen-tp-limits.py F:\\DSH工作区\\damage_tp_limits.json" % out)
    print("写出 %s（%d 条）" % (out, len(rows)))
    for r in rows:
        print("  %s|%s|%sT|%s|%s|%s" % (r["dungeon"], r["boss"], r["limitT"],
                                        r["defTier"], r["tier"] or "-", r["mobType"] or "-"))


if __name__ == "__main__":
    main()
