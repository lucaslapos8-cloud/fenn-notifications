"""Every chat this PC knows, for the quick search.

Its sources, all only read:
- Beeper: its own chat list (index.db). It holds the chats of every network
  connected in Beeper: WhatsApp, Instagram, Telegram, Discord, ...
- WhatsApp's own app (webchats.py) and Telegram's own app (its chat list, the way
  a screen reader gets it; quick.cs).
- A network you logged in to here (telegram.py, whatsapp.py, webchat.py): its own list, kept in memory only.
- Every other app: the chats whose notifications came by. Only the name, the
  app and what its click needs are kept (chat-list.json), never a message.
"""

import json
import os
import re
import sqlite3
import threading
import time
import unicodedata
import urllib.parse

BEEPER_DB = os.path.expandvars(r"%APPDATA%\BeeperTexts\index.db")
NETWORKS = {"instagramgo": "Instagram", "whatsapp": "WhatsApp", "telegram": "Telegram", "discordgo": "Discord",
            "snapchat": "Snapchat", "hungryserv": "Beeper", "matrix": "Beeper", "facebookgo": "Messenger", "messenger": "Messenger",
            "signal": "Signal", "slackgo": "Slack", "slack": "Slack", "gmessages": "Messages", "googlechat": "Google Chat", "gvoice": "Google Voice",
            "twitter": "X", "linkedin": "LinkedIn", "imessage": "iMessage", "imessagego": "iMessage", "irc": "IRC", "bluesky": "Bluesky"}


def fold(s):
    """Lower case, without accents: "Žiga" is found with "ziga"."""
    s = unicodedata.normalize("NFKD", s or "")
    return "".join(c for c in s if not unicodedata.combining(c)).casefold().strip()


def words(s):
    return [w for w in re.split(r"[^\w]+", s) if w]


def network_of(account):
    a = re.sub(r"^local-", "", (account or "").split(".", 1)[0])
    a = re.split(r"[_]", a)[0].lower()
    return NETWORKS.get(a) or a[:1].upper() + a[1:]


class Chat(object):
    __slots__ = ("key", "name", "net", "sub", "at", "unread", "img", "people", "digits", "weight", "pinned", "group",
                 "readonly", "low", "link", "aumid", "args", "kind", "icon", "channel", "phone", "user", "own", "listed", "peer", "f_name", "f_words", "f_people", "chat_id")

    def __init__(self, **kw):
        for k in self.__slots__:
            setattr(self, k, None)
        for k, v in kw.items():
            setattr(self, k, v)
        self.at = self.at or 0
        self.unread = self.unread or 0
        self.weight = self.weight or 0
        self.f_name = fold(self.name)
        self.f_words = words(self.f_name)
        self.f_people = [fold(p) for p in self.people or ()]


# Networks whose website opens a chat by the number Beeper knows it by.
BY_ADDRESS = ("Discord", "Instagram", "Messenger")


def web_link(c):
    """The chat on its network's website, for when there is no app for it here."""
    i = c.peer[0] if c.peer else c.channel or ""
    if c.net in BY_ADDRESS and i.isdigit():
        return {"Discord": "https://discord.com/channels/@me/", "Instagram": "https://www.instagram.com/direct/t/", "Messenger": "https://www.facebook.com/messages/t/"}[c.net] + i
    if c.net == "Slack" and "/" in i:
        return "https://app.slack.com/client/" + i
    return {"Instagram": "https://www.instagram.com/direct/inbox/", "WhatsApp": "https://web.whatsapp.com/", "Telegram": "https://web.telegram.org/"}.get(c.net, "")


def beeper_link(account, room):
    net = account.split(".", 1)[0]
    return "beeper://select-thread/%s/%s?accountID=%s" % tuple(urllib.parse.quote(x, safe="") for x in (net, room, account))


def _last(m, texts):
    """The chat's last message in one line."""
    if not m or not texts:
        return ""
    t = " ".join((m.get("text") or "").split())
    if not t:
        kinds = [str(a.get("type") or "") for a in m.get("attachments") or () if isinstance(a, dict)]
        if kinds:
            t = {"img": "Photo", "image": "Photo", "video": "Video", "audio": "Voice message"}.get(kinds[0], "Attachment")
    return ("You: " + t if m.get("isSender") else t)[:160] if t else ""


def read_beeper(path=BEEPER_DB, texts=True):
    """Beeper's chats, newest first. [] without Beeper."""
    if not os.path.isfile(path):
        return []
    db = sqlite3.connect("file:%s?mode=ro" % urllib.parse.quote(path.replace("\\", "/"), safe="/:"), uri=True, timeout=1.0)
    try:
        used = {}
        try:
            for i, n, sent, at in db.execute("select id, openCount, sentCount, lastOpenTime from breadcrumbs"):
                used[i] = (n or 0) + 3 * (sent or 0)
        except sqlite3.Error:
            pass
        members = {}
        for acc, room, uid, full, nick, img, me, bot in db.execute(
                "select account_id, room_id, id, full_name, nickname, img_url, is_self, is_network_bot from participants "
                "where coalesce(has_exited, 0) = 0"):
            members.setdefault(room, []).append((full or nick or "", img, bool(me), bool(bot), uid or ""))
        out = []
        for room, acc, raw, rtype in db.execute("select threadID, accountID, thread, room_type from threads"):
            if (acc or "").startswith("$") or rtype:   # spaces, reminders, ...
                continue
            try:
                d = json.loads(raw)
            except ValueError:
                continue
            extra = d.get("extra") or {}
            who = [m for m in members.get(room, ()) if not m[2]]
            people = [m for m in who if not m[3]] or who
            group = d.get("type") == "group"
            channel = ((extra.get("bridge") or {}).get("channel") or {}).get("id")
            name = (d.get("title") or "").strip()
            if not name and extra.get("isNoteToSelf"):
                name = "Note to self"
            if not name:
                name = ", ".join(m[0] for m in people[:4] if m[0])
            if not name:
                continue
            img = d.get("imgURL") or (people[0][1] if people and not group else None)
            digits = set()
            if not group:
                for m in people[:3]:
                    digits.update(x for x in re.findall(r"\d{6,}", m[4]))
            m = d.get("partialLastMessage") or {}
            out.append(Chat(key="b:" + room, chat_id=room, kind="beeper", name=name, net=network_of(acc), sub=_last(m, texts),
                            at=(d.get("timestamp") or 0) / 1000.0, unread=(d.get("unreadCount") or 0) or (1 if d.get("isMarkedUnread") else 0),
                            img=img, people=[p[0] for p in people[:60] if p[0]] if group else [], digits=" ".join(digits),
                            weight=used.get(room, 0), pinned=bool(d.get("isPinned")) or "m.favourite" in (extra.get("tags") or {}),
                            group=group, readonly=bool(d.get("isReadOnly")), low=bool(d.get("isLowPriority")), link=beeper_link(acc, room),
                            channel=str(channel or "")))
        out.sort(key=lambda c: -c.at)
        return out
    finally:
        db.close()


def own_link(c, text=""):
    """The link that opens the chat in the app it belongs to, or "". `text` is filled in, not sent."""
    t = urllib.parse.quote(text, safe="")
    if c.net == "WhatsApp" and c.phone and not c.group:
        return "whatsapp://send?phone=" + c.phone + ("&text=" + t if t else "")
    if c.net == "Telegram":
        if c.user:
            return "tg://resolve?domain=" + urllib.parse.quote(c.user, safe="") + ("&text=" + t if t else "")
        if c.phone and not c.group:
            return "tg://resolve?phone=" + c.phone + ("&text=" + t if t else "")
        ch = re.match(r"(?:channel[:-]?|-100)(\d+)$", c.channel or "")
        if ch and not text:
            return "tg://privatepost?channel=" + ch.group(1)
    if c.net == "Instagram" and c.channel and c.channel.isdigit() and not text:
        return "https://www.instagram.com/direct/t/%s/" % c.channel
    if c.net == "Discord" and c.channel and c.channel.isdigit() and not text:
        return "discord://-/channels/@me/" + c.channel
    return ""


def _score(c, q, toks, now):
    """How well a chat fits what was typed; 0: not at all."""
    n = c.f_name
    if n == q:
        s = 100
    elif n.startswith(q):
        s = 88
    elif all(any(w.startswith(t) for w in c.f_words) for t in toks):
        s = 76
    elif q in n:
        s = 60
    elif all(t in n or t in fold(c.net) for t in toks) and any(t in n for t in toks):
        s = 56
    elif c.digits and len(q) >= 4 and q.lstrip("+0").replace(" ", "").isdigit() and q.lstrip("+0").replace(" ", "") in c.digits:
        s = 58
    elif any(all(any(w.startswith(t) for w in words(p)) for t in toks) for p in c.f_people):
        s = 40
    else:
        # A letter left out or two: "stphn" still finds Stephen, but only from its first letter on.
        if len(q) < 3 or not n.startswith(q[0]):
            return 0
        i = 0
        for ch in n[:len(q) * 2 + 1]:
            if i < len(q) and ch == q[i]:
                i += 1
        if i < len(q):
            return 0
        s = 24
    return s + _habit(c, now)


def _habit(c, now):
    """The chats you use come first: often, and lately. Never more than a better match."""
    days = max(0.0, (now - c.at) / 86400.0) if c.at else 400
    s = min(6.0, c.weight ** 0.5 * 0.9) + 5.0 / (1 + days / 4.0)
    return s + (1.5 if c.pinned else 0) - (3 if c.low else 0) - (2 if c.group else 0)


class Chats(object):
    def __init__(self, data_dir, beeper_db=BEEPER_DB):
        self.file = os.path.join(data_dir, "chat-list.json")
        self.db = beeper_db
        self.beeper, self.others = [], []
        self.discord = []
        self.whatsapp, self.telegram = [], []     # from the apps themselves
        self.logins = {}                          # network -> its chats, once logged in to it
        self.contacts = {}                        # Beeper chat -> (username, phone), when it may be asked
        self.stamp = None
        self.texts = True
        self.lock = threading.Lock()
        try:
            with open(self.file, encoding="utf-8") as f:
                self.seen = json.load(f)
        except (OSError, ValueError):
            self.seen = {}
        self._rebuild()

    # ---- the other apps -----------------------------------------------------
    def remember(self, aumid, app, name, args, activation, at, image=None):
        """A chat of an app that isn't Beeper, from its notification. Names only: no message is kept."""
        name = " ".join((name or "").split())[:80]
        if not name:
            return
        k = "n:%s|%s" % (aumid.lower(), fold(name))
        self.seen[k] = {"aumid": aumid, "app": app, "name": name, "args": args or "", "act": activation or "", "at": at,
                        "n": self.seen.get(k, {}).get("n", 0) + 1, "img": image or self.seen.get(k, {}).get("img")}
        if len(self.seen) > 400:
            for old in sorted(self.seen, key=lambda x: self.seen[x]["at"])[:len(self.seen) - 400]:
                del self.seen[old]
        self._save()
        self._rebuild()

    def forget(self):
        self.seen = {}
        self._save()
        self._rebuild()

    def _save(self):
        try:
            with open(self.file + ".tmp", "w", encoding="utf-8") as f:
                json.dump(self.seen, f, ensure_ascii=False)
            os.replace(self.file + ".tmp", self.file)
        except OSError:
            pass

    def _rebuild(self):
        self.others = [Chat(key=k, kind="note", name=v["name"], net=v["app"], at=v["at"], weight=v.get("n", 0), img=v.get("img"),
                            aumid=v["aumid"], args=v) for k, v in self.seen.items()]

    # ---- Beeper -------------------------------------------------------------
    def refresh(self, force=False):
        """Reads Beeper's list again if it changed. Off the main thread: ~0.1 s."""
        stamp = tuple(os.path.getmtime(p) if os.path.exists(p) else 0 for p in (self.db, self.db + "-wal"))
        if stamp == self.stamp and not force:
            return False
        try:
            fresh = read_beeper(self.db, self.texts)
        except sqlite3.Error:
            return False
        with self.lock:
            self.beeper, self.stamp = fresh, stamp
        return True

    def set_whatsapp(self, found):
        """What webchats.py found."""
        self.whatsapp = [Chat(key="w:" + w["id"], kind="app", name=w["name"], net="WhatsApp", at=w["t"], unread=w["unread"], phone=w["phone"], digits=w["phone"],
                              group=w["group"], low=w["archived"], channel=w["id"], args=w.get("lid") or "", own=True) for w in found]
        self.merged = None

    def set_telegram(self, found):
        """Its list, top to bottom: (name, message, unread, type)."""
        now = time.time()
        times = {}
        for x in found:
            times[fold(x[0])] = times.get(fold(x[0]), 0) + 1       # several of one name can't be told apart
        self.telegram = [Chat(key="t:%s" % fold(n), kind="app", name=n, net="Telegram", sub=m if self.texts else "", at=now - 3600 * 3 * i, unread=u, own=True, listed=n,
                              group=kind.lower() in ("group", "channel", "forum"), readonly=kind.lower() == "channel", img=None, args="tg")
                         for i, (n, m, u, kind) in enumerate(found) if times[fold(n)] == 1]
        self.merged = None

    def set_login(self, net, found):
        """The chats of a network you logged in to, or None once you logged out."""
        if found is None:
            self.logins.pop(net, None)
        else:
            self.logins[net] = [Chat(key="l:%s:%s" % (net, r["id"]), kind="app", name=r["name"], net=net, sub=r["last"] if self.texts else "", at=r["at"],
                                     unread=r["unread"], pinned=r["pinned"], low=r["archived"], group=r["group"], readonly=r["readonly"], channel=r["id"],
                                     user=r["user"], phone=r["phone"], digits=r["phone"], img="login:%s:%s:%s" % (net, r["id"], r["photo"]) if r["photo"] else None,
                                     own=True, peer=(r["id"], r["hash"]), args=r.get("alias") or "") for r in found]
        self.merged = None

    def set_discord(self, found):
        """Its direct chats, top to bottom: (number, what its list says, like "Anna (direct message), Online")."""
        now = time.time()
        self.discord = []
        for i, (n, said) in enumerate(found):
            m = re.match(r"^(.*) \(([^()]*)\)(?:, [^,]*)?$", said)
            name, kind = (m.group(1), m.group(2)) if m else (said.rsplit(", ", 1)[0], "")
            self.discord.append(Chat(key="d:" + n, kind="app", name=name, net="Discord", at=now - 3600 * 6 * i, own=True, channel=n,
                                     group=bool(re.search(r"group|skupin|grup", fold(kind)))))
        self.merged = None

    merged = None

    def all(self):
        """Every chat once. One that Beeper and its own app both have keeps Beeper's side and learns the way to its app."""
        with self.lock:
            b = mine = self.beeper
        if self.merged and self.merged[0] is b and self.merged[1] is self.others:
            return self.merged[2]
        wa, tg = {}, {}
        for w in self.whatsapp:
            for i in (w.channel, w.args, w.phone and w.phone + "@c.us"):
                if i:
                    wa[i] = w
        for t in self.telegram:
            tg[t.f_name] = None if t.f_name in tg else t      # two of the same name: neither is certain
        used = set()
        known = {(net, i): r for net, rows in list(self.logins.items()) for r in rows for i in (r.args, r.channel) if i}
        taken = set()
        for c in b:
            c.listed = c.peer = None
            c.user, c.phone = self.contacts.get(c.chat_id, (c.user, c.phone))
            r = known.get((c.net, c.channel))
            if r:
                taken.add(r.key)
                c.peer, c.user, c.phone = r.peer, r.user or c.user, r.phone or c.phone
                if r.at > c.at + 1:             # Beeper hasn't seen the newest message yet
                    c.at, c.sub, c.unread = r.at, r.sub, r.unread
            elif c.net in self.logins and c.net in BY_ADDRESS and (c.channel or "").isdigit():
                c.peer = (c.channel, "")            # not in the list the website showed, but it has this address there
        # Instagram's website lists names only: one that Beeper knows by number (and that is there once) is the same chat.
        named = {}
        for c in b:
            named[c.net, c.f_name] = named.get((c.net, c.f_name), 0) + 1
        b = b + [r for (_, i), r in known.items() if i == r.channel and r.key not in taken and not (i.startswith("n:") and named.get((r.net, r.f_name)) == 1)]
        dc = {c.channel for c in b if c.net == "Discord"}
        used.update(d.key for d in self.discord if d.channel in dc)
        for c in b:
            if c.net == "WhatsApp":
                w = wa.get((c.channel or "").replace("@s.whatsapp.net", "@c.us")) or (c.peer and (wa.get(c.peer[0].replace("@s.whatsapp.net", "@c.us"))))
                if w:
                    used.add(w.key)
                    c.own, c.phone = True, c.phone or w.phone
                    c.digits = c.digits or w.phone
            elif c.net == "Telegram":
                t = tg.get(c.f_name)
                c.listed = t.listed if t else None        # the name as its own list spells it
                if t:
                    used.add(t.key)
                    c.own = True
        have = {(c.f_name, c.net.lower()) for c in b}
        extra = [c for c in self.whatsapp + self.telegram + self.discord if c.key not in used and ((c.f_name, c.net.lower()) not in have or c.phone or c.net == "Discord")]
        have |= {(c.f_name, c.net.lower()) for c in extra}
        out = b + extra + [c for c in self.others if (c.f_name, (c.net or "").lower()) not in have]
        self.merged = (mine, self.others, out)
        return out

    def networks(self):
        """The apps with chats, the most used first: [(name, how many)]."""
        n = {}
        now = time.time()
        for c in self.all():
            e = n.setdefault(c.net, [0, 0.0])
            e[0] += 1
            e[1] += max(0.0, _habit(c, now))
        return [(k, v[0]) for k, v in sorted(n.items(), key=lambda kv: -kv[1][1])]

    def get(self, key):
        return next((c for c in self.all() if c.key == key), None)

    def search(self, text, only=None, limit=40, people=None):
        """only: an app's name, or "unread". people(chat): whether it can be written to; None: every chat."""
        q = fold(text)
        toks = words(q) or ([q] if q else [])
        now = time.time()
        pool = [c for c in self.all() if (not only or (only == "unread" and c.unread) or c.net == only)
                and (not people or people(c))]
        if not q:
            top = sorted((c for c in pool if not c.low), key=lambda c: (-bool(c.pinned and not only), -c.at))
            return top[:limit]
        hits = []
        for c in pool:
            s = _score(c, q, toks, now)
            if s > 0:
                hits.append((s, c.at, c))
        hits.sort(key=lambda h: (-h[0], -h[1]))
        if hits and hits[0][0] >= 40:           # guesses only when nothing really fits
            hits = [h for h in hits if h[0] >= 36]
        return [h[2] for h in hits[:limit]]
