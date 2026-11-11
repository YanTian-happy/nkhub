# -*- coding: utf-8 -*-
"""把 Excel 账号总表导入为 accounts.json（供 NkHub 使用）"""
import json, shutil, os, sys
import openpyxl

SRC = r"I:\备忘录\奶块\奶块账号数据_分类版.xlsx"
OUT = r"F:\奶块中枢\build\data\accounts.json"

COLMAP = {
    2: "group", 3: "name", 4: "account", 5: "password", 6: "secondPwd",
    7: "roleName", 8: "job", 9: "level", 10: "mount", 11: "progress",
    12: "farmSpot", 13: "focus", 14: "daily", 15: "t5", 16: "t6",
    17: "t7", 18: "t8", 19: "note",
}

def s(v):
    if v is None:
        return ""
    if isinstance(v, float) and v == int(v):
        return str(int(v))
    return str(v).strip()

wb = openpyxl.load_workbook(SRC, data_only=True)
ws = wb["账号总表"]

accounts = []
for r in range(4, ws.max_row + 1):
    vals = {c: ws.cell(r, c).value for c in range(1, ws.max_column + 1)}
    # 跳过空行
    if all(v is None for v in vals.values()):
        continue
    # 跳过分组标题行（序号列不是数字）
    if not isinstance(vals.get(1), (int, float)):
        continue
    acc = {k: s(vals.get(c)) for c, k in COLMAP.items()}
    if not acc["name"] and not acc["account"]:
        continue
    accounts.append(acc)

print(f"解析出 {len(accounts)} 个账号")
from collections import Counter
c = Counter(a["group"] for a in accounts)
for g, n in c.items():
    print(f"  {g}: {n} 个")

# 备份现有文件
if os.path.exists(OUT):
    bak = OUT + ".before_xlsx_import"
    shutil.copy2(OUT, bak)
    print(f"已备份原文件 -> {os.path.basename(bak)}")

payload = {
    "source": "I:\\备忘录\\奶块\\奶块账号数据_分类版.xlsx",
    "accounts": accounts,
}
with open(OUT, "w", encoding="utf-8") as f:
    json.dump(payload, f, ensure_ascii=False, indent=2)
print(f"已写入 {OUT}  ({os.path.getsize(OUT)/1024:.1f} KB)")

# 校验
with open(OUT, encoding="utf-8") as f:
    chk = json.load(f)
print(f"校验：{len(chk['accounts'])} 条，首条 = {chk['accounts'][0]['group']}/{chk['accounts'][0]['name']}")
