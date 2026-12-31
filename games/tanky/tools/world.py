"""Draw the tilesets of the stage and its cave for every console but the Game Boy: python3 games/tanky/tools/world.py.

A green valley under snowy mountains, and a cave of violet rock with crystals. A tile is a 16x16 grid of the
letters of COLOURS. Each has its place in TILES, which the maps refer to, so add new tiles at the end.
"""
import math
from pathlib import Path
from PIL import Image

OUT = Path(__file__).parents[1] / 'assets/tilesets'

COLOURS = {  # letter: Mega Drive, Master System and Game Gear
    ' ': ((63, 191, 255), (63, 191, 255)),    # the sky: the map's background colour, exactly
    'k': ((73, 36, 73), (85, 0, 85)),         # outline
    'g': ((73, 182, 73), (0, 170, 0)),        # grass
    'l': ((146, 219, 73), (170, 255, 85)),
    'd': ((0, 109, 73), (0, 85, 0)),
    's': ((219, 146, 73), (255, 170, 85)),    # earth and trunks
    't': ((182, 109, 36), (170, 85, 0)),
    'u': ((109, 73, 36), (85, 0, 0)),
    'c': ((255, 219, 146), (255, 255, 170)),  # wood
    'w': ((255, 255, 255), (255, 255, 255)),  # clouds
    'v': ((182, 219, 255), (170, 255, 255)),
    'h': ((109, 146, 219), (85, 170, 170)),   # mountains far away
    'i': ((73, 109, 182), (85, 85, 170)),
    'r': ((219, 73, 73), (255, 85, 85)),      # bricks and flowers
    'q': ((255, 146, 146), (255, 170, 85)),
    'x': ((146, 36, 73), (85, 0, 85)),
    'b': ((73, 109, 219), (0, 85, 255)),      # water
    'e': ((146, 182, 255), (63, 191, 255)),
    'n': ((36, 36, 146), (0, 0, 170)),
    'a': ((146, 146, 146), (170, 170, 170)),  # stone
    'y': ((255, 219, 73), (255, 255, 170)),
    'o': ((182, 109, 36), (170, 85, 0)),
}
# The cave's rock is violet and its dark has no sky.
CAVE = {' ': ((36, 0, 73), (36, 0, 73)), 's': ((146, 73, 182), (170, 85, 170)), 't': ((109, 73, 182), (85, 85, 170)),
        'u': ((73, 36, 109), (85, 0, 85)), 'c': ((219, 182, 255), (170, 170, 255)),
        'g': ((36, 146, 146), (0, 170, 170)), 'l': ((109, 219, 182), (85, 255, 170)), 'd': ((0, 73, 109), (0, 0, 170)),
        'o': ((219, 146, 36), (255, 170, 85)),
        'h': ((73, 36, 109), (85, 0, 85)), 'i': ((36, 0, 109), (0, 0, 85))}

# On the NES a tile takes three colours beside the sky. Each palette says which one every letter becomes.
NES = {
    'land': {'l': 'g', 'g': 'g', 'd': 'k', 'k': 'k', 's': 't', 't': 't', 'u': 'k', 'c': 't'},
    'air': {'w': 'w', 'v': 'v', 'h': 'h', 'i': 'h'},
    'clay': {'r': 'r', 'q': 'c', 'x': 'k', 'c': 'c', 'k': 'k', 'w': 'c', 'v': 'c', 'a': 'c', 'n': 'k', 'o': 'r', 'g': 'k', 'y': 'c'},
    'water': {'b': 'b', 'e': 'y', 'n': 'k', 'k': 'k', 'y': 'y', 'w': 'y', 'v': 'y', 'a': 'b'},
}


def blank(letter=' '):
    return [[letter] * 16 for _ in range(16)]


def draw(rule, width=1, height=1):
    """The tiles of a picture whose pixel x, y is rule(x, y), in rows."""
    return [[[rule(tx * 16 + x, ty * 16 + y) for x in range(16)] for y in range(16)] for ty in range(height) for tx in range(width)]


def rock(x, y, across, down, wide, high):
    """A stone set in the earth, or None outside it."""
    away = ((x - across) / wide) ** 2 + ((y - down) / high) ** 2
    if away > 1:
        return None
    return 'u' if y - down > high * .35 or x - across > wide * .65 else 's'


def earth(x, y, kind):
    """Earth with clods, with a big stone or with pebbles."""
    stones = (((4, 5, 2.2, 1.6), (11, 12, 2.6, 1.7)), ((8, 8, 6, 4.6),), ((4, 11, 3.2, 2.4), (11, 5, 3.6, 2.6), (12, 13, 1.8, 1.4)))[kind]
    for stone in stones:
        letter = rock(x, y, *stone)
        if letter:
            return letter
    return 'u' if (x, y) in ((1, 14), (2, 14), (9, 2), (14, 9), (15, 9)) else 't'


BLADES = (2, 4, 6, 3, 1, 3, 5, 7, 4, 2, 0, 3, 5, 4, 1, 0)


def ground(top, kind=0, left=False, right=False):
    """Grass that hangs over the earth; top(x) is the surface, in pixels below the tile's top."""
    def rule(x, y):
        depth = y - top(x)
        if depth < 0:
            return ' '
        edge = 4 + BLADES[x]
        if depth < 1:
            letter = 'd'
        elif depth < 3:
            letter = 'l'
        elif depth < edge:
            letter = 'l' if BLADES[x] > 4 and depth == edge - 3 else 'g'
        elif depth < edge + 1:
            letter = 'd'
        elif depth < edge + 2:
            letter = 'u'
        else:
            letter = earth(x, y, kind)
        if (left and x == 0) or (right and x == 15):
            return 'k'
        return letter
    return draw(rule)[0]


def ridge(x):
    """The height of the mountains at column x: two peaks in 64 pixels."""
    rough = (0, 1, 0, 2, 1, 0, 1, 2)[x // 2 % 8]
    return max(46 - abs(x - 25) * 1.75, 30 - abs(x - 46) * 1.7) - rough


def mountain(x, y):
    """Two snowy peaks, 64 pixels wide and 48 high, with their right sides in the shade."""
    height = 48 - y
    if height > ridge(x):
        return ' '
    peak = 25 if 46 - abs(x - 25) * 1.75 > 30 - abs(x - 46) * 1.7 else 46
    crest = x - peak + (0, 1, 2, 1, 0, -1, -2, -1)[y // 2 % 8]
    snow = (32 if peak == 25 else 23) + (0, 2, 4, 1, -1, 2, 3, 0)[x // 2 % 8]
    if height > ridge(x) - 1.5:
        return 'v' if height > snow else 'i'
    if height > snow:
        return 'v' if crest > 0 else 'w'
    return 'i' if crest > 0 else 'h'


PUFFS = ((9, 11, 6.5), (20, 8, 8), (31, 9, 7), (40, 12, 5.5))


def cloud(x, y):
    depth = max(r - math.hypot(x + .5 - px, y + .5 - py) for px, py, r in PUFFS)
    if depth < 0 or y > 14:
        return ' '
    return 'v' if y > 12 or max(r - math.hypot(x + .5 - px, y + 3.5 - py) for px, py, r in PUFFS) < 0 else 'w'


LEAVES = ((13, 27, 10), (35, 28, 10), (24, 31, 11), (17, 14, 11), (32, 15, 11), (24, 9, 9))


def crown(x, y):
    """The top of a tree, 48 pixels wide and high: clumps of leaves, each lit from the upper left."""
    letter = ' '
    for across, down, reach in LEAVES:
        dx, dy = x + .5 - across, y + .5 - down
        away = math.hypot(dx, dy) + (.9 if (x * 5 + y * 3) % 7 < 3 else 0)
        if away > reach:
            continue
        light = (dx + dy * 1.6) / reach
        letter = 'd' if away > reach - 1.4 or light > 1.05 else 'l' if light < -.55 and (x + y * 2) % 5 else 'g'
    if letter == ' ' and y > 36:
        return trunk(x - 16, y)
    return letter


def trunk(x, y):
    if not 4 <= x <= 11:
        return ' '
    return 'k' if x in (4, 11) else 's' if x == 5 or (x == 6 and y % 7 < 4) else 'u' if x > 8 or (x == 7 and y % 8 == 3) else 't'


def roots(x, y):
    spread = max(0, y - 9) // 2
    if x < 4 - spread or x > 11 + spread:
        return ' '
    return 'k' if x in (4 - spread, 11 + spread) else trunk(min(max(x, 5), 10), y)


def bush(x, y):
    """A bush 32 pixels wide."""
    letter = ' '
    for across, down, reach in ((7, 11, 6.5), (25, 11, 6.5), (16, 9, 8.5)):
        dx, dy = x + .5 - across, y + .5 - down
        away = math.hypot(dx, dy) + (.8 if (x * 5 + y * 3) % 7 < 3 else 0)
        if away <= reach:
            light = (dx + dy * 1.6) / reach
            letter = 'd' if away > reach - 1.3 else 'l' if light < -.5 and (x + y * 2) % 5 else 'g'
    return letter


def boulder(x, y):
    """A rock 32 pixels wide, half buried."""
    top = (15, 12, 9, 8, 6, 5, 4, 4, 3, 3, 3, 4, 4, 5, 6, 7, 7, 6, 6, 6, 7, 7, 8, 9, 10, 11, 12, 13, 15, 16, 16, 16)[x]
    if y < top:
        return ' '
    if y == top or y == 15:
        return 'k'
    if y < top + 3 and x < 18:
        return 'v'
    return 'n' if x > 22 or y > 12 or (x in (13, 14) and y > 8) or (x == 15 and 6 < y < 11) else 'a'


def crystal(x, y):
    """A cluster of crystals, 32 pixels high."""
    letter = ' '
    for across, tip, wide in ((3.5, 17, 3), (12, 13, 3), (7.5, 1, 4)):
        side = x - across
        reach = min(wide, (y - tip) * .6)
        if abs(side) <= reach:
            letter = 'n' if abs(side) > reach - 1 else 'w' if -reach + 1 <= side < -reach + 2 else 'e' if side < .5 else 'b'
    return letter


def flower(x, y):
    """Two poppies in the grass."""
    for across, down, reach in ((5, 5, 3.4), (11.5, 9, 2.6)):
        away = math.hypot(x - across, y - down)
        if away <= reach:
            return 'y' if away < 1.2 else 'x' if y - down > reach * .5 else 'q' if y < down - 1 else 'r'
    if (x == 5 and y > 7) or (x in (11, 12) and y > 11 and x == 11):
        return 'g'
    if y > 11 and (x, y) in ((2, 12), (3, 13), (3, 14), (4, 15), (8, 12), (7, 13), (7, 14), (6, 15), (14, 13), (13, 14), (13, 15), (9, 14), (10, 15)):
        return 'g'
    return ' '


def stalactite(x, y):
    for across, long, wide in ((4, 14, 3.5), (11, 9, 3)):
        reach = wide * (1 - y / long)
        if abs(x + .5 - across) <= reach:
            return 'u' if x + .5 - across > reach - 1.3 else 's' if x + .5 < across - .5 else 't'
    return ' '


def brick(x, y):
    """Clay bricks: what a shot breaks."""
    row = y // 8
    inner = (x + 8 * row) % 16
    if y % 8 == 7 or inner == 15:
        return 'x'
    if y % 8 == 0 or inner == 0:
        return 'q'
    return 'r'


def block(x, y):
    """A slab of stone, too hard for a shot."""
    if x == 15 or y == 15:
        return 'k'
    if x == 14 or y == 14:
        return 'n'
    if x == 0 or y == 0:
        return 'v'
    return 'n' if (x, y) in ((4, 5), (5, 5), (6, 6), (6, 7), (7, 8), (11, 3), (12, 3), (3, 11), (10, 11), (11, 12)) else 'v' if (x, y) in ((5, 6), (6, 8), (11, 4), (3, 12)) else 'a'


def plank(x, y, left=False, right=False):
    """A wooden board: it lets the tank through from below."""
    if y > 7 or (left and x == 0 and y in (0, 7)) or (right and x == 15 and y in (0, 7)):
        return ' '
    if y in (0, 7) or (left and x == 0) or (right and x == 15):
        return 'k'
    if (left and x == 3 or right and x == 12) and y == 3:
        return 'k'
    if y == 1:
        return 'c'
    return 'x' if y == 6 or (y == 4 and x % 16 in (5, 6, 7, 8, 13)) or (y == 3 and x % 16 in (9, 10)) else 'o'


def water(x, y, frame, deep):
    crest = round(1.6 * math.sin((x + frame * 4) * math.pi / 8)) + 4
    if not deep:
        if y < crest:
            return ' '
        if y < crest + 2:
            return 'w'
    return 'e' if (x + 4 * frame + y * 3) % 16 < 3 and y % 6 == 5 else 'b'


def door(x, y):
    """The mouth of the cave, 16 by 32 pixels: an arch of stones, as dark inside as the way it leads to."""
    away = math.hypot(x - 7.5, y - 7.5) if y < 8 else abs(x - 7.5)
    if away > 7.9:
        return ' '
    if away > 7:
        return 'k'
    if away < 4.6:
        return 'n' if away > 3.6 else 'k'
    joint = y % 6 == 5 if y > 7 else int(math.degrees(math.atan2(7.5 - y, x - 7.5)) + 18) % 36 < 8
    return 'k' if joint else 'v' if x < 7 and away > 6 else 'a'


def pole(x, y):
    """The goal's pole, 48 pixels high, with a ball on top and a wooden foot."""
    if y > 43:
        return ' ' if x > 9 else 'k' if x in (0, 9) or y in (44, 47) else 'o'
    if y < 4:
        return ('.kkkk.', 'krqrrk', 'krrrxk', '.kkkk.')[y].replace('.', ' ')[x] if x < 6 else ' '
    return {1: 'k', 2: 'w', 3: 'v', 4: 'k'}.get(x, ' ')


def flat(x): return 0
def up45(x): return 15 - x
def down45(x): return x
def up27_low(x): return 15 - x // 2
def up27_high(x): return 7 - x // 2
def down27_high(x): return x // 2
def down27_low(x): return 8 + x // 2


def tiles():
    """(name, kind for the game, NES palette, frames) of every tile, in the order of the tileset."""
    out = []

    def add(name, kind, palette, frames):
        out.append((name, kind, palette, frames))

    def picture(name, kind, palette, rule, width, height):
        for index, tile in enumerate(draw(rule, width, height)):
            add(f'{name}{index}', kind, palette, [tile])

    add('air', None, 'air', [blank()])
    for kind in range(3):
        add(f'earth{kind}', 'Solid', 'land', draw(lambda x, y: earth(x, y, kind)))
    add('earthleft', 'Solid', 'land', draw(lambda x, y: 'k' if x == 0 else earth(x, y, 0)))
    add('earthright', 'Solid', 'land', draw(lambda x, y: 'k' if x == 15 else earth(x, y, 0)))
    add('grass0', 'Solid', 'land', [ground(flat)])
    add('grass1', 'Solid', 'land', [ground(flat, 1)])
    add('grassleft', 'Solid', 'land', [ground(flat, left=True)])
    add('grassright', 'Solid', 'land', [ground(flat, right=True)])
    for name, kind, top in (('up45', 'Up45', up45), ('down45', 'Down45', down45), ('up27low', 'Up27Low', up27_low),
                            ('up27high', 'Up27High', up27_high), ('down27high', 'Down27High', down27_high), ('down27low', 'Down27Low', down27_low)):
        add(name, kind, 'land', [ground(top)])
        # The tile below holds the rest of the grass.
        if name not in ('up27high', 'down27high'):
            add(name + 'under', 'Solid', 'land', [ground(lambda x: top(x) - 16)])
    add('brick', 'Brick', 'clay', draw(brick))
    add('block', 'Solid', 'clay', draw(block))
    add('plankleft', 'Platform', 'clay', draw(lambda x, y: plank(x, y, left=True)))
    add('plank', 'Platform', 'clay', draw(plank))
    add('plankright', 'Platform', 'clay', draw(lambda x, y: plank(x, y, right=True)))
    add('water', None, 'water', [draw(lambda x, y: water(x, y, frame, False))[0] for frame in range(4)])
    # On the NES the water moves by switching pages of patterns, which takes more of it than a row on the screen.
    add('deep', None, 'water', [draw(lambda x, y: water(x, y, frame, True))[0] for frame in range(4)])
    picture('door', None, 'clay', door, 1, 2)
    picture('pole', None, 'clay', pole, 1, 3)
    picture('cloud', None, 'air', cloud, 3, 1)
    picture('mountain', None, 'air', mountain, 4, 3)
    picture('crown', None, 'land', crown, 3, 3)
    add('trunk', None, 'land', draw(trunk))
    add('roots', None, 'land', draw(roots))
    picture('bush', None, 'land', bush, 2, 1)
    picture('boulder', None, 'clay', boulder, 2, 1)
    picture('crystal', None, 'water', crystal, 1, 2)
    add('flower', None, 'clay', draw(flower))
    add('stalactite', None, 'land', draw(stalactite))
    return out


def write(name, colours, nes):
    """A sheet for each console and the tileset with the names and kinds that the game reads."""
    sheets, xml, cells = {console: [] for console in ('md', 'sms', 'nes')}, [], 0
    for tile, kind, palette, frames in tiles():
        properties = f'<property name="kind" value="{kind}"/>' if kind else ''
        if tile == 'air':
            properties += '<property name="name" value="air"/>'
        moving = ''.join(f'<frame tileid="{cells + i}" duration="200"/>' for i in range(len(frames))) if len(frames) > 1 else ''
        if properties or moving:
            xml.append(f' <tile id="{cells}">' + (f'<properties>{properties}</properties>' if properties else '') + (f'<animation>{moving}</animation>' if moving else '') + '</tile>')
        cells += len(frames)
        for frame in frames:
            for console, sheet in sheets.items():
                image = Image.new('RGB', (16, 16))
                for y, row in enumerate(frame):
                    for x, letter in enumerate(row):
                        if console == 'nes':
                            colour = nes[' '] if letter == ' ' else nes[NES[palette][letter]]
                        else:
                            colour = colours[letter][console == 'sms']
                        image.putpixel((x, y), colour)
                sheet.append(image)
    rows = (cells + 15) // 16
    for console, sheet in sheets.items():
        image = Image.new('RGB', (256, rows * 16), sheet[0].getpixel((0, 0)))
        for i, tile in enumerate(sheet):
            image.paste(tile, (i % 16 * 16, i // 16 * 16))
        image.save(OUT / (f'{name}.png' if console == 'md' else f'{name}.{console}.png'))
    (OUT / f'{name}.tsx').write_text('<?xml version="1.0" encoding="UTF-8"?>\n'
        f'<tileset version="1.10" name="{name}" tilewidth="16" tileheight="16" tilecount="{rows * 16}" columns="16">\n'
        f' <image source="{name}.png" width="256" height="{rows * 16}"/>\n' + '\n'.join(xml) + '\n</tileset>\n')


if __name__ == '__main__':
    write('stage1', COLOURS, {' ': (63, 191, 255), 'g': (0, 171, 0), 'k': (0, 0, 0), 't': (255, 155, 59), 'w': (255, 255, 255), 'v': (171, 231, 255),
                              'h': (88, 248, 152), 'r': (216, 40, 0), 'c': (255, 219, 171), 'b': (0, 115, 239), 'y': (255, 231, 163)})
    write('cave1', COLOURS | CAVE, {' ': (0, 0, 0), 'g': (0, 235, 219), 'k': (71, 0, 159), 't': (131, 0, 243), 'w': (255, 255, 255), 'v': (171, 231, 255),
                                    'h': (71, 0, 159), 'r': (216, 40, 0), 'c': (255, 219, 171), 'b': (0, 115, 239), 'y': (255, 231, 163)})
