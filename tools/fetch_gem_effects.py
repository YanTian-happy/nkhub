# -*- coding: utf-8 -*-
"""
从 nkwiki 抓取「2.6.1 宝石效果」，生成 build\data\gem_effects.json。
区分职业宝石（骑士/弓箭手/魔导师/召唤师/龙骑士/影刃/猎魔人/占星师）与通用宝石。
用法: python tools\fetch_gem_effects.py
"""
import re, json, os, html, urllib.request

API = "https://nkwiki.cc/api/v1/articles/495"
OUT = os.path.join(os.path.dirname(__file__), "..", "build", "data", "gem_effects.json")

# 分类标题 → (类型, 职业名)
CATEGORY_RULES = [
    ("骑士专属", "job", "骑士"),
    ("弓箭手专属", "job", "弓箭手"),
    ("魔导师专属", "job", "魔导师"),
    ("召唤师专属", "job", "召唤师"),
    ("龙骑士专属", "job", "龙骑士"),
    ("影刃专属", "job", "影刃"),
    ("猎魔人专属", "job", "猎魔人"),
    ("占星师专属", "job", "占星师"),
    ("通用宝石", "common", ""),
    ("辅助类宝石", "common", ""),
    ("命运及以上宝石", "common", ""),
]


def fetch():
    req = urllib.request.Request(API, headers={
        "User-Agent": "Mozilla/5.0",
        "Referer": "https://nkwiki.cc/numericalEncyclopedia",
    })
    return json.loads(urllib.request.urlopen(req, timeout=30).read().decode("utf-8"))["data"]


def strip_tags(s):
    return html.unescape(re.sub(r"<[^>]+>", "", s)).strip()


def classify(cat_title):
    """先匹配职业专属，再匹配通用类，避免『辅助类宝石』误吞骑士条目"""
    for key, kind, job in CATEGORY_RULES:
        if kind == "job" and key in cat_title:
            return kind, job
    for key, kind, job in CATEGORY_RULES:
        if kind == "common" and key in cat_title:
            return kind, job
    return "common", ""


def main():
    data = fetch()
    raw = data["contentHtml"]

    rows = re.findall(r"<tr>(.*?)</tr>", raw, re.S)
    entries = []
    cur_cat = ""
    cur_cat_display = ""
    cur_kind, cur_job = "common", ""
    for tr in rows:
        cells = re.findall(r"<td[^>]*>(.*?)</td>", tr, re.S)
        if len(cells) < 2:
            continue
        name = strip_tags(cells[0])
        desc = strip_tags(cells[1])
        if not name:
            continue
        # 分类行：名字里带「专属宝石」或「宝石x-y」，描述为空
        if ("专属宝石" in name or re.search(r"宝石\d", name)) and not desc:
            cur_cat = name
            cur_cat_display = re.sub(r"\d.*$", "", name).strip()
            cur_kind, cur_job = classify(cur_cat)
            continue
        entries.append({
            "name": re.sub(r"\d+$", "", name),
            "label": name,
            "tier": int(m.group(1)) if (m := re.search(r"(\d+)$", name)) else 0,
            "kind": cur_kind,
            "job": cur_job,
            "category": cur_cat_display or "通用",
            "desc": desc,
        })

    payload = {
        "source": "https://nkwiki.cc/numericalEncyclopedia  ·  2.6.1宝石效果",
        "articleId": 495,
        "updatedAt": data.get("updatedAt"),
        "count": len(entries),
        "effects": entries,
    }
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    json.dump(payload, open(OUT, "w", encoding="utf-8"),
              ensure_ascii=False, separators=(",", ":"))

    jobs = {}
    commons = []
    for e in entries:
        if e["kind"] == "job":
            jobs.setdefault(e["job"], []).append(e["name"])
        else:
            commons.append(e["name"])
    print(f"写入 {OUT}")
    print(f"总数 {len(entries)}  职业宝石 {sum(len(v) for v in jobs.values())}  通用宝石 {len(commons)}")
    for j, names in jobs.items():
        print(f"  {j}: {len(names)}  {names}")
    print(f"  通用: {len(commons)}  {commons}")


if __name__ == "__main__":
    main()
