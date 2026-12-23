"""WhatsApp's own chat list, from the database its app keeps on this PC:
`python webchats.py` prints it as JSON. A program of its own, because reading
takes a few seconds of work that would hold up the search.

Only names, phone numbers, times and unread counts are read. WhatsApp keeps
its messages encrypted there; those, its keys and its sign-in are left alone."""

import glob
import json
import os
import sys

import leveldb

WHATSAPP = os.path.expandvars(r"%LOCALAPPDATA%\Packages\5319275A.WhatsAppDesktop_*\LocalCache\EBWebView\Default\IndexedDB"
                              r"\https_web.whatsapp.com_0.indexeddb.leveldb")


def folder():
    found = glob.glob(WHATSAPP)
    return found[0] if found else None


def stamp():
    """Changes when WhatsApp wrote something."""
    f = folder()
    try:
        return max(os.path.getmtime(os.path.join(f, n)) for n in os.listdir(f) if n.endswith((".log", ".ldb"))) if f else 0
    except (OSError, ValueError):
        return 0


def digits(jid):
    """The phone number in an id like 421900123456@c.us."""
    a, _, b = (jid or "").partition("@")
    a = a.split(":")[0]
    return a if b in ("c.us", "s.whatsapp.net") and a.isdigit() else ""


def read():
    f = folder()
    if not f:
        return []
    db = leveldb.databases(f).get("model-storage")
    st = leveldb.stores(f, db) if db else {}
    if "chat" not in st:
        return []
    want = {}
    for c in leveldb.records(f, db, st["chat"]):
        i = c.get("id")
        if isinstance(i, str) and i.endswith(("@c.us", "@lid", "@g.us")) and not i.startswith("0@"):
            want[i] = {"id": i, "name": c.get("name") or "", "t": c.get("t") or 0, "unread": max(0, c.get("unreadCount") or 0) or (1 if c.get("unreadCount") == -1 else 0),
                       "archived": bool(c.get("archive")), "group": i.endswith("@g.us"), "phone": digits(i),
                       "lid": i if i.endswith("@lid") else c.get("accountLid") if isinstance(c.get("accountLid"), str) else ""}
    subjects = {}
    if "group-metadata" in st:
        for g in leveldb.records(f, db, st["group-metadata"]):
            subjects[g.get("id")] = g.get("subject")
    people = {}
    if "contact" in st:
        for p in leveldb.records(f, db, st["contact"]):
            people[p.get("id")] = p
    out = []
    for i, c in want.items():
        p = people.get(i) or {}
        c["phone"] = c["phone"] or digits(p.get("phoneNumber")) or ""
        q = people.get(c["phone"] + "@c.us") or {}
        if c["group"]:
            c["name"] = c["name"] or subjects.get(i) or ""
        else:
            c["name"] = (p.get("name") or q.get("name") or c["name"] or p.get("verifiedName") or q.get("verifiedName") or p.get("pushname") or q.get("pushname")
                         or ("+" + c["phone"] if c["phone"] else ""))
        if c["name"] and c["t"]:
            out.append(c)
    return out


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        json.dump(read(), sys.stdout, ensure_ascii=False)
    except Exception as e:  # an update changed something: just no list
        sys.stderr.write("%s: %s\n" % (type(e).__name__, e))
        sys.exit(1)
