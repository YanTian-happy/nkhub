# -*- coding: utf-8 -*-
"""
生成 Windows ICO：
  - 大尺寸（48/64/128/256）用完整半身像
  - 小尺寸（16/24/32）用头部特写，保证任务栏/标题栏可辨识
手动写 ICO 容器，让每个尺寸可以用不同源图。
"""
import os, struct, io
from PIL import Image

SRC = r"C:\Users\Administrator\.dsh\attachments\v1\objects\7a\7ae43c557eaacbdcd0f209a9083f6692e4252b68a82fb9eea53caa73d7fc219f"
OUT = r"F:\奶块中枢\src\app.ico"

img = Image.open(SRC).convert("RGBA")
w, h = img.size

# --- 全身（居中正方形裁切）---
side = min(w, h)
l = (w - side) // 2
t = (h - side) // 2
full = img.crop((l, t, l + side, t + side))

# --- 头部特写（以脸部为中心，边长约为原图 52%）---
# 脸中心估计：(50%, 24%)；取边长 0.52*side
head_side = int(side * 0.52)
cx = int(w * 0.50)
cy = int(h * 0.245)
hl = max(0, cx - head_side // 2)
ht = max(0, cy - head_side // 2)
head = img.crop((hl, ht, hl + head_side, ht + head_side))

BIG = [48, 64, 128, 256]
SMALL = [16, 24, 32]

def png_bytes(im, size):
    buf = io.BytesIO()
    im.resize((size, size), Image.LANCZOS).save(buf, format="PNG", optimize=True)
    return buf.getvalue()

entries = []
for s in SMALL:
    entries.append((s, png_bytes(head, s)))
for s in BIG:
    entries.append((s, png_bytes(full, s)))

# --- 组装 ICO ---
count = len(entries)
header = struct.pack("<HHH", 0, 1, count)
offset = 6 + 16 * count
dir_entries = b""
blobs = b""
for s, data in entries:
    b = 0 if s >= 256 else s
    dir_entries += struct.pack("<BBBBHHII", b, b, 0, 0, 1, 32, len(data), offset)
    offset += len(data)
    blobs += data

with open(OUT, "wb") as f:
    f.write(header + dir_entries + blobs)

print(f"已生成 {OUT}  ({os.path.getsize(OUT)/1024:.1f} KB)")
print(f"  小尺寸 {SMALL} -> 头部特写")
print(f"  大尺寸 {BIG} -> 全身")

# 预览对比
head.resize((256, 256), Image.LANCZOS).save(r"F:\奶块中枢\src\app_icon_head.png")
full.resize((256, 256), Image.LANCZOS).save(r"F:\奶块中枢\src\app_icon_full.png")
print("预览已保存")
