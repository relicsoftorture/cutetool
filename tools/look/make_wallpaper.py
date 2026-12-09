"""CuteOS wallpaper (abstract, no characters) - CuteTool palette on graphite.
Dark left side for desktop icons, soft lavender / mauve light on the right, restrained
four-point sparkles (CuteTool emblem shape), fine grain against banding. 3840x2160 PNG.
Usage: python3 make_wallpaper.py OUT.png
"""
import sys
import numpy as np
from PIL import Image
from scipy import ndimage

W, H = 3840, 2160
BG = np.array([12, 11, 16], np.float32)          # Theme.Bg
PANEL = np.array([24, 22, 29], np.float32)       # Theme.Panel
ACC = np.array([190, 169, 199], np.float32)      # Theme.Accent
ACC2 = np.array([211, 174, 202], np.float32)     # Theme.Accent2
LOW = np.array([165, 148, 178], np.float32)      # Theme.Low
rng = np.random.default_rng(7)

y, x = np.mgrid[0:H, 0:W].astype(np.float32)
u, v = x / W, y / H


def glow(cx, cy, rx, ry, power=2.0):
    d = ((u - cx) / rx) ** 2 + ((v - cy) / ry) ** 2
    return np.exp(-d * power)


img = np.broadcast_to(BG, (H, W, 3)).copy()
# gentle vertical lift toward the panel tone
img += (PANEL - BG) * (0.55 * (1 - v) * u ** 1.4)[..., None]
# main light: lavender from the upper right, mauve-pink lower right, faint low glow on the left edge
img += ACC * (0.20 * glow(0.80, 0.30, 0.42, 0.55))[..., None]
img += ACC2 * (0.12 * glow(0.92, 0.82, 0.30, 0.38))[..., None]
img += LOW * (0.05 * glow(0.15, 1.05, 0.35, 0.30))[..., None]
# soft diagonal light sweep (a ribbon of light, very faint)
band = np.exp(-((v - (1.25 - 1.05 * u)) / 0.085) ** 2) * np.clip((u - 0.35) / 0.4, 0, 1)
img += ACC * (0.06 * band)[..., None]
band2 = np.exp(-((v - (1.42 - 1.05 * u)) / 0.035) ** 2) * np.clip((u - 0.45) / 0.35, 0, 1)
img += ACC2 * (0.045 * band2)[..., None]
# vignette
img *= (1 - 0.35 * (((u - 0.62) / 0.9) ** 2 + ((v - 0.45) / 0.8) ** 2)).clip(0.55, 1)[..., None]


def sparkle_mask(size, p=0.52):
    """four-point sparkle: |x|^p + |y|^p <= 1 (concave sides), 4x supersampled"""
    ss = 4
    n = size * ss
    yy, xx = np.mgrid[0:n, 0:n].astype(np.float32)
    xx = (xx + 0.5) / n * 2 - 1
    yy = (yy + 0.5) / n * 2 - 1
    m = (np.abs(xx) ** p + np.abs(yy) ** p <= 1).astype(np.float32)
    return m.reshape(size, ss, size, ss).mean(axis=(1, 3))


def put_sparkle(cx, cy, size, col, alpha, halo=0.0):
    global img
    m = sparkle_mask(size)
    x0, y0 = int(cx - size / 2), int(cy - size / 2)
    if halo > 0:
        g = np.zeros((H, W), np.float32)
        g[max(0, y0):y0 + size, max(0, x0):x0 + size] = m[max(0, -y0):, max(0, -x0):][:min(size, H - y0), :min(size, W - x0)]
        g = ndimage.gaussian_filter(g, size * 0.35)
        img += col * (halo * g / max(g.max(), 1e-6))[..., None]
    sub = img[y0:y0 + size, x0:x0 + size]
    a = (alpha * m)[..., None]
    sub[:] = sub * (1 - a) + col * a


# one emblem-sized sparkle in the light, a few small ones around it - restrained
put_sparkle(2930, 760, 300, ACC, 0.85, halo=0.10)
put_sparkle(3270, 520, 96, ACC2, 0.70, halo=0.05)
put_sparkle(2620, 1080, 64, LOW, 0.55)
put_sparkle(3420, 1180, 44, ACC, 0.45)
put_sparkle(2440, 430, 36, ACC2, 0.35)
put_sparkle(3060, 1500, 30, LOW, 0.30)
# dust: tiny soft points, sparse, fading out to the left
n = 260
px = rng.uniform(0.38, 0.99, n) * W
py = rng.uniform(0.05, 0.95, n) * H
dust = np.zeros((H, W), np.float32)
for cx, cy in zip(px.astype(int), py.astype(int)):
    dust[cy, cx] = rng.uniform(0.3, 1.0) * ((cx / W - 0.38) / 0.6) ** 1.5
dust = ndimage.gaussian_filter(dust, 1.6) * 9
img += ACC2 * (0.5 * dust.clip(0, 1))[..., None]

# fine grain + dither so the dark gradients never band
img += rng.normal(0, 1.1, (H, W, 1)).astype(np.float32)
img += rng.uniform(-0.5, 0.5, (H, W, 3)).astype(np.float32)
Image.fromarray(img.clip(0, 255).astype(np.uint8), 'RGB').save(sys.argv[1], optimize=True)
print('saved', sys.argv[1])
