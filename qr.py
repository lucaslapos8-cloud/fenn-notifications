"""A small QR code maker (text up to about 400 letters), for the logins."""

EACH = {"L": (7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24), "M": (10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28)}
PARTS = {"L": (1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6), "M": (1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10)}
BITS = {"L": 1, "M": 0}


def _mul(a, b):
    r = 0
    for i in range(7, -1, -1):
        r = (r << 1) ^ ((r >> 7) * 0x11D)
        r ^= ((b >> i) & 1) * a
    return r


def _check(data, n):
    """The n correction bytes (Reed-Solomon) of some data."""
    div, root = [0] * (n - 1) + [1], 1
    for _ in range(n):
        for j in range(n):
            div[j] = _mul(div[j], root)
            if j + 1 < n:
                div[j] ^= div[j + 1]
        root = _mul(root, 2)
    rest = [0] * n
    for b in data:
        f = b ^ rest.pop(0)
        rest.append(0)
        rest = [r ^ _mul(d, f) for r, d in zip(rest, div)]
    return rest


def _room(v):
    """How many bits a code of this version holds, correction included."""
    n = (16 * v + 128) * v + 64
    if v >= 2:
        a = v // 7 + 2
        n -= (25 * a - 10) * a - 55
        if v >= 7:
            n -= 36
    return n


def _marks(v):
    if v == 1:
        return []
    n = v // 7 + 2
    step = (v * 8 + n * 3 + 5) // (n * 4 - 4) * 2
    return [6] + [v * 4 + 10 - i * step for i in range(n - 1)][::-1]


MASKS = [lambda x, y: (x + y) % 2 == 0, lambda x, y: y % 2 == 0, lambda x, y: x % 3 == 0, lambda x, y: (x + y) % 3 == 0,
         lambda x, y: (x // 3 + y // 2) % 2 == 0, lambda x, y: x * y % 2 + x * y % 3 == 0,
         lambda x, y: (x * y % 2 + x * y % 3) % 2 == 0, lambda x, y: ((x + y) % 2 + x * y % 3) % 2 == 0]


def make(text, level="M"):
    """The code as rows of True (dark) and False."""
    raw = text.encode("utf-8")
    for v in range(1, 17):
        room = _room(v) // 8 - EACH[level][v - 1] * PARTS[level][v - 1]
        size_bits = 8 if v < 10 else 16
        if 4 + size_bits + 8 * len(raw) <= room * 8:
            break
    else:
        raise ValueError("too long for a QR code")
    bits = [(4 >> i) & 1 for i in (3, 2, 1, 0)] + [(len(raw) >> i) & 1 for i in range(size_bits - 1, -1, -1)]
    for b in raw:
        bits += [(b >> i) & 1 for i in range(7, -1, -1)]
    bits += [0] * min(4, room * 8 - len(bits))
    bits += [0] * (-len(bits) % 8)
    data = [int("".join(map(str, bits[i:i + 8])), 2) for i in range(0, len(bits), 8)]
    data += [(0xEC, 0x11)[i % 2] for i in range(room - len(data))]

    parts, each, total = PARTS[level][v - 1], EACH[level][v - 1], _room(v) // 8
    short, few = total // parts - each, parts - total % parts
    blocks, at = [], 0
    for i in range(parts):
        d = data[at:at + short + (i >= few)]
        at += len(d)
        blocks.append((d, _check(d, each)))
    words = [d[i] for i in range(short + 1) for d, _ in blocks if i < len(d)] + [c[i] for i in range(each) for _, c in blocks]

    n = v * 4 + 17
    m, fixed = [[False] * n for _ in range(n)], [[False] * n for _ in range(n)]

    def put(x, y, on):
        if 0 <= x < n and 0 <= y < n:
            m[y][x], fixed[y][x] = bool(on), True
    for i in range(n):
        put(6, i, i % 2 == 0)
        put(i, 6, i % 2 == 0)
    for cx, cy in ((3, 3), (n - 4, 3), (3, n - 4)):
        for dx in range(-4, 5):
            for dy in range(-4, 5):
                put(cx + dx, cy + dy, max(abs(dx), abs(dy)) not in (2, 4))
    marks = _marks(v)
    for i, x in enumerate(marks):
        for j, y in enumerate(marks):
            if (i, j) not in ((0, 0), (0, len(marks) - 1), (len(marks) - 1, 0)):
                for dx in range(-2, 3):
                    for dy in range(-2, 3):
                        put(x + dx, y + dy, max(abs(dx), abs(dy)) != 1)

    def form(mask):
        d = BITS[level] << 3 | mask
        r = d
        for _ in range(10):
            r = (r << 1) ^ ((r >> 9) * 0x537)
        b = [((d << 10 | r) ^ 0x5412) >> i & 1 for i in range(15)]
        for i in range(6):
            put(8, i, b[i])
        put(8, 7, b[6]), put(8, 8, b[7]), put(7, 8, b[8])
        for i in range(9, 15):
            put(14 - i, 8, b[i])
        for i in range(8):
            put(n - 1 - i, 8, b[i])
        for i in range(8, 15):
            put(8, n - 15 + i, b[i])
        put(8, n - 8, True)
    form(0)
    if v >= 7:
        r = v
        for _ in range(12):
            r = (r << 1) ^ ((r >> 11) * 0x1F25)
        for i in range(18):
            b = (v << 12 | r) >> i & 1
            put(n - 11 + i % 3, i // 3, b)
            put(i // 3, n - 11 + i % 3, b)

    k = 0
    for right in range(n - 1, 0, -2):
        if right <= 6:
            right -= 1
        for vert in range(n):
            for x in (right, right - 1):
                y = n - 1 - vert if (right + 1) & 2 == 0 else vert
                if not fixed[y][x] and k < len(words) * 8:
                    m[y][x] = bool(words[k >> 3] >> (7 - (k & 7)) & 1)
                    k += 1

    best = None
    for i, f in enumerate(MASKS):
        t = [[m[y][x] ^ (f(x, y) and not fixed[y][x]) for x in range(n)] for y in range(n)]
        m_, m[:] = [r[:] for r in m], t
        form(i)
        score, t = _ugly(m), [r[:] for r in m]
        m[:] = m_
        if best is None or score < best[0]:
            best = (score, t)
    return best[1]


def _ugly(m):
    """How hard a code is to read; the mask with the least wins."""
    n, s = len(m), 0
    for rows in (m, list(zip(*m))):
        for r in rows:
            run, last = 0, None
            for c in r:
                run = run + 1 if c == last else 1
                last = c
                s += 3 if run == 5 else 1 if run > 5 else 0
            line = "".join("1" if c else "0" for c in r)
            s += 40 * (line.count("10111010000") + line.count("00001011101"))
    for y in range(n - 1):
        for x in range(n - 1):
            s += 3 * (m[y][x] == m[y][x + 1] == m[y + 1][x] == m[y + 1][x + 1])
    dark = sum(map(sum, m)) * 100 // (n * n)
    return s + abs(dark - 50) // 5 * 10
