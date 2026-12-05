# -*- coding: utf-8 -*-
r"""把 nkwiki「奶块数值百科」的文章抓取结果，内化成 NkHub 自己的索引 + 说明正文。

背景（2026-11-29）：
  网页版 = 《数据摘要》8.6.26.10 的在线版；本地 build\data\databrief_tables.json 来自 8.6.26.11 docx，
  371 张表 / 7783 行，与网页 347 个编号重合、抽查逐值一致。整包镜像 = 重复 + 版本倒退，所以这里只收：
    1) 400 条索引：章节 / 编号 / 标题 / 正文说明 / 对应本地表编号
    2) 本地确实没有的表（用编号 + 标题双重匹配筛出来），例如 2.6.2.1/2.6.2.2 破甲和冲撞宝石增益比例

输入：tools\fetch-wiki-num.ps1 产出的 all_articles.json
输出：build\data\wiki_num.json（字段见下）

  {"source","note","fetchedAt","count","chapters":[{"name","count"}],
   "articles":[{"id","chapter","number","title",
                "local": "1.0.1" | null,          // 对应的本地表编号（databrief_tables.json）
                "notes": ["段落", ...],            // 正文说明（不含标题、表格）
                "table": {"caption","rows"} | null // 只在 local=null 且有表时收录
               }]}
"""
import io
import json
import os
import re
import sys
from html import unescape

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DATA = os.path.join(ROOT, "build", "data")
NUM_RE = re.compile(r"^\s*(\d+(?:\.\d+)+)")
TAG_RE = re.compile(r"(?s)<[^>]+>")


def load(path):
    with io.open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def text_of(html_fragment):
    txt = unescape(TAG_RE.sub("", html_fragment))
    return " ".join(txt.split())


def parse_article(html):
    """返回 (notes[], tables[])。h2/h3 是章节/标题面包屑，不计入正文。"""
    html = html or ""
    notes, tables = [], []

    # 按块切：<p>…</p>、<table>…</table>、<ul>/<ol> 列表
    for m in re.finditer(r"(?is)<(p|table|li)\b[^>]*>(.*?)</\1>", html):
        kind, body = m.group(1).lower(), m.group(2)
        if kind == "p":
            t = text_of(body)
            if t:
                notes.append(t)
        elif kind == "li":
            t = text_of(body)
            if t:
                notes.append(t)
        else:
            caption = ""
            rows = []
            thead = re.search(r"(?is)<thead\b[^>]*>(.*?)</thead>", body)
            if thead:
                for tr in re.findall(r"(?is)<tr\b[^>]*>(.*?)</tr>", thead.group(1)):
                    cells = [text_of(c) for c in re.findall(r"(?is)<t[hd]\b[^>]*>(.*?)</t[hd]>", tr)]
                    nonempty = [c for c in cells if c]
                    if len(nonempty) == 1 and not caption:
                        caption = nonempty[0]          # 表头上方的说明格，如「增益比例（物理防御-30%）」
                    elif nonempty:
                        rows.append(cells)
            tbody = re.search(r"(?is)<tbody\b[^>]*>(.*?)</tbody>", body)
            body_html = tbody.group(1) if tbody else body
            for tr in re.findall(r"(?is)<tr\b[^>]*>(.*?)</tr>", body_html):
                cells = [text_of(c) for c in re.findall(r"(?is)<t[hd]\b[^>]*>(.*?)</t[hd]>", tr)]
                if any(c for c in cells):
                    rows.append(cells)
            if rows:
                tables.append({"caption": caption, "rows": rows})
    return notes, tables


def norm_title(t):
    t = NUM_RE.sub("", t or "")
    t = unescape(t)
    t = re.sub(r"[\s　]+", "", t)
    return t.strip("：:-—·")


def main():
    src = sys.argv[1] if len(sys.argv) > 1 else r"F:\DSH工作区\_nkwiki\raw\all_articles.json"
    out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(DATA, "wiki_num.json")
    arts = load(src)
    brief = load(os.path.join(DATA, "databrief_tables.json"))

    # 本地表：编号 → 记录；标题 → 编号（用于跨编号匹配）
    local_by_num = {}
    local_by_title = {}
    for t in brief["tables"]:
        num = str(t.get("number") or "")
        if not num:
            continue
        local_by_num[num] = t
        nt = norm_title(t.get("title") or "")
        if nt:
            local_by_title.setdefault(nt, num)

    # 同一编号下可能有多篇：只丢掉被「（未完成）」标记的旧稿，其它（同编号不同内容，如
    # 2.3.5.1 占星师输出效果 / 2.3.5.1 猎魔人攻击逻辑、4.1.0.2 嫦娥的试炼 / 嫦娥）全部保留。
    groups = {}
    for a in arts:
        m = NUM_RE.match(a.get("title") or "")
        a["_num"] = m.group(1) if m else ""
        groups.setdefault((a.get("chapter") or "", a["_num"]), []).append(a)

    picked, seen = [], set()
    for key, items in groups.items():
        finals = [x for x in items if "未完成" not in (x.get("title") or "")]
        if len(items) > 1 and finals and len(finals) < len(items):
            items = finals
        for a in items:
            sig = (key[0], key[1], norm_title(a.get("title")))
            if sig in seen:
                continue
            seen.add(sig)
            picked.append(a)
    best = {(a.get("chapter") or "", a.get("title") or ""): a for a in picked}

    articles = []
    gap_tables = 0
    for a in sorted(best.values(), key=lambda x: (x.get("chapter") or "", x["_num"] or "zzz")):
        notes, tables = parse_article(a.get("html"))
        number = a["_num"]
        local = None
        if number and number in local_by_num:
            local = number
        elif tables or notes:
            hit = local_by_title.get(norm_title(a.get("title")))
            if hit:
                local = hit
            elif number:
                # 网页把本地的一条拆成了小节（如网页 2.5 戒指技能 ↔ 本地 2.5.1 技能说明）
                kids = [n for n in local_by_num if n.startswith(number + ".")]
                if len(kids) == 1:
                    local = kids[0]
                elif kids:
                    want = norm_title(a.get("title"))
                    def overlap(n):
                        return len(set(want) & set(norm_title(local_by_num[n].get("title") or "")))
                    local = sorted(kids, key=overlap, reverse=True)[0]
        rec = {
            "id": a.get("id"),
            "chapter": a.get("chapter") or "",
            "number": number,
            "title": a.get("title") or "",
            "local": local,
            "notes": notes,
        }
        if local is None and tables:
            rec["table"] = tables[0] if len(tables) == 1 else {"caption": "", "rows": [], "more": tables}
            gap_tables += 1
        articles.append(rec)

    chapters = {}
    for a in articles:
        chapters[a["chapter"]] = chapters.get(a["chapter"], 0) + 1

    doc_version = ""
    for a in articles:
        for n in a["notes"]:
            m = re.search(r"当前版本号为\s*([0-9.]+)", n)
            if m:
                doc_version = m.group(1)

    payload = {
        "source": "https://nkwiki.cc/numericalEncyclopedia（奶块数值百科 · 整理：咸鱼沐笙）",
        "note": "网页版自述版本 " + (doc_version or "?") + "；本地 databrief_tables.json 来自 8.6.26.11 docx（371 表），"
                "本文件只收索引 + 说明正文 + 本地没有的表（local=null 的那些），不重复已有表。",
        "fetchedAt": "2026-11-29",
        "docVersion": doc_version,
        "count": len(articles),
        "chapters": [{"name": k, "count": v} for k, v in chapters.items()],
        "articles": articles,
    }

    txt = json.dumps(payload, ensure_ascii=False, indent=1)
    try:
        with io.open(out, "w", encoding="utf-8", newline="\n") as f:
            f.write(txt + "\n")
    except PermissionError:
        raise SystemExit("[!] 写不进 %s；换个可写路径传第二个参数，例如 "
                         "python tools\\gen-wiki-num.py <dump.json> F:\\DSH工作区\\wiki_num.json" % out)

    withtable = sum(1 for a in articles if a.get("table"))
    print("写出 %s" % out)
    print("  文章 %d 篇 / 章节 %d 个 / 带说明正文 %d 篇 / 新增表 %d 张（gap 判定 %d）"
          % (len(articles), len(chapters),
             sum(1 for a in articles if a["notes"]), withtable, gap_tables))
    print("  版本自述：%s" % (doc_version or "?"))
    print("  只在本地（不重复收录）对应表：%d 条" % sum(1 for a in articles if a["local"]))
    for a in articles:
        if a.get("table"):
            print("  [新增表] %s %s（%d 行）" % (a["chapter"], a["title"], len(a["table"]["rows"])))


if __name__ == "__main__":
    main()
