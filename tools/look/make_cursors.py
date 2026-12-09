"""CuteOS cursor set - minimal, premium (original art, drawn here).

Small (75% of a standard cursor), clean white silhouettes with a thin graphite outline (CuteTool Theme.Bg family) and a soft,
small shadow, so every cursor reads on dark and light backgrounds. One stroke weight, one
shadow, one grid for every role. Only the busy/working spinners animate (a thin arc).
Every cursor ships at 32/48/64/96/128 px (.ani at 32-96) for any cursor size / DPI.
Usage: python3 make_cursors.py OUTDIR
"""
import math, struct, sys, os
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage

U = 16                 # master pixels per design unit
G = 32                 # design grid (units)
M = G * U              # master canvas 512 px
WHITE = np.array([255, 255, 255], np.float32)
INK = np.array([24, 22, 29], np.float32)        # CuteTool Theme.Panel - outline and details
FONT = '/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf'
SIZES = [32, 48, 64, 96, 128]
ANI_SIZES = [32, 48, 64, 96]
OUTLINE = 1.05         # units: 1 px at the 32 px size
SCALE = 0.75           # artwork size vs a standard Windows cursor (shrunk around the hotspot; outline stays 1 px)
PIVOT = (0.0, 0.0)     # hotspot of the cursor being drawn (master px), set by main()


def P(pts):
    return [(x * U, y * U) for x, y in pts]


def mask():
    return Image.new('L', (M, M), 0)


def disc(d, cx, cy, r, v=255):
    d.ellipse([(cx - r) * U, (cy - r) * U, (cx + r) * U, (cy + r) * U], fill=v)


def capsule(d, x1, y1, x2, y2, r, v=255):
    d.line([(x1 * U, y1 * U), (x2 * U, y2 * U)], fill=v, width=int(2 * r * U))
    disc(d, x1, y1, r, v); disc(d, x2, y2, r, v)


def xform(pts, ang, tx, ty, s=1.0):
    c, sn = math.cos(math.radians(ang)), math.sin(math.radians(ang))
    return [(tx + s * (x * c - y * sn), ty + s * (x * sn + y * c)) for x, y in pts]


def render(body, details=()):
    """body: L mask (white). details: L masks painted INK inside the body."""
    if SCALE != 1.0:   # shrink the shapes around the hotspot so the click point does not move
        px, py = PIVOT
        k = 1.0 / SCALE
        aff = (k, 0, px - px * k, 0, k, py - py * k)
        body = body.transform(body.size, Image.AFFINE, aff, resample=Image.BICUBIC)
        details = [d.transform(d.size, Image.AFFINE, aff, resample=Image.BICUBIC) for d in details]
    b = ndimage.gaussian_filter(np.asarray(body, np.float32) / 255.0, 0.35 * U / 8)
    inside = b > 0.5
    dist = ndimage.distance_transform_edt(~inside)
    ring = np.clip(OUTLINE * U + 0.5 - dist, 0.0, 1.0)
    cover = np.maximum(ring, b)
    rgb = INK * (1 - b[..., None]) + WHITE * b[..., None]
    for am in details:
        a = (np.asarray(am, np.float32) / 255.0) * b
        rgb = rgb * (1 - a[..., None]) + INK * a[..., None]
    sh = ndimage.gaussian_filter(cover, sigma=0.75 * U)
    sh = ndimage.shift(sh, (0.7 * U, 0.35 * U), order=1, mode='constant')
    sha = sh * 0.28
    oa = cover + sha * (1 - cover)
    orgb = (rgb * cover[..., None]) / np.maximum(oa[..., None], 1e-6)
    return Image.fromarray(np.dstack([orgb, oa * 255]).clip(0, 255).astype(np.uint8), 'RGBA')


def down(img, n):
    return img.convert('RGBa').resize((n, n), Image.LANCZOS).convert('RGBA')


# ---------------------------------------------------------------- shapes (one grid, one weight)
ARROW = [(3, 2), (3, 23.2), (8.1, 18.6), (11.6, 26.6), (14.9, 25.2), (11.5, 17.4), (18.4, 17.4)]
HS_ARROW = (2.6, 1.4)


def arrow_body(scale=1.0):
    m = mask(); d = ImageDraw.Draw(m)
    d.polygon(P([(3 + (x - 3) * scale, 2 + (y - 2) * scale) for x, y in ARROW]), fill=255)
    return m, d


def arrow():
    m, _ = arrow_body()
    return render(m), HS_ARROW


def badge(d, cx, cy, r):
    disc(d, cx, cy, r)


def help_():
    m, d = arrow_body()
    badge(d, 22.6, 22.6, 5.6)
    a = mask(); da = ImageDraw.Draw(a)
    disc(da, 22.6, 22.6, 4.5)
    q = mask(); dq = ImageDraw.Draw(q)
    dq.text((22.6 * U, 22.9 * U), '?', font=ImageFont.truetype(FONT, int(6.8 * U)), fill=255, anchor='mm')
    a = Image.fromarray((np.asarray(a, np.float32) * (1 - np.asarray(q, np.float32) / 255)).astype(np.uint8))
    return render(m, [a]), HS_ARROW


def ring_body(d, cx, cy, r_out, r_in):
    disc(d, cx, cy, r_out); disc(d, cx, cy, r_in, 0)


def arc_body(d, cx, cy, r1, r2, rot, span=290):
    d.arc([(cx - r2) * U, (cy - r2) * U, (cx + r2) * U, (cy + r2) * U], start=rot, end=rot + span, fill=255, width=int((r2 - r1) * U))
    rr, hw = (r1 + r2) / 2, (r2 - r1) / 2
    for t in (rot, rot + span):
        disc(d, cx + rr * math.cos(math.radians(t)), cy + rr * math.sin(math.radians(t)), hw)


def working(rot):
    m, d = arrow_body()
    arc_body(d, 22.8, 22.8, 2.9, 5.0, rot)
    return render(m), HS_ARROW


def busy(rot):
    m = mask(); d = ImageDraw.Draw(m)
    arc_body(d, 16, 16, 6.0, 8.8, rot)
    return render(m), (16, 16)


def cross():
    m = mask(); d = ImageDraw.Draw(m)
    for x1, y1, x2, y2 in ((4.5, 15.4, 12.8, 16.6), (19.2, 15.4, 27.5, 16.6), (15.4, 4.5, 16.6, 12.8), (15.4, 19.2, 16.6, 27.5)):
        d.rectangle([x1 * U, y1 * U, x2 * U, y2 * U], fill=255)
    return render(m), (16, 16)


def ibeam():
    m = mask(); d = ImageDraw.Draw(m)
    d.rectangle([15.4 * U, 6.4 * U, 16.6 * U, 25.6 * U], fill=255)
    d.rounded_rectangle([12.4 * U, 5.0 * U, 19.6 * U, 6.8 * U], radius=0.9 * U, fill=255)
    d.rounded_rectangle([12.4 * U, 25.2 * U, 19.6 * U, 27.0 * U], radius=0.9 * U, fill=255)
    return render(m), (16, 16)


def pen():
    m = mask(); d = ImageDraw.Draw(m)
    T = lambda pts: P(xform(pts, -45, 4.0, 28.0))
    d.polygon(T([(5.2, -2.3), (23.5, -2.3), (23.5, 2.3), (5.2, 2.3)]), fill=255)
    d.polygon(T([(0, 0), (5.2, -2.3), (5.2, 2.3)]), fill=255)
    a = mask(); da = ImageDraw.Draw(a)
    da.polygon(T([(0, 0), (1.9, -0.85), (1.9, 0.85)]), fill=255)              # graphite tip
    da.polygon(T([(19.6, -2.4), (20.6, -2.4), (20.6, 2.4), (19.6, 2.4)]), fill=255)   # ferrule line
    return render(m, [a]), (3.3, 28.7)


def unavailable():
    m = mask(); d = ImageDraw.Draw(m)
    ring_body(d, 16, 16, 9.6, 6.9)
    d.polygon(P(xform([(-7.2, -1.35), (7.2, -1.35), (7.2, 1.35), (-7.2, 1.35)], 45, 16, 16)), fill=255)
    return render(m), (16, 16)


def dbl_arrow_pts():
    return [(-12, 0), (-6.8, -4.8), (-6.8, -1.25), (6.8, -1.25), (6.8, -4.8), (12, 0), (6.8, 4.8), (6.8, 1.25), (-6.8, 1.25), (-6.8, 4.8)]


def resize(ang):
    m = mask(); d = ImageDraw.Draw(m)
    d.polygon(P(xform(dbl_arrow_pts(), ang, 16, 16)), fill=255)
    return render(m), (16, 16)


def move():
    m = mask(); d = ImageDraw.Draw(m)
    one = [(0, -1.2), (8.2, -1.2), (8.2, -3.7), (12.8, 0), (8.2, 3.7), (8.2, 1.2), (0, 1.2)]
    for ang in (0, 90, 180, 270):
        d.polygon(P(xform(one, ang, 16, 16)), fill=255)
    return render(m), (16, 16)


def uparrow():
    m = mask(); d = ImageDraw.Draw(m)
    d.polygon(P([(16, 3.0), (22.4, 11.2), (17.6, 11.2), (17.6, 28.2), (14.4, 28.2), (14.4, 11.2), (9.6, 11.2)]), fill=255)
    return render(m), (16, 2.0)


def hand():
    """Classic pointing hand, simplified: index finger up, three folded fingers, thumb."""
    m = mask(); d = ImageDraw.Draw(m)
    capsule(d, 12.6, 3.2, 12.6, 15.0, 1.9)                     # index finger
    capsule(d, 16.3, 12.6, 16.3, 16.0, 1.85)                   # folded fingers
    capsule(d, 19.9, 13.6, 19.9, 16.8, 1.8)
    capsule(d, 23.2, 15.2, 23.2, 18.2, 1.7)
    d.rounded_rectangle([10.7 * U, 14.2 * U, 24.9 * U, 27.6 * U], radius=4.2 * U, fill=255)   # palm
    capsule(d, 10.9, 20.6, 7.6, 16.6, 1.75)                    # thumb
    a = mask(); da = ImageDraw.Draw(a)                         # hairline knuckle gaps
    for x in (14.45, 18.1, 21.55):
        da.line([(x * U, 13.6 * U), (x * U, 17.4 * U)], fill=255, width=int(0.42 * U))
    return render(m, [a]), (12.6, 1.6)


def pin():
    m = mask(); d = ImageDraw.Draw(m)
    disc(d, 16, 11.2, 7.4)
    d.polygon(P([(9.3, 13.8), (22.7, 13.8), (16, 28.6)]), fill=255)
    h = mask(); disc(ImageDraw.Draw(h), 16, 11.2, 2.6)
    return render(m, [h]), (16, 29.6)


def person():
    m, d = arrow_body(0.86)
    disc(d, 23.0, 17.4, 3.2)
    d.chord([17.4 * U, 21.8 * U, 28.6 * U, 34.6 * U], start=180, end=360, fill=255)
    d.rectangle([17.4 * U, 28.0 * U, 28.6 * U, 29.6 * U], fill=255)
    a = mask(); da = ImageDraw.Draw(a)
    da.line([(17.4 * U, 21.5 * U), (28.6 * U, 21.5 * U)], fill=255, width=int(0.5 * U))   # neck gap
    return render(m, [a]), (2.4, 1.2)


# ---------------------------------------------------------------- file writers
def cur_bytes(master, hs, sizes):
    datas, ents = [], []
    for n in sizes:
        img = np.asarray(down(master, n))
        bgra = img[::-1, :, [2, 1, 0, 3]].tobytes()
        rowb = ((n + 31) // 32) * 4
        andm = bytearray()
        for y in range(n - 1, -1, -1):
            bits = bytearray(rowb)
            for x in range(n):
                if img[y, x, 3] == 0:
                    bits[x // 8] |= 0x80 >> (x % 8)
            andm += bits
        hdr = struct.pack('<IiiHHIIiiII', 40, n, 2 * n, 1, 32, 0, len(bgra) + len(andm), 0, 0, 0, 0)
        datas.append(hdr + bgra + bytes(andm))
        hx = min(n - 1, max(0, int(round(hs[0] * n / G))))
        hy = min(n - 1, max(0, int(round(hs[1] * n / G))))
        ents.append((n, hx, hy))
    out = struct.pack('<HHH', 0, 2, len(sizes))
    off = 6 + 16 * len(sizes)
    for (n, hx, hy), dat in zip(ents, datas):
        w = 0 if n >= 256 else n
        out += struct.pack('<BBBBHHII', w, w, 0, 0, hx, hy, len(dat), off)
        off += len(dat)
    return out + b''.join(datas)


def chunk(cid, data):
    return cid + struct.pack('<I', len(data)) + data + (b'\0' if len(data) % 2 else b'')


def ani_bytes(frames, rate):
    anih = struct.pack('<9I', 36, len(frames), len(frames), 0, 0, 0, 0, rate, 1)
    info = b'INFO' + chunk(b'INAM', b'CuteOS\0') + chunk(b'IART', b'CuteOS\0')
    fram = b'fram' + b''.join(chunk(b'icon', f) for f in frames)
    body = b'ACON' + chunk(b'LIST', info) + chunk(b'anih', anih) + chunk(b'LIST', fram)
    return b'RIFF' + struct.pack('<I', len(body)) + body


STATIC = {
    'arrow.cur': arrow, 'help.cur': help_, 'cross.cur': cross, 'text.cur': ibeam, 'pen.cur': pen,
    'unavailable.cur': unavailable, 'vert.cur': lambda: resize(90), 'horz.cur': lambda: resize(0),
    'dgn1.cur': lambda: resize(45), 'dgn2.cur': lambda: resize(-45), 'move.cur': move,
    'alternate.cur': uparrow, 'link.cur': hand, 'pin.cur': pin, 'person.cur': person,
}
FRAMES, RATE = 12, 5      # 12 frames x 5 jiffies = 1 s per turn


def main(out):
    global PIVOT
    os.makedirs(out, exist_ok=True)
    previews = {}
    for name, fn in STATIC.items():
        _, hs = fn()
        PIVOT = (hs[0] * U, hs[1] * U)
        img, hs = fn()
        open(os.path.join(out, name), 'wb').write(cur_bytes(img, hs, SIZES))
        previews[name] = img
        print('wrote', name)
    for name, fn in (('busy.ani', busy), ('working.ani', working)):
        frames = []
        _, hs = fn(0)
        PIVOT = (hs[0] * U, hs[1] * U)
        for i in range(FRAMES):
            img, hs = fn(i * 360 / FRAMES)
            frames.append(cur_bytes(img, hs, ANI_SIZES))
            if i == 0:
                previews[name] = img
        open(os.path.join(out, name), 'wb').write(ani_bytes(frames, RATE))
        print('wrote', name)
    # preview sheet: every cursor at 64 px on a light and a dark strip
    names = list(previews)
    cell = 88
    sheet = Image.new('RGB', (cell * len(names), cell * 2 + 24), (255, 255, 255))
    dr = ImageDraw.Draw(sheet)
    dr.rectangle([0, cell, sheet.width, cell * 2], fill=(24, 22, 30))
    fnt = ImageFont.truetype(FONT, 11)
    for i, n in enumerate(names):
        im = down(previews[n], 64)
        for row in (0, 1):
            sheet.paste(im, (i * cell + 12, row * cell + 12), im)
        dr.text((i * cell + cell // 2, cell * 2 + 12), n.split('.')[0], font=fnt, fill=(60, 60, 70), anchor='mm')
    sheet.save(os.path.join(os.path.dirname(out.rstrip('/')) or '.', 'cursor-preview.png'))
    print('preview saved')


if __name__ == '__main__':
    main(sys.argv[1])
