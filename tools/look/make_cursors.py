"""CuteOS cursor set generator (original art, drawn here).

White body, pink -> violet gradient outline, soft shadow. Link cursor is a paw with
pink beans; busy / working are animated (.ani). Every cursor ships at 32/48/64/96/128 px
(.ani at 32-96) so it stays sharp at any Windows cursor size / display scaling.
Usage: python3 make_cursors.py OUTDIR
"""
import math, struct, sys, os
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage

U = 16                 # master pixels per design unit
G = 32                 # design grid (units)
M = G * U              # master canvas 512 px
PINK = np.array([255, 90, 160], np.float32)
VIOLET = np.array([155, 92, 255], np.float32)
WHITE = np.array([255, 255, 255], np.float32)
DEEP = np.array([110, 52, 210], np.float32)
FONT = '/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf'
SIZES = [32, 48, 64, 96, 128]
ANI_SIZES = [32, 48, 64, 96]

YY, XX = np.mgrid[0:M, 0:M].astype(np.float32)
GRAD = (PINK * (1 - ((XX + YY) / (2 * M))[..., None]) + VIOLET * ((XX + YY) / (2 * M))[..., None])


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


def render(body, accents=(), outline=1.5):
    """body: L mask (white area). accents: list of (L mask, colour) painted inside, in order.
    colour = 3-vector or (M,M,3) array."""
    b = np.asarray(body, np.float32) / 255.0
    inside = b > 0.5
    dist = ndimage.distance_transform_edt(~inside)
    ring = np.clip(outline * U + 0.5 - dist, 0.0, 1.0)
    cover = np.maximum(ring, b)
    rgb = GRAD * (1 - b[..., None]) + WHITE * b[..., None]
    for am, col in accents:
        a = (np.asarray(am, np.float32) / 255.0) * b
        col = np.asarray(col, np.float32)
        rgb = rgb * (1 - a[..., None]) + (col if col.ndim == 3 else col[None, None, :]) * a[..., None]
    sh = ndimage.gaussian_filter(cover, sigma=1.0 * U)
    sh = ndimage.shift(sh, (1.0 * U, 0.6 * U), order=1, mode='constant')
    sha = sh * 0.40
    oa = cover + sha * (1 - cover)
    orgb = (rgb * cover[..., None]) / np.maximum(oa[..., None], 1e-6)
    img = np.dstack([orgb, oa * 255]).clip(0, 255).astype(np.uint8)
    return Image.fromarray(img, 'RGBA')


def down(img, n):
    return img.convert('RGBa').resize((n, n), Image.LANCZOS).convert('RGBA')


# ---------------------------------------------------------------- shapes
ARROW = [(3, 2), (3, 24), (8.6, 19.2), (12.2, 27.6), (16.0, 26.0), (12.4, 17.8), (19.6, 17.8)]


def arrow_body(scale=1.0):
    m = mask(); d = ImageDraw.Draw(m)
    pts = [(3 + (x - 3) * scale, 2 + (y - 2) * scale) for x, y in ARROW]
    d.polygon(P(pts), fill=255)
    return m, d


def arrow():
    m, _ = arrow_body()
    return render(m), (2.2, 1.2)


def help_():
    m, d = arrow_body()
    disc(d, 23.6, 22.6, 6.8)
    a1 = mask(); disc(ImageDraw.Draw(a1), 23.6, 22.6, 5.4)
    a2 = mask(); dd = ImageDraw.Draw(a2)
    f = ImageFont.truetype(FONT, int(8.6 * U))
    dd.text((23.6 * U, 22.9 * U), '?', font=f, fill=255, anchor='mm')
    return render(m, [(a1, PINK), (a2, WHITE)]), (2.2, 1.2)


def conic(cx, cy, rot):
    ang = (np.degrees(np.arctan2(YY - cy * U, XX - cx * U)) - rot) % 360 / 360.0
    return PINK * (1 - ang[..., None]) + VIOLET * ang[..., None]


def spinner_accent(cx, cy, r1, r2, rot, span=280):
    a = mask(); d = ImageDraw.Draw(a)
    d.arc([(cx - r2) * U, (cy - r2) * U, (cx + r2) * U, (cy + r2) * U], start=rot, end=rot + span, fill=255, width=int((r2 - r1) * U))
    # round the two arc ends
    for t in (rot, rot + span):
        rr = (r1 + r2) / 2; hw = (r2 - r1) / 2
        disc(d, cx + rr * math.cos(math.radians(t)), cy + rr * math.sin(math.radians(t)), hw)
    return a


def paw_accent(d, cx, cy, s):
    disc(d, cx, cy + 1.2 * s, 2.3 * s)
    for dx, dy in ((-2.6, -1.6), (-0.9, -3.2), (0.9, -3.2), (2.6, -1.6)):
        disc(d, cx + dx * s, cy + dy * s, 1.05 * s)


def working(rot):
    m, d = arrow_body()
    disc(d, 24.2, 24.2, 6.6)
    a = spinner_accent(24.2, 24.2, 3.2, 5.3, rot)
    return render(m, [(a, conic(24.2, 24.2, rot))]), (2.2, 1.2)


def busy(rot):
    m = mask(); d = ImageDraw.Draw(m)
    disc(d, 16, 16, 11.2)
    a = spinner_accent(16, 16, 7.4, 9.8, rot)
    p = mask(); paw_accent(ImageDraw.Draw(p), 16, 16.2, 1.25)
    return render(m, [(a, conic(16, 16, rot)), (p, PINK)]), (16, 16)


def cross():
    m = mask(); d = ImageDraw.Draw(m)
    for x1, y1, x2, y2 in ((3.5, 15.2, 12.6, 16.8), (19.4, 15.2, 28.5, 16.8), (15.2, 3.5, 16.8, 12.6), (15.2, 19.4, 16.8, 28.5)):
        d.rectangle([x1 * U, y1 * U, x2 * U, y2 * U], fill=255)
    disc(d, 16, 16, 1.9)
    a = mask(); disc(ImageDraw.Draw(a), 16, 16, 1.3)
    return render(m, [(a, PINK)], outline=1.3), (16, 16)


def ibeam():
    m = mask(); d = ImageDraw.Draw(m)
    d.rounded_rectangle([15.0 * U, 6.0 * U, 17.0 * U, 26.0 * U], radius=0.6 * U, fill=255)
    d.rounded_rectangle([11.4 * U, 4.4 * U, 20.6 * U, 6.6 * U], radius=1.1 * U, fill=255)
    d.rounded_rectangle([11.4 * U, 25.4 * U, 20.6 * U, 27.6 * U], radius=1.1 * U, fill=255)
    return render(m, outline=1.3), (16, 16)


def pen():
    m = mask(); d = ImageDraw.Draw(m)
    body = [(5, -2.6), (22, -2.6), (22, 2.6), (5, 2.6)]
    cone = [(0, 0), (5, -2.6), (5, 2.6)]
    T = lambda pts: P(xform(pts, -45, 4.2, 27.8))
    d.polygon(T(body), fill=255); d.polygon(T(cone), fill=255)
    capsule(d, *xform([(22, 0)], -45, 4.2, 27.8)[0], *xform([(25.2, 0)], -45, 4.2, 27.8)[0], 2.6)
    a1 = mask(); d1 = ImageDraw.Draw(a1); d1.polygon(T([(6.2, -1.6), (19.6, -1.6), (19.6, 1.6), (6.2, 1.6)]), fill=255)
    a2 = mask(); d2 = ImageDraw.Draw(a2)
    capsule(d2, *xform([(23.2, 0)], -45, 4.2, 27.8)[0], *xform([(25.2, 0)], -45, 4.2, 27.8)[0], 1.6)
    a3 = mask(); d3 = ImageDraw.Draw(a3); d3.polygon(T([(0, 0), (1.9, -1.0), (1.9, 1.0)]), fill=255)
    return render(m, [(a1, PINK), (a2, VIOLET), (a3, DEEP)]), (3.4, 28.6)


def unavailable():
    m = mask(); d = ImageDraw.Draw(m)
    disc(d, 16, 16, 11.0); disc(d, 16, 16, 7.0, 0)
    bar = xform([(-9, -2.0), (9, -2.0), (9, 2.0), (-9, 2.0)], 45, 16, 16)
    d.polygon(P(bar), fill=255)
    a = mask(); da = ImageDraw.Draw(a)
    disc(da, 16, 16, 9.9); disc(da, 16, 16, 8.1, 0)
    da.polygon(P(xform([(-8.4, -0.9), (8.4, -0.9), (8.4, 0.9), (-8.4, 0.9)], 45, 16, 16)), fill=255)
    return render(m, [(a, PINK)]), (16, 16)


def dbl_arrow_pts():
    return [(-12.5, 0), (-6.8, -5.2), (-6.8, -1.5), (6.8, -1.5), (6.8, -5.2), (12.5, 0), (6.8, 5.2), (6.8, 1.5), (-6.8, 1.5), (-6.8, 5.2)]


def resize(ang):
    m = mask(); d = ImageDraw.Draw(m)
    d.polygon(P(xform(dbl_arrow_pts(), ang, 16, 16)), fill=255)
    return render(m), (16, 16)


def move():
    m = mask(); d = ImageDraw.Draw(m)
    one = [(0, -1.3), (8.4, -1.3), (8.4, -4.0), (13.4, 0), (8.4, 4.0), (8.4, 1.3), (0, 1.3)]
    for ang in (0, 90, 180, 270):
        d.polygon(P(xform(one, ang, 16, 16)), fill=255)
    disc(d, 16, 16, 3.0)
    a = mask(); disc(ImageDraw.Draw(a), 16, 16, 1.7)
    return render(m, [(a, PINK)]), (16, 16)


def uparrow():
    m = mask(); d = ImageDraw.Draw(m)
    d.polygon(P([(16, 2.6), (23.2, 11.6), (18.0, 11.6), (18.0, 28.6), (14.0, 28.6), (14.0, 11.6), (8.8, 11.6)]), fill=255)
    return render(m), (16, 1.6)


def paw_link():
    m = mask(); d = ImageDraw.Draw(m)
    d.ellipse([9.0 * U, 16.0 * U, 23.4 * U, 28.4 * U], fill=255)            # palm
    disc(d, 8.4, 15.2, 2.8)                                                 # outer toe
    capsule(d, 13.0, 4.4, 13.0, 12.4, 2.8)                                  # pointing toe (hotspot)
    disc(d, 18.8, 11.0, 2.9)
    disc(d, 23.6, 15.2, 2.8)
    a = mask(); da = ImageDraw.Draw(a)
    da.ellipse([11.6 * U, 19.0 * U, 20.8 * U, 26.6 * U], fill=255)          # palm bean
    disc(da, 8.4, 15.4, 1.6); disc(da, 13.0, 5.4, 1.6); disc(da, 18.8, 11.2, 1.7); disc(da, 23.6, 15.4, 1.6)
    return render(m, [(a, PINK)]), (13.0, 1.4)


def pin():
    m = mask(); d = ImageDraw.Draw(m)
    disc(d, 16, 11, 8.0)
    d.polygon(P([(8.6, 14.0), (23.4, 14.0), (16, 29.4)]), fill=255)
    a = mask(); da = ImageDraw.Draw(a)
    disc(da, 16, 11, 6.6); da.polygon(P([(9.9, 13.6), (22.1, 13.6), (16, 26.8)]), fill=255)
    h = mask(); disc(ImageDraw.Draw(h), 16, 11, 2.8)
    return render(m, [(a, PINK), (h, WHITE)]), (16, 30.4)


def person():
    m, d = arrow_body(0.82)
    disc(d, 23.4, 16.8, 3.5)
    d.chord([17.0 * U, 21.0 * U, 29.8 * U, 35.0 * U], start=180, end=360, fill=255)
    d.rectangle([17.0 * U, 27.6 * U, 29.8 * U, 29.6 * U], fill=255)
    a = mask(); da = ImageDraw.Draw(a)
    disc(da, 23.4, 16.8, 2.4)
    da.chord([18.3 * U, 22.3 * U, 28.5 * U, 33.7 * U], start=180, end=360, fill=255)
    da.rectangle([18.3 * U, 27.6 * U, 28.5 * U, 28.4 * U], fill=255)
    return render(m, [(a, PINK)]), (2.0, 1.0)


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
    'alternate.cur': uparrow, 'link.cur': paw_link, 'pin.cur': pin, 'person.cur': person,
}
FRAMES, RATE = 12, 5      # 12 frames x 5 jiffies = 1 s per turn


def main(out):
    os.makedirs(out, exist_ok=True)
    previews = {}
    for name, fn in STATIC.items():
        img, hs = fn()
        open(os.path.join(out, name), 'wb').write(cur_bytes(img, hs, SIZES))
        previews[name] = img
        print('wrote', name)
    for name, fn in (('busy.ani', busy), ('working.ani', working)):
        frames = []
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
