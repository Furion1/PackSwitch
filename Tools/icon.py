"""Draws App/app.ico: the pixel sphere breaking apart. Each size gets its own dot grid so it stays sharp."""
import math, sys
from PIL import Image, ImageDraw

ICE, BASE, S = (205, 239, 241), (20, 21, 25), 8  # S: supersampling for the rounded corners

# size: (dots across the sphere, dot pitch in px, dot size in px, sphere left, sphere top)
LAYOUT = {256: (13, 14, 11, 26, 48), 128: (13, 7, 5, 13, 24), 64: (9, 5, 4, 6, 12), 48: (9, 4, 3, 4, 8), 32: (7, 3, 2, 4, 7), 24: (5, 3, 2, 4, 6), 16: (5, 2, 2, 2, 4)}

def draw(size):
    n, pitch, dot, left, top = LAYOUT[size]
    big = Image.new("RGBA", (size * S, size * S), (0, 0, 0, 0))
    d = ImageDraw.Draw(big)
    d.rounded_rectangle([0, 0, size * S - 1, size * S - 1], int(size * S * 0.235), fill=BASE + (255,))
    im = big.resize((size, size), Image.LANCZOS)
    d = ImageDraw.Draw(im)
    lx, ly, lz = -0.55, -0.55, 0.63
    def put(col, row, v):
        x, y = left + round(col * pitch), top + round(row * pitch)
        if x < 0 or y < 0 or x + dot > size or y + dot > size: return
        c = tuple(int(b + (i - b) * v) for i, b in zip(ICE, BASE))
        if size >= 128: d.rounded_rectangle([x, y, x + dot - 1, y + dot - 1], max(1, dot // 5), fill=c + (255,))
        else: d.rectangle([x, y, x + dot - 1, y + dot - 1], fill=c + (255,))
    for row in range(n):
        for col in range(n):
            x, y = (col + .5) / n * 2 - 1, (row + .5) / n * 2 - 1
            r = x * x + y * y
            if r > 1.02: continue
            # The upper right side has flown away.
            if x - y > 1.05: continue
            lit = max(0, x * lx + y * ly + math.sqrt(max(0, 1 - r)) * lz)
            put(col, row, min(1, 0.30 + 0.85 * lit))
    # Loose pixels, in units of the sphere's width.
    loose = [(.80, .10, .95), (.96, .22, .8), (.92, -.06, .75), (1.10, .04, .6), (1.14, .26, .45)]
    for x, y, v in loose[:5 if size >= 48 else 3]: put(round(x * n), round(y * n), v)
    return im

ims = [draw(s) for s in sorted(LAYOUT, reverse=True)]
ims[0].save("App/app.ico", sizes=[i.size for i in ims], append_images=ims[1:])
if len(sys.argv) > 1:
    sheet = Image.new("RGB", (980, 300), (60, 62, 68)); x = 16
    for i in ims: sheet.paste(i, (x, 20), i); x += i.width + 16
    x = 620
    for i in ims[-3:]: z = i.resize((i.width * 4, i.height * 4), Image.NEAREST); sheet.paste(z, (x, 130), z); x += z.width + 12
    sheet.save(sys.argv[1])
