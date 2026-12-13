"""Scales the supplied pictures (art/*-source.png) and draws the installer artwork around them, writing every file the app
and the packages use.

The outputs are committed; run this only after changing the art:  python packaging/art/make_art.py
Needs Pillow, and the Segoe UI fonts of Windows for the pictures with text.
"""
import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[2]
PACKAGING = ROOT / "packaging"

INK = (254, 251, 255)
DARK = (19, 19, 22)  # the app's window background
ACCENT = (232, 69, 107)  # AccentColor in Styles/Theme.axaml
# Behind the file names in the .dmg: Finder writes them in black or white, and both are readable on this (4.5:1).
LABEL_PLATE = (201, 74, 104)

def art(name, size):
    """One of the supplied pictures (art/<name>-source.png) at size x size."""
    return Image.open(PACKAGING / f"art/{name}-source.png").convert("RGBA").resize((size, size), Image.LANCZOS)


def icon(size):
    """The app icon (Windows, Linux, installer pictures) at size x size."""
    return art("icon", size)


def squircle(size, corner, exponent):
    """An anti-aliased square mask with continuous (superellipse) corners that reach `corner` pixels along each edge."""
    scale = 4
    edge, reach = size * scale, corner * scale
    curve = [(reach * (1 - math.cos(a) ** (2 / exponent)), reach * (1 - math.sin(a) ** (2 / exponent)))
             for a in (math.pi / 2 * step / 96 for step in range(97))]
    # clockwise: top left, top right, bottom right, bottom left
    points = (curve + [(edge - x, y) for x, y in reversed(curve)]
              + [(edge - x, edge - y) for x, y in curve] + [(x, edge - y) for x, y in reversed(curve)])
    mask = Image.new("L", (edge, edge))
    ImageDraw.Draw(mask).polygon(points, fill=255)
    return mask.resize((size, size), Image.LANCZOS)


def macos_icon():
    """The painted macOS icon (art/macos-source.png), cut cleanly and put on Apple's 1024 px grid with a soft shadow."""
    source = Image.open(PACKAGING / "art/macos-source.png").convert("RGB")
    assert source.size == (1024, 1024), "MAC_BODY and the corner below were measured on this picture"
    # The body without the source's jagged outline, pale fringe and painted-on shadow.
    body = source.resize((824, 824), Image.LANCZOS, box=(3, 4, 1021, 1006))
    mask = Image.new("L", (1024, 1024))
    mask.paste(squircle(824, 259, 2.52), (100, 100))

    shadow = Image.new("L", (1024, 1024))
    shadow.paste(mask.point(lambda v: round(v * 0.3)), (0, 10))
    result = Image.new("RGBA", (1024, 1024))
    result.putalpha(shadow.filter(ImageFilter.GaussianBlur(10)))
    art = Image.new("RGBA", (1024, 1024))
    art.paste(body, (100, 100))
    art.putalpha(mask)
    return Image.alpha_composite(result, art)


def font(size, bold=False):
    return ImageFont.truetype("C:/Windows/Fonts/" + ("seguisb.ttf" if bold else "segoeui.ttf"), size)


def paste_icon(picture, size, center):
    art = icon(size)
    picture.paste(art, (center[0] - size // 2, center[1] - size // 2), art)


def centered(draw, xy, text, size, color, bold=False):
    draw.text(xy, text, font=font(size, bold), fill=color, anchor="mm")


def dmg_background(k):
    """660 x 400 points at k pixels per point. The icon positions match packaging/macos/dmg.py."""
    picture = Image.new("RGB", (660 * k, 400 * k), DARK)
    draw = ImageDraw.Draw(picture)
    centered(draw, (330 * k, 46 * k), "Shirabe", 30 * k, INK, bold=True)
    centered(draw, (330 * k, 80 * k), "Drag Shirabe onto Applications to install it", 14 * k, (160, 160, 170))
    for x in (180, 480):
        draw.rounded_rectangle(((x - 70) * k, 255 * k, (x + 70) * k, 283 * k), radius=14 * k, fill=LABEL_PLATE)
    draw.line((278 * k, 185 * k, 372 * k, 185 * k), fill=ACCENT, width=7 * k)
    draw.polygon([(366 * k, 168 * k), (392 * k, 185 * k), (366 * k, 202 * k)], fill=ACCENT)
    return picture


def splash():
    picture = Image.new("RGB", (480, 300), DARK)
    draw = ImageDraw.Draw(picture)
    paste_icon(picture, 112, (240, 105))
    centered(draw, (240, 195), "Shirabe", 32, INK, bold=True)
    centered(draw, (240, 235), "Installing…", 15, (160, 160, 170))
    return picture


def msi_dialog():
    """493 x 312. Windows writes black text from x = 180 on, so only the left strip is dark."""
    picture = Image.new("RGB", (493, 312), (255, 255, 255))
    draw = ImageDraw.Draw(picture)
    draw.rectangle((0, 0, 163, 311), fill=DARK)
    paste_icon(picture, 96, (82, 124))
    centered(draw, (82, 200), "Shirabe", 24, INK, bold=True)
    return picture


def msi_banner():
    """493 x 58. The page title is written in black on the left."""
    picture = Image.new("RGB", (493, 58), (255, 255, 255))
    paste_icon(picture, 44, (460, 29))
    ImageDraw.Draw(picture).rectangle((0, 56, 492, 57), fill=ACCENT)
    return picture


def main():
    for folder in ("art", "linux/icons", "macos", "windows"):
        (PACKAGING / folder).mkdir(parents=True, exist_ok=True)

    sizes = [256, 128, 64, 48, 40, 32, 24, 20, 16]
    frames = [icon(s) for s in sizes]
    frames[0].save(ROOT / "Shirabe.Client/Assets/app.ico", sizes=[(s, s) for s in sizes], append_images=frames[1:])
    icon(512).save(ROOT / "Shirabe.Client/Assets/Icon.png")
    for name, size in (("logo", 128), ("tray-color", 128), ("tray-white", 128)):
        art(name, size).save(ROOT / f"Shirabe.Client/Assets/{name}.png")
    for size in (48, 128, 256, 512):
        icon(size).save(PACKAGING / f"linux/icons/{size}.png")
    macos_icon().save(PACKAGING / "macos/Shirabe.icns")

    dmg_background(1).save(PACKAGING / "macos/dmg-background.png")
    dmg_background(2).save(PACKAGING / "macos/dmg-background@2x.png")
    splash().save(PACKAGING / "windows/splash.png")
    msi_dialog().save(PACKAGING / "windows/msi-dialog.bmp")
    msi_banner().save(PACKAGING / "windows/msi-banner.bmp")


if __name__ == "__main__":
    main()
