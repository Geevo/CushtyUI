#!/usr/bin/env python3
"""Writes the JPEG files the image decoder's tests compare on, into tests/CushtyUI.Tests/Images/jpeg.

    eng/jpeg-test-images.py

Needs Pillow. The files are checked in, so the tests need neither it nor this script; run it again only to add a
kind. One small drawn picture goes out in each kind a JPEG has: sampling, progressive or not, restart intervals,
its own Huffman tables, greyscale, CMYK, sizes that aren't whole blocks.
"""
import os
import random

from PIL import Image, ImageDraw

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(REPO, "tests", "CushtyUI.Tests", "Images", "jpeg")


def picture(width, height, seed):
    """Smooth colour, hard edges and some noise: every part of the coder gets something."""
    rng = random.Random(seed)
    image = Image.new("RGB", (width, height))
    pixels = image.load()
    for y in range(height):
        for x in range(width):
            pixels[x, y] = ((x * 255) // max(1, width - 1), (y * 255) // max(1, height - 1),
                            ((x + y) * 255) // max(1, width + height - 2))
    draw = ImageDraw.Draw(image)
    for _ in range(6):
        x0, y0 = rng.randrange(width), rng.randrange(height)
        x1, y1 = x0 + rng.randrange(1, width // 2 + 2), y0 + rng.randrange(1, height // 2 + 2)
        colour = (rng.randrange(256), rng.randrange(256), rng.randrange(256))
        draw.rectangle([x0, y0, x1, y1], fill=colour)
    draw.line([0, 0, width, height], fill=(255, 255, 255), width=1)
    for _ in range(width * height // 20):
        pixels[rng.randrange(width), rng.randrange(height)] = (rng.randrange(256), rng.randrange(256), rng.randrange(256))
    return image


def save(name, image, **options):
    path = os.path.join(OUT, name + ".jpg")
    image.save(path, "JPEG", **options)
    print(f"{name}.jpg {os.path.getsize(path):,} B")


def main():
    os.makedirs(OUT, exist_ok=True)
    base = picture(61, 47, 1)
    samplings = {"444": "4:4:4", "422": "4:2:2", "420": "4:2:0"}
    for label, sampling in samplings.items():
        save(f"baseline-{label}", base, quality=85, subsampling=sampling)
        save(f"progressive-{label}", base, quality=85, subsampling=sampling, progressive=True)
        save(f"optimized-{label}", base, quality=60, subsampling=sampling, optimize=True)
        save(f"restart-{label}", base, quality=85, subsampling=sampling, restart_marker_blocks=3)
    save("progressive-restart-420", base, quality=85, subsampling="4:2:0", progressive=True, restart_marker_rows=1)
    save("quality-5", base, quality=5)
    save("quality-100", base, quality=100, subsampling="4:4:4")
    save("grey", base.convert("L"), quality=85)
    save("grey-progressive", base.convert("L"), quality=85, progressive=True)
    save("cmyk", base.convert("CMYK"), quality=85)
    save("cmyk-progressive", base.convert("CMYK"), quality=85, progressive=True)
    save("rgb-no-transform", base, quality=90, keep_rgb=True)

    # Sizes that aren't whole blocks or whole MCUs, down to one pixel.
    for width, height in [(1, 1), (2, 3), (7, 9), (8, 8), (9, 17), (16, 16), (17, 33), (33, 1), (1, 40)]:
        small = picture(width, height, width * 100 + height)
        save(f"size-{width}x{height}-420", small, quality=85, subsampling="4:2:0")
        save(f"size-{width}x{height}-422-progressive", small, quality=85, subsampling="4:2:2", progressive=True)

    # Larger, so restart intervals and runs of empty blocks come up many times.
    large = picture(200, 150, 9)
    save("large-420", large, quality=75, subsampling="4:2:0")
    save("large-progressive-444", large, quality=75, subsampling="4:4:4", progressive=True)
    save("large-restart-422", large, quality=75, subsampling="4:2:2", restart_marker_blocks=7)


if __name__ == "__main__":
    main()
