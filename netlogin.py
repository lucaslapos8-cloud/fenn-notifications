"""What the logins (telegram.py, whatsapp.py) have in common: each runs a
program of its own that talks to its network, JSON lines in, JSON lines out.
It is started when there is something to do and ends by itself afterwards."""

import json
import os
import shutil
import subprocess
import threading

import secretbox

HERE = os.path.dirname(os.path.abspath(__file__))
VERSION = "1.6.0"           # what the phone shows next to "Fenn Notifications"


class Account(object):
    """`tell(dict)` hears what happens, on another thread."""
    net = ""
    short = ""              # its files in the data folder: <short>.key, <short>-faces
    has_keys = True         # False: something has to be typed in first

    def __init__(self, data_dir, tell):
        self.data, self.tell = data_dir, tell
        self.file = os.path.join(data_dir, self.short + ".key")
        self.lock = threading.RLock()
        self.proc = None
        self.waiting = {}       # number of a message on its way -> done(ok, why, unsent)
        self.n = 0
        self.key = secretbox.load(self.file) or {}

    # ---- different for each network
    def command(self):
        raise NotImplementedError

    def installed(self):
        raise NotImplementedError

    def install(self):
        """Downloads what it needs, once. Raises OSError or ValueError."""
        raise NotImplementedError

    def heard(self, m):
        """A look at what its program said, before anybody else hears it; None: nobody has to."""
        return m

    def ended(self):
        """Its program is gone."""

    # ---- the same for all
    @property
    def on(self):
        return bool(self.key.get("session"))

    @property
    def name(self):
        return self.key.get("name") or ""

    def _say(self, **m):
        with self.lock:
            if not self.proc:
                self.proc = subprocess.Popen(self.command(), stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, cwd=HERE, creationflags=0x08000000)
                threading.Thread(target=self._hear, args=(self.proc,), daemon=True).start()
                threading.Thread(target=self._errors, args=(self.proc,), daemon=True).start()
            try:
                self.proc.stdin.write((json.dumps(m) + "\n").encode("ascii"))
                self.proc.stdin.flush()
            except (OSError, ValueError):
                raise OSError("its program ended")

    def _errors(self, p):
        said = p.stderr.read().decode("utf-8", "replace").strip().splitlines()
        if said and p.wait():
            self.tell({"is": "log", "text": said[-1].split(":")[0][:120]})      # the kind of error only

    def _hear(self, p):
        for raw in p.stdout:
            try:
                m = json.loads(raw)
            except ValueError:
                continue
            if m["is"] == "sent":
                done = self.waiting.pop(m["n"], None)
                if done:
                    done(m["ok"], m.get("why") or "", bool(m.get("unsent")))
                continue
            m = self.heard(m)
            if m is None:
                continue
            if m["is"] == "out":
                shutil.rmtree(os.path.join(self.data, self.short + "-faces"), ignore_errors=True)
            self.tell(m)
        with self.lock:
            if self.proc is p:
                self.proc = None
            left, self.waiting = self.waiting, {}
        for done in left.values():
            done(False, f"The connection to {self.net} ended. Look in the chat before you send it again", False)
        self.ended()
        self.tell({"is": "ended"})

    def ask(self, **m):
        """Tells its program something, started if it has to be. False: that didn't work."""
        for _ in range(2):          # it may have ended by itself just now
            try:
                self._say(**m)
                return True
            except OSError:
                with self.lock:
                    self.proc = None
        return False

    def login(self):
        """Shows a code to scan: tell() gets "qr", maybe "password", then "in" or "failed"."""
        def go():
            try:
                if not self.installed():
                    self.tell({"is": "getting"})
                    self.install()
            except OSError:
                self.tell({"is": "failed", "why": "What it needs couldn\u2019t be downloaded"})
                return
            except ValueError as e:
                self.tell({"is": "failed", "why": str(e)})
                return
            self.before_login()
            self.tell({"is": "connecting"})
            if not self.ask(do="login"):
                self.tell({"is": "failed", "why": "Its program doesn\u2019t start"})
        threading.Thread(target=go, daemon=True).start()

    def before_login(self):
        pass

    def stop_login(self):
        if self.proc:
            self.ask(do="stop")

    def password(self, text):
        self.ask(do="password", text=text)

    def chats(self):
        if self.on and self.installed():
            self.ask(do="chats")

    def faces(self, wanted):
        if self.on:
            self.ask(do="faces", faces=wanted)

    def send(self, peer, text, done):
        """peer: (chat, its access number). done(ok, why, unsent) on another thread; unsent: certainly nothing went out."""
        with self.lock:
            self.n += 1
            n = self.n
            self.waiting[n] = done
        if not self.ask(do="send", n=n, chat=peer[0], hash=peer[1], text=text) and self.waiting.pop(n, None):
            done(False, "Its program doesn\u2019t start", True)

    def logout(self):
        """Ends the login at the network too, and forgets the key here."""
        if self.on:
            self.ask(do="logout")

    def quit(self):
        if self.proc:
            self.ask(do="quit")
