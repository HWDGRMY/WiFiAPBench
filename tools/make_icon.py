# -*- coding: utf-8 -*-
"""生成 WiFiAutoSelect 的图标（蓝青渐变圆角底 + 白色 Wi-Fi 波纹 + 金色星标）"""
import math
import numpy as np
from PIL import Image, ImageDraw

S = 1024
SS = 4  # supersample factor for drawing
W = S * SS

# ---------- 1. 渐变圆角底 ----------
def make_gradient(size):
    y, x = np.mgrid[0:size, 0:size].astype(np.float32)
    t = (x + y) / (2.0 * size)
    # #2563EB -> #22D3EE
    r = 0x25 + (0x22 - 0x25) * t
    g = 0x63 + (0x83 - 0x63) * t
    b = 0xEB + (0xEE - 0xEB) * t
    arr = np.stack([r, g, b], axis=-1).astype(np.uint8)
    return Image.fromarray(arr, "RGB").convert("RGBA")

bg = make_gradient(W)

mask = Image.new("L", (W, W), 0)
md = ImageDraw.Draw(mask)
rad = int(0.225 * W)
md.rounded_rectangle([0, 0, W - 1, W - 1], radius=rad, fill=255)

base = Image.new("RGBA", (W, W), (0, 0, 0, 0))
base.paste(bg, (0, 0), mask)

d = ImageDraw.Draw(base)

# subtle top-left highlight (soft white wash)
hl = Image.new("RGBA", (W, W), (0, 0, 0, 0))
hd = ImageDraw.Draw(hl)
hd.ellipse([-0.35 * W, -0.55 * W, 0.75 * W, 0.45 * W], fill=(255, 255, 255, 38))
base.alpha_composite(hl)

# ---------- 2. 白色 Wi-Fi 波纹 ----------
cx, cy = 0.43 * W, 0.74 * W          # 圆心（信号发射点）

def arc_round(draw, cx, cy, r, a0, a1, width, fill):
    box = [cx - r, cy - r, cx + r, cy + r]
    draw.arc(box, a0, a1, fill=fill, width=width)
    # 圆头端点
    for a in (a0, a1):
        ax = cx + r * math.cos(math.radians(a))
        ay = cy + r * math.sin(math.radians(a))
        hw = width / 2.0
        draw.ellipse([ax - hw, ay - hw, ax + hw, ay + hw], fill=fill)

WHITE = (255, 255, 255, 255)

# 圆点
dot_r = 0.072 * W
d.ellipse([cx - dot_r, cy - dot_r, cx + dot_r, cy + dot_r], fill=WHITE)

# 三条波纹（朝上 225° -> 315°）
for rr, wd in ((0.16, 0.08), (0.29, 0.08), (0.42, 0.08)):
    arc_round(d, cx, cy, rr * W, 225, 315, int(wd * W), WHITE)

# ---------- 3. 金色星标（“选优”） ----------
def star_points(cx, cy, r_out, r_in, n=5, rot=-90):
    pts = []
    for i in range(n * 2):
        r = r_out if i % 2 == 0 else r_in
        a = math.radians(rot + i * 180.0 / n)
        pts.append((cx + r * math.cos(a), cy + r * math.sin(a)))
    return pts

sx, sy = 0.79 * W, 0.21 * W
badge_r = 0.17 * W
# 白色圆形徽章底
d.ellipse([sx - badge_r, sy - badge_r, sx + badge_r, sy + badge_r], fill=(255, 255, 255, 245))
# 金色五角星
d.polygon(star_points(sx, sy, 0.12 * W, 0.052 * W), fill=(250, 190, 20, 255))

# ---------- 4. 收尾：细白边 + 高光 ----------
border = Image.new("RGBA", (W, W), (0, 0, 0, 0))
bd = ImageDraw.Draw(border)
bd.rounded_rectangle([3, 3, W - 4, W - 4], radius=rad - 3, outline=(255, 255, 255, 90), width=int(0.018 * W))
base.alpha_composite(border)

# 外圈浅阴影（圆角外）
# 缩回 1024
out = base.resize((S, S), Image.LANCZOS)
out.save(r"F:\PycharmProjects\WiFiAutoSelect\docs\icon_preview.png")
out.resize((512, 512), Image.LANCZOS).save(r"F:\PycharmProjects\WiFiAutoSelect\docs\icon_512.png")

# 多尺寸 ICO
ico_src = out.resize((256, 256), Image.LANCZOS)
ico_src.save(
    r"F:\PycharmProjects\WiFiAutoSelect\src\app.ico",
    format="ICO",
    sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)],
)
print("icon written")
