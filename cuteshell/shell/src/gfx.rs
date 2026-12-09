// Pixel + GDI helpers (premultiplied BGRA in u32), shared design with the CuteOS dock.
#![allow(dead_code)]
use crate::win::*;
use std::ffi::c_void;

// ---------------------------------------------------------------- pixels (premultiplied BGRA in u32)
#[derive(Clone)]
pub struct Img { pub w: i32, pub h: i32, pub px: Vec<u32> }


pub fn pm(c: [f32; 3], a: f32) -> u32 {
    let a = a.clamp(0.0, 1.0);
    let ch = |v: f32| ((v * a) + 0.5).clamp(0.0, 255.0) as u32;
    (((a * 255.0 + 0.5) as u32) << 24) | (ch(c[0]) << 16) | (ch(c[1]) << 8) | ch(c[2])
}
pub fn over(d: u32, s: u32) -> u32 {
    let sa = s >> 24;
    if sa == 255 { return s; }
    if sa == 0 { return d; }
    let inv = 255 - sa;
    let mut out = 0u32;
    for sh in [0u32, 8, 16, 24] {
        let v = ((s >> sh) & 255) + ((((d >> sh) & 255) * inv + 127) / 255);
        out |= v.min(255) << sh;
    }
    out
}
pub fn scale_px(p: u32, k: f32) -> u32 {
    if k >= 1.0 { return p; }
    let mut out = 0u32;
    for sh in [0u32, 8, 16, 24] { out |= ((((p >> sh) & 255) as f32 * k + 0.5) as u32).min(255) << sh; }
    out
}
pub fn lerp3(a: [f32; 3], b: [f32; 3], t: f32) -> [f32; 3] { [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t] }
pub fn smooth(e0: f32, e1: f32, x: f32) -> f32 { let t = ((x - e0) / (e1 - e0)).clamp(0.0, 1.0); t * t * (3.0 - 2.0 * t) }
pub fn sd_rrect(px: f32, py: f32, cx: f32, cy: f32, hx: f32, hy: f32, r: f32) -> f32 {
    let qx = (px - cx).abs() - (hx - r);
    let qy = (py - cy).abs() - (hy - r);
    let (ox, oy) = (qx.max(0.0), qy.max(0.0));
    (ox * ox + oy * oy).sqrt() + qx.max(qy).min(0.0) - r
}

pub fn fill_rrect(dst: &mut [u32], dw: i32, dh: i32, x: f32, y: f32, w: f32, h: f32, r: f32, c: [f32; 3], a: f32) {
    let (cx, cy, hx, hy) = (x + w / 2.0, y + h / 2.0, w / 2.0, h / 2.0);
    for py in (y.floor() as i32).max(0)..((y + h).ceil() as i32).min(dh) {
        for px in (x.floor() as i32).max(0)..((x + w).ceil() as i32).min(dw) {
            let cov = (0.5 - sd_rrect(px as f32 + 0.5, py as f32 + 0.5, cx, cy, hx, hy, r)).clamp(0.0, 1.0);
            if cov > 0.0 { let i = (py * dw + px) as usize; dst[i] = over(dst[i], pm(c, a * cov)); }
        }
    }
}

pub fn draw_img(dst: &mut [u32], dw: i32, dh: i32, img: &Img, x: i32, y: i32, alpha: f32) {
    for iy in 0..img.h {
        let py = y + iy;
        if py < 0 || py >= dh { continue; }
        for ix in 0..img.w {
            let px = x + ix;
            if px < 0 || px >= dw { continue; }
            let s = scale_px(img.px[(iy * img.w + ix) as usize], alpha);
            let i = (py * dw + px) as usize;
            dst[i] = over(dst[i], s);
        }
    }
}

// bilinear, centred on (cx, cy), drawn `size` px wide/high
pub fn draw_scaled(dst: &mut [u32], dw: i32, dh: i32, img: &Img, cx: f32, cy: f32, size: f32) {
    let (x0, y0) = (cx - size / 2.0, cy - size / 2.0);
    let tex = |x: i32, y: i32| -> u32 { if x < 0 || y < 0 || x >= img.w || y >= img.h { 0 } else { img.px[(y * img.w + x) as usize] } };
    for py in (y0.floor() as i32).max(0)..((y0 + size).ceil() as i32 + 1).min(dh) {
        for px in (x0.floor() as i32).max(0)..((x0 + size).ceil() as i32 + 1).min(dw) {
            let u = (px as f32 + 0.5 - x0) / size * img.w as f32 - 0.5;
            let v = (py as f32 + 0.5 - y0) / size * img.h as f32 - 0.5;
            if u < -1.0 || v < -1.0 || u > img.w as f32 || v > img.h as f32 { continue; }
            let (iu, iv) = (u.floor() as i32, v.floor() as i32);
            let (fu, fv) = (u - iu as f32, v - iv as f32);
            let (a, b, c, d) = (tex(iu, iv), tex(iu + 1, iv), tex(iu, iv + 1), tex(iu + 1, iv + 1));
            let mut out = 0u32;
            for sh in [0u32, 8, 16, 24] {
                let g = |p: u32| ((p >> sh) & 255) as f32;
                let v = (g(a) * (1.0 - fu) + g(b) * fu) * (1.0 - fv) + (g(c) * (1.0 - fu) + g(d) * fu) * fv;
                out |= ((v + 0.5) as u32).min(255) << sh;
            }
            let i = (py * dw + px) as usize;
            dst[i] = over(dst[i], out);
        }
    }
}

// ---------------------------------------------------------------- GDI helpers
pub unsafe fn dib(dc: HDC, w: i32, h: i32) -> (isize, *mut u32) {
    let bi = BITMAPINFO {
        bmiHeader: BITMAPINFOHEADER { biSize: 40, biWidth: w, biHeight: -h, biPlanes: 1, biBitCount: 32, biCompression: 0, biSizeImage: 0, biXPelsPerMeter: 0, biYPelsPerMeter: 0, biClrUsed: 0, biClrImportant: 0 },
        bmiColors: [0; 4],
    };
    let mut bits: *mut c_void = std::ptr::null_mut();
    let bm = CreateDIBSection(dc, &bi, 0, &mut bits, 0, 0);
    (bm, bits as *mut u32)
}

/// White anti-aliased text; coverage becomes alpha.
pub unsafe fn text_img(s: &str, px: i32, weight: i32) -> Img { text_img_face(s, px, weight, "Segoe UI") }

pub unsafe fn text_img_face(s: &str, px: i32, weight: i32, face_name: &str) -> Img {
    let dc = CreateCompatibleDC(0);
    let face = wide(face_name);
    let font = CreateFontW(-px, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 4, 0, face.as_ptr());
    let old_f = SelectObject(dc, font);
    let w: Vec<u16> = s.encode_utf16().collect();
    let mut sz = SIZE::default();
    GetTextExtentPoint32W(dc, w.as_ptr(), w.len() as i32, &mut sz);
    let (iw, ih) = (sz.cx.max(1) + 4, sz.cy.max(1) + 2);
    let (bm, bits) = dib(dc, iw, ih);
    let mut img = Img { w: iw, h: ih, px: vec![0; (iw * ih) as usize] };
    if bm != 0 && !bits.is_null() {
        let old_b = SelectObject(dc, bm);
        std::ptr::write_bytes(bits, 0, (iw * ih) as usize);
        SetBkMode(dc, 1);
        SetTextColor(dc, 0x00FF_FFFF);
        TextOutW(dc, 2, 1, w.as_ptr(), w.len() as i32);
        GdiFlush();
        let src = std::slice::from_raw_parts(bits, (iw * ih) as usize);
        for (o, p) in img.px.iter_mut().zip(src) { let c = (p >> 8) & 255; *o = (c << 24) | (c << 16) | (c << 8) | c; }
        SelectObject(dc, old_b);
        DeleteObject(bm);
    }
    SelectObject(dc, old_f);
    DeleteObject(font);
    DeleteDC(dc);
    img
}

pub unsafe fn icon_to_img(h: isize) -> Option<Img> {
    let mut ii = ICONINFO { fIcon: 0, xHotspot: 0, yHotspot: 0, hbmMask: 0, hbmColor: 0 };
    if GetIconInfo(h, &mut ii) == 0 { return None; }
    let mut out = None;
    if ii.hbmColor != 0 {
        let mut bm: BITMAP = std::mem::zeroed();
        GetObjectW(ii.hbmColor, std::mem::size_of::<BITMAP>() as i32, &mut bm as *mut _ as *mut c_void);
        let (w, hh) = (bm.bmWidth, bm.bmHeight.abs());
        if w > 0 && hh > 0 {
            let dc = GetDC(0);
            let mut bi = BITMAPINFO {
                bmiHeader: BITMAPINFOHEADER { biSize: 40, biWidth: w, biHeight: -hh, biPlanes: 1, biBitCount: 32, biCompression: 0, biSizeImage: 0, biXPelsPerMeter: 0, biYPelsPerMeter: 0, biClrUsed: 0, biClrImportant: 0 },
                bmiColors: [0; 4],
            };
            let mut px = vec![0u32; (w * hh) as usize];
            if GetDIBits(dc, ii.hbmColor, 0, hh as u32, px.as_mut_ptr() as *mut c_void, &mut bi, 0) != 0 {
                if px.iter().all(|p| p >> 24 == 0) {
                    // old-style icon: take transparency from the AND mask
                    let mut mask = vec![0u32; (w * hh) as usize];
                    bi.bmiHeader.biHeight = -hh;
                    if ii.hbmMask != 0 && GetDIBits(dc, ii.hbmMask, 0, hh as u32, mask.as_mut_ptr() as *mut c_void, &mut bi, 0) != 0 {
                        for (p, m) in px.iter_mut().zip(&mask) { *p = if m & 0xFF_FFFF == 0 { *p | 0xFF00_0000 } else { 0 }; }
                    } else {
                        for p in px.iter_mut() { *p |= 0xFF00_0000; }
                    }
                }
                for p in px.iter_mut() {   // straight -> premultiplied
                    let a = *p >> 24;
                    let f = |sh: u32| (((*p >> sh) & 255) * a + 127) / 255;
                    *p = (a << 24) | (f(16) << 16) | (f(8) << 8) | f(0);
                }
                out = Some(Img { w, h: hh, px });
            }
            ReleaseDC(0, dc);
        }
        DeleteObject(ii.hbmColor);
    }
    if ii.hbmMask != 0 { DeleteObject(ii.hbmMask); }
    out
}

pub unsafe fn load_icon(file: &str, index: i32, size: i32) -> Option<Img> {
    if file.is_empty() { return None; }
    let w = wide(file);
    let mut large: isize = 0;
    if SHDefExtractIconW(w.as_ptr(), index, 0, &mut large, std::ptr::null_mut(), (size as u32 & 0xFFFF) | (16 << 16)) == 0 && large != 0 {
        let img = icon_to_img(large);
        DestroyIcon(large);
        if img.is_some() { return img; }
    }
    // shortcuts, folders, documents: the shell's own (32 px) icon
    let mut fi: SHFILEINFOW = std::mem::zeroed();
    if SHGetFileInfoW(w.as_ptr(), 0, &mut fi, std::mem::size_of::<SHFILEINFOW>() as u32, 0x100) != 0 && fi.hIcon != 0 {
        let img = icon_to_img(fi.hIcon);
        DestroyIcon(fi.hIcon);
        return img;
    }
    None
}

/// Pastel bubble with the app's first letter - used when an app has no icon.
pub unsafe fn letter_icon(name: &str, size: i32) -> Img {
    const COLS: [[f32; 3]; 5] = [[190.0, 169.0, 199.0], [211.0, 174.0, 202.0], [165.0, 148.0, 178.0], [190.0, 166.0, 187.0], [142.0, 127.0, 149.0]];   // CuteTool palette
    let hash = name.bytes().fold(7u32, |h, b| h.wrapping_mul(31).wrapping_add(b as u32));
    let mut img = Img { w: size, h: size, px: vec![0; (size * size) as usize] };
    let s = size as f32;
    fill_rrect(&mut img.px, size, size, s * 0.06, s * 0.06, s * 0.88, s * 0.88, s * 0.3, COLS[(hash % 5) as usize], 1.0);
    let ch: String = name.chars().next().unwrap_or('?').to_uppercase().collect();
    let t = text_img(&ch, (s * 0.5) as i32, 700);
    let (x, y) = ((size - t.w) / 2, (size - t.h) / 2);
    draw_img(&mut img.px, size, size, &tint(&t, [12.0, 11.0, 16.0]), x, y, 1.0);   // Theme.Bg letter on a palette tile
    img
}


/// Coverage image (from text_img) painted in one colour.
pub fn tint(img: &Img, c: [f32; 3]) -> Img {
    Img { w: img.w, h: img.h, px: img.px.iter().map(|p| pm(c, (p >> 24) as f32 / 255.0)).collect() }
}

pub fn rgb(hex: u32) -> [f32; 3] { [((hex >> 16) & 255) as f32, ((hex >> 8) & 255) as f32, (hex & 255) as f32] }

/// HBITMAP (32 bpp, e.g. from IShellItemImageFactory) -> premultiplied Img.
pub unsafe fn hbitmap_to_img(hb: isize) -> Option<Img> {
    let mut bm: BITMAP = std::mem::zeroed();
    GetObjectW(hb, std::mem::size_of::<BITMAP>() as i32, &mut bm as *mut _ as *mut c_void);
    let (w, h) = (bm.bmWidth, bm.bmHeight.abs());
    if w <= 0 || h <= 0 { return None; }
    let dc = GetDC(0);
    let mut bi = BITMAPINFO { bmiHeader: BITMAPINFOHEADER { biSize: 40, biWidth: w, biHeight: -h, biPlanes: 1, biBitCount: 32, biCompression: 0, biSizeImage: 0, biXPelsPerMeter: 0, biYPelsPerMeter: 0, biClrUsed: 0, biClrImportant: 0 }, bmiColors: [0; 4] };
    let mut px = vec![0u32; (w * h) as usize];
    let ok = GetDIBits(dc, hb, 0, h as u32, px.as_mut_ptr() as *mut c_void, &mut bi, 0) != 0;
    ReleaseDC(0, dc);
    if !ok { return None; }
    if px.iter().all(|p| p >> 24 == 0) { for p in px.iter_mut() { *p |= 0xFF00_0000; } }
    // straight alpha if any colour channel exceeds alpha; otherwise it is already premultiplied
    let straight = px.iter().any(|p| { let a = p >> 24; ((p >> 16) & 255) > a || ((p >> 8) & 255) > a || (p & 255) > a });
    if straight {
        for p in px.iter_mut() {
            let a = *p >> 24;
            let f = |sh: u32| (((*p >> sh) & 255) * a + 127) / 255;
            *p = (a << 24) | (f(16) << 16) | (f(8) << 8) | f(0);
        }
    }
    Some(Img { w, h, px })
}
