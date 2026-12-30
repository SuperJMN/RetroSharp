#!/usr/bin/env python3
"""Build original geometric test art from tile counts, palette budgets and flip relations."""

import json
import re
import struct
import zlib
from pathlib import Path


HERE = Path(__file__).resolve().parent
FLIPS = "-hvr"  # identity, horizontal, vertical, half turn


def png(width, height, rows):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    header = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    data = b"".join(b"\0" + b"".join(row) for row in rows)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
            + chunk(b"IDAT", zlib.compress(data, 9)) + chunk(b"IEND", b""))


def aseprite(frames, tags=None, box=None):
    """An Aseprite file of one layer: each frame a list of rows of RGBA pixels, shown for the time its tag gives it."""
    def text(name):
        return struct.pack("<H", len(name.encode())) + name.encode()

    def chunk(kind, data):
        return struct.pack("<IH", 6 + len(data), kind) + data

    height, width = len(frames[0]), len(frames[0][0])
    colors = [bytes(4), *dict.fromkeys(pixel for rows in frames for row in rows for pixel in row if pixel[3])]
    index = {color: i for i, color in enumerate(colors)}
    milliseconds = [100] * len(frames)
    for first, *times in (tags or {}).values():
        milliseconds[first:first + len(times)] = times
    setup = [
        chunk(0x2019, struct.pack("<III8x", len(colors), 0, len(colors) - 1)
              + b"".join(bytes(2) + color for color in colors)),
        chunk(0x2004, struct.pack("<HHHHHHB3x", 3, 0, 0, 0, 0, 0, 255) + text("character")),
    ]
    if tags:
        setup.append(chunk(0x2018, struct.pack("<H8x", len(tags)) + b"".join(
            struct.pack("<HHBH10x", first, first + len(times) - 1, 0, 0) + text(name)
            for name, (first, *times) in tags.items())))
    if box:
        setup.append(chunk(0x2022, struct.pack("<III", 1, 0, 0) + text("box") + struct.pack("<IiiII", 0, *box)))
    body = b""
    for number, rows in enumerate(frames):
        pixels = bytes(index.get(pixel, 0) for row in rows for pixel in row)
        # Stored, not deflated, so that every zlib writes the same bytes.
        cel = chunk(0x2005, struct.pack("<HhhBHh5xHH", 0, 0, 0, 255, 2, 0, width, height) + zlib.compress(pixels, 0))
        chunks = [*(setup if number == 0 else []), cel]
        data = b"".join(chunks)
        body += struct.pack("<IHHH2xI", 16 + len(data), 0xF1FA, len(chunks), milliseconds[number], len(chunks)) + data
    header = struct.pack("<IHHHHHIH8xB3xHBBhhHH84x", 128 + len(body), 0xA5E0, len(frames), width, height, 8, 1, 100,
                         0, len(colors), 1, 1, 0, 0, 16, 16)
    return header + body


def flip(tile, axis):
    if axis in "vr":
        tile = tile[::-1]
    if axis in "hr":
        tile = tuple(row[::-1] for row in tile)
    return tile


def jewel(code, width, height, colors, seed, used):
    # A symmetry prefix groups pixels that must have the same colour. A repeated
    # tile instead uses @index and the transform of that earlier tile.
    counts = code.lstrip("bhvr")
    symmetry = code[:len(code) - len(counts)]
    axes = FLIPS if symmetry == "b" else "-" + symmetry
    indices = tuple(tuple(range(y * width, (y + 1) * width)) for y in range(height))
    groups = sorted({tuple(sorted(set(group))) for group in zip(
        *(sum(flip(indices, axis), ()) for axis in axes))})
    pixels = []
    for pair in counts.split(","):
        color, count = map(int, pair.split(":"))
        pixels.extend([colors[color]] * count)
    # From a transparent rim to the brightest facet.
    pixels.sort(key=lambda c: (c[3], sum(c[:3])))
    for attempt in range(500):
        phase = seed + attempt * 701
        cx = width - 1 + phase % 7 - 3
        cy = height - 1 + (phase // 7) % 7 - 3

        def distance(group):
            y, x = divmod(group[0], width)
            dx, dy = abs(2*x - cx), abs(2*y - cy)
            return (3 * max(dx, dy) + min(dx, dy) * (phase % 4),
                    (x * 19 + y * phase) % 71)

        order = sorted(groups, key=distance, reverse=True)
        result = [None] * (width * height)
        for i, pixel in zip((p for group in order for p in group), pixels, strict=True):
            result[i] = pixel
        tile = tuple(tuple(result[i] for i in row) for row in indices)
        variants = {flip(tile, axis) for axis in FLIPS}
        if len(variants) * len(axes) == 4 and tile not in used:
            used.update(variants)
            return tile
    raise ValueError(f"Cannot fit a distinct tile for {code}")


# Each digit is one four-bit row of a small sans-serif face.
GLYPHS = {
    "A": "699f999", "B": "e99e99e", "C": "7888887", "D": "e99999e", "E": "f88e88f",
    "F": "f88e888", "G": "788b997", "H": "999f999", "I": "e44444e", "J": "72222a4",
    "K": "99aca99", "L": "888888f", "M": "9ff9999", "N": "9ddbb99", "O": "6999996",
    "P": "e99e888", "Q": "69999a5", "R": "e99ea99", "S": "788611e", "T": "f444444",
    "U": "9999996", "V": "9999966", "W": "9999ff9", "X": "9966699", "Y": "aa44444",
    "Z": "f11248f", "0": "69bdd96", "1": "4c4444e", "2": "691248f", "3": "e11611e",
    "4": "26aaf22", "5": "f88e11e", "6": "688e996", "7": "f112244", "8": "6996996",
    "9": "6997116", ".": "0000066", ",": "0000664", "!": "4444404", "?": "6912404",
    "'": "6440000", "-": "000e000", ":": "0660066", ">": "0842480",
    "a": "0071797", "b": "88e999e", "c": "0078887", "d": "1179997", "e": "0069f87",
    "f": "348e888", "g": "0079716", "h": "88e9999", "i": "40c444e", "j": "20222a4",
    "k": "889aca9", "l": "c44444e", "m": "009ff99", "n": "00e9999", "o": "0069996",
    "p": "00e99e8", "q": "0079971", "r": "00bc888", "s": "007861e", "t": "44e4442",
    "u": "0099997", "v": "0099996", "w": "00999f9", "x": "0099699", "y": "0099716",
    "z": "00f124f",
}


def font(sheet, colors):
    rows = [[bytes(4)] * sheet["width"] for _ in range(8)]
    for index, character in enumerate(sheet["glyphs"]):
        for y, row in enumerate(GLYPHS[character]):
            for x in range(4):
                if int(row, 16) & (8 >> x):
                    column = index * 8 + x + 2
                    rows[y][column] = colors[1]
                    if len(colors) == 3:
                        rows[y + 1][column + 1] = colors[2]
    return rows


def render(sheet):
    width, height, frame = sheet["width"], sheet["height"], sheet["frame"]
    colors = [bytes.fromhex(color) for color in sheet["colors"]]
    if "glyphs" in sheet:
        return font(sheet, colors)
    widths = [min(8, frame - x) for x in range(0, frame, 8)] * (width // frame)
    used, tiles, rows = set(), [], []
    seed = sheet.get("seed", 0)
    for row in sheet["rows"]:
        strip = []
        for code, w in zip(row.split(), widths, strict=True):
            if code.startswith("@"):
                ref, _, palette = code.partition("/")
                tile = flip(tiles[int(ref[1:-1])], ref[-1])
                if palette:
                    pairs = (map(int, pair.split(":")) for pair in palette.split(","))
                    swap = {colors[a]: colors[b] for a, b in pairs}
                    tile = tuple(tuple(swap.get(c, c) for c in row) for row in tile)
                    used.update(flip(tile, axis) for axis in FLIPS)
            else:
                tile = jewel(code, w, min(8, height - len(rows)), colors, seed + len(tiles) * 157, used)
            tiles.append(tile)
            strip.append(tile)
        rows.extend(sum(line, ()) for line in zip(*strip, strict=True))
    return rows


def encode(rows, sheet, path, characters):
    if path.endswith(".png"):
        return png(sheet["width"], sheet["height"], rows)
    # hero.gb.aseprite and hero.aseprite are files of one character.
    character = characters.get(re.sub(r"(\.\w+)+$", "", path), {})
    frame = sheet["frame"]
    frames = [[row[x:x + frame] for row in rows] for x in range(0, sheet["width"], frame)]
    return aseprite(frames, character.get("tags"), character.get("box"))


def generate(root):
    characters = json.loads((HERE / "characters.json").read_text())
    for sheet in json.loads((HERE / "graphics.json").read_text()):
        rows = render(sheet)
        for path in sheet["paths"]:
            target = root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(encode(rows, sheet, path, characters))


if __name__ == "__main__":
    generate(HERE.parent.parent)
