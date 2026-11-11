# -*- coding: utf-8 -*-
"""
从「仓库管理中枢」本地服务采集 附魔ID -> 名称 映射，存到 build\\data\\enchant_map.json。
只需跑一次（游戏加新附魔时再跑）。运行前提：仓库管理中枢在运行。
"""
import json, os, sqlite3, urllib.request, urllib.parse

BASE = "http://127.0.0.1:708"
WH = r"C:\Users\Administrator\Downloads\data\warehouse.db"
OUT = os.path.join(os.path.dirname(__file__), "..", "build", "data", "enchant_map.json")


def search(q):
    u = BASE + "/api/search?" + urllib.parse.urlencode(
        {"q": q, "min_count": 0, "gems_only": 0, "chest_only": 0})
    try:
        return json.loads(urllib.request.urlopen(u, timeout=20).read().decode("utf-8")).get("results") or []
    except Exception:
        return []


def main():
    con = sqlite3.connect(f"file:{WH}?mode=ro", uri=True)
    rows = con.execute("""SELECT DISTINCT item_id, name FROM chest_items
                          WHERE attrs IS NOT NULL AND attrs != 'null'""").fetchall()
    con.close()
    print(f"带附魔的物品类型: {len(rows)}")

    emap = {}
    if os.path.exists(OUT):
        try:
            emap = json.load(open(OUT, encoding="utf-8"))
        except Exception:
            emap = {}
    print(f"已有映射: {len(emap)}")

    for i, (iid, nm) in enumerate(rows, 1):
        if not nm:
            continue
        for r in search(nm):
            for e in (r.get("enchants") or []):
                eid, en = e.get("id"), e.get("name")
                if eid is not None and en:
                    emap[str(eid)] = en
        if i % 50 == 0:
            print(f"  {i}/{len(rows)}  映射 {len(emap)}")

    # 搜索可能覆盖不全：再按附魔 id 前缀扫一遍常见条目名不可行，
    # 所以最后用「已知 id 是否都已覆盖」做提示
    json.dump(emap, open(OUT, "w", encoding="utf-8"), ensure_ascii=False, indent=0)
    print(f"写入 {OUT}: {len(emap)} 条")

    # 覆盖率报告：warehouse.db 里出现的 attrs id 有多少已解析
    con = sqlite3.connect(f"file:{WH}?mode=ro", uri=True)
    ids = set()
    for (a,) in con.execute("SELECT attrs FROM chest_items WHERE attrs IS NOT NULL AND attrs != 'null'"):
        try:
            for x in json.loads(a):
                ids.add(str(x))
        except Exception:
            pass
    con.close()
    got = sum(1 for x in ids if x in emap)
    print(f"attrs 里的附魔 id: {len(ids)} 个，已解析 {got} ({got*100//max(len(ids),1)}%)")
    miss = sorted(x for x in ids if x not in emap)
    if miss:
        print("未解析 id 前 20:", miss[:20])


if __name__ == "__main__":
    main()
