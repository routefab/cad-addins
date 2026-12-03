# -*- coding: utf-8 -*-
"""Makes vaulttab.bmp - the picture of the "RouteFab Vault" tab in the SolidWorks task pane: the UCASE symbol alone,
with no tile behind it. Run from this folder: python make-vault-tab-icon.py [preview.png]. Needs Pillow.

What the task pane does with a picture (measured on SolidWorks 2016 from a screenshot of main16.bmp):
  - pure white (255,255,255) is the see-through colour; every other colour is drawn as it is - also the grey
    (192,192,192) that is see-through on the toolbar, and the almost-white of a smoothed edge;
  - the picture must be 16 wide and 18 high: a 16 x 16 one gets two black rows under it.
So the symbol is drawn in one dark ink on pure white, and its edge is smoothed towards the tab's own colour (the
picked tab is 247 grey, the others 212), never towards white - a white fringe would show on every tab."""
import sys
from PIL import Image, ImageFilter

THICKEN = 5           # odd; how much the strokes grow, in eighths of a pixel
W, H = 16, 18
INK = (58, 58, 58)
EDGE = 229            # between the two tab colours: the smoothed edge is right on neither, and wrong on neither
CUT = 0.22            # a pixel covered less than this stays see-through


def tab_icon():
    symbol = Image.open("../../../branding/ucase-symbol.png").convert("RGBA")
    alpha = symbol.getchannel("A")
    alpha = alpha.crop(alpha.getbbox())
    side, k = 16, 8
    scale = min(side / alpha.width, side / alpha.height)
    # the strokes of the symbol are hair-thin at 16 pixels: they are thickened at 8 times the size, then scaled down
    big = alpha.resize((max(1, round(alpha.width * scale * k)), max(1, round(alpha.height * scale * k))), Image.LANCZOS).filter(ImageFilter.MaxFilter(THICKEN))
    small = big.resize((max(1, round(big.width / k)), max(1, round(big.height / k))), Image.BOX)
    cover = Image.new("L", (W, H), 0)
    cover.paste(small, ((W - small.width) // 2, (H - small.height) // 2))
    out = Image.new("RGB", (W, H), (255, 255, 255))
    for y in range(H):
        for x in range(W):
            a = min(1.0, cover.getpixel((x, y)) / 255 * 1.35)      # thin strokes keep their weight at this size
            if a < CUT:
                continue
            c = tuple(round(INK[i] * a + EDGE * (1 - a)) for i in range(3))
            out.putpixel((x, y), (254, 254, 254) if c == (255, 255, 255) else c)
    return out


icon = tab_icon()
icon.save("vaulttab.bmp")
print("vaulttab.bmp", icon.size, "see-through pixels:", sum(1 for y in range(H) for x in range(W) if icon.getpixel((x, y)) == (255, 255, 255)), "of", W * H)
if len(sys.argv) > 1:
    # how it looks on the picked tab and on another tab, 12 times larger
    k = 12
    sheet = Image.new("RGB", ((W + 8) * 2 * k, (H + 8) * k), (131, 131, 131))
    for i, tab in enumerate(((247, 247, 247), (212, 212, 212))):
        cell = Image.new("RGB", (W + 8, H + 8), tab)
        for y in range(H):
            for x in range(W):
                p = icon.getpixel((x, y))
                if p != (255, 255, 255):
                    cell.putpixel((x + 4, y + 4), p)
        sheet.paste(cell.resize((cell.width * k, cell.height * k), Image.NEAREST), (i * (W + 8) * k, 0))
    sheet.save(sys.argv[1])
    print("preview:", sys.argv[1])
