"""Read Tanky's drawing, `tanky.aseprite`: its poses, in the order of FRAMES, and its level cannon."""
import runpy
from pathlib import Path
from PIL import Image
HERE = Path(__file__).parent
ART = runpy.run_path(str(HERE / 'art.py')); ASE = runpy.run_path(str(HERE / 'ase.py')); CLEAN = runpy.run_path(str(HERE / 'clean_edge.py'))
LAYERS = ('canon', 'antena', 'cabeza', 'casco', 'orugas', 'ruedas', 'ojo')
# Each frame's tilt. The two level ones alternate while Tanky drives.
FRAMES = (0, 0, -27, -45, 27, 45)
PIVOT = (16 + ART['PIVOTS'][0][0], 24 + ART['PIVOTS'][0][1])

def grid(im, letters):
    return [[letters.get(p[:3], p[:3]) if p[3] > 127 else '.' for p in (im.getpixel((x, y)) for x in range(32))] for y in range(32)]

def load(path):
    """The hulls of the five tilts from nose up to nose down, the second level frame and barrel(angle, at)."""
    size, _, frames = ASE['read'](path); assert size == (32, 32), f'the canvas must stay 32x32, not {size}'
    assert len(frames) == len(FRAMES), f'{len(frames)} frames, not {len(FRAMES)}'
    letters = {ART['COLOURS'][c][0]: c for c in 'KDGLWPVBMapOY'}; empty = Image.new('RGBA', (32, 32)); seen = set()
    for n, f in enumerate(frames):
        unknown = [l for l in f if l not in LAYERS and 'referencia' not in l]; assert not unknown, f'frame {n + 1}: unknown layers {unknown}'
        seen |= {p[:3] for l in f if l in LAYERS for p in f[l].getdata() if p[3] > 127}
    assert len(seen) <= 15, f'{len(seen)} colours; the Mega Drive takes 15'
    hulls = []
    for f in frames:
        hulls.append(ART['blank'](32, 32))
        for l in LAYERS[1:]: ART['put'](hulls[-1], grid(f.get(l, empty), letters), 0, 0)
    gun = grid(frames[0]['canon'], letters)
    def barrel(deg, at):
        """The level cannon at an angle, turned by cleanEdge in a 16x16 frame with its pivot at `at`."""
        c = CLEAN['rotate'](gun, deg, (PIVOT[0] + .5, PIVOT[1] + .5), (at[0] + .5, at[1] + .5), (16, 16), lambda q: ART['COLOURS'][q][0])
        def grey(x, y): return any(c[j][i] not in '.K' for j in range(max(y - 1, 0), min(y + 2, 16)) for i in range(max(x - 1, 0), min(x + 2, 16)))
        # A square corner turned leaves a spike: the outline keeps only what touches the inside. A light cannon reads
        # better than a middle grey one where there are only three tones.
        return [['c' if q == 'G' else '.' if q == 'K' and deg and not grey(x, y) else q for x, q in enumerate(row)] for y, row in enumerate(c)]
    level, second, *slopes = hulls; at = dict(zip(FRAMES[2:], slopes))
    return [at[-45], at[-27], level, at[27], at[45]], second, barrel
