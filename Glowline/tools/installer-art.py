"""Draws the pictures of the Windows installer (installer/setup-*.png).

The installer window (installer/SetupTheme.xml) is 720 x 460: a black panel with the
Glowline mark on the left, the page on white on the right. Run with Pillow installed:

    python tools/installer-art.py
"""
from pathlib import Path

from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parent.parent / "installer"

WIDTH, HEIGHT = 720, 460
PANEL = 232
PANEL_COLOR = (0x0B, 0x0B, 0x0D)
PAGE_COLOR = (0xFF, 0xFF, 0xFF)
WHITE = (0xF5, 0xF5, 0xF7)
RED = (0xFF, 0x3B, 0x30)
BLUE = (0x00, 0x7A, 0xFF)
BLUE_HOVER = (0x00, 0x6E, 0xE6)
GREY = (0xE8, 0xE8, 0xED)
GREY_HOVER = (0xDC, 0xDC, 0xE1)
TRACK = (0xE5, 0xE5, 0xEA)
SUPER = 4


def background():
    # WiX refuses a window as wide as its background, so the picture is one pixel larger.
    image = Image.new("RGB", (WIDTH + 1, HEIGHT + 1), PAGE_COLOR)
    draw = ImageDraw.Draw(image)
    draw.rectangle([0, 0, PANEL - 1, HEIGHT], fill=PANEL_COLOR)
    image.save(OUT / "setup-background.png")


def mark(size=256):
    """The five bars of the app icon, on the panel color (the picture has no transparency)."""
    big = size * SUPER
    image = Image.new("RGB", (big, big), PANEL_COLOR)
    draw = ImageDraw.Draw(image)
    scale = big / 256
    lefts = [12, 64, 117, 170, 222]
    heights = [80, 160, 240, 160, 80]
    for i, (left, height) in enumerate(zip(lefts, heights)):
        top = 128 - height / 2
        draw.rectangle([left * scale, top * scale, (left + 22) * scale - 1, (top + height) * scale - 1],
                       fill=RED if i == 2 else WHITE)
    image.resize((size, size), Image.LANCZOS).save(OUT / "setup-mark.png")


def button(name, color, width=240, height=68):
    """A rounded button, drawn at twice its size so it stays sharp on scaled displays."""
    big = Image.new("RGB", (width * SUPER, height * SUPER), PAGE_COLOR)
    ImageDraw.Draw(big).rounded_rectangle([0, 0, width * SUPER - 1, height * SUPER - 1],
                                          radius=16 * SUPER, fill=color)
    big.resize((width, height), Image.LANCZOS).save(OUT / f"setup-{name}.png")


def progress():
    """thmutil reads the columns as: left end, done, still to do, right end."""
    image = Image.new("RGB", (4, 6))
    for y in range(6):
        image.putpixel((0, y), BLUE)
        image.putpixel((1, y), BLUE)
        image.putpixel((2, y), TRACK)
        image.putpixel((3, y), TRACK)
    image.save(OUT / "setup-progress.png")


if __name__ == "__main__":
    background()
    mark()
    button("button-primary", BLUE)
    button("button-primary-hover", BLUE_HOVER)
    button("button", GREY)
    button("button-hover", GREY_HOVER)
    progress()
    print("installer pictures written to", OUT)
