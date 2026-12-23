"""A small reader for the databases web apps keep on this PC (IndexedDB in
Chromium's LevelDB format). Read-only, standard library only. Reads just the
wanted tables: `python leveldb.py` isn't used on its own, see webchats.py."""

import os
import struct


def varint(b, i):
    r = s = 0
    while True:
        c = b[i]
        i += 1
        r |= (c & 0x7F) << s
        if c < 0x80:
            return r, i
        s += 7


def unsnap(b):
    """Snappy, the compression LevelDB uses."""
    n, i = varint(b, 0)
    out = bytearray()
    end = len(b)
    while i < end:
        t = b[i]
        i += 1
        k = t & 3
        if k == 0:
            ln = t >> 2
            if ln >= 60:
                x = ln - 59
                ln = int.from_bytes(b[i:i + x], "little")
                i += x
            ln += 1
            out += b[i:i + ln]
            i += ln
            continue
        if k == 1:
            ln, off = ((t >> 2) & 7) + 4, ((t >> 5) << 8) | b[i]
            i += 1
        elif k == 2:
            ln, off = (t >> 2) + 1, b[i] | (b[i + 1] << 8)
            i += 2
        else:
            ln, off = (t >> 2) + 1, int.from_bytes(b[i:i + 4], "little")
            i += 4
        p = len(out) - off
        if p < 0:
            raise ValueError("damaged block")
        if off >= ln:
            out += out[p:p + ln]
        else:
            part = bytes(out[p:])
            out += (part * (ln // off + 1))[:ln]
    if len(out) != n:
        raise ValueError("damaged block")
    return bytes(out)


def entries(block):
    n = struct.unpack_from("<I", block, len(block) - 4)[0]
    end = len(block) - 4 - 4 * n
    i, key = 0, b""
    while i < end:
        shared, i = varint(block, i)
        rest, i = varint(block, i)
        size, i = varint(block, i)
        key = key[:shared] + block[i:i + rest]
        i += rest
        yield key, block[i:i + size]
        i += size


def table(path, lo, hi):
    """The entries of a table file whose keys may lie in lo..hi: (key, sequence, alive, value)."""
    with open(path, "rb") as f:
        f.seek(0, 2)
        size = f.tell()
        if size < 48:
            return
        f.seek(size - 48)
        foot = f.read(48)
        if foot[40:] != b"\x57\xfb\x80\x8b\x24\x75\x47\xdb":
            return

        def block(off, ln):
            f.seek(off)
            d = f.read(ln + 1)
            return unsnap(d[:ln]) if d[ln] == 1 else d[:ln]
        _, i = varint(foot, 0)
        _, i = varint(foot, i)
        off, i = varint(foot, i)
        ln, i = varint(foot, i)
        for last, h in entries(block(off, ln)):
            if last[:-8] < lo:
                continue
            o, j = varint(h, 0)
            s, j = varint(h, j)
            beyond = False
            for k, v in entries(block(o, s)):
                u = k[:-8]
                if u < lo:
                    continue
                if u >= hi:
                    beyond = True
                    break
                x = struct.unpack("<Q", k[-8:])[0]
                yield u, x >> 8, (x & 0xFF) == 1, v
            if beyond:
                return


def journal(path, lo, hi):
    """The same from a log file: what was written last."""
    with open(path, "rb") as f:
        data = f.read()
    rec, i = b"", 0
    while i + 7 <= len(data):
        left = 32768 - i % 32768
        if left < 7:
            i += left
            continue
        ln, kind = struct.unpack_from("<HB", data, i + 4)
        if kind == 0:
            i += left
            continue
        part = data[i + 7:i + 7 + ln]
        i += 7 + ln
        rec = part if kind in (1, 2) else rec + part
        if kind not in (1, 4) or len(rec) < 12:
            continue
        try:
            seq, n = struct.unpack_from("<QI", rec, 0)
            j = 12
            for x in range(n):
                t = rec[j]
                a, j = varint(rec, j + 1)
                k = rec[j:j + a]
                j += a
                v = b""
                if t:
                    a, j = varint(rec, j)
                    v = rec[j:j + a]
                    j += a
                if lo <= k < hi:
                    yield k, seq + x, bool(t), v
        except (IndexError, struct.error):
            pass


def scan(folder, lo, hi):
    """{key: value} of everything alive between lo and hi, newest version each."""
    best = {}
    for name in os.listdir(folder):
        p = os.path.join(folder, name)
        fn = table if name.endswith(".ldb") else journal if name.endswith(".log") else None
        if not fn:
            continue
        try:
            for k, seq, alive, v in fn(p, lo, hi):
                if k not in best or seq > best[k][0]:
                    best[k] = (seq, alive, v)
        except (OSError, ValueError, IndexError, struct.error):
            continue            # just being rewritten
    return {k: v for k, (_, alive, v) in best.items() if alive}


def prefix(db, store, index):
    """The start of IndexedDB's keys."""
    def enc(n):
        b = b""
        while True:
            b += bytes((n & 0xFF,))
            n >>= 8
            if not n:
                return b
    a, b, c = enc(db), enc(store), enc(index)
    return bytes(((len(a) - 1) << 5 | (len(b) - 1) << 2 | (len(c) - 1),)) + a + b + c


def after(p):
    return p[:-1] + bytes((p[-1] + 1,)) if p[-1] < 255 else p + b"\xff" * 8


def databases(folder):
    """{name: number} of the databases in it."""
    out = {}
    for k, v in scan(folder, b"\x00\x00\x00\x00\xc9", b"\x00\x00\x00\x00\xca").items():
        try:
            i = 5
            n, i = varint(k, i)
            i += 2 * n
            n, i = varint(k, i)
            out[k[i:i + 2 * n].decode("utf-16-be")] = int.from_bytes(v, "little")
        except (IndexError, UnicodeDecodeError):
            pass
    return out


def stores(folder, db):
    """{name: number} of a database's tables."""
    p = prefix(db, 0, 0) + b"\x32"
    out = {}
    for k, v in scan(folder, p, after(p)).items():
        n, i = varint(k, len(p))
        if k[i:] == b"\x00":
            out[v.decode("utf-16-be", "replace")] = n
    return out


def records(folder, db, store):
    p = prefix(db, store, 1)
    for v in scan(folder, p, after(p)).values():
        try:
            r = value(v)
        except (IndexError, struct.error, ValueError, RecursionError, UnicodeDecodeError):
            continue
        if isinstance(r, dict):
            yield r


def value(v):
    """What a web page stored (Chromium's wrapping around V8's format)."""
    _, i = varint(v, 0)                       # the record's version
    b = v[i:]
    if b[:3] == b"\xff\x11\x02":
        b = unsnap(b[3:])
    elif b[:3] == b"\xff\x11\x01":
        raise ValueError("kept in a file of its own")
    i = 0
    if b[0] == 0xFF:
        ver, i = varint(b, 1)
        if ver >= 21 and b[i] == 0xFE:
            i += 13
    return _V8(b, i).top()


class _V8(object):
    def __init__(self, b, i):
        self.b, self.i, self.refs = b, i, []

    def num(self):
        r, self.i = varint(self.b, self.i)
        return r

    def dbl(self):
        self.i += 8
        return struct.unpack_from("<d", self.b, self.i - 8)[0]

    def top(self):
        if self.b[self.i] == 0xFF:
            self.i += 1
            self.num()
        return self.read()

    def props(self, end, o):
        while True:
            while self.b[self.i] == 0:
                self.i += 1
            if self.b[self.i] == end:
                self.i += 1
                return o
            k = self.read()
            x = self.read()
            if isinstance(k, (str, int, float)):
                o[k] = x

    def read(self):
        b = self.b
        while b[self.i] == 0:
            self.i += 1
        t = chr(b[self.i])
        self.i += 1
        if t == '"' or t == "S":
            n = self.num()
            self.i += n
            return b[self.i - n:self.i].decode("latin-1" if t == '"' else "utf-8", "replace")
        if t == "c":
            n = self.num()
            self.i += n
            return b[self.i - n:self.i].decode("utf-16-le", "replace")
        if t in "_0-":
            return None
        if t == "T" or t == "y":
            return True
        if t == "F" or t == "x":
            return False
        if t == "I":
            n = self.num()
            return (n >> 1) ^ -(n & 1)
        if t == "U":
            return self.num()
        if t in "NDn":
            x = self.dbl()
            if t != "N":
                self.refs.append(x)
            return x
        if t == "Z":
            n = self.num() >> 1
            self.i += n
            return int.from_bytes(b[self.i - n:self.i], "little")
        if t == "o":
            o = {}
            self.refs.append(o)
            self.props(ord("{"), o)
            self.num()
            return o
        if t == "a" or t == "A":
            n = self.num()
            o = []
            self.refs.append(o)
            if t == "A":
                for _ in range(n):
                    o.append(self.read())
            extra = self.props(ord("@" if t == "a" else "$"), {})
            self.num()
            self.num()
            if t == "a":
                o.extend(extra.values())
            return o
        if t == ";":
            o = {}
            self.refs.append(o)
            self.props(ord(":"), o)
            self.num()
            return o
        if t == "'":
            o = []
            self.refs.append(o)
            while b[self.i] != ord(","):
                o.append(self.read())
            self.i += 1
            self.num()
            return o
        if t == "B":
            n = self.num()
            self.i += n
            self.refs.append(None)
            if self.i < len(b) and b[self.i] == ord("V"):      # a view on it follows
                self.i += 2
                self.num()
                self.num()
                self.num()
                self.refs.append(None)
            return None
        if t == "^":
            n = self.num()
            return self.refs[n] if n < len(self.refs) else None
        if t == "s":
            x = self.read()
            self.refs.append(x)
            return x
        raise ValueError("unknown %r" % t)
