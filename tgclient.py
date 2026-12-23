"""Talks to Telegram for your own account (its official API, through the open
source library Telethon). A program of its own, started by telegram.py while
it is needed; it ends by itself after a few quiet minutes.

It only does what you do: it reads the chat list for the search, fetches the
pictures you see, and sends what you send. It never marks anything as read
and never writes on its own. JSON lines in, JSON lines out.
"""

import asyncio
import ctypes.util
import json
import os
import sys
import threading
import time

LIB, DATA, VERSION = sys.argv[1:4]
sys.path.insert(1, LIB)
QUIET = 300             # seconds without a word before it ends
MAX_CHATS = 1500


def _fast_crypto():
    """Telethon can use OpenSSL; Python brings its own along."""
    try:
        import _ssl
        dll = os.path.join(os.path.dirname(_ssl.__file__), "libcrypto-3.dll")
    except (ImportError, AttributeError):
        return
    find = ctypes.util.find_library
    if os.path.isfile(dll):
        ctypes.util.find_library = lambda name: dll if name == "ssl" else find(name)


_fast_crypto()

from telethon import TelegramClient, errors, functions, types, utils  # noqa: E402
from telethon.sessions import StringSession  # noqa: E402

import secretbox  # noqa: E402

KEY = os.path.join(DATA, "telegram.key")
FACES = os.path.join(DATA, "telegram-faces")


def say(**kw):
    sys.stdout.write(json.dumps(kw) + "\n")
    sys.stdout.flush()


def plain(e):
    """What went wrong, for people. Never the error's own text: that can hold private things."""
    if isinstance(e, errors.FloodWaitError):
        n = e.seconds
        return "Telegram asks to wait %s before the next try" % ("%d seconds" % n if n < 120 else "%d minutes" % (n // 60 + 1))
    if isinstance(e, (errors.ApiIdInvalidError, errors.ApiIdPublishedFloodError)):
        return "Telegram doesn\u2019t accept this api_id and api_hash"
    if isinstance(e, (errors.PeerFloodError, errors.UserBannedInChannelError)):
        return "Telegram has limited your account for now, so it wasn\u2019t sent"
    if isinstance(e, (errors.ChatWriteForbiddenError, errors.ChatAdminRequiredError, errors.UserIsBlockedError, errors.ChannelPrivateError)):
        return "You can\u2019t write in this chat"
    if isinstance(e, errors.SlowModeWaitError):
        return "This group is in slow mode: wait %d seconds" % e.seconds
    if isinstance(e, errors.MessageTooLongError):
        return "This message is too long for Telegram"
    if isinstance(e, (ConnectionError, OSError, asyncio.TimeoutError)):
        return "No connection to Telegram"
    return "Telegram said no (%s)" % type(e).__name__


GONE = (errors.AuthKeyUnregisteredError, errors.SessionRevokedError, errors.SessionExpiredError, errors.UserDeactivatedError,
        errors.UserDeactivatedBanError, errors.AuthKeyDuplicatedError)


class Main(object):
    def __init__(self):
        self.key = secretbox.load(KEY) or {}
        self.client = None
        self.inbox = asyncio.Queue()
        self.heard = time.monotonic()
        self.login_task = None
        self.password = None
        self.busy = 0

    def make(self, updates):
        # Exactly what Telegram shows under Settings > Devices. No false names.
        return TelegramClient(StringSession(self.key.get("session") or ""), int(self.key["id"]), self.key["hash"],
                              device_model="Fenn Notifications", system_version="Windows", app_version=VERSION,
                              request_retries=2, connection_retries=2, retry_delay=1, flood_sleep_threshold=0,
                              receive_updates=updates)

    async def up(self):
        """Connected and logged in."""
        if not self.client:
            self.client = self.make(False)
        if not self.client.is_connected():
            await asyncio.wait_for(self.client.connect(), 20)

    def gone(self, left=False):
        """The login was ended, here or on the phone. left: Telegram couldn't be told."""
        self.key.pop("session", None)
        self.key.pop("name", None)
        secretbox.save(KEY, self.key)
        say(**{"is": "out", "left": left})

    # ---- logging in -----------------------------------------------------------
    async def login(self):
        import qr
        c = None
        try:
            c = self.make(True)
            await asyncio.wait_for(c.connect(), 20)
            code = await c.qr_login()
            me, end = None, time.monotonic() + 600
            while me is None:
                rows = qr.make(code.url)
                say(**{"is": "qr", "size": len(rows), "bits": "".join("1" if x else "0" for r in rows for x in r)})
                try:
                    me = await code.wait()
                except asyncio.TimeoutError:
                    if time.monotonic() > end:
                        say(**{"is": "failed", "why": "The code wasn\u2019t scanned"})
                        return
                    await code.recreate()
                except errors.SessionPasswordNeededError:
                    me = await self.second(c)
            name = utils.get_display_name(me) or "your account"
            self.key.update(session=c.session.save(), name=name)
            secretbox.save(KEY, self.key)
            say(**{"is": "in", "name": name})
            await c.disconnect()
            c = None
            await self.chats()
        except asyncio.CancelledError:
            raise
        except Exception as e:
            say(**{"is": "failed", "why": plain(e), "keys": isinstance(e, (errors.ApiIdInvalidError, errors.ApiIdPublishedFloodError))})
        finally:
            self.password = None
            if c:
                await c.disconnect()

    async def second(self, c):
        """The account's own password (two-step verification). It is only used once and kept nowhere."""
        wrong = False
        hint = (await c(functions.account.GetPasswordRequest())).hint or ""
        while True:
            self.password = asyncio.get_running_loop().create_future()
            say(**{"is": "password", "hint": hint, "wrong": wrong})
            word = await self.password
            try:
                return await c.sign_in(password=word)
            except errors.PasswordHashInvalidError:
                wrong = True

    # ---- what the search needs --------------------------------------------------
    @staticmethod
    def last(m):
        if not m or isinstance(m, types.MessageService):
            return ""
        t = " ".join((m.message or "").split())
        if not t and m.media:
            t = ("Photo" if m.photo else "Sticker" if m.sticker else "Voice message" if m.voice else "Video" if m.video or m.video_note
                 else "GIF" if m.gif else "Audio" if m.audio else "Location" if m.geo else "Poll" if m.poll else "Attachment")
        return ("You: " + t if m.out else t)[:160] if t else ""

    @staticmethod
    def readonly(e):
        if isinstance(e, types.User):
            return bool(e.deleted) or e.id == 777000
        if isinstance(e, types.Channel):
            own = e.creator or e.admin_rights
            if e.broadcast:
                return not (e.creator or (e.admin_rights and e.admin_rights.post_messages))
            banned = (e.banned_rights and e.banned_rights.send_messages) or (e.default_banned_rights and e.default_banned_rights.send_messages)
            return bool(e.left or (banned and not own))
        if isinstance(e, types.Chat):
            banned = e.default_banned_rights and e.default_banned_rights.send_messages
            return bool(e.deactivated or e.left or (banned and not (e.creator or e.admin_rights)))
        return True

    async def chats(self):
        await self.up()
        rows = []
        async for d in self.client.iter_dialogs(limit=MAX_CHATS):
            e = d.entity
            if isinstance(e, types.User):
                kind = "user"
            elif isinstance(e, types.Channel):
                kind = "channel"
            elif isinstance(e, types.Chat):
                if e.migrated_to:
                    continue            # it lives on as a bigger group
                kind = "chat"
            else:
                continue                # a group you were thrown out of
            name = "Saved Messages" if kind == "user" and e.is_self else " ".join((d.name or "").split())[:80]
            if not name or (kind == "user" and e.deleted):
                continue
            photo = getattr(e.photo, "photo_id", None) if e.photo else None
            names = [u.username for u in getattr(e, "usernames", None) or () if u.active]
            rows.append({"id": "%s:%d" % (kind, e.id), "hash": str(getattr(e, "access_hash", None) or 0), "name": name, "last": self.last(d.message),
                         "at": d.date.timestamp() if d.date else 0, "unread": d.unread_count or (1 if d.dialog.unread_mark else 0), "pinned": bool(d.pinned),
                         "archived": bool(d.archived), "group": kind != "user", "readonly": self.readonly(e),
                         "user": getattr(e, "username", None) or (names[0] if names else ""), "phone": getattr(e, "phone", None) or "", "photo": str(photo or "")})
        say(**{"is": "chats", "rows": rows})

    @staticmethod
    def peer(chat, access):
        kind, n = chat.split(":")
        n, access = int(n), int(access)
        return (types.InputPeerUser(n, access) if kind == "user" else types.InputPeerChannel(n, access) if kind == "channel" else types.InputPeerChat(n))

    async def send(self, m):
        # Telethon repeats a request that got lost with the same number, so Telegram never shows a message twice.
        try:
            await self.up()
        except (ConnectionError, OSError, asyncio.TimeoutError):
            say(**{"is": "sent", "n": m["n"], "ok": False, "unsent": True, "why": "No connection to Telegram"})
            return
        await asyncio.wait_for(self.client.send_message(self.peer(m["chat"], m["hash"]), m["text"], parse_mode=None, link_preview=True), 25)
        say(**{"is": "sent", "n": m["n"], "ok": True})

    async def faces(self, m):
        """Small pictures of the chats on the screen, one after the other."""
        await self.up()
        os.makedirs(FACES, exist_ok=True)
        for f in m["faces"]:
            path = os.path.join(FACES, "%s.jpg" % f["photo"])
            try:
                if not os.path.isfile(path):
                    where = types.InputPeerPhotoFileLocation(self.peer(f["chat"], f["hash"]), int(f["photo"]), big=False)
                    data = await asyncio.wait_for(self.client.download_file(where, bytes), 15)
                    with open(path + ".tmp", "wb") as out:
                        out.write(data)
                    os.replace(path + ".tmp", path)
                say(**{"is": "face", "id": f["id"], "path": path})
            except errors.FloodWaitError:
                return
            except GONE:
                raise
            except Exception:           # one picture less
                say(**{"is": "face", "id": f["id"], "path": ""})

    async def logout(self):
        told = False
        try:
            await self.up()
            told = await asyncio.wait_for(self.client.log_out(), 15)
        except GONE:
            told = True
        finally:
            self.gone(not told)

    # ---- the loop -----------------------------------------------------------------
    async def do(self, m):
        what = m["do"]
        self.busy += 1
        try:
            if not self.key.get("session"):
                raise errors.AuthKeyUnregisteredError(None)
            await {"chats": self.chats, "logout": self.logout}[what]() if what in ("chats", "logout") else await {"send": self.send, "faces": self.faces}[what](m)
        except Exception as e:
            if what == "logout":
                return
            if isinstance(e, GONE):
                if what == "send":
                    say(**{"is": "sent", "n": m["n"], "ok": False, "why": "Telegram is no longer logged in here"})
                if self.key.get("session"):
                    self.gone()
            elif what == "send":
                lost = isinstance(e, (asyncio.TimeoutError, ConnectionError)) and self.client and self.client.is_connected()
                say(**{"is": "sent", "n": m["n"], "ok": False,
                       "why": "Telegram didn\u2019t answer. Look in the chat before you send it again" if lost else plain(e)})
            else:
                say(**{"is": "trouble", "what": what, "why": plain(e)})
        finally:
            self.busy -= 1
            self.heard = time.monotonic()

    async def run(self):
        loop = asyncio.get_running_loop()

        def listen():
            for raw in sys.stdin.buffer:
                try:
                    loop.call_soon_threadsafe(self.inbox.put_nowait, json.loads(raw))
                except ValueError:
                    pass
            loop.call_soon_threadsafe(self.inbox.put_nowait, {"do": "quit"})
        threading.Thread(target=listen, daemon=True).start()
        say(**{"is": "ready"})
        tasks = set()
        while True:
            try:
                m = await asyncio.wait_for(self.inbox.get(), 20)
            except asyncio.TimeoutError:
                idle = time.monotonic() - self.heard > QUIET
                if idle and not self.busy and not (self.login_task and not self.login_task.done()):
                    break
                continue
            self.heard = time.monotonic()
            what = m.get("do")
            if what == "quit":
                break
            if what == "login":
                if self.login_task and not self.login_task.done():
                    self.login_task.cancel()
                    await asyncio.wait([self.login_task])
                self.key = secretbox.load(KEY) or {}
                self.login_task = asyncio.ensure_future(self.login())
            elif what == "stop":
                if self.login_task:
                    self.login_task.cancel()
            elif what == "password":
                if self.password and not self.password.done():
                    self.password.set_result(m.get("text") or "")
            elif what in ("chats", "send", "faces", "logout"):
                t = asyncio.ensure_future(self.do(m))
                tasks.add(t)
                t.add_done_callback(tasks.discard)
        if tasks:
            await asyncio.wait(tasks, timeout=3)
        if self.client:
            await self.client.disconnect()


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        asyncio.run(Main().run())
    except KeyboardInterrupt:
        pass
    os._exit(0)
