#!/usr/bin/env python3
"""Writes the WebP files the image decoder's tests compare on, into tests/CushtyUI.Tests/Images/webp.

    eng/webp-test-images.py

Needs Pillow built with libwebp. The files are checked in, so the tests need neither it nor this script; run it
again only to add a kind. Pictures of several characters go out lossless and lossy, with and without alpha, at
several efforts, so each of the format's tools is used somewhere: the predictor, colour and subtract-green
transforms, a palette of each bit width, the colour cache, backward references.
"""
import os
import random
import shutil
import subprocess

from PIL import Image, ImageDraw

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(REPO, "tests", "CushtyUI.Tests", "Images", "webp")


def drawn(width, height, seed, alpha):
    """Smooth colour, hard edges and some noise."""
    rng = random.Random(seed)
    image = Image.new("RGBA" if alpha else "RGB", (width, height))
    pixels = image.load()
    for y in range(height):
        for x in range(width):
            colour = ((x * 255) // max(1, width - 1), (y * 255) // max(1, height - 1),
                      ((x + y) * 255) // max(1, width + height - 2))
            pixels[x, y] = colour + ((x * 7 + y * 13) % 256,) if alpha else colour
    draw = ImageDraw.Draw(image)
    for _ in range(5):
        x0, y0 = rng.randrange(width), rng.randrange(height)
        x1, y1 = x0 + rng.randrange(1, width // 2 + 2), y0 + rng.randrange(1, height // 2 + 2)
        colour = (rng.randrange(256), rng.randrange(256), rng.randrange(256))
        draw.rectangle([x0, y0, x1, y1], fill=colour + (rng.choice([0, 128, 255]),) if alpha else colour)
    return image


def noise(width, height, seed, alpha):
    rng = random.Random(seed)
    image = Image.new("RGBA" if alpha else "RGB", (width, height))
    image.putdata([tuple(rng.randrange(256) for _ in range(4 if alpha else 3)) for _ in range(width * height)])
    return image


def few_colours(width, height, seed, colours, alpha):
    """A picture of a handful of colours, in runs: what a palette and backward references are for."""
    rng = random.Random(seed)
    palette = [tuple(rng.randrange(256) for _ in range(4 if alpha else 3)) for _ in range(colours)]
    data = []
    colour = palette[0]
    for _ in range(width * height):
        if rng.randrange(5) == 0:
            colour = rng.choice(palette)
        data.append(colour)
    image = Image.new("RGBA" if alpha else "RGB", (width, height))
    image.putdata(data)
    return image


def save(name, image, **options):
    path = os.path.join(OUT, name + ".webp")
    image.save(path, "WEBP", **options)
    print(f"{name}.webp {os.path.getsize(path):,} B")


def main():
    os.makedirs(OUT, exist_ok=True)

    # Lossless.
    for alpha in (False, True):
        tag = "rgba" if alpha else "rgb"
        for method in (0, 3, 6):
            save(f"lossless-drawn-{tag}-m{method}", drawn(61, 47, 1, alpha), lossless=True, method=method, exact=True)
        save(f"lossless-drawn-{tag}-q0", drawn(61, 47, 2, alpha), lossless=True, quality=0, method=1, exact=True)
        save(f"lossless-noise-{tag}", noise(40, 33, 3, alpha), lossless=True, exact=True)
        for colours in (1, 2, 3, 4, 9, 16, 17, 100, 256):
            save(f"lossless-{colours}-colours-{tag}", few_colours(53, 29, colours, colours, alpha),
                 lossless=True, method=4, exact=True)
    for width, height in [(1, 1), (2, 1), (1, 5), (7, 9), (16, 16), (17, 3), (129, 2)]:
        save(f"lossless-size-{width}x{height}", drawn(width, height, width + height, True), lossless=True, exact=True)
        save(f"lossless-size-{width}x{height}-3-colours", few_colours(width, height, width, 3, False), lossless=True)
    save("lossless-large", drawn(300, 200, 7, True), lossless=True, method=6, exact=True)
    save("lossless-large-few", few_colours(300, 200, 8, 12, False), lossless=True, method=6)
    save("lossless-not-exact", drawn(61, 47, 9, True), lossless=True, method=4)

    # Lossy.
    for alpha in (False, True):
        tag = "rgba" if alpha else "rgb"
        for quality in (5, 50, 90, 100):
            save(f"lossy-drawn-{tag}-q{quality}", drawn(61, 47, 10 + quality, alpha), quality=quality, method=4)
        save(f"lossy-noise-{tag}", noise(40, 33, 11, alpha), quality=75)
        save(f"lossy-few-{tag}", few_colours(53, 29, 12, 6, alpha), quality=60, method=6)
    for width, height in [(1, 1), (2, 3), (15, 17), (16, 16), (17, 33), (33, 1), (1, 40)]:
        save(f"lossy-size-{width}x{height}", drawn(width, height, width * 3 + height, False), quality=80)
        save(f"lossy-size-{width}x{height}-alpha", drawn(width, height, width * 5 + height, True), quality=80)
    save("lossy-large", drawn(300, 200, 13, False), quality=70, method=6)
    save("lossy-large-alpha", drawn(300, 200, 14, True), quality=70, method=6, alpha_quality=50)
    save("lossy-sharp", drawn(64, 64, 15, False), quality=30, method=0)

    # Animations, of which the first frame is what is shown.
    frames = [drawn(40, 30, 20 + index, True) for index in range(3)]
    save("animated-lossless", frames[0], save_all=True, append_images=frames[1:], duration=100, lossless=True)
    save("animated-lossy", frames[0], save_all=True, append_images=frames[1:], duration=100, quality=70)
    opaque = [drawn(33, 21, 30 + index, False) for index in range(2)]
    save("animated-lossy-opaque", opaque[0], save_all=True, append_images=opaque[1:], duration=50, quality=80)

    # What Pillow has no setting for, through ImageMagick: the simple loop filter, sharpness, several partitions,
    # an alpha plane stored raw and with each of its filters.
    magick = shutil.which("magick")
    if magick is None:
        print("no ImageMagick: the option-* files were not written")
        return
    source = os.path.join(OUT, "option-source.png")
    drawn(70, 53, 40, True).save(source)
    options = {
        "simple-filter": ["webp:filter-type=0"],
        "sharpness-3": ["webp:filter-sharpness=3"],
        "sharpness-7": ["webp:filter-sharpness=7", "webp:filter-strength=80"],
        "no-filter": ["webp:filter-strength=0"],
        "partitions-1": ["webp:partitions=1"],
        "partitions-3": ["webp:partitions=3", "webp:filter-type=0"],
        "segments-1": ["webp:segments=1"],
        "alpha-raw": ["webp:alpha-compression=0"],
        "alpha-raw-filtered": ["webp:alpha-compression=0", "webp:alpha-filtering=2"],
        "alpha-filter-fast": ["webp:alpha-filtering=1"],
        "alpha-filter-best": ["webp:alpha-filtering=2", "webp:alpha-quality=60"],
        "alpha-unfiltered": ["webp:alpha-filtering=0"],
    }
    for name, defines in options.items():
        path = os.path.join(OUT, f"lossy-option-{name}.webp")
        command = [magick, source, "-quality", "70"]
        for define in defines:
            command += ["-define", define]
        subprocess.run(command + [path], check=True)
        print(f"lossy-option-{name}.webp {os.path.getsize(path):,} B")
    os.remove(source)


if __name__ == "__main__":
    main()
