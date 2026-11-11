# -*- coding: utf-8 -*-
"""
从「仓库管理中枢」本地服务（127.0.0.1:708）采集权威的 item_id -> 图标名 映射，
并把图标 PNG 下载到 build\\data\\icons\\，最后重写 items_meta.json。

用法: python tools\fetch_icons_from_tool.py
前提: 仓库管理中枢 v2.2 正在运行（它提供 /api/search 与 /items/<png>）
"""
import json, os, sys, urllib.request, urllib.parse, time

BASE = "http://127.0.0.1:708"
OUT_DIR = os.path.join(os.path.dirname(__file__), "..", "build", "data")
ICON_DIR = os.path.join(OUT_DIR, "icons")
META_PATH = os.path.join(OUT_DIR, "items_meta.json")

os.makedirs(ICON_DIR, exist_ok=True)


def http_get(url, timeout=20):
    req = urllib.request.Request(url, headers={"User-Agent": "nk-hub/1.0"})
    return urllib.request.urlopen(req, timeout=timeout).read()


def search(q):
    url = BASE + "/api/search?" + urllib.parse.urlencode(
        {"q": q, "min_count": 0, "gems_only": 0, "chest_only": 0})
    try:
        return json.loads(http_get(url).decode("utf-8")).get("results") or []
    except Exception:
        return []


def main():
    if not os.path.exists(META_PATH):
        print("缺少 items_meta.json，先跑 export_assets.py")
        return 1
    meta = json.load(open(META_PATH, encoding="utf-8"))
    print(f"现有物品: {len(meta)}")

    # 1) 逐物品查图标名
    icon_of = {}
    names = {}
    tried = 0
    for item_id, m in meta.items():
        nm = m.get("name") or ""
        if not nm:
            continue
        tried += 1
        rows = search(nm)
        for r in rows:
            iid = r.get("item_id")
            ic = r.get("icon") or ""
            if iid and ic:
                icon_of.setdefault(iid, ic)
                names[iid] = r.get("name") or names.get(iid, "")
        if tried % 100 == 0:
            print(f"  已查 {tried}/{len(meta)}  映射 {len(icon_of)}")
    print(f"查询完成: 得到 {len(icon_of)} 个 item_id -> icon 映射")

    # 2) 下载图标
    files = {}
    ok = fail = 0
    for iid, icon in icon_of.items():
        ns, sep, short = iid.partition(':')
        if not sep:
            short = iid
        safe = short + ".png"
        if safe in files:
            continue
        try:
            data = http_get(BASE + "/items/" + urllib.parse.quote(icon), timeout=15)
            if data[:8] == b'\x89PNG\r\n\x1a\n':
                with open(os.path.join(ICON_DIR, safe), "wb") as f:
                    f.write(data)
                files[safe] = True
                ok += 1
            else:
                fail += 1
        except Exception:
            fail += 1
        if (ok + fail) % 200 == 0:
            print(f"  下载 {ok} 成功 / {fail} 失败")
    print(f"图标下载: 成功 {ok}, 失败 {fail}")

    # 3) 重写 items_meta.json（图标名以工具为准）
    updated = 0
    for iid, m in meta.items():
        ic = icon_of.get(iid)
        if not ic:
            continue
        ns, sep, short = iid.partition(':')
        if not sep:
            short = iid
        safe = short + ".png"
        if files.get(safe) or os.path.exists(os.path.join(ICON_DIR, safe)):
            if m.get("icon") != safe:
                updated += 1
            m["icon"] = safe
            if names.get(iid):
                m["name"] = names[iid]
    json.dump(meta, open(META_PATH, "w", encoding="utf-8"),
              ensure_ascii=False, separators=(',', ':'))
    have = sum(1 for m in meta.values() if m.get("icon"))
    print(f"items_meta.json 已更新: 图标 {have}/{len(meta)} ({have*100//len(meta)}%), 变更 {updated}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
