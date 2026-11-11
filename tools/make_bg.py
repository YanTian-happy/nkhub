# -*- coding: utf-8 -*-
"""把背景图旋转为横向（90°），输出 src\\app_bg.jpg"""
import os
from PIL import Image, ImageEnhance

SRC = r"C:\Users\Administrator\.dsh\attachments\v1\objects\bc\bc694b7e3cd0dbab5240ea868e9011d401b0c3f892e88ba3155c67359dfc5e83"
OUT = r"F:\奶块中枢\src\app_bg.jpg"

img = Image.open(SRC).convert("RGB")
print(f"原图: {img.size}")

# 顺时针旋转 90° → 竖图变横图
rot = img.rotate(-90, expand=True)
print(f"旋转后: {rot.size}")

# 横向背景宽 1400 足够（CSS cover 会再缩放）
w = 1400
h = int(rot.height * w / rot.width)
rot2 = rot.resize((w, h), Image.LANCZOS)

# 压暗，避免抢 UI 注意力
rot2 = ImageEnhance.Brightness(rot2).enhance(0.72)
rot2 = ImageEnhance.Color(rot2).enhance(0.85)

rot2.save(OUT, format="JPEG", quality=82, optimize=True, progressive=True)
print(f"输出: {OUT}  {rot2.size}  {os.path.getsize(OUT)/1024:.0f} KB")
