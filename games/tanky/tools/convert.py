"""Convert Tanky's drawing, the toys, the battery and the effects into the assets of every console but the Game Boy, which has
its own drawings: see gameboy.py."""
import math, runpy, struct
from pathlib import Path
from PIL import Image
OUT = Path(__file__).parents[1] / 'assets'

def md(c): return tuple(min(7, (v * 7 + 127) // 255) * 255 // 7 for v in c)

def quantize(im, n=15):
    """At most n opaque colours of the console's 512, binary alpha."""
    px = [p for p in im.getdata()]
    opaque = [md(p[:3]) for p in px if p[3] > 127]
    if len(set(opaque)) > n:
        strip = Image.new('RGB', (len(opaque), 1)); strip.putdata([p[:3] for p in px if p[3] > 127])
        k = n
        while True:
            q = strip.quantize(k, Image.Quantize.MEDIANCUT, kmeans=4, dither=0)
            pal = [tuple(q.getpalette()[i * 3:i * 3 + 3]) for i in range(k)]
            cols = {md(c) for c in pal}
            if len(cols) <= n: break
            k -= 1
        cols = list(cols)
        def near(c): return min(cols, key=lambda d: sum(w * (a - b) ** 2 for w, a, b in zip((3, 6, 1), c, d)))
        res = [(*near(p[:3]), 255) if p[3] > 127 else (0, 0, 0, 0) for p in px]
    else:
        res = [(*md(p[:3]), 255) if p[3] > 127 else (0, 0, 0, 0) for p in px]
    o = Image.new('RGBA', im.size); o.putdata(res); return o

K, G1, G2, W = (0, 0, 0), (85, 85, 85), (170, 170, 170), (255, 255, 255)
# One palette for every sprite of the Master System and the Game Gear.
SMS = [K, G1, G2, W, (85, 0, 85), (170, 0, 170), (0, 0, 85), (255, 0, 0), (170, 0, 0), (255, 170, 170),
       (255, 170, 0), (170, 85, 0), (255, 255, 0), (0, 170, 0), (85, 255, 85)]
# Three colours for each NES sheet.
GREY = [K, (173, 173, 173), W]
NES = {'tanky': GREY, 'cannon': GREY, 'shot': GREY, 'flag': GREY, 'toys': [K, (181, 49, 32), W],
       'explosion': [K, (234, 158, 34), W], 'battery': [K, (56, 135, 0), W]}

def remap(im, pal):
    cache = {}
    def near(c):
        if c not in cache: cache[c] = min(pal, key=lambda d: sum(w * (a - b) ** 2 for w, a, b in zip((3, 6, 1), c, d)))
        return cache[c]
    o = Image.new('RGBA', im.size)
    o.putdata([(*near(p[:3]), 255) if p[3] > 127 else (0, 0, 0, 0) for p in im.getdata()]); return o

WIDTHS = {'tanky': 32, 'cannon': 16, 'shot': 8, 'toys': 24, 'flag': 16, 'explosion': 24, 'battery': 32}
ASE = runpy.run_path(str(Path(__file__).parent / 'ase.py'))
def save(name, console, sheet): ASE['write'](OUT / f'sprites/{name}.{console}.aseprite', sheet, WIDTHS[name])

def emit(name, im, rich, three=None):
    """Save a sheet for each console: 15 colours, the shared 15 and three."""
    for console, sheet in ('md', rich), ('sms', remap(im, SMS)), ('nes', remap(three or im, NES[name])): save(name, console, sheet)

def strip(frames):
    o = Image.new('RGBA', (sum(f.width for f in frames), frames[0].height)); x = 0
    for f in frames: o.paste(f, (x, 0)); x += f.width
    return o

# Tanky is SuperJMN's drawing, and the toys and the shot are drawn by hand in art.py: the originals lose their shape at this size.
ART = runpy.run_path(str(Path(__file__).parent / 'art.py'))
TILTS = [-45, -27, 0, 27, 45]
def aim(f, a): return round(62 * f(math.radians(a)))
def drawn(name, frames):
    for i, console in enumerate(('md', 'sms')): save(name, console, ART['sheet'](frames, i))
    save(name, 'nes', ART['sheet'](frames, 0, NES[name]))
DRAWING = runpy.run_path(str(Path(__file__).parent / 'drawing.py'))
hulls, tread, turned = DRAWING['load'](Path(__file__).parents[1] / 'art/tanky.aseprite'); drawn('tanky', hulls + [tread])
def barrel(a): return turned(a, (8 - (aim(math.cos, a) >> 4), 8 - (aim(math.sin, a) >> 4)))
# The cannon's eight aims at each of the five tilts, as Tank.Draw picks them.
poses = [(t, -110 + 10 * (5 + turn + i)) for t, turn in zip(TILTS, (-5, -3, 0, 3, 5)) for i in range(8)]
drawn('cannon', [barrel(a) for _, a in poses])
# AimX and AimY of src/tank.rcs.
print('aim x', [aim(math.cos, a) for a in range(-110, 70, 10)])
print('aim y', [aim(math.sin, a) for a in range(-110, 70, 10)])
# The mouse in frames 0 to 3, the drone in 4 to 6, the hopper in 7 to 9 and the cork gun in 10 to 12. On the NES the
# cork gun takes the battery's green instead of the red of the other toys.
def tall(frame): return frame + ART['blank'](24, 8)
toys = [tall(ART['mouse'](k)) for k in range(4)] + [tall(ART['drone'](k)) for k in range(3)] + [ART['hopper'](k) for k in range(3)]
guns = [ART['popgun'](40), ART['popgun'](40, 3), ART['popgun'](70)]
drawn('toys', toys + guns)
save('toys', 'nes', strip([ART['sheet'](toys, 0, NES['toys']), ART['sheet'](guns, 0, NES['battery'])]))
# Tanky's shot, the drone's bomb and the cork.
shots = [ART['shot'](), ART['bomb'](), ART['cork']()]; drawn('shot', shots)

# On the Mega Drive the toys and the shots share some greys, to stay within one palette of 15 colours.
same = {'G': 'm', 'D': 'n', 'q': 'm', 'o': 'O'}
for name, frames in (('toys', toys + guns), ('shot', shots)):
    save(name, 'md', ART['sheet']([[[same.get(c, c) for c in row] for row in f] for f in frames], 0))

ART['sheet']([ART['letter'](g) for g in ART['FONT']], 0).save(OUT / 'fonts/font.png')

drawn('flag', [ART['cloth'](k) for k in range(4)])
drawn('explosion', [ART['blast'](k) for k in range(4)])

# The battery of hud.gd: outline, shell, nub and four cells.
fr = []
for hp in range(5):
    c = Image.new('RGBA', (32, 8)); d = c.load()
    def rect(x, y, w, h, col):
        for j in range(y, y + h):
            for i in range(x, x + w): d[i, j] = (*col, 255)
    ol, shl, em = (24, 20, 30), (226, 228, 236), (98, 102, 118)
    rect(0, 0, 25, 8, ol); rect(25, 1, 3, 6, ol); rect(1, 1, 23, 6, shl); rect(24, 2, 3, 4, shl); rect(2, 2, 21, 4, ol)
    ch = [(232, 51, 41), (255, 222, 69), (89, 217, 89)][min(max(hp, 1), 3) - 1]
    for i in range(4): rect(3 + i * 5, 2, 4, 4, ch if i < hp else em)
    fr.append(c)
sh = strip(fr); three = Image.new('RGBA', sh.size)
# With three colours an empty cell is as dark as the outline.
three.putdata([(*K, 255) if p[:3] == em else p for p in sh.getdata()])
emit('battery', sh, quantize(sh), three)

# PSG effects: (tone period or None, tone attenuation, noise mode, noise attenuation) per frame.
def sfx(name, frames):
    d = bytearray(256); d[:4] = b'Vgm '; struct.pack_into('<I', d, 8, 0x161); struct.pack_into('<I', d, 0xC, 3579545)
    struct.pack_into('<I', d, 0x18, 735 * (len(frames) + 1)); struct.pack_into('<I', d, 0x24, 60)
    struct.pack_into('<HBB', d, 0x28, 9, 16, 0); struct.pack_into('<I', d, 0x34, 256 - 0x34)
    w = lambda v: d.extend((0x50, v)); mode = None
    for p, ta, nm, na in frames:
        if p: w(0xC0 | p & 15); w(p >> 4); w(0xD0 | ta)
        if nm is not None:
            if nm != mode: w(0xE0 | nm); mode = nm
            w(0xF0 | na)
        d.append(0x62)
    w(0xDF)
    if mode is not None: w(0xFF)
    d.append(0x62); d.append(0x66); struct.pack_into('<I', d, 4, len(d) - 4)
    (OUT / f'sfx/{name}.sms.vgm').write_bytes(d)
sfx('jump', [(420 - i * 18, 3 + i // 3, None, 0) for i in range(16)])
sfx('shoot', [(150 + i * 45, 3 + i, 4, 2 + i) for i in range(10)])
sfx('boom', [(500 + i * 18, 4 + i // 3, 5 if i < 8 else 6, min(15, 1 + i // 2)) for i in range(28)])
sfx('hurt', [(300 if i // 3 % 2 else 440, 3 + i // 3, None, 0) for i in range(20)])
sfx('boing', [(520 - (i * 26 if i < 9 else 234 - (i % 3) * 30), 4 + i // 3, None, 0) for i in range(18)])
sfx('door', [(700 - (i // 4) * 60, 3 + i // 5, 6 if i % 8 < 2 else None, 6) for i in range(32)])
