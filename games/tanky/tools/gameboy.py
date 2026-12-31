"""Turn the Game Boy drawings, art/gameboy/*.aseprite, into its sheets: python3 games/tanky/tools/gameboy.py.

They are drawn by hand and enter the game pixel by pixel. `valle` and `cueva` show the tiles as whole pictures, which
SHEETS cuts, and the other files have a frame for each picture.
"""
import re, runpy
from pathlib import Path
from PIL import Image

HERE = Path(__file__).parent
ART, OUT = HERE.parent / 'art/gameboy', HERE.parent / 'assets'
ASE = runpy.run_path(str(HERE / 'ase.py'))
WORLD = runpy.run_path(str(HERE / 'world.py'))
MODEL = runpy.run_path(str(HERE / 'art.py'))
TONES = (0, 85, 170, 255)
TILTS = (-45, -27, 0, 27, 45)
SPRITES = {'enemigos': 'toys', 'disparos': 'shot', 'explosion': 'explosion', 'bandera': 'flag', 'bateria': 'battery'}


def spread(column, row, name, width=1, height=1):
    return {(column + x, row + y): f'{name}{y * width + x}' for y in range(height) for x in range(width)}


GROUND = {(0, 6): 'grassleft', (1, 6): 'grass0', (2, 6): 'grass1', (3, 6): 'grassright',
          (0, 7): 'earthleft', (1, 7): 'earth0', (2, 7): 'earth1', (3, 7): 'earthright', (1, 8): 'earth2'}
# Where each tile is in the picture, in columns and rows of 16 pixels.
SHEETS = {
    'valle': spread(0, 0, 'crown', 3, 3) | {(1, 3): 'trunk', (1, 4): 'roots'} | spread(4, 0, 'mountain', 4, 3)
             | spread(9, 0, 'cloud', 3) | spread(9, 2, 'bush', 2) | spread(12, 2, 'boulder', 2) | {(4, 4): 'flower'}
             | spread(15, 0, 'door', 1, 2) | spread(17, 0, 'pole', 1, 3) | GROUND
             | {(5, 7): 'up27low', (5, 8): 'up27lowunder', (6, 7): 'up27high', (7, 7): 'down27high', (8, 7): 'down27low', (8, 8): 'down27lowunder',
                (10, 7): 'up45', (10, 8): 'up45under', (11, 7): 'down45', (11, 8): 'down45under',
                (13, 6): 'brick', (15, 6): 'block', (13, 8): 'plankleft', (14, 8): 'plank', (15, 8): 'plankright'},
    'cueva': {(c, r - 6): name for (c, r), name in GROUND.items()} | {(5, 1): 'down45', (7, 0): 'stalactite'} | spread(9, 0, 'crystal', 1, 2),
}


def tone(pixel):
    return min(TONES, key=lambda t: abs(t - sum(pixel[:3]) / 3))


def frames(name):
    """The frames of a drawing with its visible layers joined, in the console's tones."""
    size, _, cels = ASE['read'](ART / f'{name}.aseprite')
    out = []
    for frame in cels:
        whole = Image.new('RGBA', size)
        for layer, image in frame.items():
            if 'referencia' not in layer:
                whole.alpha_composite(image)
        whole.putdata([(*[tone(p)] * 3, 255) if p[3] > 127 else (0, 0, 0, 0) for p in whole.getdata()])
        out.append(whole)
    if name in ('tanky', 'canon', *SPRITES) and any(p == (85, 85, 85, 255) for image in out for p in image.getdata()):
        print(f'{name}: a sprite shows three tones, so where its dark grey meets the light one it turns light')
    return out


def save(name, images):
    out = Image.new('RGBA', (sum(i.width for i in images), images[0].height))
    for n, image in enumerate(images):
        out.paste(image, (n * image.width, 0))
    ASE['write'](OUT / f'sprites/{name}.gb.aseprite', out, images[0].width)


def cannon(hulls, aims):
    """The cannon's eight aims at each tilt. The console puts the leftmost sprite in front, whatever the drawing order,
    so it leaves out what the tank covers."""
    out = []
    for tilt, turn, hull in zip(TILTS, (-5, -3, 0, 3, 5), hulls):
        for i in range(8):
            n = 5 + turn + i
            x, y = WORLD['math'].cos(WORLD['math'].radians(10 * n - 110)), WORLD['math'].sin(WORLD['math'].radians(10 * n - 110))
            px, py = MODEL['PIVOTS'][tilt]
            left, up = 8 + px + (round(62 * x) >> 4), 16 + py + (round(62 * y) >> 4)
            frame = aims[n].copy()
            for v in range(16):
                for u in range(16):
                    if 0 <= left + u < 32 and 0 <= up + v < 32 and hull.getpixel((left + u, up + v))[3]:
                        frame.putpixel((u, v), (0, 0, 0, 0))
            out.append(frame)
    return out


def tilesets():
    ids, count = {}, 0
    for name, _, _, moving in WORLD['tiles']():
        ids[name] = count
        count += len(moving)
    valley, water = frames('valle')[0], frames('agua')
    for sheet, picture in (('stage1', valley), ('cave1', frames('cueva')[0])):
        out = Image.new('RGBA', (256, (count + 15) // 16 * 16), (255, 255, 255, 255))

        def place(tile, source, x, y):
            out.alpha_composite(source.crop((x, y, x + 16, y + 16)), (tile % 16 * 16, tile // 16 * 16))
        # The cave has the valley's bricks, boards, stones and doors.
        for source, cells in ((valley, SHEETS['valle']),) + (((picture, SHEETS['cueva']),) if sheet == 'cave1' else ()):
            for (column, row), name in cells.items():
                if source is picture:
                    out.paste((255, 255, 255, 255), (ids[name] % 16 * 16, ids[name] // 16 * 16, ids[name] % 16 * 16 + 16, ids[name] // 16 * 16 + 16))
                place(ids[name], source, column * 16, row * 16)
        for n, frame in enumerate(water):
            place(ids['water'] + n, frame, 0, 0)
            place(ids['deep'] + n, frame, 0, 16)
        out = out.convert('RGB')
        out.save(OUT / f'tilesets/{sheet}.gb.png')
        used = {int(v) - 1 for v in re.search(r'csv">(.*?)</data>', (OUT / f'maps/{sheet}.tmx').read_text(), re.S)[1].split(',')}
        pieces = {out.crop((t % 16 * 16 + x, t // 16 * 16 + y, t % 16 * 16 + x + 8, t // 16 * 16 + y + 8)).tobytes() for t in used for x in (0, 8) for y in (0, 8)}
        print(f'{sheet}: {len(pieces)} different pieces of 8x8')


if __name__ == '__main__':
    tank = frames('tanky')
    save('tanky', tank)
    save('cannon', cannon(tank, frames('canon')))
    for drawing, sheet in SPRITES.items():
        save(sheet, frames(drawing))
    tilesets()
