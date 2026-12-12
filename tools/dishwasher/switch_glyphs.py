"""Redraws The Dishwasher's controller glyphs in Switch style, in the player's own sprite sheet. Writes a new
Content/gfx/sprites.xnb (and a PNG preview). Run on the uncompressed XNBs from xnb_unpack.

    python3 switch_glyphs.py <title>/Content/gfx/sprites.xnb <title>/Content/gfx/ctext.xnb <out sprites.xnb> [preview.png]

What changes, in place, at the same positions and sizes (the game's draw calls are untouched):
  - A B X Y: the coloured discs become dark grey with white letters (the game's own hand-drawn letters, recoloured).
    The game's actions follow the letters: FNA_NX_LABEL_BUTTONS (fna-switch.patch) maps them to the Switch buttons
    with the same letters.
  - LB RB LT RT: new dark plates of the same size with L R ZL ZR, in the game's own hand-drawn font (ctext).
  - Back / Start: round dark buttons with - and +, from the same font.
Everything else in the sheet is kept as it is, pixel for pixel (DXT5 decoded; written uncompressed BGRA).
"""
import struct
import sys

import numpy as np
from PIL import Image

# glyph windows in sprites.xnb (x0, x1), rows 636-712: found by eye from a dump of the sheet, then tightened by alpha
ROW = (636, 712)
DISCS = {"X": (128, 192), "Y": (192, 258), "A": (318, 386), "B": (386, 452)}
PLATES = {"LB": ("L", (578, 642)), "RB": ("R", (642, 702)), "LT": ("ZL", (702, 766)), "RT": ("ZR", (766, 832))}
PILLS = {"BACK": ("-", (898, 966)), "START": ("+", (966, 1030))}
# ctext.xnb is a 16 x 12 grid of 64 px cells
CTEXT = {"L": (1, 3), "R": (2, 1), "Z": (3, 1), "-": (5, 6), "+": (5, 7)}


def r7(d, o):
    v = s = 0
    while True:
        b = d[o]
        o += 1
        v |= (b & 0x7F) << s
        s += 7
        if b < 0x80:
            return v, o


def read_texture(path):
    """-> (header bytes up to the texture data, format, w, h, mips, RGBA array). Xbox (x) XNB, version 4."""
    d = open(path, "rb").read()
    assert d[:4] == b"XNBx" and d[4] == 4, d[:5]
    o = 10
    n, o = r7(d, o)
    for _ in range(n):
        ln, o = r7(d, o)
        o += ln + 4
    _, o = r7(d, o)
    _, o = r7(d, o)
    head = d[10:o]
    fmt, w, h, mips = struct.unpack_from("<4i", d, o)
    o += 16
    size = struct.unpack_from("<i", d, o)[0]
    o += 4
    data = bytearray(d[o:o + size])
    data[0::2], data[1::2] = data[1::2], data[0::2]          # Xbox 16-bit swap
    if fmt == 32:
        rgba = dxt5(bytes(data), w, h)
    elif fmt == 1:
        rgba = np.frombuffer(bytes(data), np.uint8).reshape(h, w, 4)[:, :, [2, 1, 0, 3]].copy()
    else:
        raise ValueError(f"surface format {fmt} not handled")
    return head, rgba


def dxt5(data, w, h):
    blocks = np.frombuffer(data, np.uint8).reshape(-1, 16)
    a0 = blocks[:, 0].astype(np.int32)
    a1 = blocks[:, 1].astype(np.int32)
    abits = np.zeros(len(blocks), np.uint64)
    for i in range(6):
        abits |= blocks[:, 2 + i].astype(np.uint64) << np.uint64(8 * i)
    k = np.arange(1, 7)
    pal8 = np.stack([a0, a1, *[(a0 * (7 - j) + a1 * j) // 7 for j in k]], 1)
    pal6 = np.stack([a0, a1, *[(a0 * (5 - j) + a1 * j) // 5 for j in range(1, 5)], np.zeros_like(a0), np.full_like(a0, 255)], 1)
    apal = np.where((a0 > a1)[:, None], pal8, pal6)
    c0 = blocks[:, 8].astype(np.int32) | (blocks[:, 9].astype(np.int32) << 8)
    c1 = blocks[:, 10].astype(np.int32) | (blocks[:, 11].astype(np.int32) << 8)
    cbits = (blocks[:, 12].astype(np.uint32) | (blocks[:, 13].astype(np.uint32) << 8) |
             (blocks[:, 14].astype(np.uint32) << 16) | (blocks[:, 15].astype(np.uint32) << 24))

    def rgb(c):
        return np.stack([((c >> 11) & 31) * 255 // 31, ((c >> 5) & 63) * 255 // 63, (c & 31) * 255 // 31], 1)
    p0, p1 = rgb(c0), rgb(c1)
    cpal = np.stack([p0, p1, (2 * p0 + p1) // 3, (p0 + 2 * p1) // 3], 1)
    out = np.zeros((len(blocks), 16, 4), np.uint8)
    for t in range(16):
        ci = (cbits >> np.uint32(2 * t)) & 3
        ai = ((abits >> np.uint64(3 * t)) & np.uint64(7)).astype(np.int64)
        out[:, t, :3] = cpal[np.arange(len(blocks)), ci]
        out[:, t, 3] = apal[np.arange(len(blocks)), ai]
    bw, bh = w // 4, h // 4
    return out.reshape(bh, bw, 4, 4, 4).transpose(0, 2, 1, 3, 4).reshape(h, w, 4)


def write_texture(path, head, rgba):
    """Windows (w) XNB version 4, legacy format 1 (BGRA), one level: FNA reads it as ColorBgraEXT, unswapped."""
    h, w = rgba.shape[:2]
    bgra = rgba[:, :, [2, 1, 0, 3]].tobytes()
    body = head + struct.pack("<5i", 1, w, h, 1, len(bgra)) + bgra
    xnb = b"XNBw" + bytes([4, 0]) + struct.pack("<I", 10 + len(body)) + body
    open(path, "wb").write(xnb)


def tight(img, x0, x1, y0, y1):
    a = img[y0:y1, x0:x1, 3] > 24
    ys, xs = np.nonzero(a)
    return x0 + xs.min(), x0 + xs.max() + 1, y0 + ys.min(), y0 + ys.max() + 1


def erode(mask, n):
    m = mask.copy()
    for _ in range(n):
        m[1:-1, 1:-1] &= m[:-2, 1:-1] & m[2:, 1:-1] & m[1:-1, :-2] & m[1:-1, 2:]
        m[0, :] = m[-1, :] = m[:, 0] = m[:, -1] = False
    return m


def lum(rgb):
    return rgb[..., 0] * 0.299 + rgb[..., 1] * 0.587 + rgb[..., 2] * 0.114


def ctext_glyph(ctext, ch):
    r, c = CTEXT[ch]
    cell = ctext[r * 64:(r + 1) * 64, c * 64:(c + 1) * 64]
    ys, xs = np.nonzero(cell[:, :, 3] > 24)
    return cell[ys.min():ys.max() + 1, xs.min():xs.max() + 1]


def text_image(ctext, text, height, color):
    glyphs = [ctext_glyph(ctext, ch) for ch in text]
    scale = height / max(g.shape[0] for g in glyphs)
    parts = []
    for g in glyphs:
        im = Image.fromarray(g, "RGBA")
        im = im.resize((max(1, round(im.width * scale)), max(1, round(im.height * scale))), Image.LANCZOS)
        parts.append(im)
    gap = max(1, round(height * 0.08))
    out = Image.new("RGBA", (sum(p.width for p in parts) + gap * (len(parts) - 1), max(p.height for p in parts)))
    x = 0
    for p in parts:
        out.alpha_composite(p, (x, (out.height - p.height) // 2))
        x += p.width + gap
    a = np.array(out)
    a[:, :, :3] = color
    return a


def draw_plate(w, h, radius):
    """A dark rounded plate with a black outline, drawn at 4x and scaled down for smooth edges."""
    from PIL import ImageDraw
    k = 4
    im = Image.new("RGBA", (int(w) * k, int(h) * k), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    lw = max(2, int(min(w, h) * 0.09)) * k
    d.rounded_rectangle([0, 0, im.width - 1, im.height - 1], radius=int(radius * k), fill=(10, 10, 10, 255))
    d.rounded_rectangle([lw, lw, im.width - 1 - lw, im.height - 1 - lw], radius=max(1, int(radius * k) - lw),
                        fill=(52, 52, 52, 255))
    return np.array(im.resize((int(w), int(h)), Image.LANCZOS))


def paste(img, glyph, cx, cy):
    h, w = glyph.shape[:2]
    x0, y0 = int(round(cx - w / 2)), int(round(cy - h / 2))
    dst = Image.fromarray(img[y0:y0 + h, x0:x0 + w].copy(), "RGBA")
    dst.alpha_composite(Image.fromarray(glyph, "RGBA"))
    img[y0:y0 + h, x0:x0 + w] = np.array(dst)


def main(sprites_path, ctext_path, out_path, preview=None):
    head, img = read_texture(sprites_path)
    _, ctext = read_texture(ctext_path)
    y0, y1 = ROW
    # A B X Y: disc -> dark grey (keeping its shading), letter -> white; coloured edges -> grey too
    for name, (x0, x1) in DISCS.items():
        bx0, bx1, by0, by1 = tight(img, x0, x1, y0, y1)
        reg = img[by0:by1, bx0:bx1]
        rgb = reg[:, :, :3].astype(float)
        L = lum(rgb)
        sat = rgb.max(2) - rgb.min(2)
        inside = erode(reg[:, :, 3] > 200, 6)
        letter = inside & (L < 110) & (sat < 90)
        coloured = (reg[:, :, 3] > 0) & (sat >= 60) & ~letter
        g = np.clip(45 + L * 0.22, 35, 95).astype(np.uint8)
        for c in range(3):
            reg[:, :, c] = np.where(coloured, g, reg[:, :, c])
        # thicken the letter by one pixel so it reads at the game's small sizes
        thick = letter.copy()
        thick[1:, :] |= letter[:-1, :]; thick[:, 1:] |= letter[:, :-1]
        thick &= inside
        reg[thick, :3] = 240
    # LB RB LT RT and Back / Start: new dark plates, the same size, with the game's own letters
    pill_d = min(min(b[1] - b[0], b[3] - b[2]) for b in (tight(img, x0, x1, y0, y1) for _, (x0, x1) in PILLS.values())) - 2
    for name, (text, (x0, x1)) in {**PLATES, **PILLS}.items():
        bx0, bx1, by0, by1 = tight(img, x0, x1, y0, y1)
        img[by0:by1, bx0:bx1] = 0
        w, h = bx1 - bx0, by1 - by0
        if name in PILLS:                      # a round button, like the Switch's - and +
            d = pill_d                         # the same size for both
            plate = draw_plate(d, d, d / 2)
            glyph_h = d * (0.5 if text == "+" else 0.13)
        else:
            ph = int(h * 0.78)
            plate = draw_plate(w - 2, ph, ph * 0.28)
            glyph_h = ph * (0.62 if len(text) == 1 else 0.56)
        paste(img, plate, (bx0 + bx1) / 2, (by0 + by1) / 2)
        if text == "-":
            glyph = text_image(ctext, "-", glyph_h, (240, 240, 240))
            # the font's dash is thin: draw it at a set width instead of a set height
            want_w = plate.shape[1] * 0.5
            im = Image.fromarray(glyph, "RGBA")
            im = im.resize((int(want_w), max(3, int(plate.shape[0] * 0.13))), Image.LANCZOS)
            glyph = np.array(im)
        else:
            glyph = text_image(ctext, text, glyph_h, (240, 240, 240))
        paste(img, glyph, (bx0 + bx1) / 2, (by0 + by1) / 2)
    write_texture(out_path, head, img)
    if preview:
        crop = Image.fromarray(img[630:716, 120:1040], "RGBA")
        bg = Image.new("RGBA", crop.size, (96, 96, 96, 255))
        bg.alpha_composite(crop)
        bg.resize((bg.width * 2, bg.height * 2), Image.LANCZOS).save(preview)


if __name__ == "__main__":
    main(*sys.argv[1:])
