# -*- coding: utf-8 -*-
"""
从「仓库管理中枢」本地服务采集 附魔ID -> 名称，合并进 build\\data\\enchant_map.json。

旧版 tools\\fetch_enchants.py 只按 warehouse.db 里的物品名逐条查，覆盖不全；
本脚本直接遍历服务的 /api/search（它的名字来自游戏运行时数据表），
再用关键词多轮扫描补齐，可与旧表合并，避免映射表越用越旧。

用法（仓库管理中枢在运行时）：
    python tools\\fetch_enchant_map_api.py
    python tools\\fetch_enchant_map_api.py --write-modules   # 同时写 %APPDATA%\\NkHub\\modules\\data 覆盖内嵌数据
"""
import json, os, re, sys, urllib.parse, urllib.request

BASE = "http://127.0.0.1:708"
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "build", "data", "enchant_map.json")
MODULES = os.path.join(os.environ.get("APPDATA", ""), "NkHub", "modules", "data")

ROMAN = ["Ⅰ", "Ⅱ", "Ⅲ", "Ⅳ", "Ⅴ", "Ⅵ", "Ⅶ", "Ⅷ", "Ⅸ", "Ⅹ", "Ⅺ", "Ⅻ"]

QUERIES = [
    "", "指环", "戒指", "项链", "头饰", "头盔", "战靴", "鞋", "护腿", "护胸", "盾", "弓",
    "法杖", "魔杖", "匕首", "短匕", "刺剑", "战刃", "火铳", "镰", "斧", "剑", "刀", "枪", "杖",
    "T1", "T2", "T3", "T4", "T5", "T6", "T7", "T8",
]


def api_search(q):
    url = BASE + "/api/search?" + urllib.parse.urlencode(
        {"q": q, "min_count": 0, "gems_only": 0, "chest_only": 0})
    with urllib.request.urlopen(url, timeout=60) as r:
        return json.loads(r.read().decode("utf-8"))


def norm_name(name):
    """结尾的拉丁罗马数字/阿拉伯数字统一成 Ⅰ..Ⅻ（NkHub 两套都能解析，统一只为显示好看）"""
    if not name:
        return name
    m = re.search(r"([0-9]+|[IVXivx]+)$", name)
    if not m:
        return name
    suf = m.group(1)
    base = name[:m.start()]
    if suf.isdigit():
        lv = int(suf)
    else:
        vals = {"I": 1, "V": 5, "X": 10}
        lv, prev = 0, 0
        for ch in reversed(suf.upper()):
            v = vals.get(ch, 0)
            if v < prev:
                lv -= v
            else:
                lv += v
                prev = v
    if 1 <= lv <= len(ROMAN):
        return base + ROMAN[lv - 1]
    return name


def harvest():
    found = {}
    for q in QUERIES:
        try:
            res = api_search(q).get("results") or []
        except Exception as e:
            print("  查询失败 %r: %s" % (q, e))
            continue
        for r in res:
            for e in (r.get("enchants") or []):
                i, nm = e.get("id"), e.get("name")
                if isinstance(i, int) and nm and not nm.startswith("#"):
                    found[str(i)] = norm_name(nm)
    return found


def main():
    emap = {}
    if os.path.exists(OUT):
        try:
            emap = {str(k): v for k, v in json.load(open(OUT, encoding="utf-8")).items()}
        except Exception:
            emap = {}
    before = len(emap)
    print("已有映射: %d" % before)

    found = harvest()
    print("服务采集: %d" % len(found))
    added = 0
    fixed = 0
    for k, v in found.items():
        if k not in emap:
            added += 1
        elif emap[k] != v:
            fixed += 1
        emap[k] = v

    # NkHub 的「从游戏数据表重建名字库」若跑过，这里再补一次（词条表最权威）
    dump = os.path.join(MODULES, "gem_effect_names.json")
    dump_n = 0
    if os.path.exists(dump):
        try:
            raw = json.load(open(dump, encoding="utf-8-sig"))
            for k, v in raw.items():
                if isinstance(v, str) and v.strip() and k.isdigit():
                    emap[str(k)] = norm_name(v)
                    dump_n += 1
        except Exception as e:
            print("词条表读取失败: %s" % e)
    print("词条表补充: %d" % dump_n)

    out = {k: emap[k] for k in sorted(emap, key=int)}
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=0)
    print("写入 %s：%d 条（新增 %d，修正 %d）" % (OUT, len(out), added, fixed))

    if "--write-modules" in sys.argv:
        os.makedirs(MODULES, exist_ok=True)
        mp = os.path.join(MODULES, "enchant_map.json")
        with open(mp, "w", encoding="utf-8") as f:
            json.dump(out, f, ensure_ascii=False, indent=0)
        print("写入覆盖文件 %s（重启 NkHub 生效）" % mp)

    # 覆盖率报告：NkHub 实际记录里还有多少 id 没有名字
    live = os.path.join(os.environ.get("APPDATA", ""), "NkHub", "data", "chests.json")
    if os.path.exists(live):
        try:
            d = json.load(open(live, encoding="utf-8"))
            ids = {str(e["id"]) for it in d.get("items", []) for e in (it.get("enchants") or [])}
            miss = sorted((i for i in ids if i not in out), key=int)
            print("实盘附魔 id %d 个，未解析 %d 个：%s" % (len(ids), len(miss), miss))
        except Exception as e:
            print("覆盖率报告失败: %s" % e)


if __name__ == "__main__":
    main()
