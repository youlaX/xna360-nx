"""Draws a plain icon for a game-free NRO when its game has no icon.py: the game's id and name on a dark tile, nothing
from the game. 256x256, saved as PNG; build_nro.py converts it to the JPEG elf2nro wants.

Usage: python3 make_icon.py <out.png> <id> [<name>]
"""
import sys
import textwrap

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


def main(out, gid, name=""):
    im = Image.new("RGB", (W, W), (18, 20, 26))
    d = ImageDraw.Draw(im)
    d.rounded_rectangle([12 * S, 12 * S, W - 12 * S, W - 12 * S], radius=24 * S, outline=(70, 160, 90), width=4 * S)
    f1, f2, f3 = font(26 * S), font(15 * S), font(12 * S)
    y = W * 0.30
    for line in textwrap.wrap(name, 18)[:3]:
        w = d.textlength(line, font=f2)
        d.text(((W - w) / 2, y), line, font=f2, fill=(220, 222, 228))
        y += 20 * S
    w = d.textlength(gid, font=f1)
    d.text(((W - w) / 2, W * 0.62), gid, font=f1, fill=(110, 200, 130))
    tag = "XNA on Switch"
    w = d.textlength(tag, font=f3)
    d.text(((W - w) / 2, W * 0.80), tag, font=f3, fill=(130, 134, 144))
    im.resize((256, 256), Image.LANCZOS).save(out)


if __name__ == "__main__":
    main(*sys.argv[1:4])
