"""Read the drawings of `art/` and write the sprites that the game reads, all of them .aseprite files."""
import struct, zlib
from PIL import Image

# The animations of each sprite: name, first and last frame, and the milliseconds of each drawing.
TAGS = {'toys': [('propeller', 4, 6, 50)], 'flag': [('wave', 0, 3, 133)]}

def _text(s): b = s.encode(); return struct.pack('<H', len(b)) + b
def _chunk(kind, data): return struct.pack('<IH', len(data) + 6, kind) + data

def write(path, strip, width):
    """Save the frames, `width` pixels wide and side by side in `strip`, as one layer with the tags of its sprite."""
    tags = TAGS.get(path.name.split('.')[0], []); out = b''; count = strip.width // width
    for n in range(count):
        chunks = []
        if n == 0:
            chunks.append(_chunk(0x2004, struct.pack('<6HB3x', 3, 0, 0, 0, 0, 0, 255) + _text('drawing')))
            if tags:
                chunks.append(_chunk(0x2018, struct.pack('<H8x', len(tags)) + b''.join(
                    struct.pack('<HHBH6x4B', a, b, 0, 0, 90, 140, 220, 0) + _text(name) for name, a, b, _ in tags)))
        im = strip.crop((n * width, 0, n * width + width, strip.height)); box = im.getbbox()
        if box:
            im = im.crop(box)
            chunks.append(_chunk(0x2005, struct.pack('<HhhBHh5xHH', 0, box[0], box[1], 255, 2, 0, *im.size) + zlib.compress(im.tobytes())))
        body = b''.join(chunks); time = next((ms for _, a, b, ms in tags if a <= n <= b), 100)
        out += struct.pack('<IHHH2xI', len(body) + 16, 0xF1FA, len(chunks), time, len(chunks)) + body
    head = struct.pack('<IHHHHHIHIIB3xHBBhhHH84x', len(out) + 128, 0xA5E0, count, width, strip.height, 32, 1, 100, 0, 0, 0, 0, 1, 1, 0, 0, 8, 8)
    path.write_bytes(head + out)

def read(path):
    """The canvas size, the tags {name: first frame} and, for each frame, {visible layer: RGBA image of the canvas}."""
    d = open(path, 'rb').read(); _, magic, count, w, h, depth = struct.unpack_from('<IHHHHH', d)
    assert magic == 0xA5E0, 'not an .aseprite file'
    clear = d[28]; p = 128; names, hidden, tags, frames, palette = [], set(), {}, [], {}
    for n in range(count):
        size, _, old, _, new = struct.unpack_from('<IHHH2xI', d, p); q = p + 16; cels = {}; frames.append(cels)
        for _ in range(new or old):
            length, kind = struct.unpack_from('<IH', d, q); c = q + 6; q += length
            if kind == 0x2004:
                t = struct.unpack_from('<H', d, c + 16)[0]; names.append(d[c + 18:c + 18 + t].decode())
                if not d[c] & 1: hidden.add(names[-1])
            elif kind == 0x2019:
                _, a, b = struct.unpack_from('<III', d, c); e = c + 20
                for i in range(a, b + 1):
                    has = struct.unpack_from('<H', d, e)[0]; palette[i] = tuple(d[e + 2:e + 6]); e += 6
                    if has & 1: e += 2 + struct.unpack_from('<H', d, e)[0]
            elif kind == 0x2018:
                e = c + 10
                for _ in range(struct.unpack_from('<H', d, c)[0]):
                    t = struct.unpack_from('<H', d, e + 17)[0]; tags[d[e + 19:e + 19 + t].decode()] = struct.unpack_from('<H', d, e)[0]; e += 19 + t
            elif kind == 0x2005:
                layer, x, y, _, form = struct.unpack_from('<HhhBH', d, c); name = names[layer]
                if form == 1: cels[name] = frames[struct.unpack_from('<H', d, c + 16)[0]][name].copy(); continue
                assert form in (0, 2), f'layer {name} is a tile map'
                iw, ih = struct.unpack_from('<HH', d, c + 16); raw = d[c + 20:q]
                if form == 2: raw = zlib.decompress(raw)
                if depth == 32: im = Image.frombytes('RGBA', (iw, ih), raw)
                elif depth == 16: im = Image.frombytes('LA', (iw, ih), raw).convert('RGBA')
                else: im = Image.new('RGBA', (iw, ih)); im.putdata([(0, 0, 0, 0) if v == clear else palette[v] for v in raw])
                full = Image.new('RGBA', (w, h)); full.paste(im, (x, y)); cels[name] = full
        p += size
    return (w, h), tags, [{name: im for name, im in cels.items() if name not in hidden} for cels in frames]
