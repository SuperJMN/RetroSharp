"""Rotate pixel art with cleanEdge, the algorithm behind Aseprite's Clean Rotate extension: it finds the lines
between pixels and samples them as slopes, so an outline stays whole at any angle.

Ported from https://gist.github.com/torcado194/e2794f5a4b22049ac0a41f972d14c329
MIT LICENSE. Copyright (c) 2022 torcado
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions: The above copyright notice and
this permission notice shall be included in all copies or substantial portions of the Software. THE SOFTWARE IS PROVIDED
"AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT
HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
"""
import math

def same(*c): return all(a == b for a, b in zip(c, c[1:]))

def sampler(rows, colour, highest=(0, 0, 0)):
    """The art `rows`, letters with '.' for nothing, as a function of a point; `colour` gives a letter's RGB."""
    value = {c: (*(v / 255 for v in colour(c)), 1.) if c != '.' else (0., 0., 0., 0.) for row in rows for c in row}
    value['.'] = (0., 0., 0., 0.); top = [v / 255 for v in highest]
    far = {(a, b): math.dist(value[a], value[b]) for a in value for b in value}
    rank = {c: math.dist(v[:3], top) for c, v in value.items()}
    def cd(a, b): return far[a, b]
    def higher(a, b): return a != b and (rank[a] < rank[b] if '.' not in (a, b) else b == '.')
    def pixel(x, y): return rows[y][x] if 0 <= y < len(rows) and 0 <= x < len(rows[0]) else '.'
    def cut(point, main, way, ub, u, uf, uff, b, c, f, ff, db, d, df, dff, ddb, dd, ddf):
        px, py = (m * (p - .5) + .5 for m, p in zip(main, point))
        against = 4 * cd(f, d) + cd(uf, c) + cd(c, db) + cd(ff, df) + cd(df, dd)
        towards = 4 * cd(c, df) + cd(u, f) + cd(f, dff) + cd(b, d) + cd(d, ddf)
        if not (against < towards or against < towards + .001 and not higher(c, f)): return None
        if same(f, d, b, u) and same(uf, df, db, ub) and c != f: return None
        def line(x1, y1, x2, y2, side):
            x1, x2, y1, y2 = .5 + x1 * way[0], .5 + x2 * way[0], .5 + y1 * way[1], .5 + y2 * way[1]
            nx, ny = y2 - y1, x1 - x2
            return (1 if nx * way[0] * side + ny * way[1] * side > 0 else -1) * (nx * (x1 - px) + ny * (y1 - py)) / math.hypot(nx, ny)
        def slice_(flip, flipped, plain, near, one, two):
            dist = 1 - line(*flipped, -1) if flip else line(*plain, 1)
            return (one if cd(near, one) <= cd(near, two) else two) if dist <= .5 else None
        if same(f, d, db) and not same(f, d, b) and uf != db:
            flip = not (c == df and higher(c, f)) and (higher(c, f) or u == f and c != df and not higher(c, u))
            return slice_(flip, (1.5, -1, -.5, 0), (1.5, 0, -.5, 1), c, f, d)
        if same(uf, f, d) and not same(u, f, d) and uf != db:
            flip = not (c == df and higher(c, d)) and (higher(c, d) or b == d and c != df and not higher(c, d))
            return slice_(flip, (0, -.5, -1, 1.5), (1, -.5, 0, 1.5), c, f, d)
        if f == d:
            if c == df and higher(c, f): flip = c != dd and c != ff
            else: flip = higher(c, f) or c != b and same(b, f, d, u)
            if (f == db and same(u, f, df) or uf == d and same(b, d, df)) and c != df: flip = True
            return slice_(flip, (1, -1, -1, 1), (1, 0, 0, 1), c, f, d)
        if same(ff, df, d) and not same(ff, df, c) and uff != d:
            flip = not (f == dff and higher(f, ff)) and (higher(f, ff) or uf == ff and f != dff and not higher(f, uf))
            return slice_(flip, (2.5, -1, .5, 0), (2.5, 0, .5, 1), f, ff, df)
        if same(f, df, dd) and not same(c, df, dd) and f != ddb:
            flip = not (d == ddf and higher(d, dd)) and (higher(d, dd) or db == dd and d != ddf and not higher(d, dd))
            return slice_(flip, (0, .5, -1, 2.5), (1, .5, 0, 2.5), d, df, dd)
        return None
    def at(x, y):
        ix, iy = math.floor(x), math.floor(y); local = x - ix, y - iy; way = tuple(1 if v >= .5 else -1 for v in local)
        p = lambda i, j: pixel(ix + i * way[0], iy + j * way[1])
        u, d, b, f, c = p(0, -1), p(0, 1), p(-1, 0), p(1, 0), p(0, 0); ub, uf, db, df = p(-1, -1), p(1, -1), p(-1, 1), p(1, 1)
        ubb, uff, dbb, dff, bb, ff = p(-2, -1), p(2, -1), p(-2, 1), p(2, 1), p(-2, 0), p(2, 0)
        uub, uu, uuf, ddb, dd, ddf = p(-1, -2), p(0, -2), p(1, -2), p(-1, 2), p(0, 2), p(1, 2)
        return (cut(local, (1, -1), way, db, d, df, dff, b, c, f, ff, ub, u, uf, uff, uub, uu, uuf)
                or cut(local, (-1, 1), way, uf, u, ub, ubb, f, c, b, bb, df, d, db, dbb, ddf, dd, ddb)
                or cut(local, (1, 1), way, ub, u, uf, uff, b, c, f, ff, db, d, df, dff, ddb, dd, ddf) or c)
    return at

def rotate(rows, deg, pivot, to, size, colour):
    """`rows` turned clockwise by `deg`, with the point `pivot` of them at `to` of a canvas of `size`."""
    at = sampler(rows, colour); a = math.radians(deg); s, k = math.sin(a), math.cos(a)
    return [[at(pivot[0] + (x + .5 - to[0]) * k + (y + .5 - to[1]) * s, pivot[1] - (x + .5 - to[0]) * s + (y + .5 - to[1]) * k)
             for x in range(size[0])] for y in range(size[1])]
