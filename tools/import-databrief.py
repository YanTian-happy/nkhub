# -*- coding: utf-8 -*-
"""把《数据摘要》docx 的 371 张表格抽成结构化 JSON（供 NkHub 内置）。

之前只用了 docx 的 txt 导出，表格结构全丢；这个脚本按文档流顺序，给每张表挂上最近的章节标题，
输出 build\\data\\databrief_tables.json。

用法：python tools\\import-databrief.py --src "refs\\数据摘要8.6.26.11.docx" --out build\\data
"""
import argparse, io, json, os, re, sys
import docx
from docx.oxml.ns import qn

def cell_text(c):
    return " ".join((c.text or "").split())

def row_texts(row):
    out, prev = [], None
    for c in row.cells:                      # 合并单元格会重复文本，去重
        t = cell_text(c)
        if t == prev:
            continue
        out.append(t)
        prev = t
    return out

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=os.path.join("refs", "数据摘要8.6.26.11.docx"))
    ap.add_argument("--out", default=os.path.join("build", "data"))
    a = ap.parse_args()

    d = docx.Document(a.src)
    body = d.element.body
    tables = d.tables

    head_re = re.compile(r"^\s*(\d+(?:\.\d+)*)\s*[\.、]?\s*(.+)$")
    cur_num, cur_title, cur_path = "", "", []
    items, ti = [], 0

    for child in body.iterchildren():
        if child.tag == qn("w:p"):
            txt = "".join(n.text or "" for n in child.iter(qn("w:t"))).strip()
            if not txt:
                continue
            m = head_re.match(txt)
            if m and len(txt) <= 60:
                cur_num, cur_title = m.group(1), m.group(2).strip()
                depth = cur_num.count(".")
                cur_path = cur_path[:depth] + ["%s %s" % (cur_num, cur_title)]
            elif len(txt) <= 40 and not txt.startswith("（"):
                cur_title = txt
        elif child.tag == qn("w:tbl"):
            t = tables[ti]
            rows = [row_texts(r) for r in t.rows]
            rows = [r for r in rows if any(x for x in r)]
            if not rows:
                ti += 1
                continue
            width = max(len(r) for r in rows)
            items.append({
                "index": ti,
                "section": " / ".join(cur_path[-2:]) if cur_path else cur_title,
                "number": cur_num,
                "title": cur_title,
                "cols": width,
                "rows": len(rows),
                "header": rows[0],
                "data": rows[1:] if len(rows) > 1 else [],
            })
            ti += 1

    out = {
        "source": os.path.basename(a.src),
        "note": "《数据摘要》docx 全表抽取；按文档顺序挂章节，合并单元格已去重",
        "count": len(items),
        "totalRows": sum(i["rows"] for i in items),
        "tables": items,
    }
    os.makedirs(a.out, exist_ok=True)
    dst = os.path.join(a.out, "databrief_tables.json")
    io.open(dst, "w", encoding="utf-8").write(json.dumps(out, ensure_ascii=False, separators=(",", ":")))
    print("表格 %d 张 / 数据行 %d / %.2f MB -> %s" % (
        out["count"], out["totalRows"], os.path.getsize(dst) / 1048576, dst))

    # 顺手报几个关键表
    for it in sorted(items, key=lambda x: -x["rows"])[:8]:
        print("  [%4d 行 %2d 列] %s  ← %s" % (it["rows"], it["cols"], it["title"][:36], it["number"]))

if __name__ == "__main__":
    main()
