# -*- coding: utf-8 -*-
"""奶块中枢 · 一次性数据导出
把三份现有数据转成统一 JSON，供 C# 客户端读取。

用法:
    python export_all.py
输入（按优先级自动选第一个存在的）:
    账号表   F:\\奶块文件\\奶块账号数据_分类版.xlsx
             F:\\奶块文件\\奶块账号数据 (1).xlsx
             F:\\备忘录\\奶块\\奶块账号数据.xlsx
    仓库库   C:\\Users\\Administrator\\Downloads\\data\\warehouse.db
输出:
    F:\\奶块中枢\\data\\chests.json
    F:\\奶块中枢\\data\\accounts.json
"""
import sqlite3
import json
import os

BASE = r"F:\奶块中枢\data"
DB = r"C:\Users\Administrator\Downloads\data\warehouse.db"

XLSX_CANDIDATES = [
    r"F:\奶块文件\奶块账号数据_分类版.xlsx",
    r"F:\奶块文件\奶块账号数据 (1).xlsx",
    r"F:\备忘录\奶块\奶块账号数据.xlsx",
    r"I:\备忘录\奶块\奶块账号数据.xlsx",
]


def pick_xlsx():
    for p in XLSX_CANDIDATES:
        if os.path.exists(p):
            return p
    return None


def export_chests():
    if not os.path.exists(DB):
        print("[!] warehouse.db 不存在，跳过")
        return
    con = sqlite3.connect(f"file:{DB}?mode=ro", uri=True)
    con.row_factory = sqlite3.Row
    cur = con.cursor()

    # 附魔 ID -> 名称（由 fetch_enchants.py 采集）
    emap = {}
    emp = os.path.join(os.path.dirname(__file__), "..", "build", "data", "enchant_map.json")
    if os.path.exists(emp):
        try:
            emap = json.load(open(emp, encoding="utf-8"))
        except Exception:
            emap = {}

    chests = []
    for r in cur.execute("SELECT * FROM chests ORDER BY cz, cx, cy"):
        chests.append({
            "cx": r["cx"], "cy": r["cy"], "cz": r["cz"],
            "label": r["label"],
            "slotCount": r["slot_count"],
            "itemEntries": r["item_entries"],
            "firstSeen": r["first_seen"],
            "lastSeen": r["last_seen"],
            "syncCount": r["sync_count"],
        })

    def parse(js):
        try:
            v = json.loads(js) if js and js != "null" else []
            return v if isinstance(v, list) else []
        except Exception:
            return []

    items = []
    for r in cur.execute("SELECT * FROM chest_items"):
        enchants = []
        for eid in parse(r["attrs"]):
            enchants.append({"id": eid, "name": emap.get(str(eid), "未知(%s)" % eid)})
        items.append({
            "cx": r["cx"], "cy": r["cy"], "cz": r["cz"],
            "slot": r["slot"],
            "itemId": r["item_id"],
            "name": r["name"],
            "count": r["count"],
            "durable": r["durable"],
            "enchants": enchants,
            "gems": parse(r["gems"]),
            "gemCount": r["gems_count"],
            "isChest": r["is_chest"],
        })
    con.close()

    payload = {"source": DB, "chests": chests, "items": items}
    for base in (BASE, os.path.join(os.path.dirname(__file__), "..", "build", "data")):
        os.makedirs(base, exist_ok=True)
        path = os.path.join(base, "chests.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(payload, f, ensure_ascii=False, separators=(",", ":"))
    n_en = sum(1 for i in items if i["enchants"])
    n_gem = sum(1 for i in items if i["gems"])
    print(f"[OK] chests.json: {len(chests)} 箱子 / {len(items)} 物品  "
          f"（带附魔 {n_en} · 带宝石 {n_gem}）")


def export_accounts():
    src = pick_xlsx()
    if not src:
        print("[!] 找不到账号 xlsx，跳过")
        return
    try:
        import openpyxl
    except ImportError:
        print("[!] 缺少 openpyxl，跳过账号导出")
        return

    wb = openpyxl.load_workbook(src, data_only=True)
    rows = []
    group_labels = {"主号", "挂机号", "江团号", "小号", "备用", "已出售"}

    # 分类版：账号总表（B=分类, C=账号名称, D=登录账号, E=密码, F=二级密码,
    #                  G=角色名, H=职业, I=等级, J=坐骑, K=任务, L=挂机, M=培养)
    if "账号总表" in wb.sheetnames:
        ws = wb["账号总表"]
        for r in range(1, ws.max_row + 1):
            kind = ws.cell(r, 2).value
            name = ws.cell(r, 3).value
            if not name:
                continue
            kind = "" if kind is None else str(kind).strip()
            if kind not in group_labels:
                continue
            rows.append({
                "group": kind,
                "name": str(name).strip(),
                "account": str(ws.cell(r, 4).value or "").strip(),
                "password": str(ws.cell(r, 5).value or "").strip(),
                "secondPwd": str(ws.cell(r, 6).value or "").strip(),
                "roleName": str(ws.cell(r, 7).value or "").strip(),
                "job": str(ws.cell(r, 8).value or "").strip(),
                "level": str(ws.cell(r, 9).value or "").strip(),
                "mount": str(ws.cell(r, 10).value or "").strip(),
                "progress": str(ws.cell(r, 11).value or "").strip(),
                "farmSpot": str(ws.cell(r, 12).value or "").strip(),
                "focus": str(ws.cell(r, 13).value or "").strip(),
                "daily": str(ws.cell(r, 14).value or "").strip(),
                "t5": str(ws.cell(r, 15).value or "").strip(),
                "t6": str(ws.cell(r, 16).value or "").strip(),
                "t7": str(ws.cell(r, 17).value or "").strip(),
                "t8": str(ws.cell(r, 18).value or "").strip(),
                "note": str(ws.cell(r, 19).value or "").strip(),
            })
    else:
        # 旧版「成绩」表
        ws = wb["成绩"] if "成绩" in wb.sheetnames else wb.worksheets[0]
        group = ""
        for r in range(1, ws.max_row + 1):
            vals = ["" if ws.cell(r, c).value is None else str(ws.cell(r, c).value).strip()
                    for c in range(2, 15)]
            name = vals[0]
            if not name:
                continue
            if name in group_labels:
                group = name
                continue
            if name == "角色名字":
                continue
            rows.append({
                "group": group, "name": name,
                "account": vals[1], "password": vals[2], "secondPwd": "",
                "roleName": name, "job": vals[3], "level": "",
                "mount": vals[4], "progress": vals[5], "farmSpot": vals[6],
                "focus": vals[7], "daily": vals[8],
                "t5": vals[9], "t6": vals[10], "t7": vals[11], "t8": vals[12],
                "note": "",
            })
        # 江团号在「好友」表
        if "好友" in wb.sheetnames:
            ws2 = wb["好友"]
            for r in range(1, ws2.max_row + 1):
                nm = ws2.cell(r, 2).value
                if not nm:
                    continue
                nm = str(nm).strip()
                if not nm.startswith("江团"):
                    continue
                rows.append({
                    "group": "江团号", "name": nm,
                    "account": str(ws2.cell(r, 3).value or ""),
                    "password": str(ws2.cell(r, 4).value or ""),
                    "secondPwd": str(ws2.cell(r, 8).value or ""),
                    "roleName": nm,
                    "job": str(ws2.cell(r, 5).value or ""),
                    "level": "", "mount": "",
                    "progress": str(ws2.cell(r, 6).value or ""),
                    "farmSpot": str(ws2.cell(r, 7).value or ""),
                    "focus": "", "daily": "",
                    "t5": "", "t6": "", "t7": "", "t8": "", "note": "",
                })

    path = os.path.join(BASE, "accounts.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump({"source": src, "accounts": rows},
                  f, ensure_ascii=False, indent=1)
    print(f"[OK] accounts.json: {len(rows)} 账号 (来源 {os.path.basename(src)})  "
          f"{os.path.getsize(path)/1024:.0f} KB")


if __name__ == "__main__":
    export_chests()
    export_accounts()
