"""Erzeugt die Bilder des Windows-Installationsprogramms aus derselben Form wie wwwroot/favicon.svg (nur bei geändertem
Zeichen oder Namen nötig). Ergebnis: installer/images/seite-*.png (linke Seite von Begrüßung und Abschluss) und
installer/images/zeichen-*.png (oben rechts auf den übrigen Seiten).

Aufruf unter Windows: python build/make-installer-images.py   (braucht Pillow; die Schrift Segoe UI bringt Windows mit)
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

BLUE = (15, 98, 254)
BLUE_DEEP = (6, 62, 178)
WHITE = (255, 255, 255)
# Größen, die Inno Setup 6.6 je nach Bildschirmskalierung (100 bis 250 %) braucht.
SIDE_SIZES = [(202, 386), (269, 515), (336, 643), (403, 772), (430, 824), (534, 1022)]
MARK_SIZES = [58, 77, 97, 116, 124, 159]
SCALE = 4  # viermal so groß zeichnen und verkleinern: glatte Kanten

root = Path(__file__).resolve().parent.parent
target = root / "installer" / "images"
target.mkdir(parents=True, exist_ok=True)


def mark(width: int, sheet, lines) -> Image.Image:
    """Das Zeichen ohne Rand: ein Blatt mit drei Zeilen, 24 breit und 28 hoch im Raster des SVG."""
    unit = width / 24
    image = Image.new("RGBA", (width, round(28 * unit)), (0, 0, 0, 0))
    pen = ImageDraw.Draw(image)
    pen.rounded_rectangle((0, 0, width - 1, round(28 * unit) - 1), radius=4 * unit, fill=sheet)
    half = 1.2 * unit
    for y, right in ((8, 18), (13, 18), (18, 13)):
        pen.rounded_rectangle((6 * unit - half, y * unit - half, right * unit + half, y * unit + half), radius=half, fill=lines)
    return image


def side(width: int, height: int) -> Image.Image:
    w, h = width * SCALE, height * SCALE
    # Verlauf von oben links nach unten rechts, erst klein gerechnet: Das ist schnell und ohne Stufen.
    ramp = Image.new("L", (64, 64))
    ramp.putdata([round((x + y) / 126 * 255) for y in range(64) for x in range(64)])
    ramp = ramp.resize((w, h), Image.BICUBIC)
    image = Image.composite(Image.new("RGB", (w, h), BLUE_DEEP), Image.new("RGB", (w, h), BLUE), ramp).convert("RGBA")

    # Großes, blasses Blatt im Hintergrund – gibt der Fläche Tiefe, ohne vom Namen abzulenken.
    ghost = mark(round(w * 1.25), (255, 255, 255, 18), (255, 255, 255, 16)).rotate(-14, Image.BICUBIC, expand=True)
    image.alpha_composite(ghost, (round(w * 0.22), round(h * 0.52)))

    sheet = mark(round(w * 0.36), WHITE + (255,), BLUE + (255,))
    x, y = (w - sheet.width) // 2, round(h * 0.27)
    shadow = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    shadow.paste((0, 20, 70, 90), (x, y + round(w * 0.025)), sheet.getchannel("A"))
    image.alpha_composite(shadow.filter(ImageFilter.GaussianBlur(w * 0.03)))
    image.alpha_composite(sheet, (x, y))

    pen = ImageDraw.Draw(image)
    name = ImageFont.truetype("seguisb.ttf", round(w * 0.118))
    pen.text((w / 2, y + sheet.height + round(w * 0.16)), "RechnungsWerk", font=name, fill=WHITE + (255,), anchor="ms")
    line = ImageFont.truetype("segoeui.ttf", round(w * 0.062))
    for index, text in enumerate(("Ansehen · Prüfen · Schreiben", "Archivieren")):
        pen.text((w / 2, y + sheet.height + round(w * (0.27 + 0.09 * index))), text, font=line, fill=(255, 255, 255, 205), anchor="ms")
    return image.convert("RGB").resize((width, height), Image.LANCZOS)


for old in target.glob("*.png"):
    old.unlink()
for width, height in SIDE_SIZES:
    side(width, height).save(target / f"seite-{width}.png", optimize=True)
for size in MARK_SIZES:
    canvas = Image.new("RGBA", (size * SCALE, size * SCALE), (0, 0, 0, 0))
    sheet = mark(round(size * SCALE * 0.62), BLUE + (255,), WHITE + (255,))
    canvas.alpha_composite(sheet, ((canvas.width - sheet.width) // 2, (canvas.height - sheet.height) // 2))
    canvas.resize((size, size), Image.LANCZOS).save(target / f"zeichen-{size}.png", optimize=True)

for file in sorted(target.glob("*.png")):
    print(file.relative_to(root), file.stat().st_size, "Byte")
