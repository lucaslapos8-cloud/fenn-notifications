"""The WhatsApp login (optional). WhatsApp's rules don't allow unofficial apps
and it can ban accounts for it, so nothing here runs before you accepted that.
Its program (whatsapp/, written in Go around the open source library
whatsmeow) links this PC like WhatsApp Web does."""

import hashlib
import io
import os
import urllib.request
import zipfile

import netlogin
import qr
import secretbox

# The program: built from the folder whatsapp/, and only taken with exactly these fingerprints.
URL = "https://github.com/lucaslapos8-cloud/fenn-notifications/releases/download/v1.6.0/fennwa.zip"
ZIP = "1521a8e3967c1ca5ced7bb092a73d6663ce8b54adcc982be162f087a05e2d283"
EXE = "a8540a9615b6311dcdd22e2f199e8c99ecccc655595531285c4ef83e678ab0c9"


def _sha(data):
    return hashlib.sha256(data).hexdigest()


class WhatsApp(netlogin.Account):
    net, short = "WhatsApp", "whatsapp"

    def __init__(self, data_dir, tell):
        netlogin.Account.__init__(self, data_dir, tell)
        self.exe = os.path.join(data_dir, "lib", "whatsapp-" + EXE[:10], "fennwa.exe")
        self.good = False
        if self.on and not os.path.isfile(os.path.join(data_dir, "whatsapp.keys")):
            self.key = {}           # the login itself is gone

    def command(self):
        return [self.exe, self.data, netlogin.VERSION]

    def heard(self, m):
        if m["is"] == "qr":
            rows = qr.make(m["text"], "L")
            return {"is": "qr", "size": len(rows), "bits": "".join("1" if x else "0" for r in rows for x in r)}
        if m["is"] == "in":
            self.key = {"session": True, "name": m["name"]}
            secretbox.save(self.file, self.key)
        elif m["is"] == "out":
            self.key = {}
            try:
                os.remove(self.file)
            except OSError:
                pass
        return m

    def installed(self):
        if not self.good and os.path.isfile(self.exe):
            with open(self.exe, "rb") as f:
                self.good = _sha(f.read()) == EXE
        return self.good

    def install(self):
        if self.installed():
            return
        if not URL:
            raise ValueError("The WhatsApp login isn\u2019t released yet")
        with urllib.request.urlopen(urllib.request.Request(URL, headers={"User-Agent": "python"}), timeout=60) as r:
            data = r.read(64 << 20)
        if _sha(data) != ZIP:
            raise ValueError("The downloaded file wasn\u2019t the expected one")
        exe = zipfile.ZipFile(io.BytesIO(data)).read("fennwa.exe")
        if _sha(exe) != EXE:
            raise ValueError("The downloaded file wasn\u2019t the expected one")
        os.makedirs(os.path.dirname(self.exe), exist_ok=True)
        with open(self.exe + ".new", "wb") as f:
            f.write(exe)
        os.replace(self.exe + ".new", self.exe)
