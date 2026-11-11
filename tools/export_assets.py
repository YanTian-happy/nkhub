# -*- coding: utf-8 -*-
"""
从 warehouse.db + icons.db 导出：
  build\data\icons\<name>.png     物品图标（PNG）
  build\data\items_meta.json      item_id -> {name(中文), icon(文件名)}
  build\data\no_icon.png          缺图占位图
"""
import sqlite3, os, json, base64, io

SRC_WH = r"C:\Users\Administrator\Downloads\data\warehouse.db"
SRC_ICONS = r"C:\Users\Administrator\Downloads\data\icons.db"
OUT_DIR = os.path.join(os.path.dirname(__file__), "..", "build", "data")
ICON_DIR = os.path.join(OUT_DIR, "icons")

os.makedirs(ICON_DIR, exist_ok=True)

# ---- 1. 中文名映射 ----
wh = sqlite3.connect(f"file:{SRC_WH}?mode=ro", uri=True)
id2name = {}
for iid, nm in wh.execute("SELECT DISTINCT item_id, name FROM chest_items"):
    if iid and nm:
        id2name[iid] = nm
wh.close()

# ---- 2. 图标 ----
icons = sqlite3.connect(f"file:{SRC_ICONS}?mode=ro", uri=True)
icon_blobs = {r[0]: r[1] for r in icons.execute("SELECT name, data FROM icons")}
icons.close()

PREFIXES = ['items_', 'default_', 'doors_', 'stairs_', 'tools_', 'weaponry_',
            'farming_', 'canopy_', 'coal_', 'charcoal_', 'diamondblock_']

# 建立 stem 索引：图标名 -> 规范化后的候选键
def stems_of(icon_name):
    base = icon_name[:-4] if icon_name.endswith('.png') else icon_name
    out = set()
    for seg in base.split('^'):           # 复合图标取各段
        out.add(seg)
        for p in PREFIXES:
            if seg.startswith(p):
                out.add(seg[len(p):])
                break
    return out

stem = {}
for ic in icon_blobs:
    for k in stems_of(ic):
        stem.setdefault(k, ic)

# 工具类图标名与 item 名顺序不一致的别名
ALIAS = {
    'axe_diamond': 'diamondaxe',
    'axe_diamond_newbee': 'diamondaxe_newbee',
    'hoe_diamond': 'diamondhoe',
    'pick_diamond': 'diamondpick',
    'shovel_diamond': 'diamondshovel',
    'shovel_steel': 'steelshovel',
}

import re as _re
def resolve_icon(name):
    if name in stem:
        return stem[name]
    a = ALIAS.get(name)
    if a and a in stem:
        return stem[a]
    # 词序反转：t2_staff <-> staff_t2；t8_sword <-> sword_t8 等
    m = _re.match(r'^(t\d+)_(.+)$', name)
    if m and (m.group(2) + '_' + m.group(1)) in stem:
        return stem[m.group(2) + '_' + m.group(1)]
    m = _re.match(r'^(.+)_(t\d+)$', name)
    if m and (m.group(2) + '_' + m.group(1)) in stem:
        return stem[m.group(2) + '_' + m.group(1)]
    return None

# 生成占位图（无字体依赖：深色槽 + 浅色内框）
def make_placeholder(size=64):
    try:
        from PIL import Image, ImageDraw
        img = Image.new('RGBA', (size, size), (0, 0, 0, 0))
        d = ImageDraw.Draw(img)
        d.rounded_rectangle([2, 2, size-3, size-3], radius=8,
                            fill=(52, 58, 72, 255), outline=(233, 201, 124, 120), width=2)
        d.rounded_rectangle([10, 10, size-11, size-11], radius=5,
                            fill=(40, 45, 58, 255))
        buf = io.BytesIO()
        img.save(buf, 'PNG')
        return buf.getvalue()
    except Exception:
        # 兜底：1x1 透明 PNG
        return base64.b64decode(
            'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=')

placeholder = make_placeholder()

meta = {}
icon_miss = 0
for iid, nm in id2name.items():
    ns, sep, name = iid.partition(':')
    if not sep:
        name, ns = ns, 'default'
    ic = resolve_icon(name)
    if ic:
        # 以 item 名保存，规避复合名里的 '^' 等特殊字符
        safe = name + '.png'
        dst = os.path.join(ICON_DIR, safe)
        if not os.path.exists(dst):
            with open(dst, 'wb') as f:
                f.write(icon_blobs[ic])
        meta[iid] = {"name": nm, "icon": safe}
    else:
        icon_miss += 1
        meta[iid] = {"name": nm, "icon": ""}

# 占位图
with open(os.path.join(ICON_DIR, 'no_icon.png'), 'wb') as f:
    f.write(placeholder)

# ---- 3. 写出 items_meta.json ----
meta_path = os.path.join(OUT_DIR, 'items_meta.json')
with open(meta_path, 'w', encoding='utf-8') as f:
    json.dump(meta, f, ensure_ascii=False, separators=(',', ':'))

total = len(meta)
have_icon = total - icon_miss
print(f"items_meta.json 写入: {meta_path}")
print(f"物品类型: {total}   中文名: {total}   图标: {have_icon} ({have_icon*100//total}%)   缺图: {icon_miss}")
print(f"图标文件数: {len(os.listdir(ICON_DIR))}")
