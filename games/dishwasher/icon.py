"""Draws dishwasher-nx's icon (build_nro.py runs a game's icon.py when it has one): our own art, a cracked plate
and a cleaver and the port's name, nothing from the game. 256x256, saved as PNG; build_nro.py converts it to the
JPEG elf2nro wants.

Usage: python3 icon.py <out.png>
"""
import math
import sys

from PIL import Image, ImageDraw, ImageFont

S = 4                     # drawn at 4x, scaled down for smooth edges
W = 256 * S


def font(size):
    for path in ("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
                 "/usr/share/fonts/truetype/google-fonts/Poppins-Bold.ttf"):
        try:
            return ImageFont.truetype(path, size)
        except OSError:
            pass
    return ImageFont.load_default()


def main(out):
    im = Image.new("RGB", (W, W), (14, 14, 16))
    d = ImageDraw.Draw(im)
    # a faint red wash, low right
    for r in range(W // 2, 0, -8 * S):
        a = int(40 * (1 - r / (W / 2)))
        d.ellipse([W * 0.72 - r, W * 0.78 - r, W * 0.72 + r, W * 0.78 + r], fill=(14 + a, 14, 16))
    # the plate
    cx, cy, R = W * 0.5, W * 0.38, W * 0.29
    d.ellipse([cx - R, cy - R, cx + R, cy + R], fill=(228, 228, 222), outline=(10, 10, 10), width=6 * S)
    r2 = R * 0.66
    d.ellipse([cx - r2, cy - r2, cx + r2, cy + r2], outline=(170, 170, 164), width=4 * S)
    # a crack across it
    pts, x, y = [], cx - R * 0.15, cy - R
    for i in range(7):
        pts.append((x, y))
        x += (R * 0.16) * (1 if i % 2 else -0.6)
        y += R * 0.3
    d.line(pts, fill=(20, 20, 20), width=5 * S, joint="curve")
    # a cleaver, crossing the plate
    ang = math.radians(-35)
    ca, sa = math.cos(ang), math.sin(ang)

    def rot(px, py):
        return (cx + px * ca - py * sa, cy + px * sa + py * ca)
    blade = [rot(-R * 1.05, -R * 0.42), rot(R * 0.35, -R * 0.42), rot(R * 0.35, R * 0.18), rot(-R * 1.05, R * 0.30)]
    d.polygon(blade, fill=(150, 156, 162), outline=(10, 10, 10), width=5 * S)
    d.line([rot(-R * 1.0, R * 0.22), rot(R * 0.30, R * 0.12)], fill=(220, 225, 230), width=4 * S)
    handle = [rot(R * 0.35, -R * 0.16), rot(R * 1.05, -R * 0.16), rot(R * 1.05, R * 0.06), rot(R * 0.35, R * 0.06)]
    d.polygon(handle, fill=(40, 26, 20), outline=(10, 10, 10), width=4 * S)
    hx, hy = rot(-R * 0.75, -R * 0.2)
    d.ellipse([hx - 9 * S, hy - 9 * S, hx + 9 * S, hy + 9 * S], fill=(14, 14, 16))
    # a drop of red
    d.ellipse([cx + R * 0.55, cy + R * 0.75, cx + R * 0.75, cy + R * 0.95], fill=(150, 16, 18))
    # the name
    f1, f2 = font(30 * S), font(22 * S)
    t1, t2 = "dishwasher", "nx"
    w1 = d.textlength(t1, font=f1)
    d.text(((W - w1) / 2, W * 0.745), t1, font=f1, fill=(236, 236, 236))
    w2 = d.textlength(t2, font=f2)
    d.text(((W - w2) / 2, W * 0.745 + 31 * S), t2, font=f2, fill=(170, 20, 24))
    im.resize((256, 256), Image.LANCZOS).save(out)


if __name__ == "__main__":
    main(sys.argv[1])
