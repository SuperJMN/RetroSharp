"""The toys drawn pixel by pixel at the size they have in the Godot stage, with its art as the model.

Each letter is a colour. The Mega Drive and the Sega 8-bit consoles take their own shade of it; the NES has
three for a whole sheet, so it folds the greys and the tracks into them. The Game Boy has its own drawings.
"""
import math, runpy
from pathlib import Path
from PIL import Image
CLEAN = runpy.run_path(str(Path(__file__).parent / 'clean_edge.py'))

COLOURS = {  # letter: Mega Drive, Master System and Game Gear, NES tone (0 dark, 1 middle, 2 light)
    'K': ((0, 0, 0), (0, 0, 0), 0), 'D': ((109, 109, 109), (85, 85, 85), 1), 'G': ((146, 146, 146), (170, 170, 170), 1),
    'L': ((219, 219, 219), (170, 170, 170), 2), 'W': ((255, 255, 255), (255, 255, 255), 2),
    'P': ((219, 36, 219), (170, 0, 170), 1), 'V': ((109, 0, 109), (85, 0, 85), 0), 'B': ((0, 0, 109), (0, 0, 85), 0),
    'M': ((182, 73, 109), (170, 0, 170), 0), 'R': ((219, 36, 36), (255, 0, 0), 1), 'r': ((146, 0, 0), (170, 0, 0), 0),
    'a': ((219, 0, 0), (255, 0, 0), 0),
    'c': ((146, 146, 146), (170, 170, 170), 2),
    'p': ((255, 146, 109), (255, 170, 170), 2), 'Y': ((255, 219, 73), (255, 255, 0), 2), 'O': ((219, 146, 36), (255, 170, 0), 1),
    # Greys of the mouse, which is white where only three tones exist.
    'm': ((146, 146, 182), (170, 170, 170), 2), 'n': ((73, 73, 109), (85, 85, 85), 1), 'b': ((73, 73, 109), (85, 85, 85), 0),
    # The spring hopper's rubber, and the cork gun's dome and wooden block.
    'H': ((146, 73, 219), (170, 0, 170), 1), 'h': ((73, 36, 146), (85, 0, 85), 1), 'q': ((182, 146, 255), (255, 170, 170), 2),
    'g': ((73, 182, 73), (0, 170, 0), 1), 'j': ((146, 219, 109), (85, 255, 85), 2), 
    'w': ((182, 109, 36), (170, 85, 0), 1), 'o': ((219, 146, 36), (255, 170, 0), 2)}

def grid(text): return [row for row in text.split()]

def put(canvas, rows, x, y):
    for j, row in enumerate(rows):
        for i, c in enumerate(row):
            if c != '.' and 0 <= x + i < len(canvas[0]) and 0 <= y + j < len(canvas): canvas[y + j][x + i] = c

def blank(w, h): return [['.'] * w for _ in range(h)]

MOUSE = grid('''
.........KKK.......
........KpppK......
......KKmpppKK.....
....KKmmmppmmmKK...
...KmWWmmmmKKKKmK..
...KmWWmmmmKWKKmmK.
.KKmmmmmmmmKWKKmmmK
KnnmmmmmmmmKWWKmmRR
.KKmmmmmmmmmKKmmmRK
..KnmmmmmmmmmmmmnK.
...KnnnmmmmnnKKKK..''')
LEGS = (grid('''
...KnnKKKnnK.......
...KKKK..KKKK......'''), grid('''
....KKnnnnK........
......KKKKK........'''))
KEYS = (grid('''
.KKKK..
KYYYYK.
KYOYYK.
.KYYK..
KYYOYK.
KYYYYK.
.KKYOOK'''), grid('''
..KK...
.KYYK..
.KYYK..
..KYK..
.KYYK..
.KYYK..
..KOOOK'''), grid('''
..KK...
..KOK..
..KOK..
..KOK..
..KOK..
..KOK..
..KOOOK'''))
DRONE = grid('''
.......DD.......
.....KKDDKK.....
...KKRRRRRRKK...
..KRppRKKKKRrK..
.KRpWpRKWWKRRrK.
.KRppRRKWKKRRrK.
.KRRRRRKWKKRRrK.
.KRRRRRKWWKRrrK.
..KRRRRRKKRrrK..
...KRRnnnnrrK...
....KKnnnnKK....
......KKKK......''')
ROTORS = (grid('''
KKKKKKKKKKKKKKKK
KWWWWWLYYLGGGGGK
KKKKKKKKKKKKKKKK'''), grid('''
...KKKKKKKKKK...
...KWWLYYLGGK...
...KKKKKKKKKK...'''), grid('''
......KKKK......
......KYYK......
......KKKK......'''))
SHOT = grid('''
.KKK.
KWDDK
KDDDK
KDDKK
.KKK.''')

HEAD = grid('''
....KKKKKK....
..KKHHHHHHKK..
.KHqqHHHHHHhK.
KHqqKKKKKKKHhK
KHHKWWKKWWKHhK
KHHKWKKKWKKHhK
KHHKWWKKWWKHhK
KHHHKKKKKKHHhK
.KHHHHKKKRHhK.
..KhhHHHHhhK..
...KKKKKKKK...''')
CROUCH = grid('''
....KKKKKKKK....
..KKHHHHHHHHKK..
.KHqqHHHHHHHHhK.
KHHqKKKKKKKHHHhK
KHHKDDKKDDKHHHhK
KHHKWKKKWKKHHHhK
KHHHKKKKKKHHHHhK
.KhHHHKKKKRHHhK.
..KKhhhHHhhhKK..
....KKKKKKKK....
...KDLLLLLGDK...
...KKKKKKKKKK...''')
SPRING = grid('''
...KLWLLGK...
...KDGGDDK...''')
FOOT = grid('''
..KDLLLLGDK..
..KKKKKKKKK..''')
DOME = grid('''
.....KKKKKK.....
...KKggggggKK...
..KgjjgKKKKKgK..
..KjWjgKWWKKgK..
.KgjjggKWKKKggK.
.KgggggKWWKKggK.
.KggggggKKKgggK.
KKKKKKKKKKKKKKKK
KooooooooooooooK
KwwwwwwYYwwwwwwK
KwwwwwYYYYwwwwwK
KwwwwwwwwwwwwwwK
KKKKKKKKKKKKKKKK''')
BARREL = grid('''
KKKKKKKKKKKKK
KLLLLLLLLKppK
KGGGGGGGGKRRK
KDDDDDDDDKrrK
KKKKKKKKKKKKK''')
BOMB = grid('''
....OY.
..KKO..
.KKKKK.
KmWbbbK
KWmbbbK
KbbbbbK
.KbbbK.
..KKK..''')
CORK = grid('''
.KKKKK.
KppoOwK
KooOowK
KwOwwwK
.KKKKK.''')
# How far each column of the goal's flag drops, in its four waves.
WAVES = ((0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 1), (0, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1), (1, 1, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0), (1, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0))

# The letters of the goal's message, in the order of LETTERS.
LETTERS = 'ACEGJLMPRSTU!'
FONT = [grid(g) for g in ('''
.KKKKK.
KK...KK
KK...KK
KKKKKKK
KK...KK
KK...KK
KK...KK''', '''
.KKKKK.
KK...KK
KK.....
KK.....
KK.....
KK...KK
.KKKKK.''', '''
KKKKKKK
KK.....
KK.....
KKKKKK.
KK.....
KK.....
KKKKKKK''', '''
.KKKKK.
KK.....
KK.....
KK..KKK
KK...KK
KK...KK
.KKKKK.''', '''
.....KK
.....KK
.....KK
.....KK
KK...KK
KK...KK
.KKKKK.''', '''
KK.....
KK.....
KK.....
KK.....
KK.....
KK.....
KKKKKKK''', '''
KK...KK
KKK.KKK
KKKKKKK
KK.K.KK
KK...KK
KK...KK
KK...KK''', '''
KKKKKK.
KK...KK
KK...KK
KKKKKK.
KK.....
KK.....
KK.....''', '''
KKKKKK.
KK...KK
KK...KK
KKKKKK.
KK.KK..
KK..KK.
KK...KK''', '''
.KKKKK.
KK...KK
KK.....
.KKKKK.
.....KK
KK...KK
.KKKKK.''', '''
KKKKKKK
..KKK..
..KKK..
..KKK..
..KKK..
..KKK..
..KKK..''', '''
KK...KK
KK...KK
KK...KK
KK...KK
KK...KK
KK...KK
.KKKKK.''', '''
..KKK..
..KKK..
..KKK..
..KKK..
..KKK..
.......
..KKK..''')]

# The cannon's pivot at each tilt, which ../src/tank.rcs repeats as PivotX and PivotY.
PIVOTS = {-45: (-4, -10), -27: (0, -11), 0: (3, -11), 27: (6, -8), 45: (9, -4)}

def mouse(k):
    c = blank(24, 16); put(c, KEYS[(0, 1, 2, 1)[k]], 1, 1); put(c, MOUSE, 3, 3); put(c, LEGS[k & 1], 3, 14); return c

def drone(k):
    c = blank(24, 16); put(c, DRONE, 4, 3); put(c, ROTORS[k], 4, 1); return c

def shot():
    c = blank(8, 8); put(c, SHOT, 2, 2); return c

def bomb():
    c = blank(8, 8); put(c, BOMB, 0, 0); return c

def cork():
    c = blank(8, 8); put(c, CORK, 0, 2); return c

def hopper(k):
    """Crouched, at rest and stretched, with its foot on the last row of a 24x24 frame."""
    c = blank(24, 24)
    if k == 0: put(c, CROUCH, 4, 12); return c
    turns = 2 if k == 1 else 4
    put(c, FOOT, 6, 22)
    for i in range(turns): put(c, SPRING, 6, 20 - 2 * i)
    put(c, HEAD, 5, 12 - 2 * turns + 1); return c

def popgun(turn, recoil=0):
    """The cork gun with its barrel up by `turn` degrees from the pivot, 8 pixels over the ground."""
    c = CLEAN['rotate'](BARREL, -turn, (recoil + .5, 2.5), (12, 15.5), (24, 24), lambda q: COLOURS[q][0]); put(c, DOME, 4, 11); return c

def letter(rows):
    c = blank(8, 8); put(c, rows, 0, 0); return c

def cloth(wave):
    """The goal's chequered flag."""
    c = blank(16, 16)
    for x in range(12):
        for y in range(11): c[WAVES[wave][x] + y][x] = 'K' if y in (0, 10) or x == 11 or (x // 3 + (y - 1) // 3) % 2 else 'W'
    return c

# Each frame of the explosion as puffs (x, y, radius), then the hole that opens in the middle.
BLASTS = ((((12, 12, 5), (8, 10, 3), (15, 9, 3), (15, 15, 3), (9, 15, 3)), 0),
          (((12, 12, 8), (6, 8, 4), (17, 6, 4), (19, 14, 4), (12, 19, 4), (5, 16, 4)), 0),
          (((12, 5, 4.5), (18.5, 9, 4.5), (17, 17, 4.5), (9, 19, 4), (4.5, 12.5, 4), (6, 6, 3.5)), 4),
          (((13, 3.5, 2.6), (20, 9, 3), (17, 19, 3), (6, 19, 2.4), (3.5, 10, 3)), 0))

def blast(k):
    """A cartoon explosion: outlined puffs that shade from red to white inside."""
    puffs, hole = BLASTS[k]; c = blank(24, 24)
    for y in range(24):
        for x in range(24):
            depth = max(r - math.hypot(x + .5 - px, y + .5 - py) for px, py, r in puffs)
            if hole: depth = min(depth, math.hypot(x + .5 - 12, y + .5 - 12) - hole)
            if depth > 0: c[y][x] = 'K' if depth < 1 else 'R' if depth < 2 else 'O' if depth < 3.2 else 'Y' if depth < 5 else 'W'
    return c

def shades(rgb):
    """A colour of the owner's that has no letter: the nearest of each console, and a tone by its brightness."""
    r, g, b = rgb; light = (3 * r + 6 * g + b) / 10
    return tuple(round(v / 255 * 7) * 255 // 7 for v in rgb), tuple(round(v / 85) * 85 for v in rgb), 0 if light < 70 else 1 if light < 175 else 2

def sheet(frames, console, tones=None):
    """Frames side by side in a console's colours; `tones` gives the three of the NES."""
    w, h = len(frames[0][0]), len(frames[0]); o = Image.new('RGBA', (w * len(frames), h))
    for i, f in enumerate(frames):
        for y in range(h):
            for x in range(w):
                if f[y][x] != '.':
                    k = COLOURS[f[y][x]] if f[y][x] in COLOURS else shades(f[y][x])
                    o.putpixel((i * w + x, y), (*(tones[k[2]] if tones else k[console]), 255))
    return o
