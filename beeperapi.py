"""Beeper's own interface on this PC (http://localhost:23373), for opening a
chat directly and for sending. You allow it once, on Beeper's own page; the
key it hands out is kept encrypted for your Windows account and only ever
goes to Beeper on this PC."""

import base64
import ctypes
import hashlib
import http.server
import json
import os
import secrets
import threading
import urllib.error
import urllib.parse
import urllib.request

BASE = "http://localhost:23373"
NAME = "Fenn Notifications"


class _Blob(ctypes.Structure):
    _fields_ = [("n", ctypes.c_uint32), ("p", ctypes.POINTER(ctypes.c_char))]


def _dpapi(data, protect):
    """Windows' own encryption, tied to the signed-in user."""
    buf = ctypes.create_string_buffer(data, len(data))
    src, dst = _Blob(len(data), ctypes.cast(buf, ctypes.POINTER(ctypes.c_char))), _Blob()
    fn = ctypes.windll.crypt32.CryptProtectData if protect else ctypes.windll.crypt32.CryptUnprotectData
    if not fn(ctypes.byref(src), None, None, None, None, 1, ctypes.byref(dst)):
        raise OSError("Windows could not %s the key" % ("encrypt" if protect else "decrypt"))
    try:
        return ctypes.string_at(dst.p, dst.n)
    finally:
        ctypes.windll.kernel32.LocalFree.argtypes = [ctypes.c_void_p]
        ctypes.windll.kernel32.LocalFree(dst.p)


class BeeperError(Exception):
    pass


class BeeperAway(BeeperError):
    """Beeper isn't running: certainly nothing was sent."""


class Beeper(object):
    def __init__(self, data_dir, base=BASE):
        self.base = base
        self.file = os.path.join(data_dir, "beeper.key")
        self.token = None
        self.waiting = None
        try:
            with open(self.file, "rb") as f:
                self.token = _dpapi(f.read(), False).decode()
        except (OSError, ValueError):
            pass
        # Never through a proxy: this stays on the PC.
        self.web = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    @property
    def connected(self):
        return bool(self.token)

    def _call(self, method, path, body=None, form=None, auth=True, timeout=8):
        data, head = None, {}
        if body is not None:
            data, head["Content-Type"] = json.dumps(body).encode(), "application/json"
        elif form is not None:
            data, head["Content-Type"] = urllib.parse.urlencode(form).encode(), "application/x-www-form-urlencoded"
        if auth:
            if not self.token:
                raise BeeperError("Beeper isn't connected yet")
            head["Authorization"] = "Bearer " + self.token
        try:
            with self.web.open(urllib.request.Request(self.base + path, data=data, headers=head, method=method), timeout=timeout) as r:
                return json.loads(r.read().decode("utf-8") or "{}")
        except urllib.error.HTTPError as e:
            if e.code == 401 and auth:
                self.forget()
                raise BeeperError("Beeper no longer allows it. Connect again.")
            try:
                msg = json.loads(e.read().decode("utf-8", "replace")).get("message")
            except (ValueError, AttributeError):
                msg = None
            raise BeeperError(msg or "Beeper answered with an error (%d)" % e.code)
        except (urllib.error.URLError, OSError, ValueError) as e:
            if isinstance(getattr(e, "reason", e), ConnectionRefusedError):
                raise BeeperAway("Beeper isn't running")
            raise BeeperError("Beeper didn't answer. Look in the chat before you send it again" if method == "POST" and path.endswith("/messages") else "Beeper didn't answer")

    def running(self):
        try:
            return bool(self._call("GET", "/v1/info", auth=False, timeout=1.5))
        except BeeperError:
            return False

    def focus(self, chat_id, draft=None):
        body = {"chatID": chat_id}
        if draft:
            body["draftText"] = draft
        self._call("POST", "/v1/focus", body)

    def send(self, chat_id, text):
        return self._call("POST", "/v1/chats/%s/messages" % urllib.parse.quote(chat_id, safe=""), {"text": text}, timeout=20)

    def forget(self):
        self.token = None
        try:
            os.remove(self.file)
        except OSError:
            pass

    def disconnect(self):
        """Hands the key back to Beeper, then deletes it here."""
        t = self.token
        if t:
            try:
                self._call("POST", "/oauth/revoke", form={"token": t}, auth=False)
            except BeeperError:
                pass
        self.forget()

    def connect(self, open_url, done):
        """Opens Beeper's consent page; done(error or None) once you answered."""
        if self.waiting:
            self.waiting.server_close()
            self.waiting = None
        verifier = secrets.token_urlsafe(48)
        state = secrets.token_urlsafe(16)
        challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
        me, got = self, {}

        class Answer(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                u = urllib.parse.urlparse(self.path)
                q = {k: v[0] for k, v in urllib.parse.parse_qs(u.query).items()}
                if u.path != "/done" or not secrets.compare_digest(q.get("state", ""), state):
                    self.send_error(404)
                    return
                got.update(q)
                ok = "code" in q
                page = ("<!doctype html><meta charset=utf-8><title>Fenn</title><body style='font:17px Segoe UI Variable,Segoe UI;"
                        "background:#111;color:#eee;display:grid;place-items:center;height:90vh'><p>%s</p>"
                        % ("Connected. You can close this page." if ok else "Not connected. You can close this page.")).encode()
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.send_header("Content-Length", str(len(page)))
                self.end_headers()
                self.wfile.write(page)

            def log_message(self, *a):
                pass

        srv = self.waiting = http.server.HTTPServer(("127.0.0.1", 0), Answer)
        srv.timeout = 300
        back = "http://127.0.0.1:%d/done" % srv.server_port

        def run():
            err = None
            try:
                c = me._call("POST", "/oauth/register", {"client_name": NAME, "redirect_uris": [back], "scope": "read write"}, auth=False)
                open_url(me.base + "/oauth/authorize?" + urllib.parse.urlencode({
                    "client_id": c["client_id"], "redirect_uri": back, "response_type": "code", "scope": "read write",
                    "state": state, "code_challenge": challenge, "code_challenge_method": "S256"}))
                for _ in range(20):             # a favicon or a stray request doesn't end it
                    srv.handle_request()
                    if got or me.waiting is not srv:
                        break
                if me.waiting is not srv:
                    return
                if "code" not in got:
                    raise BeeperError("Beeper wasn't connected")
                t = me._call("POST", "/oauth/token", form={"grant_type": "authorization_code", "code": got["code"], "code_verifier": verifier,
                                                          "client_id": c["client_id"], "redirect_uri": back}, auth=False)
                me.token = t["access_token"]
                with open(me.file, "wb") as f:
                    f.write(_dpapi(me.token.encode(), True))
            except (BeeperError, KeyError, OSError, ValueError) as e:
                err = str(e) or "Beeper wasn't connected"
            finally:
                if me.waiting is srv:
                    me.waiting = None
                try:
                    srv.server_close()
                except OSError:
                    pass
            done(err)
        threading.Thread(target=run, daemon=True).start()
