"""Draws the extension icon, `icon.png`, as 32x32 pixel art scaled to 256x256. Run: python3 images/icon.py"""
from pathlib import Path

from PIL import Image

GRID, SCALE = 32, 8
BACKGROUND, SHADOW, LETTER, SHARP = (36, 38, 77), (18, 19, 40), (244, 233, 200), (255, 159, 67)
TARGETS = [(139, 172, 15), (228, 87, 46), (58, 134, 255), (247, 184, 1)]  # Game Boy, NES, Master System, Game Gear

R = ["####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#"]
HASH = [".#.#.", ".#.#.", "#####", ".#.#.", "#####", ".#.#.", ".#.#."]

pixels = [[BACKGROUND] * GRID for _ in range(GRID)]
for row, cut in ((0, 2), (1, 1), (GRID - 2, 1), (GRID - 1, 2)):
    for column in [*range(cut), *range(GRID - cut, GRID)]:
        pixels[row][column] = None


def glyph(rows, left, top, color):
    for y, line in enumerate(rows):
        for x, cell in enumerate(line):
            if cell == "#":
                for dy in range(2):
                    for dx in range(2):
                        pixels[top + 2 * y + dy + 1][left + 2 * x + dx + 1] = SHADOW
    for y, line in enumerate(rows):
        for x, cell in enumerate(line):
            if cell == "#":
                for dy in range(2):
                    for dx in range(2):
                        pixels[top + 2 * y + dy][left + 2 * x + dx] = color


glyph(R, 5, 6, LETTER)
glyph(HASH, 17, 6, SHARP)
for index, color in enumerate(TARGETS):
    for row in (24, 25):
        for column in range(5 + 6 * index, 9 + 6 * index):
            pixels[row][column] = color

image = Image.new("RGBA", (GRID * SCALE, GRID * SCALE))
for y in range(GRID):
    for x in range(GRID):
        if pixels[y][x] is not None:
            for dy in range(SCALE):
                for dx in range(SCALE):
                    image.putpixel((x * SCALE + dx, y * SCALE + dy), (*pixels[y][x], 255))
image.save(Path(__file__).resolve().parent.parent / "icon.png")
