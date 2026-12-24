"""Lets our Island Search plugin use the chat list and the ways to send, when
it is installed too: a pipe on this PC, only for the same Windows user. Whoever
connects has to know the key in link.json (only this user can read the data
folder), and everything is JSON, never pickled objects."""

import json
import multiprocessing.connection as mc
import os
import secrets
import threading
import time


class Link(object):
    """`asked(question, answer)` runs on another thread; answer(dict) may be called later. `here(n)`: how many have
    connected to stay; while there is one, its bar takes our shortcut."""

    def __init__(self, data_dir, asked, here):
        self.file = os.path.join(data_dir, "link.json")
        self.asked, self.here = asked, here
        self.lock = threading.Lock()
        self.staying = []
        self.hello = {}
        self.listener, self.mine = None, ""
        threading.Thread(target=self._serve, daemon=True).start()

    def _serve(self):
        name, key = r"\\.\pipe\fenn-notifications-" + secrets.token_hex(8), secrets.token_bytes(32)
        try:
            self.listener = mc.Listener(name, family="AF_PIPE")
            self.mine = name
            with open(self.file + ".tmp", "w", encoding="utf-8") as f:
                json.dump({"pipe": name, "key": key.hex()}, f)
            os.replace(self.file + ".tmp", self.file)
        except OSError:
            return
        while True:
            try:
                c = self.listener.accept()
            except (OSError, EOFError, AttributeError):
                if self.listener is None:
                    return
                time.sleep(0.2)
                continue
            threading.Thread(target=self._talk, args=(c, key), daemon=True).start()

    def _talk(self, c, key):
        stay = False
        try:        # the key first, here and not while accepting: one that never answers keeps nobody else waiting
            mc.deliver_challenge(c, key)
            mc.answer_challenge(c, key)
            while True:
                q = json.loads(c.recv_bytes(1 << 20).decode("utf-8"))
                if q.get("do") == "here":
                    stay = True
                    with self.lock:
                        self.staying.append(c)
                        c.send_bytes(json.dumps(self.hello).encode())
                    self.here(len(self.staying))
                    continue
                done, a = threading.Event(), {}
                self.asked(q, lambda r: (a.update(r or {}), done.set()))
                done.wait(80)
                c.send_bytes(json.dumps(a).encode())
        except (OSError, EOFError, ValueError, mc.AuthenticationError):
            pass
        finally:
            c.close()
            if stay:
                with self.lock:
                    self.staying.remove(c)
                self.here(len(self.staying))

    def tell(self, **hello):
        """What the other side should know: our shortcut and the networks with chats."""
        if hello == {k: v for k, v in self.hello.items() if k != "do"}:
            return
        with self.lock:
            self.hello = dict(hello, do="changed")
            for c in self.staying:
                try:
                    c.send_bytes(json.dumps(self.hello).encode())
                except (OSError, ValueError):
                    pass

    def close(self):
        l, self.listener = self.listener, None
        try:        # after an update the next one may already have written its own
            with open(self.file, encoding="utf-8") as f:
                mine = json.load(f).get("pipe") == self.mine
            if mine:
                os.remove(self.file)
        except (OSError, ValueError):
            pass
        if l:
            try:
                l.close()
            except OSError:
                pass
