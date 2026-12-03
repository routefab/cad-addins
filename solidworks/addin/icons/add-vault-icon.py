# -*- coding: utf-8 -*-
"""Adds the "Vault" button image (a drawer cabinet, drawn like the settings gear: dark grey on the transparent grey)
as the third image of the toolbar strips toolbar16/24/32/48.bmp. Run once from this folder: python add-vault-icon.py
A strip that already has three images is left alone. Needs Pillow."""
from PIL import Image, ImageDraw

BG = (192, 192, 192)      # SolidWorks treats this grey as transparent
INK = (68, 68, 68)


def cabinet(size):
    k = 8                                             # drawn 8 times larger, then scaled down for smooth edges
    s = size * k
    im = Image.new("RGB", (s, s), BG)
    d = ImageDraw.Draw(im)
    m = s * 0.14                                      # margin
    d.rounded_rectangle([m, m, s - m, s - m], radius=s * 0.07, fill=INK)
    gap = s * 0.055
    inner = m + gap
    mid = s / 2
    for top, bottom in ((inner, mid - gap / 2), (mid + gap / 2, s - inner)):   # two drawers
        d.rectangle([inner, top, s - inner, bottom], fill=BG)
        h = (bottom - top)
        d.rounded_rectangle([s * 0.38, top + h * 0.36, s * 0.62, top + h * 0.64], radius=s * 0.02, fill=INK)   # handle
    return im.resize((size, size), Image.LANCZOS)


for size in (16, 24, 32, 48):
    name = "toolbar%d.bmp" % size
    strip = Image.open(name).convert("RGB")
    if strip.width >= size * 3:
        print(name, "already has three images")
        continue
    out = Image.new("RGB", (size * 3, size), BG)
    out.paste(strip, (0, 0))
    out.paste(cabinet(size), (size * 2, 0))
    out.save(name)
    print(name, "->", out.size)
