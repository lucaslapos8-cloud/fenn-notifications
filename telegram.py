"""The Telegram login (optional). Gets the open source library it needs, keeps
the key, and runs tgclient.py while there is something to do."""

import hashlib
import io
import os
import re
import shutil
import sys
import tarfile
import urllib.request
import zipfile

import netlogin
import secretbox

# The api_id of this plugin, once it has one of its own. Until then everybody enters theirs from my.telegram.org.
APP = None
FILES = "https://files.pythonhosted.org/packages/"
# What is downloaded, and its fingerprint: anything else is refused.
PARTS = [
    ("82/33/30d84b58c52231ae6b3e6b918cee4a8a040338eef814e4e57217e849f18a/telethon-1.46.0-py3-none-any.whl", "telethon",
     "c56e55e4a1f95fde556fe13459a542fc758e8ba501c0bf76f2fc5d8409fa81cb"),
    ("44/66/2c17bae31c906613795711fc78045c285048168919ace2220daa372c7d72/pyaes-1.6.1.tar.gz", "pyaes",
     "02c1b1405c38d3c370b085fb952dd8bea3fadcee6411ad99f312cc129c536d8f"),
    ("64/8d/0133e4eb4beed9e425d9a98ed6e081a55d195481b7632472be1af08d2f6b/rsa-4.9.1-py3-none-any.whl", "rsa",
     "68635866661c6836b8d39430f97a996acbd61bfa49406748ea243539fe239762"),
    ("19/1f/3eefd5c84c35cae44549ce1c7f7e58f7945b34f5a6bce07a135438522073/pyasn1-0.6.5-py3-none-any.whl", "pyasn1",
     "4017b0fce125096b8573b39c989fdb1a4b19cf761e683398184550fea0e66587"),
]


class Telegram(netlogin.Account):
    net, short = "Telegram", "telegram"

    def __init__(self, data_dir, tell):
        netlogin.Account.__init__(self, data_dir, tell)
        self.lib = os.path.join(data_dir, "lib", "telegram-" + hashlib.sha1("".join(p[2] for p in PARTS).encode()).hexdigest()[:10])

    def command(self):
        return [sys.executable, os.path.join(netlogin.HERE, "tgclient.py"), self.lib, self.data, netlogin.VERSION]

    def heard(self, m):
        if m["is"] in ("in", "out"):
            self.key = secretbox.load(self.file) or {}
        return m

    @property
    def has_keys(self):
        return bool(APP or (self.key.get("id") and self.key.get("hash")))

    def before_login(self):
        if APP and not self.key.get("id"):
            self.key = {"id": APP[0], "hash": APP[1]}
            secretbox.save(self.file, self.key)

    def set_keys(self, i, h):
        """False: these can't be right."""
        i, h = i.strip(), h.strip().lower()
        if not re.fullmatch(r"\d{4,12}", i) or not re.fullmatch(r"[0-9a-f]{32}", h):
            return False
        self.key = {"id": i, "hash": h}
        secretbox.save(self.file, self.key)
        return True

    # ---- the library -------------------------------------------------------------
    def installed(self):
        return os.path.isfile(os.path.join(self.lib, "ok"))

    def install(self):
        """Downloads the library, about 1 MB, once. Raises OSError or ValueError."""
        if self.installed():
            return
        tmp = self.lib + ".new"
        shutil.rmtree(tmp, ignore_errors=True)
        os.makedirs(tmp)
        for path, top, fingerprint in PARTS:
            with urllib.request.urlopen(urllib.request.Request(FILES + path, headers={"User-Agent": "python"}), timeout=30) as r:
                data = r.read(8 << 20)
            if hashlib.sha256(data).hexdigest() != fingerprint:
                raise ValueError("A downloaded file wasn\u2019t the expected one")
            if path.endswith(".whl"):
                z = zipfile.ZipFile(io.BytesIO(data))
                files = [(n, lambda n=n: z.read(n)) for n in z.namelist() if not n.endswith("/")]
            else:
                t = tarfile.open(fileobj=io.BytesIO(data))
                files = [(m.name.split("/", 1)[-1], lambda m=m: t.extractfile(m).read()) for m in t.getmembers() if m.isfile()]
            for name, read in files:
                parts = name.split("/")
                keep = parts[0] == top and name.endswith(".py") or "LICENSE" in parts[-1]
                if not keep or ".." in parts or "\\" in name or ":" in name:
                    continue
                if parts[0] != top:                     # its licence, next to its code
                    parts = [top, parts[-1]]
                out = os.path.join(tmp, *parts)
                os.makedirs(os.path.dirname(out), exist_ok=True)
                with open(out, "wb") as f:
                    f.write(read())
        open(os.path.join(tmp, "ok"), "w").close()
        shutil.rmtree(self.lib, ignore_errors=True)
        os.replace(tmp, self.lib)
