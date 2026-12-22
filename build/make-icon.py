"""Erzeugt src/RechnungsWerk.Web/app.ico aus derselben Form wie wwwroot/favicon.svg (nur bei geändertem Symbol nötig).

Aufruf: python build/make-icon.py   (braucht Pillow)
"""
from pathlib import Path

from PIL import Image, ImageDraw

SCALE = 32  # Zeichenfläche 1024 px für das 32er-Raster des SVG
BLUE = (15, 98, 254, 255)
WHITE = (255, 255, 255, 255)


def draw(size: int) -> Image.Image:
    canvas = Image.new("RGBA", (32 * SCALE, 32 * SCALE), (0, 0, 0, 0))
    pen = ImageDraw.Draw(canvas)
    pen.rounded_rectangle((4 * SCALE, 2 * SCALE, 28 * SCALE, 30 * SCALE), radius=4 * SCALE, fill=BLUE)
    half = 1.2 * SCALE
    for y, right in ((10, 22), (15, 22), (20, 17)):
        pen.rounded_rectangle((10 * SCALE - half, y * SCALE - half, right * SCALE + half, y * SCALE + half), radius=half, fill=WHITE)
    return canvas.resize((size, size), Image.LANCZOS)


target = Path(__file__).resolve().parent.parent / "src" / "RechnungsWerk.Web" / "app.ico"
sizes = [256, 128, 96, 72, 64, 60, 48, 40, 32, 24, 20, 16]
images = [draw(size) for size in sizes]
images[0].save(target, format="ICO", append_images=images[1:], sizes=[(size, size) for size in sizes])
print(target, target.stat().st_size, "Byte")
