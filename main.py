"""Notifications: every Windows toast pops out of the island instead of the
corner of the screen. A small bubble grows out of the pill with the app,
sender and message, shrinks back into it after a few seconds, and a click
opens the exact chat or page the toast came from (same as clicking the
Windows toast).

The bubble is its own little window (bubble.ps1) drawn over Fenn's pill, so
Fenn itself never opens or pins. The plugin's page, opened from Fenn, lists
recent notifications and the settings."""

import base64
import ctypes
import glob
import json
import os
import re
import subprocess
import sys
import threading
import time
import urllib.parse

import beeperapi
import chats
import deeplinks
import fenn
import link
import memtrim
import quick
import telegram
import webchat
import webchats
import whatsapp
import winnotif as wn

# Fenn's protocol is UTF-8 JSON lines. Fenn sets PYTHONIOENCODING for plugins,
# but don't rely on it: emoji in a message would otherwise break the output.
for _stream in (sys.stdout, sys.stdin):
    try:
        _stream.reconfigure(encoding="utf-8")
    except (AttributeError, ValueError):
        pass

HERE = os.path.dirname(os.path.abspath(__file__))

app = fenn.Plugin()
feed = wn.NotificationFeed()
cache = os.path.join(app.data_dir, "cache")
os.makedirs(cache, exist_ok=True)

DEFAULTS = {"popup": True, "seconds": 6, "hide_banners": False,
            "muted": [], "banner_changed": [], "fullscreen": False, "vm_quiet": True,
            "style": "tinted", "size": 2, "tint": 0,
            "photos": True, "pill_badge": 1, "marker": 1,
            "sound_on": False, "sound": "b:message", "volume": 70, "app_sounds": {},
            "custom_sounds": [], "mute_windows_sounds": False, "saved_sounds": {},
            "app_volumes": {}, "color_emoji": True, "known_apps": {},
            "mute_until": {},  # aumid -> unix time the mute ends, 0 = until unmuted
            # Calls: a looping ringtone ("app" = the app's own), its volume, how long it rings,
            # and each app's own ringtone and volume.
            "ring_on": False, "ringtone": "app", "ring_volume": 80, "ring_seconds": 45,
            "app_rings": {}, "app_ring_volumes": {},
            "click_kinds": {},  # app -> how a click on its notification opens the chat (Apps tab)
            "chat_apps": [],  # apps whose notifications had a reply box (the Apps tab lists chat apps)
            "apps_show_all": False,  # the Apps tab: every app, not just chat apps
            "nc_click": True,  # open exact chats by clicking the notification in Windows' notification center
            "quick_switch": False,  # open Discord DMs through Discord's quick switcher (Ctrl+K, name, Enter)
            # The quick search: a shortcut drops a bar out of the island that finds any chat.
            "quick_on": True, "quick_key": "Alt+S", "quick_preview": True,
            # How messages are sent: "beeper" (recommended), "login" (telegram.py), "native" (only the apps themselves).
            # What the chosen way doesn't have always goes through the apps themselves.
            "send_way": "beeper",
            "quick_own": True,       # chats open in the app they belong to, when it can; else in Beeper
            "quick_discord_send": False,  # its rules forbid automation: only when switched on
            "welcomed": "",          # the WELCOME that was shown last
            "quick_whatsapp": True, "quick_telegram": True, "quick_discord": True,  # read their own chat lists
            "calls_muted": []}  # apps whose calls are off: no bubble, no ringtone (still in the history)
_saved = app.load("settings", None)
settings = {**DEFAULTS, **(_saved or {})}
settings.pop("welcome", None)
# The welcome window (quick.cs) comes up once after the installation, and again after an update
# that has something new to show: then this number is raised.
WELCOME = "1.6"
fresh_install = _saved is None
for _a in settings.get("muted", []):
    settings["mute_until"].setdefault(_a, 0)
settings["muted"] = []
DURATIONS = [4, 6, 10, 20]
STYLES = ["solid", "glass", "tinted"]
STYLE_NAMES = ["Solid", "Glass", "Tinted"]
SIZE_NAMES = ["XS", "S", "M", "L", "XL"]  # XS is as small as Fenn's own pill
TINT_NAMES = ["Full", "High", "Medium", "Light"]
BADGE_NAMES = ["Off", "10 s", "Until read"]  # how long the unread marker stays
MARKERS = ["dot", "count", "fenn"]
MARKER_NAMES = ["Dot", "Count", "Fenn badge"]  # dot/count sit between the time and the date
BADGE_HOLD = 10  # Tinted look: same blur, more see-through

notes = []          # newest first: {order, id, aumid, app, icon, image, info, at, unread}
badge_until = 0.0   # monotonic time the pill's unread badge goes away ("10 s" mode)
badge_shown = False
marker_sent = None  # last marker line sent to the bubble process
photo_check = 0.0   # when missing sender photos were last looked for
showing = None      # the note in the bubble
last_check = 0.0


player = wn.SoundPlayer()
SOUNDS_DIR = os.path.join(app.data_dir, "sounds")


def sound_library():
    """[(key, name, path)]: Windows' built-in sounds, then the user's own files."""
    out = [("b:" + i, name, os.path.join(wn.MEDIA, f)) for i, name, f in wn.BUILTIN_SOUNDS
           if os.path.isfile(os.path.join(wn.MEDIA, f))]
    for c in settings["custom_sounds"]:
        if os.path.isfile(c["path"]):
            out.append(("f:" + c["path"], c["name"], c["path"]))
    return out


def sound_name(key):
    if key == "default":
        return "Default"
    if key == "none":
        return "No sound"
    return next((n for k, n, _ in sound_library() if k == key), "Message")


def sound_path(key):
    return next((path for k, _, path in sound_library() if k == key), None)


def sound_for(note):
    """The file to play for a notification, or None for silence."""
    if not settings["sound_on"] or note["info"].get("silent"):
        return None
    key = settings["app_sounds"].get(note["aumid"], "default")
    if key == "none":
        return None
    if key == "default":
        key = settings["sound"]
    return sound_path(key) or sound_path("b:message")


def app_volume(aumid):
    """An app's own volume, or the main one until it gets its own."""
    return settings["app_volumes"].get(aumid, settings["volume"])


def play(path, volume=None):
    if path:
        player.play(path, settings["volume"] if volume is None else volume)


RING_SECONDS = [20, 30, 45, 60]
preview_until = 0.0  # a ringtone test plays until then


def ring_library():
    """[(key, name, path)]: the app's own, Windows' ringtones, then the user's own files."""
    out = [("app", "App\u2019s own", None)]
    out += [("w:" + k, name, os.path.join(wn.MEDIA, f)) for k, name, f in wn.RINGTONES
            if os.path.isfile(os.path.join(wn.MEDIA, f))]
    for c in settings["custom_sounds"]:
        if os.path.isfile(c["path"]):
            out.append(("f:" + c["path"], c["name"], c["path"]))
    return out


def ring_name(key):
    if key == "default":
        return "Default"
    if key == "none":
        return "No ringtone"
    return next((n for k, n, _ in ring_library() if k == key), "App\u2019s own")


def ring_path(key, aumid, info=None):
    """The file for a ringtone key ("app" looks up the app's own)."""
    if key == "app":
        return wn.app_ringtone(aumid, info, cache)[0]
    return next((path for k, _, path in ring_library() if k == key), None)


def app_ring_key(aumid):
    key = settings["app_rings"].get(aumid, "default")
    return settings["ringtone"] if key == "default" else key


def ring_volume(aumid):
    return settings["app_ring_volumes"].get(aumid, settings["ring_volume"])


def start_ring(n):
    """A call came in: its buttons show until it's answered, declined or
    gone, and its ringtone loops (in the bubble process) for a while."""
    n["ringing"], n["silenced"], n["ring_at"] = True, False, time.monotonic()
    key = app_ring_key(n["aumid"])
    path = ring_path(key, n["aumid"], n["info"]) if settings["ring_on"] and key != "none" else None
    if path:
        bubble.send(f"ring|{b64(path)}|{ring_volume(n['aumid'])}|1")
    else:
        n["silenced"] = True


def end_ring(n=None):
    """Stops the ringtone; with a note, that call's buttons go too."""
    bubble.send("ringstop")
    for x in ([n] if n else notes):
        if x.get("ringing"):
            x["ringing"] = False
            x["silenced"] = True


CALL_ACCEPT = re.compile(r"accept|answer|pick\s*up|join", re.I)
CALL_DECLINE = re.compile(r"decline|reject|ignore|dismiss|hang\s*up|end\s*call", re.I)


def call_action(n, what):
    """Accept, Decline or Mute a call, from the bubble or the list."""
    app.log(f"call: {what} ({n['app']})")
    if what == "mute":
        n["silenced"] = True
        bubble.send("ringstop")
        draw()
        return
    end_ring(n)
    acts = n["info"]["actions"]
    want = CALL_ACCEPT if what == "accept" else CALL_DECLINE
    act = next((a for a in acts if want.search(a["content"] + " " + a["arguments"])), None)
    if act:
        run_action(n, act)  # the app's own Accept / Decline
    elif what == "accept":
        open_note(n)  # no Accept button in the toast: bring the call up in the app
    else:
        n["unread"] = False  # nothing to tell the app: just stop ringing here
    if showing is n:
        bubble.send("hide")
    draw()


MUTE_OPTIONS = [("off", "Unmute"), ("15", "15 minutes"), ("60", "1 hour"), ("forever", "Until I unmute")]
mute_menu_for = None  # the app whose mute options are open in the Sounds tab


def is_muted(aumid):
    until = settings["mute_until"].get(aumid)
    return until is not None and (until == 0 or time.time() < until)


def mute_text(aumid):
    until = settings["mute_until"].get(aumid)
    if until is None or not is_muted(aumid):
        return ""
    if until == 0:
        return "Muted"
    left = int((until - time.time() + 59) // 60)
    return f"Muted \u00b7 {left} min left" if left < 60 else f"Muted \u00b7 {left // 60} h {left % 60} min left"


def set_mute(aumid, mode):
    """Muted apps still go into the history, but don't pop out or play a sound."""
    if mode == "off":
        settings["mute_until"].pop(aumid, None)
    elif mode == "forever":
        settings["mute_until"][aumid] = 0
    else:
        settings["mute_until"][aumid] = time.time() + int(mode) * 60
    if aumid not in settings["known_apps"]:
        settings["known_apps"][aumid] = wn.app_name(aumid, feed)
    save_settings()


def expire_mutes():
    gone = [a for a, until in settings["mute_until"].items() if until and time.time() >= until]
    for a in gone:
        settings["mute_until"].pop(a)
    if gone:
        save_settings()
    return bool(gone)


def save_settings():
    app.save("settings", settings)


def ago(ts):
    s = max(0, time.time() - ts)
    if s < 45:
        return "now"
    if s < 3600:
        return f"{int(s // 60)}m"
    return time.strftime("%H:%M", time.localtime(ts))


def list_time(ts):
    """Apple-style: now, 5m, 14:05 today, Yesterday, a weekday this week, else a date."""
    s = max(0, time.time() - ts)
    if s < 45:
        return "now"
    if s < 3600:
        return f"{int(s // 60)}m"
    t, today = time.localtime(ts), time.localtime()
    days = (time.mktime(today[:3] + (0, 0, 0, 0, 0, -1)) - time.mktime(t[:3] + (0, 0, 0, 0, 0, -1))) / 86400
    if days < 0.5:
        return time.strftime("%H:%M", t)
    if days < 1.5:
        return "Yesterday"
    if days < 6.5:
        return time.strftime("%A", t)
    return time.strftime("%d %b", t).lstrip("0")


def conv_key(n):
    return (n["aumid"], (n["info"]["title"] or n["app"]).strip().lower())


def conversations():
    """Notifications grouped by app + sender, newest group first, like a
    messages list: [(latest note, all notes in the group)]."""
    groups, order = {}, []
    for n in notes:  # notes are newest first
        key = conv_key(n)
        if key not in groups:
            groups[key] = []
            order.append(key)
        groups[key].append(n)
    return [(groups[k][0], groups[k]) for k in order]


def clip(s, n):
    s = " ".join((s or "").split())
    return s if len(s) <= n else s[: n - 1].rstrip() + "…"


# ---------------------------------------------------------------------------
# The bubble window


class Bubble:
    """Runs bubble.ps1 and talks to it line by line. Restarts it if it dies."""

    def __init__(self):
        self.proc = None
        self.lock = threading.Lock()

    def _start(self):
        log = open(os.path.join(app.data_dir, "bubble.log"), "a", encoding="utf-8")
        self.proc = subprocess.Popen(
            ["powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-STA",
             "-File", os.path.join(HERE, "bubble.ps1")],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log,
            creationflags=0x08000000,  # CREATE_NO_WINDOW
            cwd=HERE, text=True, encoding="ascii", errors="replace", bufsize=1)
        threading.Thread(target=self._read, args=(self.proc,), daemon=True).start()
        self.mtime = self._script_mtime()
        self._send_now(f"theme|{'dark' if app.dark else 'light'}|{app.accent}")
        self._send_now(config_line())
        self._send_now(emoji_line())
        if layout_sent:
            self._send_now(layout_sent)  # where Fenn's notch is
        if marker_sent:
            self._send_now(marker_sent)  # a restarted bubble process gets the marker back

    @staticmethod
    def _script_mtime():
        try:
            return max(os.path.getmtime(os.path.join(HERE, f)) for f in ("bubble.ps1", "liveblur.cs", "liveglass.cs", "glass.hlsl"))
        except OSError:
            return 0

    def _read(self, proc):
        for line in proc.stdout:
            line = line.strip()
            if line:
                app._inbox.put({"type": "bubble", "line": line})

    def _send_now(self, line):
        try:
            self.proc.stdin.write(line + "\n")
            self.proc.stdin.flush()
            return True
        except (OSError, ValueError):
            return False

    def send(self, line):
        with self.lock:
            if self.proc is not None and self.proc.poll() is None and self._script_mtime() != self.mtime:
                self._send_now("quit")  # bubble.ps1 was edited: start the new one
                self.proc = None
            if self.proc is None or self.proc.poll() is not None:
                self._start()
            if not self._send_now(line):
                self._start()
                self._send_now(line)

    def stop(self):
        if self.proc and self.proc.poll() is None:
            try:
                self.proc.stdin.write("quit\n")
                self.proc.stdin.flush()
            except (OSError, ValueError):
                pass


bubble = Bubble()


def emoji_line():
    return f"emoji|{1 if settings['color_emoji'] else 0}|{b64(os.path.join(app.data_dir, 'emoji'))}"


def config_line():
    style = settings["style"] if settings["style"] in STYLES else "solid"
    return (f"config|{style}|{min(4, max(0, int(settings['size'])))}"
            f"|{min(3, max(0, int(settings.get('tint', 0))))}")


# ---------------------------------------------------------------------------
# Following Fenn's own notch settings (position, monitor, margin, shape,
# auto-hide), so the bubble and the unread marker sit on the real pill.

FENN_CONFIG = os.path.join(os.environ.get("APPDATA", ""), "Fenn", "config.toml")
fenn_config_mtime = None
layout_sent = None


def read_fenn_config():
    """Top-level keys of Fenn's config.toml (a tiny parser: Python 3.8 has no
    tomllib, and only plain `key = value` lines before the first table matter)."""
    out = {}
    try:
        with open(FENN_CONFIG, encoding="utf-8") as f:
            for line in f:
                line = line.strip()
                if line.startswith("["):
                    break
                if not line or line.startswith("#") or "=" not in line:
                    continue
                key, _, value = line.partition("=")
                value = value.split(" #")[0].strip()
                if value[:1] in "\"'":
                    value = value[1:-1]
                elif value in ("true", "false"):
                    value = value == "true"
                else:
                    try:
                        value = float(value)
                    except ValueError:
                        pass
                out[key.strip()] = value
    except OSError:
        pass
    return out


def layout_line():
    cfg = read_fenn_config()
    placement = str(cfg.get("placement", "center")).lower()
    monitor = str(cfg.get("monitor", "primary")).lower().replace("_", "").replace("-", "")
    monitor = "cursor" if "cursor" in monitor or "follow" in monitor else monitor
    try:
        margin = max(0.0, min(64.0, float(cfg.get("margin", 0))))
    except (TypeError, ValueError):
        margin = 0.0
    shape = "notch" if str(cfg.get("shape", "pill")).lower() == "notch" else "pill"
    hide = 1 if cfg.get("auto_hide") is True else 0
    return f"layout|{placement}|{monitor}|{margin:g}|{shape}|{hide}"


def place_line():
    """The same for the search bar, with the island's size and length (percent) for when it can't be seen."""
    cfg = read_fenn_config()

    def percent(key):
        try:
            return max(40.0, min(300.0, float(cfg.get(key, 100))))
        except (TypeError, ValueError):
            return 100.0
    return f"place|{'|'.join(layout_line().split('|')[1:])}|{percent('notch_size'):g}|{percent('notch_length'):g}"


def check_fenn_config(force=False):
    """Sends the layout when Fenn's settings change (or on start)."""
    global fenn_config_mtime, layout_sent
    try:
        mtime = os.path.getmtime(FENN_CONFIG)
    except OSError:
        mtime = None
    if not force and mtime == fenn_config_mtime:
        return
    fenn_config_mtime = mtime
    line = layout_line()
    if force or line != layout_sent:
        layout_sent = line
        bubble.send(line)
    window.send(place_line())


def b64(s):
    return base64.b64encode((s or "").encode("utf-8")).decode("ascii")


def fullscreen_app_running():
    """True while a game, video or presentation is full screen."""
    state = ctypes.c_int(0)
    try:
        ctypes.windll.shell32.SHQueryUserNotificationState(ctypes.byref(state))
    except OSError:
        return False
    return state.value in (2, 3, 4)  # busy, D3D full screen, presentation mode


# Virtual machines' windows (QEMU, so also reims-go's macOS, VMware, VirtualBox,
# Hyper-V): the system inside shows its own notifications.
VM_EXE = re.compile(r"^(qemu-system-[\w.-]+|vmware|vmware-vmx|virtualboxvm|vmconnect)\.exe$", re.I)


def vm_in_front():
    """True while a virtual machine's window is the one in front."""
    try:
        return any(VM_EXE.match(os.path.basename(p)) for p in wn.foreground_paths())
    except Exception:
        return False


def reply_input(note):
    return next((i for i in note["info"]["inputs"] if i["type"] == "text"), None)


def bubble_buttons(note):
    """What the bubble's Options menu offers besides Reply and muting."""
    # The app's own buttons (e.g. Mark as Read).
    own = [a for a in note["info"]["actions"] if a["content"] and not a["input"]]
    # No button of its own (WhatsApp keeps its actions in the right-click
    # menu, e.g. "Mute chat for 8 hours"): use those, never "turn off".
    menu = [a for a in note["info"].get("menu", [])
            if a["content"] and not MENU_SKIP.search(a["content"] + " " + a["arguments"])]
    return (own or menu)[:5]


# Menu items that would switch the app's notifications off or open settings
# (labels follow the app's language, e.g. WhatsApp's "Zastaviť upozornenia").
MENU_SKIP = re.compile(r"disable|turn\s*off|\bstop|settings|vypn|zastav|nastaven|ausschalten|beenden|einstellungen"
                       r"|d[eé]sactiv|desactiv|arr[eê]t|disattiv|wy[lł][aą]cz|zatrzym|vypnout", re.I)


def pop(note):
    global showing, badge_until
    showing = note
    badge_until = time.monotonic() + settings["seconds"] + BADGE_HOLD
    # Older unread messages of the same chat: the stack under the bubble (the newest four; the rest is in Fenn).
    older = [x for x in notes if x["unread"] and x is not note and conv_key(x) == conv_key(note)]
    info = note["info"]
    body = clip(info["body"] or info["attribution"], 220)
    inp = reply_input(note)
    hint = (inp["hint"] or "Reply") if inp else "Reply" if reply_way(note)[0] else ""
    labels = chr(0x1F).join(clip(a["content"], 40) for a in bubble_buttons(note))
    call = bool(note.get("ringing"))
    if call:
        hint, labels = "", ""
    stack = chr(0x1E).join(chr(0x1F).join([
        str(x["order"]), clip(x["info"]["body"] or x["info"]["attribution"], 160), ago(x["at"])]) for x in older[:4])
    bubble.send("|".join([
        "show", str(note["order"]), b64(note["app"]), b64(clip(info["title"], 90)), b64(body),
        b64(note["image"] or note["icon"] or ""), str(len(older)),
        str(settings["ring_seconds"] if call else settings["seconds"]), b64(ago(note["at"])),
        b64(hint), b64(labels) if labels else "",
        b64(note["icon"] if note["image"] and note["icon"] else ""),  # small app icon on the sender's photo
        "1" if is_muted(note["aumid"]) else "0",
        "1" if call else "0",  # a ringing call: Accept, Decline and Mute stay out
        "1" if note.get("silenced") else "0",  # it isn't ringing (app's calls muted, or no ringtone)
        b64(stack),
    ]))


# ---------------------------------------------------------------------------
# Fenn views: the tile and the page (history + settings)


def avatar(note, size):
    path = note["image"] or note["icon"]
    if path:
        return fenn.image(path=path, width=size, height=size, rounding=size / 2)
    return fenn.icon("bell", size=size * 0.6, color="accent")


def tile_view():
    unread = [n for n in notes if n["unread"]]
    if not notes:
        return fenn.row([
            fenn.icon("bell", size=22, color="dim"),
            fenn.column([
                fenn.text("Notifications", size="small", color="dim", bold=True),
                fenn.text("All caught up", wrap=False),
            ], gap=0),
        ], gap=10, align="center")
    n = unread[0] if unread else notes[0]
    head = n["app"] + (f"  ·  {len(unread)} new" if len(unread) > 1 else f"  ·  {ago(n['at'])}")
    return fenn.row([
        avatar(n, 32),
        fenn.column([
            fenn.text(head, size="small", color="dim", bold=True),
            fenn.text(clip(n["info"]["title"] or n["app"], 60), bold=True, wrap=False),
            fenn.text(clip(n["info"]["body"], 70), color="dim", wrap=False),
        ], gap=0),
    ], gap=10, align="center")


ROW_H = 46          # one conversation row, in points (photo is 40)
LINE_H = 24         # one older message under an expanded row
CHEVRON_W = 46      # right part of a row that expands it instead of opening
X_W = 22            # the far right of a message line: its x deletes that message
expanded = set()    # conversation keys whose older messages are shown
row_width = 400     # canvas width of the rows, for hit-testing the chevron
page_width = 536    # updated from Fenn's layout message


def fit(text, width, size):
    """Cuts text to roughly fit `width` points at font `size` (no measuring
    API in a plugin, so this uses an average glyph width)."""
    text = " ".join((text or "").split())
    chars = max(4, int(width / (size * 0.52)))
    return text if len(text) <= chars else text[: chars - 1].rstrip() + "\u2026"


def conversation_row(latest, group, last):
    """The header row, plus the older messages when it's expanded."""
    many = len(group) > 1
    open_ = many and conv_key(latest) in expanded
    rows = [header_row(latest, group, last or open_, many, open_)]
    if open_:
        older = group[1:11]
        lines = [older_line(n, last_one=(i == len(older) - 1 and not last)) for i, n in enumerate(older)]
        if len(group) > 11:
            lines.append(fenn.row([fenn.canvas(LINE_H, [], width=60),
                                   fenn.canvas(LINE_H, [fenn.label(2, 11, f"+{len(group) - 11} older", size=11.5, color="faint")],
                                               width=row_width)], gap=10))
        rows.append(fenn.column(lines, gap=0))
    return fenn.column(rows, gap=2) if len(rows) > 1 else rows[0]


def call_pills(n, w):
    """[(x0, x1, what, label, fill)] for a ringing call's buttons in its row."""
    items = [("accept", "Accept", "#2EBD59"), ("decline", "Decline", "#E5484D"),
             ("mute", "Muted" if n.get("silenced") else "Mute", "#8080803A")]
    out, x = [], w - 2
    for what, label, fill in reversed(items):
        width = len(label) * 11.5 * 0.56 + 22
        out.insert(0, (x - width, x, what, label, fill))
        x -= width + 6
    return out


def older_line(n, last_one):
    """One older message, indented under the name; clicking opens the chat."""
    text = n["info"]["body"] or n["info"]["title"] or n["app"]
    when = list_time(n["at"])
    w = row_width
    shapes = [
        fenn.label(2, 11, fit(text, w - X_W - len(when) * 6.5 - 16, 12.5), size=12.5,
                   color="text" if n["unread"] else "dim"),
        fenn.label(w - X_W - 2, 11, when, size=11, color="faint", anchor="end"),
        fenn.glyph(w - 9, 12, "x", size=10, color="faint"),
    ]
    if last_one:
        shapes.append(fenn.line([[2, LINE_H - 0.5], [w, LINE_H - 0.5]], color="faint", width=0.5))
    # 60 + the row gap lines the text up with the name above (dot, photo, gaps).
    return fenn.row([fenn.canvas(LINE_H, [], width=60),
                     fenn.canvas(LINE_H, shapes, width=w, id=f"n:{n['order']}",
                                 tooltip="Open in " + n["app"] + "  \u00b7  x deletes this message")], gap=10)


def header_row(latest, group, last, many, open_):
    """One messages-list row: unread dot, round photo, then a canvas with the
    name, latest message and time. A canvas has a fixed height (a list would
    stretch and push the photo out of line) and its clicks open the chat."""
    unread = sum(1 for n in group if n["unread"])
    name = latest["info"]["title"] or latest["app"]
    message = latest["info"]["body"] or latest["info"]["attribution"]
    if unread > 1:
        message = f"{unread} new  \u00b7  {message}"
    when = list_time(latest["at"])
    # With a sender photo the app isn't visible any more, so name it by the time.
    trailing = f"{latest['app']}  \u00b7  {when}" if latest["image"] else when

    global row_width
    w = max(160, page_width - 9 - 40 - 2 * 10 - 14)  # dot, photo, gaps, scrollbar
    row_width = w
    time_w = len(trailing) * 11.5 * 0.55 + 12
    msg_w = w - 8 - X_W - (CHEVRON_W if many else 0)
    pills = call_pills(latest, w) if latest.get("ringing") else []
    if pills:
        msg_w = pills[0][0] - 10
    shapes = [
        # Rows are top-aligned (a centred row in Fenn takes all the height it
        # can get), so the text is placed to sit level with the 40 pt photo.
        fenn.label(2, 11, fit(name, w - time_w - 6, 14.5), size=14.5, bold=True, color="text"),
        fenn.label(w - 2, 11, trailing, size=11.5, color="accent" if unread else "faint", anchor="end"),
        fenn.label(2, 30, fit(message, msg_w, 12.5), size=12.5, color="dim"),
    ]
    for x0, x1, what, label, fill in pills:  # a ringing call's Accept, Decline and Mute
        shapes.append(fenn.rect(x0, 19, x1 - x0, 22, fill=fill, radius=11))
        shapes.append(fenn.label((x0 + x1) / 2, 30, label, size=11.5, bold=True,
                                 color="#FFFFFF" if what != "mute" else "text", anchor="center"))
    if many and not pills:
        # How many, and a chevron that opens the older ones (clicks here don't open the chat).
        shapes.append(fenn.label(w - X_W - 22, 30, str(len(group)), size=11.5, color="faint", anchor="end"))
        shapes.append(fenn.glyph(w - X_W - 10, 30, "caret-up" if open_ else "caret-down", size=13, color="dim"))
    if not pills:
        shapes.append(fenn.glyph(w - 9, 31, "x", size=11, color="faint"))  # deletes this message
    if not last:
        shapes.append(fenn.line([[2, ROW_H - 0.5], [w, ROW_H - 0.5]], color="faint", width=0.5))
    # A fixed 10x10 canvas, empty when read: a spacer here grows tall in Fenn's
    # rows and pushes the whole row down.
    dot = fenn.canvas(40, [fenn.circle(5, 20, 4.5, fill="accent")] if unread else [], width=10)
    return fenn.row([
        dot,
        avatar(latest, 40),
        fenn.canvas(ROW_H, shapes, width=w, id=f"n:{latest['order']}",
                    tooltip=("Open in " + latest["app"]) + ("  \u00b7  arrow shows older messages" if many else "")
                            + ("" if pills else "  \u00b7  x deletes this message")),
    ], gap=10)


TAB_NAMES = ["Bubble", "Search", "Options", "Sounds", "Calls", "Apps"]
settings_tab = 0  # which settings tab the page shows


def bubble_settings():
    """How the bubble pops out, looks and leaves a marker in the pill."""
    parts = [
        fenn.toggle("popup", settings["popup"], label="Pop out of the island when one arrives"),
        fenn.row([
            fenn.text("Collapse after", color="dim"),
            fenn.chips("seconds", [f"{d}s" for d in DURATIONS],
                       DURATIONS.index(settings["seconds"]) if settings["seconds"] in DURATIONS else 1),
        ], gap=8),
        fenn.row([
            fenn.text("Look", color="dim"),
            fenn.chips("style", STYLE_NAMES, STYLES.index(settings["style"]) if settings["style"] in STYLES else 0),
        ], gap=8),
    ]
    if settings["style"] == "tinted":
        parts.append(fenn.row([
            fenn.text("Tint", color="dim"),
            fenn.chips("tint", TINT_NAMES, min(3, max(0, int(settings.get("tint", 0))))),
        ], gap=8))
    parts += [
        fenn.row([
            fenn.text("Size", color="dim"),
            fenn.chips("size", SIZE_NAMES, min(4, max(0, int(settings["size"])))),
        ], gap=8),
        fenn.row([
            fenn.text("Unread marker", color="dim"),
            fenn.chips("marker", MARKER_NAMES, min(2, max(0, int(settings.get("marker", 1))))),
        ], gap=8),
        fenn.row([
            fenn.text("Show it", color="dim"),
            fenn.chips("pill_badge", BADGE_NAMES, min(2, max(0, int(settings.get("pill_badge", 1))))),
        ], gap=8),
    ]
    return parts


def option_settings():
    return [
        fenn.toggle("photos", settings["photos"], label="Sender photos (Beeper: from its local contact list)"),
        fenn.toggle("color_emoji", settings["color_emoji"],
                    label="Color emoji in the bubble (Twemoji pictures, downloaded once each)"),
        fenn.toggle("fullscreen", settings["fullscreen"], label="Also pop out over full-screen apps and games"),
        fenn.toggle("vm_quiet", settings.get("vm_quiet", True),
                    label="Stay quiet while a virtual machine is in front (QEMU, reims-go, VMware, …)"),
        fenn.text("The system inside shows its own notifications. They still go into the history, already "
                  "read. Once you switch back to Windows, new ones pop out again.",
                  size="small", color="faint", wrap=True),
        fenn.toggle("nc_click", settings["nc_click"],
                    label="Open the exact chat through Windows’ notification center"),
        fenn.text("For apps whose notifications don’t say which chat they’re from (Discord, …): a click "
                  "opens Windows’ notification center for a moment and clicks the notification there, like you "
                  "would. Works while Windows still has the notification.",
                  size="small", color="faint", wrap=True),
        fenn.toggle("quick_switch", settings["quick_switch"],
                    label="Open Discord chats through Discord\u2019s quick switcher"),
        fenn.text("For Discord messages Windows no longer has (DMs after a few seconds, server messages "
                  "once clicked): a click opens Discord, presses Ctrl+K, types the sender\u2019s name or the "
                  "#channel and opens it. It presses Enter only when the switcher holds exactly that text and "
                  "the highlighted result is that chat (for a channel: that exact channel name); otherwise it "
                  "stops. "
                  "Off: the Direct Messages list for DMs, Discord for server messages.",
                  size="small", color="faint", wrap=True),
        fenn.toggle("hide_banners", settings["hide_banners"],
                    label="Hide Windows banners (show them only here)"),
        fenn.text("Turns off \u201cShow notification banners\u201d for each app in Windows; they still go to "
                  "the notification center. Switching this off puts the banners back. If an app keeps "
                  "showing banners, sign out and in once, or turn on Do not disturb.",
                  size="small", color="faint", wrap=True),
        fenn.row([
            fenn.button("report_bug", label="Report a bug", icon="bug",
                        tooltip="Opens a new GitHub issue with the plugin and Windows version filled in"),
            fenn.button("open_readme", label="Help", icon="question",
                        tooltip="The plugin\u2019s guide on GitHub: features, app notes, limits"),
            fenn.button("show_welcome", label="Welcome tour", icon="sparkle",
                        tooltip="The window from the first start: what the plugin does, and the main choices"),
        ], gap=8),
    ]


def sound_settings():
    """The sound, its volume, Windows' own sounds, and every app's switch,
    sound and volume (apps stay listed after the history is cleared)."""
    parts = [
        fenn.toggle("sound_on", settings["sound_on"], label="Play a sound with each notification"),
        fenn.row([
            fenn.text("Sound", color="dim"),
            fenn.button("sound_next", label=sound_name(settings["sound"]), icon="music-note",
                        tooltip="Click for the next sound"),
            fenn.button("sound_test", icon="play", tooltip="Play it"),
        ], gap=8),
        fenn.row([
            fenn.text("Volume", color="dim"),
            fenn.slider("volume", settings["volume"], min=0, max=100, step=5),
        ], gap=8),
        fenn.text("Drop an MP3 or WAV file on this page to add your own sound.",
                  size="small", color="faint", wrap=True),
        fenn.toggle("mute_windows_sounds", settings["mute_windows_sounds"],
                    label="Mute Windows\u2019 own notification sounds"),
        fenn.text("Sets the Notification sounds in Control Panel \u203a Sound to (None); alarms and calls "
                  "keep ringing. Switching this off puts the old sounds back.",
                  size="small", color="faint", wrap=True),
    ]
    apps = dict(settings["known_apps"])
    for n in notes:
        apps.setdefault(n["aumid"], n["app"])
    for aumid in list(settings["mute_until"]) + list(settings["app_sounds"]) + list(settings["app_volumes"]):
        apps.setdefault(aumid, wn.app_name(aumid, feed))
    if apps:
        parts.append(fenn.text("Apps", size="small", color="dim", bold=True))
        for aumid, name in sorted(apps.items(), key=lambda kv: kv[1].lower()):
            muted = is_muted(aumid)
            parts.append(fenn.row([
                fenn.button(f"bell:{aumid}", icon="bell-slash" if muted else "bell",
                            tooltip=(mute_text(aumid) + " \u00b7 click to change") if muted else "Mute this app"),
                fenn.text(clip(name, 22), color="faint" if muted else "text"),
                fenn.button(f"snd:{aumid}", label=sound_name(settings["app_sounds"].get(aumid, "default")),
                            icon="speaker-high", tooltip="Sound for this app: click for the next one"),
                fenn.slider(f"vol:{aumid}", app_volume(aumid), min=0, max=100, step=5, width=90,
                            tooltip="Volume for this app"),
            ], gap=10))
            if mute_menu_for == aumid:
                options = [(k, label) for k, label in MUTE_OPTIONS if k != "off" or muted]
                parts.append(fenn.row(
                    ([fenn.text(mute_text(aumid), size="small", color="dim")] if muted else [])
                    + [fenn.button(f"mute:{k}:{aumid}", label=label, primary=(k == "off")) for k, label in options],
                    gap=6))
    else:
        parts.append(fenn.text("Apps show up here after their first notification.",
                               size="small", color="faint", wrap=True))
    return parts


def all_apps():
    apps = dict(settings["known_apps"])
    for n in notes:
        apps.setdefault(n["aumid"], n["app"])
    for aumid in list(settings["mute_until"]) + list(settings["app_sounds"]) + list(settings["app_volumes"]) \
            + list(settings["app_rings"]) + list(settings["app_ring_volumes"]) + list(settings["calls_muted"]):
        apps.setdefault(aumid, wn.app_name(aumid, feed))
    return apps


def call_settings():
    """Ringing for calls: the ringtone (an app's own, Windows' or your own
    file), its volume, how long it rings, and each app's ringtone and volume."""
    parts = [
        fenn.toggle("ring_on", settings["ring_on"], label="Ring for incoming calls"),
        fenn.row([
            fenn.text("Ringtone", color="dim"),
            fenn.button("ring_next", label=ring_name(settings["ringtone"]), icon="phone-call",
                        tooltip="Click for the next ringtone"),
            fenn.button("ring_test", icon="stop" if preview_until else "play",
                        tooltip="Stop" if preview_until else "Play it"),
        ], gap=8),
        fenn.row([
            fenn.text("Volume", color="dim"),
            fenn.slider("ring_volume", settings["ring_volume"], min=0, max=100, step=5),
        ], gap=8),
        fenn.row([
            fenn.text("Ring for", color="dim"),
            fenn.chips("ring_seconds", ["20 s", "30 s", "45 s", "1 min"],
                       RING_SECONDS.index(settings["ring_seconds"]) if settings["ring_seconds"] in RING_SECONDS else 2),
        ], gap=8),
        fenn.text("App\u2019s own: the ringtone the app uses (WhatsApp has its own; Phone Link uses Windows\u2019 call "
                  "sound), or Windows\u2019 call sound for apps that have none. Drop an MP3, WAV or M4A file on this "
                  "page to add your own ringtone. Calls show Accept, Decline and Mute in the bubble and the list.",
                  size="small", color="faint", wrap=True),
    ]
    apps = all_apps()
    if apps:
        parts.append(fenn.text("Apps", size="small", color="dim", bold=True))
        for aumid, name in sorted(apps.items(), key=lambda kv: kv[1].lower()):
            key = settings["app_rings"].get(aumid, "default")
            tip = "Ringtone for this app: click for the next one"
            if app_ring_key(aumid) == "app":
                path, where = wn.app_ringtone(aumid, None, cache)
                tip += f"\nApp\u2019s own here: {os.path.basename(path or '') or 'none'} ({where})"
            muted = aumid in settings["calls_muted"]
            parts.append(fenn.row([
                fenn.button(f"callmute:{aumid}", icon="phone-slash" if muted else "phone",
                            tooltip="This app\u2019s calls are off (no bubble, no ringtone; they still go in the list) "
                                    "\u00b7 click to turn them on" if muted
                            else "Turn this app\u2019s calls off: no bubble and no ringtone. To keep the bubble "
                                 "but ring quieter or not at all, use the volume slider instead."),
                fenn.text(clip(name, 22), color="faint" if muted else "text"),
                fenn.button(f"ringapp:{aumid}", label="Calls off" if muted else ring_name(key), icon="phone", tooltip=tip),
                fenn.slider(f"ringvol:{aumid}", ring_volume(aumid), min=0, max=100, step=5, width=90,
                            tooltip="Ringtone volume for this app"),
                fenn.button(f"ringtest:{aumid}", icon="play", tooltip="Play this app\u2019s ringtone"),
            ], gap=10))
    return parts


REPO = "https://github.com/lucaslapos8-cloud/fenn-notifications"
CLICK_KINDS = {
    # kind: (icon, color, what a click does, needs a helper)
    "link": ("check-circle", "green", "Opens the exact chat, every time (through the app’s chat link)", False),
    "data": ("check-circle", "green", "Opens the exact chat, every time (the notification says which)", False),
    "once": ("warning-circle", "yellow", "Exact chat on the first click; after that a notification of the same "
                                         "chat the app still remembers, or just the app", True),
    "app": ("info", "orange", "Opens the app (its notifications don’t say which chat they’re from)", True),
}


def click_kind(aumid, info):
    """How a click on this app's notifications opens the chat:
    link = a helper in deeplinks.py knows the chat's link, data = the
    notification carries the chat (most apps), once = the app forgets a
    notification after one click (Electron), app = no chat in it at all."""
    if aumid.lower() in deeplinks.HELPERS:
        return "link"
    probe = {"info": info}
    if not info["launch"] and any("tag=" in a["arguments"] for a in info["actions"]):
        return "once"
    if info["launch"] or wn.click_arguments(probe):
        return "data"
    return "app"


def plugin_version():
    try:
        with open(os.path.join(HERE, "plugin.toml"), encoding="utf-8") as f:
            m = re.search(r'^version\s*=\s*"([^"]+)"', f.read(), re.M)
        return m.group(1) if m else "?"
    except OSError:
        return "?"


def support_url(aumid, name, kind):
    """A new GitHub issue with the app filled in (no message, sender or
    other personal data: only the app's name and id)."""
    title = f"Support request: open the right chat in {name}"
    body = "\n".join([
        f"**App:** {name}",
        f"**App id (AppUserModelID):** `{aumid}`",
        f"**How clicks work now:** {CLICK_KINDS.get(kind, ('', '', 'not known yet'))[2]}",
        f"**Plugin version:** {plugin_version()}",
        "",
        "**Can you help?** (fill in what you know)",
        "- Does the app have a “Copy link” option for a chat or conversation? "
        "What does such a link look like? (replace names and numbers with xxx)",
        "- Anything else about how the app opens chats:",
    ])
    return f"{REPO}/issues/new?title={urllib.parse.quote(title)}&body={urllib.parse.quote(body)}"


# Chat apps whose notifications may have no reply box (matched in the app's
# id or name). Others count as chat apps once a notification has one.
KNOWN_CHAT = re.compile(r"whatsapp|telegram|discord|signal|slack|teams|messenger|beeper|viber|\belement\b"
                        r"|yourphone|phone link|skype|instagram", re.I)


def learn_app(aumid, info):
    """Remembers how the app's clicks work and whether it's a chat app (its
    notification has a reply box). True when something changed."""
    changed = False
    kind = click_kind(aumid, info)
    if settings["click_kinds"].get(aumid) != kind:
        settings["click_kinds"][aumid] = kind
        changed = True
    if aumid not in settings["chat_apps"] and any(i["type"] == "text" for i in info["inputs"]):
        settings["chat_apps"].append(aumid)
        changed = True
    return changed


def is_chat_app(aumid, name):
    return aumid in settings["chat_apps"] or bool(KNOWN_CHAT.search(f"{aumid} {name}"))


def bug_url():
    """A new GitHub issue with the versions filled in (nothing personal)."""
    import platform
    body = "\n".join([
        f"**Plugin version:** {plugin_version()}",
        f"**Windows:** {platform.platform()}",
        "",
        "**What happened?**",
        "",
        "**What did you expect?**",
        "",
        "**Which app's notifications?** (e.g. WhatsApp, Discord)",
        "",
        "**Steps to make it happen again:**",
        "1. ",
        "",
        "<!-- Fenn's log is %APPDATA%\\Fenn\\fenn.log. Lines with [plugin:notifications] can help, "
        "but check them for names or message text before you paste them. -->",
    ])
    return f"{REPO}/issues/new?title={urllib.parse.quote('Bug: ')}&body={urllib.parse.quote(body)}"


def app_settings():
    """The chat apps that have sent notifications (or, switched on, every
    app), and how a click on them opens the chat, with a link to ask for a
    helper where it can't be exact."""
    parts = [fenn.text("How clicking a message opens the chat it came from, for each chat app. Apps marked "
                       "yellow or orange can get exact chats through a helper: Request support opens a "
                       "GitHub issue with the app’s name filled in (nothing else is sent).",
                       size="small", color="faint", wrap=True)]
    every = all_apps()
    if settings["apps_show_all"]:
        apps = every
    else:  # chat apps that have sent at least one notification
        apps = {a: n for a, n in every.items() if a in settings["click_kinds"] and is_chat_app(a, n)}
    if not apps:
        parts.append(fenn.text("Chat apps show up here after their first message.", size="small", color="faint",
                               wrap=True))
    for aumid, name in sorted(apps.items(), key=lambda kv: kv[1].lower()):
        kind = "link" if aumid.lower() in deeplinks.HELPERS else settings["click_kinds"].get(aumid)
        icon, color, what, ask = CLICK_KINDS.get(kind, ("question", "faint", "Not known yet: shows after its next "
                                                                          "notification", False))
        if kind == "app" and settings["nc_click"]:
            icon, color = "warning-circle", "yellow"
            what = ("Exact chat through Windows’ notification center while Windows still has the "
                    "notification; after that, " + ("the list the chat is in (e.g. Direct Messages)"
                                                    if aumid.lower() in deeplinks.FALLBACKS else "just the app"))
        if ask and not is_chat_app(aumid, name):
            # A launcher, an editor...: no chat to open, so nothing to ask a helper for.
            icon, color, ask = "info", "faint", False
            what = "Not a chat app: opens the app, or what the notification is about if the app supports it"
        head = [fenn.icon(icon, color=color), fenn.text(clip(name, 28), bold=True), fenn.spacer()]
        if ask:
            head.append(fenn.button(f"support:{aumid}", label="Request support", icon="github-logo",
                                    tooltip="Opens a GitHub issue asking for a helper for this app"))
        parts.append(fenn.row(head, gap=8))
        parts.append(fenn.text(what, size="small", color="dim", wrap=True))
    parts.append(fenn.toggle("apps_show_all", settings["apps_show_all"], label="Show all apps, not just chat apps"))
    return parts


def preview_ring(key, aumid=None, volume=None):
    global preview_until
    path = ring_path(key, aumid or "", None) if key not in ("none", "default") else None
    if path:
        bubble.send(f"ring|{b64(path)}|{settings['ring_volume'] if volume is None else volume}|0")
        preview_until = time.monotonic() + 7
    else:
        bubble.send("ringstop")
        preview_until = 0.0


def page_view():
    parts = []
    if notes:
        convs = conversations()[:30]
        for i, (latest, group) in enumerate(convs):
            parts.append(conversation_row(latest, group, i == len(convs) - 1))
    else:
        parts.append(fenn.column([
            fenn.icon("bell", size=28, color="faint"),
            fenn.text("No notifications", bold=True),
            fenn.text("You're all caught up.", color="faint"),
        ], gap=4, align="center"))

    parts.append(fenn.divider())
    parts.append(fenn.chips("tab", TAB_NAMES, settings_tab))
    if settings_tab == 0:
        parts += bubble_settings()
    elif settings_tab == 1:
        parts += search_settings()
    elif settings_tab == 2:
        parts += option_settings()
    elif settings_tab == 3:
        parts += sound_settings()
    elif settings_tab == 4:
        parts += call_settings()
    else:
        parts += app_settings()
    return fenn.column(parts, gap=8, scroll=True)


def draw():
    app.tile(tile_view())
    app.page(page_view(), actions=[{"id": "clear", "icon": "broom", "tooltip": "Clear all"}])
    global badge_shown, marker_sent
    unread = sum(1 for n in notes if n["unread"])
    mode = settings.get("pill_badge", 1)
    show = bool(unread) and (mode == 2 or (mode == 1 and time.monotonic() < badge_until))
    style = MARKERS[min(2, max(0, int(settings.get("marker", 1))))]
    if show and style == "fenn":
        app.badge_ring(1.0, str(unread) if unread < 100 else "99+")
    else:
        app.clear_badge()
    line = f"marker|{style if show and style != 'fenn' else 'none'}|{unread}"
    if line != marker_sent:
        marker_sent = line
        bubble.send(line)
    badge_shown = show


# ---------------------------------------------------------------------------
# Incoming


CALL_ICON = os.path.join(os.path.dirname(os.path.abspath(__file__)), "call.png")  # green phone for calls


def ingest(raw):
    aumid = raw["aumid"]
    info = wn.parse_toast(raw["payload"])
    if not (info["title"] or info["body"]):
        return None
    at = wn.filetime_to_unix(raw["arrival"]) if raw["arrival"] else time.time()
    if at > time.time() + 60 or at < time.time() - 86400:
        at = time.time()
    if settings["hide_banners"]:
        hide_banner_for(aumid)
    if aumid not in settings["known_apps"]:  # keep its settings row even after the history is cleared
        settings["known_apps"][aumid] = wn.app_name(aumid, feed)
        save_settings()
    learn_app(aumid, info) and save_settings()
    call = wn.is_call(info, raw["tag"], raw.get("group", ""))
    if call:
        # Any app's call: a green phone as the picture, the app's icon as its badge.
        info["title"] = info["title"] or "Incoming call"
        if not info["body"] or info["body"] == info["title"]:
            info["body"] = "Incoming call"
        image = CALL_ICON
    else:
        image = wn.sender_photo(aumid, info, cache) if settings["photos"] else wn.local_image(info["image"], cache)
        remember_chat(aumid, info, at, image)
    return {
        "order": raw["order"], "id": raw["id"], "aumid": aumid, "tag": raw["tag"],
        "app": wn.app_name(aumid, feed),
        "icon": wn.app_icon(aumid, cache, feed),
        "image": image, "call": call,
        "info": info, "at": at, "unread": True,
    }


def poll():
    global last_check, badge_until, photo_check
    if badge_shown and settings.get("pill_badge", 1) == 1 and time.monotonic() >= badge_until:
        draw()  # the 10 s are up: the pill goes back to Fenn's own view
    fresh = []
    for raw in feed.poll():
        note = ingest(raw)
        if note and (is_muted(note["aumid"]) or (note.get("call") and note["aumid"] in settings["calls_muted"])):
            note["unread"] = False  # no bubble, no sound, no marker
            note["quiet"] = True
        if note:
            fresh.append(note)
    if fresh and settings.get("vm_quiet", True) and vm_in_front():
        for n in fresh:   # seen inside the VM already: history only, read, no bubble, sound or ring
            n["unread"] = False
            n["quiet"] = True
    if fresh:
        for n in fresh:
            notes.insert(0, n)
        del notes[60:]
        badge_until = time.monotonic() + BADGE_HOLD
        quiet = not settings["fullscreen"] and fullscreen_app_running()
        calls = [n for n in fresh if n.get("call") and not n.get("quiet")]
        if calls and not quiet:
            start_ring(calls[-1])  # rings instead of the message sound
        elif not quiet:
            loud = next((n for n in reversed(fresh) if not n.get("quiet") and sound_for(n)), None)
            if loud:
                play(sound_for(loud), app_volume(loud["aumid"]))
        shown = [n for n in fresh if not n.get("quiet")]
        if shown and settings["popup"] and (settings["fullscreen"] or not fullscreen_app_running()):
            pop(shown[-1])  # also pushes the badge timer past the bubble's own time
        draw()

    # Photos that weren't there yet (Beeper downloads a new contact's avatar
    # once it shows the chat): look again now and then and fill them in.
    now = time.monotonic()
    if settings["photos"] and now - photo_check > 30:
        photo_check = now
        found = False
        for n in notes[:40]:
            if not n["image"]:
                n["image"] = wn.sender_photo(n["aumid"], n["info"], cache)
                found = found or bool(n["image"])
        if found:
            draw()

    player.cleanup()
    if expire_mutes():
        draw()

    # A call rings for a while, then its buttons go (it's still in the list).
    global preview_until
    for n in notes[:10]:
        if n.get("ringing") and now - n.get("ring_at", now) > settings["ring_seconds"]:
            end_ring(n)
            draw()
    if preview_until and now > preview_until:
        preview_until = 0.0
        if not any(n.get("ringing") and not n.get("silenced") for n in notes[:10]):
            bubble.send("ringstop")
        draw()

    # Toasts dismissed in Windows (or retracted by the app) leave here too.
    if now - last_check > 3:
        last_check = now
        gone = [n for n in notes if (n["unread"] or n.get("ringing")) and not feed.still_present(n["id"])]
        if gone:
            for n in gone:
                n["unread"] = False
                if n.get("ringing"):
                    end_ring(n)  # answered or ended elsewhere
            if showing in gone and not (showing["aumid"] == OWN_APPS["Discord"] and time.time() - showing["at"] < 60):
                bubble.send("hide")     # (Discord takes its own away after 2.5 s: that isn't you having read it)
            draw()


def find(order):
    try:
        order = int(order)
    except ValueError:
        return None
    return next((x for x in notes if x["order"] == order), None)


def run_action(n, action, inputs=None):
    n["unread"] = False
    wn.activate(n["aumid"], action["arguments"], action["activation"], inputs or {}, log=app.log)
    draw()


def one_shot(n):
    """Apps built on Electron (Beeper and many more) answer a click only
    while they still remember the notification: until its first click, and
    while Windows still has it. Their clicks carry just the notification's
    tag, with no launch string of their own."""
    return not n["info"]["launch"] and "tag=" in wn.click_arguments(n)


def open_note(n):
    """Opens the chat a notification came from, however old it is and
    however often it was clicked:
    1. A direct link to the chat when the app has one (deeplinks.py).
    2. Apps whose notifications don't say which chat (Discord, ...), or
       that have forgotten an already-clicked one: the notification is
       clicked in Windows' notification center, like a user would, while
       Windows still has it (option "nc_click").
    3. Otherwise the notification's own click, which most apps understand
       every time (it says which chat it is).
    4. For apps that forget a notification after one click: a notification
       of the same chat they still remember, or else just the app."""
    n["unread"] = False
    exact = n["aumid"].lower() in deeplinks.HELPERS
    if not exact and settings["nc_click"] and needs_center(n) and feed.still_present(n["id"]):
        app.log(f"{n['app']}: clicking it in the notification center")
        nc_pending[str(n["order"])] = n
        info = n["info"]
        bubble.send("|".join(["ncclick", str(n["order"]), b64(n["app"]), b64(info["title"]), b64(info["body"])]))
    else:
        open_link_or_direct(n)
    n["clicked"] = True
    draw()


qs_pending = {}  # notification order -> note waiting for the quick switcher's answer


def open_link_or_direct(n, switch=True):
    """The app's quick switcher (option), the app's chat link (exact, or for
    some apps the list the chat is in), else the notification's own click."""
    target = deeplinks.switch_target(n) if switch and settings["quick_switch"] else None
    if target:
        name, within = target
        def go():
            folder = wn.app_folder(n["aumid"])
            hwnd = wn.main_window(folder) if folder else None
            if not hwnd:  # not running: its link starts it
                open_link_or_direct(n, switch=False)
                return
            wn.raise_window(hwnd)
            app.log(f"{n['app']}: opening the chat through its quick switcher")
            qs_pending[str(n["order"])] = n
            bubble.send("|".join(["qswitch", str(n["order"]), str(hwnd), b64(name), b64(within)]))
        threading.Thread(target=go, daemon=True).start()
        return
    link = deeplinks.chat_link(n)
    if link:
        app.log(f"{n['app']}: opening it through the app’s link")
        wn.activate(n["aumid"], link, "protocol", log=app.log, check=True)
    else:
        open_direct(n)


nc_pending = {}  # notification order -> note waiting for the notification center's answer


def needs_center(n):
    """The plugin's own click can't reach the exact chat: the notification
    carries nothing to say which (Discord), or the app forgets one once
    clicked and this one was."""
    kind = click_kind(n["aumid"], n["info"])
    return kind == "app" or (kind == "once" and bool(n.get("clicked")))


def open_direct(n):
    target = n
    if one_shot(n) and (n.get("clicked") or not feed.still_present(n["id"])):
        key = conv_key(n)
        target = next((x for x in notes if conv_key(x) == key and not x.get("clicked")
                       and feed.still_present(x["id"])), None)
    if target is not None:
        target["clicked"] = True
        wn.activate(target["aumid"], wn.click_arguments(target), target["info"]["activation"], log=app.log,
                    check=True)
    else:
        wn.activate(n["aumid"], "", "foreground", log=app.log, launch_only=True)


@app.on_message("bubble")
def on_bubble(msg):
    global showing, badge_until
    kind, _, arg = msg["line"].partition("|")
    if kind == "click":
        n = find(arg)
        if n:
            open_note(n)
    elif kind == "debug":
        app.log(arg)
    elif kind == "history":
        app.open_page()
    elif kind == "qswitch":
        oid, _, result = arg.partition("|")
        n = qs_pending.pop(oid, None)
        if n is not None and result == "ok":
            app.log(f"{n['app']}: opened the chat through its quick switcher")
        elif n is not None:
            app.log(f"{n['app']}: quick switcher stopped ({result.partition('|')[2] or 'no reason'}), "
                    "using its link instead")
            open_link_or_direct(n, switch=False)
    elif kind == "ncclick":
        oid, _, result = arg.partition("|")
        n = nc_pending.pop(oid, None)
        if n is not None and result == "ok":
            app.log(f"{n['app']}: clicked it in the notification center")
        elif n is not None:
            app.log(f"{n['app']}: not clicked in the notification center ({result.partition('|')[2] or 'no reason'}), "
                    "opening it directly")
            open_link_or_direct(n)
    elif kind == "dismiss":
        n = find(arg)
        if n:
            n["unread"] = False
            draw()
    elif kind == "delete":  # the x on an older message of the stack
        n = find(arg)
        if n:
            delete_note(n)
    elif kind == "action":
        oid, _, idx = arg.partition("|")
        n = find(oid)
        if n:
            buttons = bubble_buttons(n)
            if idx.isdigit() and int(idx) < len(buttons):
                run_action(n, buttons[int(idx)])
    elif kind == "reply":
        oid, text, before = (arg.split("|") + ["", ""])[:3]
        n = find(oid)
        if n:
            bubble_reply(n, base64.b64decode(text).decode("utf-8", "replace"), before)
        else:
            bubble.send(f"replied|{oid}|no|" + b64("This message is gone from the list"))
    elif kind == "call":
        oid, _, what = arg.partition("|")
        n = find(oid)
        if n and what in ("accept", "decline", "mute"):
            call_action(n, what)
    elif kind == "mute":
        oid, _, mode = arg.partition("|")
        n = find(oid)
        if n and mode in ("off", "15", "60", "forever"):
            set_mute(n["aumid"], mode)
            draw()
    elif kind == "hidden":
        badge_until = time.monotonic() + BADGE_HOLD  # count from when the bubble went back into the pill
        showing = None


# ---------------------------------------------------------------------------
# Page controls


def delete_note(n):
    """Takes one message out of the history (Windows' feed only hands over new
    toasts, so it doesn't come back)."""
    if n.get("ringing"):
        end_ring(n)
    if showing is n:
        bubble.send("hide")
    notes.remove(n)
    draw()


# ---------------------------------------------------------------------------
# The quick search (quick.cs): a shortcut drops a bar out of the island. It
# finds every chat (chats.py), opens it, and sends through Beeper (beeperapi.py).

book = chats.Chats(app.data_dir)
beeper = beeperapi.Beeper(app.data_dir)
# The networks you can log in to right here. Optional; what they say arrives in on_login.
logins = {c.net: c(app.data_dir, lambda m, net=c.net: app._inbox.put({"type": "login", "net": net, "m": m})) for c in (telegram.Telegram, whatsapp.WhatsApp, webchat.Discord, webchat.Instagram, webchat.Messenger, webchat.Slack)}
BEEPER_AUMID = "com.automattic.beeper.desktop"
quick_state = ""        # "", "taken" or what went wrong
connect_state = ""
faces = {}              # a chat's picture: its address -> a small copy, or None
last_query = None


def remember_chat(aumid, info, at, image):
    """Chats of apps outside Beeper are only known from their notifications."""
    if aumid.lower() in wn.BEEPER_AUMIDS or not info["title"] or not is_chat_app(aumid, wn.app_name(aumid, feed)):
        return
    book.remember(aumid, wn.app_name(aumid, feed), deeplinks.BIDI.sub("", info["title"]), wn.click_arguments({"info": info}),
                  info["activation"], at, image)


def welcome_due():
    return settings["welcomed"] != WELCOME


def quick_first():
    mods, key = quick.KEYS.get(settings["quick_key"], (0, 0)) if settings["quick_on"] and not search_there else (0, 0)
    return [f"look|{settings['style']}", place_line(), f"hotkey|{mods}|{key}", f"can|{1 if beeper.connected else 0}"]


def quick_update():
    """Starts, changes or stops the bar, as the settings say."""
    if settings["quick_on"] or welcome_due() or search_there:      # (it also sends for the other bar)
        window.start(quick_first)
    else:
        window.stop()


def way_to_write(c, skip=()):
    """How a message gets to a chat, the best way there is:
    login: straight to the network, once you logged in to it here. beeper: through Beeper. whatsapp, telegram, instagram, discord: through the app itself, unseen (Courier in quick.cs).
    reply: like a reply typed into its notification. fill: its app opens with the text. copy: its app
    opens and the text is copied. ask: once Beeper is allowed. "": not at all."""
    if c.readonly:
        return ""
    can = {"login": c.peer and c.net in logins and logins[c.net].on, "beeper": c.kind == "beeper" and beeper.connected}
    for way in {"beeper": ("beeper", "login"), "login": ("login", "beeper")}.get(settings["send_way"], ()):
        if can[way] and way not in skip:
            return way
    own = c.net if c.net in ("WhatsApp", "Telegram", "Discord", "Instagram") and own_app(c.net) else None
    if own == "WhatsApp" and c.phone and not c.group:
        return "whatsapp"
    if own == "Telegram" and c.listed:
        return "telegram"
    if own == "Instagram" and c.channel:
        return "instagram"
    if own == "Discord" and c.channel and settings["quick_discord_send"]:
        return "discord"
    if reply_note(c):
        return "reply"
    if own and chats.own_link(c, "x"):
        return "fill"
    if c.kind == "note" or (own and chats.own_link(c)):
        return "copy"
    return "ask" if c.kind == "beeper" else ""


def can_write(c):
    """For the bar. 1: right away. 2: the app opens with it. 3: Beeper has to be allowed first. 0: no."""
    return {"login": "1", "beeper": "1", "whatsapp": "1", "telegram": "1", "instagram": "1", "discord": "1", "reply": "1", "fill": "2", "copy": "2", "ask": "3"}.get(way_to_write(c), "0")


def chat_of(n):
    """The chat a notification belongs to, or None. Only when that is certain, because an answer goes there:
    by the chat's number, or by a name that exists once and, but for Discord, the same newest message."""
    if n.get("chat"):
        return book.get(n["chat"])
    title = deeplinks.BIDI.sub("", n["info"]["title"] or "").strip()
    c = None
    if n["aumid"].lower() in wn.BEEPER_AUMIDS:
        link = deeplinks.chat_link(n)
        c = book.get("b:" + urllib.parse.unquote(link.split("?")[0].split("/")[-1])) if link else None
    else:
        net = next((x for x in ("WhatsApp", "Telegram", "Discord", "Instagram") if own_app(x) and own_app(x).lower() == n["aumid"].lower()), None)
        if not net or not title:
            return None
        pool = [x for x in book.all() if x.net == net and x.kind != "note"]
        said = urllib.parse.unquote(" ".join([n["info"]["launch"]] + [a["arguments"] for a in n["info"]["actions"]]))
        ids = set(re.findall(r"(\d{5,}(?:-\d+)?@(?:c\.us|s\.whatsapp\.net|g\.us|lid))", said)) if net == "WhatsApp" else set()
        ids = {i for i in ids if i.endswith("@g.us")} or ids      # in a group the sender's number is there too
        if ids:
            hit = [x for x in pool if {(x.channel or "").replace("@s.whatsapp.net", "@c.us"), x.args if x.kind == "app" else None}
                   & {i.replace("@s.whatsapp.net", "@c.us") for i in ids}]
        else:
            body = " ".join((n["info"]["body"] or "").split())[:60]
            hit = [x for x in pool if x.f_name == chats.fold(title)]
            if len(hit) == 1 and (hit[0].group or (net != "Discord" and not (len(body) > 1 and body in (hit[0].sub or "")))):
                hit = []
        c = hit[0] if len(hit) == 1 else None
    if c:
        n["chat"] = c.key
    return c


UNSEEN = ("whatsapp", "telegram", "instagram", "discord")


def reply_way(n):
    """(how an answer from the bubble gets there, the chat): like the search bar, but the notification's own reply
    field comes before an unseen window: it can't miss the chat. ("", None): not at all."""
    c = chat_of(n)
    way = way_to_write(c) if c else ""
    if way in ("login", "beeper"):
        return way, c
    if reply_input(n) and feed.still_present(n["id"]):
        return "toast", c
    if way in UNSEEN and settings["quick_on"]:
        return way, c
    return "", None


def bubble_reply(n, text, before=""):
    """An answer typed into the bubble. The bubble says how it went, and keeps the text if it didn't."""
    def tell(ok, note=""):
        app._inbox.put({"type": "replied", "n": n, "ok": ok, "note": note})
    way, c = reply_way(n)
    if way == "toast":
        if not send_reply(n, text, tell):
            tell(False, "This app takes no reply here. Click the message to open it")
    elif way:
        send_to(c, text, tell, before=before)
    else:
        tell(False, "No reply possible any more. Click the message to open it")


@app.on_message("replied")
def on_replied(msg):
    n = msg["n"]
    bubble.send(f"replied|{n['order']}|{'ok' if msg['ok'] else 'no'}|" + b64(msg["note"]))
    if msg["ok"]:
        n["unread"] = False
        draw()


def reply_note(c):
    """The chat's newest notification with a reply field that Windows still has."""
    if c.kind != "note" and not c.own and c.kind != "app":
        return None
    for n in notes:
        if (n["aumid"] == c.aumid if c.aumid else n["app"] == c.net) and chats.fold(deeplinks.BIDI.sub("", n["info"]["title"] or "")) == c.f_name:
            if reply_input(n) and feed.still_present(n["id"]):
                return n
    return None


OWN_APPS = {"Telegram": "Telegram.TelegramDesktop", "Discord": "com.squirrel.Discord.Discord", "Instagram": "Facebook.InstagramBeta_8xx8rvfyw5nnt!App"}
INSTAGRAM_ID = "akpamiohjfcnimfljfndmaldlcfphjmp"   # Instagram's app is its web page in a window of Edge
own_apps = {}


def own_app(net):
    """The app of a network, if it is on this PC."""
    if net not in own_apps:
        a = OWN_APPS.get(net)
        if net == "WhatsApp":
            f = webchats.folder()
            a = re.search(r"Packages\\([^\\]+)", f).group(1) + "!App" if f else None
        elif net == "Instagram":
            a = a if instagram_app() else None
        elif a and not wn.app_folder(a):
            a = None
        own_apps[net] = a
    return own_apps[net]


def instagram_app():
    """(Edge, the profile Instagram is installed in) or None."""
    for d in glob.glob(os.path.expandvars(r"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\Web Applications\_crx_*" + INSTAGRAM_ID + "*")):
        for root in (os.environ.get("ProgramFiles(x86)", ""), os.environ.get("ProgramFiles", "")):
            exe = os.path.join(root, r"Microsoft\Edge\Application\msedge.exe")
            if os.path.isfile(exe):
                return exe, os.path.basename(os.path.dirname(os.path.dirname(d)))
    return None


def instagram_command(link):
    exe, profile = instagram_app()
    return [exe, "--profile-directory=" + profile, "--app-id=" + INSTAGRAM_ID, "--app-launch-url-for-shortcuts-menu-item=" + link]


def quick_rows(found, people):
    rows = []
    for c in found:
        sub = c.net if people or not (c.sub and settings["quick_preview"]) else f"{c.net}  \u00b7  {c.sub}"
        rows.append([c.key, "person" if people else "chat", c.name, sub, "" if people or not c.at else list_time(c.at), faces.get(c.img) or "", c.net,
                     "1" if c.unread else "0", can_write(c)])
    return rows


def quick_query(number, people, only, text):
    global last_query
    last_query = (number, people, only, text)
    found = book.search(text, only or None, limit=40, people=(lambda c: can_write(c) != "0") if people else None)
    rows = quick_rows(found, people)
    word = chats.fold(text)
    if not people and len(word) >= 2 and "send message".startswith(word):
        rows.insert(0, ["a:send", "action", "Send Message", "Write to anyone, right from here", "", "", "", "0", "0"])
    window.send("rows|%d|%s" % (number, quick.table(rows)))
    missing = [c for c in found[:24] if c.img and c.img not in faces]
    if missing:
        threading.Thread(target=find_faces, args=(missing,), daemon=True).start()


# ---- our Island Search plugin, when it is there: one bar for everything (link.py)

search_there = False
search_left = 0.0


def tell_search():
    """Our shortcut (it opens the other bar, right at the messages) and the networks with chats."""
    other.tell(hotkey=list(quick.KEYS.get(settings["quick_key"], (0, 0))) if settings["quick_on"] else [0, 0],
               nets=[n for n, _ in book.networks()[:8]] if not welcome_due() else [])


@app.on_message("key_again")
def on_key_again(msg):
    if quick_state == "taken" and not search_there:
        quick_update()


@app.on_message("search_here")
def on_search_here(msg):
    global search_there, search_left
    if search_there != (msg["n"] > 0):
        search_there = msg["n"] > 0
        search_left = 0.0 if search_there else time.time()
        tell_search()
        quick_update()
        draw()


@app.on_message("search_asks")
def on_search_asks(msg):
    try:
        search_asks(msg["q"], msg["answer"])
    except Exception as e:      # the other side waits for an answer, whatever happens here
        app.log(f"island search: {type(e).__name__} at line {e.__traceback__.tb_next.tb_lineno if e.__traceback__.tb_next else 0}", "warn")
        msg["answer"]({"ok": False, "note": "Notifications couldn\u2019t do that"})


def search_asks(q, answer):
    what = q.get("do")
    if what == "opened":
        global quick_open_now
        quick_open_now = True           # as if our own bar had opened: the lists are read again
        refresh_book()
        quick_open_now = False
        tell_search()
        answer({})
    elif what == "search":
        people = bool(q.get("people"))
        found = book.search(str(q.get("text") or ""), q.get("only") or None, limit=min(60, int(q.get("limit") or 20)), people=(lambda c: can_write(c) in ("1", "2")) if people else None)
        rows = [{"key": r[0], "name": r[2], "sub": r[3], "time": r[4], "img": r[5], "net": r[6], "unread": r[7] == "1", "can": r[8] in ("1", "2")} for r in quick_rows(found, people)]
        missing = [c for c in found[:24] if c.img and c.img not in faces]
        if missing:
            threading.Thread(target=find_faces, args=(missing,), daemon=True).start()
        answer({"rows": rows})
    elif what == "faces":
        got = {}
        for k in q.get("keys") or ():
            c = book.get(k)
            if c and faces.get(c.img):
                got[k] = faces[c.img]
        answer({"faces": got})
    elif what == "open" and book.get(q.get("key")):
        quick_open(q["key"], bool(q.get("other")))
        answer({"ok": True})
    elif what == "send" and book.get(q.get("key")) and str(q.get("text") or "").strip():
        send_to(book.get(q["key"]), str(q["text"]), lambda ok, note="": answer({"ok": ok, "note": note}), before=str(q.get("before") or "") or None)
    else:
        answer({"ok": False, "note": "This chat isn\u2019t in the list any more"})


faces_lock = threading.Lock()
face_asked = {}         # (network, picture) -> the chat that waits for it


def find_faces(found):
    """Small copies of the pictures, from Beeper's own picture folder."""
    with faces_lock:
        wn.com_init()
        wanted = {}
        for c in found:
            if c.img in faces:
                continue
            if c.img.startswith("login:"):          # its network has to be asked; the answer comes to on_login
                if c.peer and c.net in logins and (c.net, c.img) not in face_asked:
                    face_asked[c.net, c.img] = c.key
                    wanted.setdefault(c.net, []).append({"id": c.img, "chat": c.peer[0], "hash": c.peer[1], "photo": c.img.rsplit(":", 1)[1]})
                continue
            path = wn._mxc_path(c.img) or c.img
            small = None
            try:
                small = wn._cached_copy(path, cache, 96) if path and os.path.isfile(path) else None
            except Exception as e:  # one bad picture doesn't stop the others
                app.log(f"picture: {e}", "warn")
            faces[c.img] = small
            if small:
                window.send(f"img|{quick.e64(c.key)}|{quick.e64(small)}")
        for net, list_ in wanted.items():
            logins[net].faces(list_)


def quick_open(key, other=False):
    """other: Shift was held, so in the app it wouldn't open in otherwise."""
    if key == "a:connect":
        connect_beeper()
        return
    c = book.get(key)
    if not c:
        return
    if c.kind == "note":
        open_noted(c)
        return
    own = settings["quick_own"] != other or c.kind != "beeper"
    threading.Thread(target=open_chat, args=(c, own), daemon=True).start()


def open_chat(c, own):
    aumid = own_app(c.net) if own else None
    if aumid:
        link = chats.own_link(c)
        if c.net == "Instagram" and link:
            subprocess.Popen(instagram_command(link), stdin=subprocess.DEVNULL, close_fds=True)
            return
        if c.net == "Telegram" and c.listed and not c.user:
            wn.com_init()
            if not wn.main_window(wn.app_folder(aumid)):
                wn.activate(aumid, "", "foreground", log=app.log, launch_only=True)
            tg_waiting.append(c)
            window.send("tgopen|" + quick.e64(c.listed))      # picked in its own list; answers "tg|..."
            return
        if link or c.kind != "beeper":                      # without a link: at least the app
            wn.activate(aumid, link, "protocol" if link else "foreground", log=app.log, check=bool(link), launch_only=not link)
            return
    if c.kind == "beeper":
        open_beeper(c)
    elif c.peer and chats.web_link(c):          # a login without its app: the website, in your browser
        app.open(chats.web_link(c))


tg_waiting = []


def on_telegram(f):
    """Telegram's answers: its list, or whether it opened a chat."""
    if f[1] == "rows":
        found = [r.split(quick.FS) for r in quick.d64(f[2]).split(quick.RS) if r]
        if not found:
            return          # nothing readable right now: the list from before still holds
        book.set_telegram([(r[0], " ".join(r[1].split())[:160], int("".join(ch for ch in r[2] if ch.isdigit()) or 0) if r[2] else 0, r[3]) for r in found if len(r) == 4])
        on_book(None)
        return
    if not tg_waiting:
        return              # its list couldn't be read: Telegram isn't running
    c = tg_waiting.pop()
    link = chats.own_link(c)
    if f[1] == "opened":
        wn.raise_window(int(f[2]))
    elif link:
        wn.activate(OWN_APPS["Telegram"], link, "protocol", log=app.log, check=True)
    elif c.kind == "beeper":
        threading.Thread(target=open_beeper, args=(c,), daemon=True).start()
    elif f[1] == "missing":
        wn.raise_window(int(f[2]))


def open_noted(c):
    """An app that is only known from its notifications: as if the last one was clicked."""
    n = next((x for x in notes if x["aumid"] == c.aumid and chats.fold(deeplinks.BIDI.sub("", x["info"]["title"] or "")) == c.f_name), None)
    if n:
        open_note(n)
        return
    a = c.args
    open_link_or_direct({"order": -int(a["at"] * 1000), "id": -1, "aumid": c.aumid, "app": c.net, "icon": None, "image": None, "call": False, "at": a["at"],
                         "unread": False, "clicked": True, "tag": "",
                         "info": {"title": c.name, "body": "", "launch": a["args"], "activation": a["act"] or "foreground", "actions": [], "inputs": [], "image": None}})


def open_beeper(c):
    """Right on the chat: Beeper switches to it before its window comes up."""
    if beeper.connected:
        try:
            beeper.focus(c.chat_id)
            folder = wn.app_folder(BEEPER_AUMID)
            hwnd = wn.main_window(folder) if folder else None
            if hwnd:
                wn.raise_window(hwnd)
            return
        except beeperapi.BeeperError as e:
            app.log(f"Beeper: {e}, using its link instead", "warn")
    wn.activate(BEEPER_AUMID, c.link, "protocol", log=app.log, check=True)


on_the_way = []       # (chat, text) the bar is handing to an app


def bar_says(ok, note=""):
    window.send(("sent|ok" if ok else "sent|no") + ("|" + quick.e64(note) if note else ""))


def quick_send(key, text):
    send_to(book.get(key), text, bar_says)


@app.on_message("again")
def on_again(msg):
    """A way that wasn't there after all (Beeper closed, no connection): certainly nothing was sent, so the next one."""
    send_to(msg["c"], msg["text"], msg["tell"], msg["skip"], msg["before"])


def send_to(c, text, tell, skip=(), before=None):
    """Sends a message the best way there is; tell(ok, note) says how it went, maybe on another thread.
    before: it comes from the bubble, and that window had the keyboard before."""
    way = way_to_write(c, skip) if c else ""

    def next_way(why):
        if way_to_write(c, skip + (way,)) in ("", "ask"):
            tell(False, why)
        else:
            app.log(f"{c.net}: {why}, so the next way")
            app._inbox.put({"type": "again", "c": c, "text": text, "tell": tell, "skip": skip + (way,), "before": before})
    if way in UNSEEN:
        aumid = own_app(c.net)
        exe = os.path.join(wn.app_folder(aumid) or "", "Telegram.exe") if way == "telegram" else ""
        if way == "instagram":
            exe = quick.FS.join(instagram_command(chats.own_link(c)))
        on_the_way.append((c, text, tell))
        window.send("|".join(["deliver", c.net, quick.e64(c.listed or c.name), quick.e64(c.phone), quick.e64(chats.own_link(c, text) or chats.own_link(c)), quick.e64(exe), quick.e64(text), before or ""]))
    elif way == "reply":
        if not send_reply(reply_note(c), text, tell):
            tell(False, "Its notification takes no reply any more")
    elif way in ("fill", "copy"):
        by_hand(c, text, way, tell)
    elif way == "login":
        # On its own thread: its program may have to start first.
        threading.Thread(target=logins[c.net].send, args=(c.peer, text, lambda ok, why, unsent: next_way(why) if unsent else tell(ok, why)), daemon=True).start()
    elif way == "beeper":
        def go():
            try:
                beeper.send(c.chat_id, text)
                tell(True)
            except beeperapi.BeeperAway as e:
                next_way(str(e))
            except beeperapi.BeeperError as e:
                tell(False, str(e))
        threading.Thread(target=go, daemon=True).start()
    else:
        tell(False, "This chat can\u2019t be written to from here")


def by_hand(c, text, way, tell):
    """The last step is yours: its app opens with the text in the field, or with the text copied."""
    if way == "fill":
        tell(True, f"Press Enter in {c.net} to send it")
        wn.activate(own_app(c.net), chats.own_link(c, text), "protocol", log=app.log, check=True)
        return
    app.copy(text)
    tell(True, f"Copied. Paste it in {c.net} with Ctrl+V")
    quick_open(c.key) if c.kind == "note" else threading.Thread(target=open_chat, args=(c, True), daemon=True).start()


def on_delivered(f):
    """Whether the app took it. If it wasn't certain, nothing was sent, and the app opens instead."""
    c, text, tell = on_the_way.pop(0) if on_the_way else (None, "", bar_says)
    if f[1] == "ok":
        tell(True)
    elif c:
        app.log(f"{c.net}: not sent unseen ({f[2] if len(f) > 2 else 'no reason'}), opening it instead", "warn")
        by_hand(c, text, "fill" if chats.own_link(c, "x") else "copy", tell)


def send_reply(n, text, tell):
    """A reply typed into a notification. False: it has no reply field."""
    inp = reply_input(n) if n else None
    if not inp:
        return False
    acts = n["info"]["actions"]
    act = (next((a for a in acts if a["input"] == inp["id"]), None)
           or next((a for a in acts if "reply" in (a["arguments"] + a["content"]).lower()), None))
    if act:
        wn.reply(n["aumid"], act["arguments"], {inp["id"]: text}, app.log,
                 lambda ok: tell(ok, "" if ok else f"{n['app']} didn\u2019t take the reply. Click the message to open it"))
    else:
        app.log(f"{n['app']}: no send action for the reply box", "warn")
    return bool(act)


def connect_beeper():
    global connect_state
    connect_state = "Waiting for your answer in the browser\u2026"
    draw()
    beeper.connect(app.open, lambda err: app._inbox.put({"type": "connected", "error": err}))


@app.on_message("connected")
def on_connected(msg):
    global connect_state
    connect_state = msg["error"] or ""
    window.send("wstate|on" if beeper.connected else "wstate|off|" + quick.e64(connect_state))
    window.send(f"can|{1 if beeper.connected else 0}")
    threading.Thread(target=read_contacts, daemon=True).start()
    draw()


def read_contacts():
    """User names and phone numbers from Beeper (once allowed): what WhatsApp's and Telegram's links need. In memory only."""
    if not beeper.connected:
        return
    found, cursor = {}, None
    try:
        for _ in range(12):
            r = beeper._call("GET", "/v1/chats?limit=200" + ("&direction=before&cursor=" + urllib.parse.quote(cursor) if cursor else ""), timeout=30)
            for c in r.get("items") or ():
                who = [p for p in (c.get("participants") or {}).get("items") or () if not p.get("isSelf")]
                if c.get("type") == "single" and who:
                    found[c["id"]] = ((who[0].get("username") or "").lstrip("@"), re.sub(r"\D", "", who[0].get("phoneNumber") or ""))
            cursor = r.get("oldestCursor")
            if not r.get("hasMore") or not cursor:
                break
    except (beeperapi.BeeperError, KeyError, TypeError) as e:
        app.log(f"Beeper contacts: {e}", "warn")
    book.contacts = found
    book.merged = None


# ---- logging in right here (telegram.py, whatsapp.py, webchat.py), with its window (class Login in quick.cs)

login_now = {}      # the network whose window is open: "net", "at" (start, keys, busy, code, password, done, failed)


def login_step(at, *more):
    """The login window's next page."""
    login_now["at"] = at
    window.send("lstate|%s|%s" % (at, quick.e64(quick.FS.join(str(x) for x in more))))


def open_login(net):
    login_now.update(net=net, at="start")
    window.send("|".join(["login", "1" if app.dark else "0", net]))


def on_login_window(f):
    """What you did in the login window. What you typed there is passed on and never logged."""
    net, what = f[1], f[2]
    way = logins.get(net)
    if not way:
        return
    if what == "go":
        if way.has_keys:
            way.login()
        else:
            login_step("keys", "")
    elif what == "newkeys":
        login_step("keys", "")
    elif what == "keys" and len(f) > 4:
        if way.set_keys(quick.d64(f[3]), quick.d64(f[4])):
            way.login()
        else:
            login_step("keys", "The api_id is a number, the api_hash has 32 letters and digits")
    elif what == "password" and len(f) > 3:
        login_step("busy", "Checking\u2026")
        way.password(quick.d64(f[3]))
    elif what == "site":
        app.open("https://my.telegram.org/apps")
    elif what == "close":
        if login_now.get("at") not in ("done", None):
            way.stop_login()
        login_now.clear()


def login_news():
    """The welcome window and the settings show who is logged in."""
    for net, way in logins.items():
        window.send("wlogin|%s|%s" % (net, "1" if way.on else "0"))
    draw()


@app.on_message("login")
def on_login(msg):
    """What a network's own program says."""
    net, m, way = msg["net"], msg["m"], logins[msg["net"]]
    what, here = m["is"], login_now.get("net") == msg["net"]
    if what == "chats":
        book.set_login(net, m["rows"] if way.on else None)
        on_book(None)
    elif what == "face":
        key = face_asked.get((net, m["id"]))
        faces[m["id"]] = m["path"] or None
        if key and m["path"]:
            window.send(f"img|{quick.e64(key)}|{quick.e64(m['path'])}")
    elif what == "in":
        login_note.pop(net, None)
        if here:
            login_step("done", m["name"])
        login_news()
    elif what == "out":
        login_note[net] = "" if not m.get("left") else (f"Logged out here. {net} may still list this login for a while: you can end it in its settings." if isinstance(way, webchat.Web) else
                           f"Logged out here, but {net} couldn\u2019t be told. Remove \u201cFenn Notifications\u201d there too, under Settings > {'Linked devices' if net == 'WhatsApp' else 'Devices'}.")
        book.set_login(net, None)
        for k in [k for k in faces if k and k.startswith(f"login:{net}:")]:
            del faces[k]
        for k in [k for k in face_asked if k[0] == net]:
            del face_asked[k]
        login_news()
        on_book(None)
    elif what in ("trouble", "log"):
        app.log(f"{net}: {m.get('why') or m.get('text')}", "warn")
        if m.get("what") in ("blocked", "login"):       # the account is restricted, or this version is too old: you should know
            login_note[net] = m["why"] + "."
            draw()
    elif what == "ended":
        for k in [k for k in face_asked if k[0] == net and k[1] not in faces]:
            del face_asked[k]           # asked for again when they are on the screen again
        if here and login_now.get("at") in ("busy", "code", "password"):
            login_step("failed", "The connection ended", "")
    elif here:
        if what == "getting":
            login_step("busy", "Getting what it needs\u2026")
        elif what == "connecting":
            login_step("busy", f"Connecting to {net}\u2026")
        elif what == "qr":
            login_step("code", m["size"], m["bits"])
        elif what == "website":
            login_step("busy", f"Sign in in the window that just opened. It shows the real {way.host} website, and what you type there goes only to {net}.")
        elif what == "scanned":
            login_step("busy", "Your phone said yes. Getting your chats\u2026")
        elif what == "password":
            login_step("password", m["hint"], "1" if m["wrong"] else "")
        elif what == "failed":
            login_step("failed", m["why"], "1" if m.get("keys") else "")


login_note = {}         # network -> what there is to say about its login


def login_buttons():
    """Two buttons for every network: in and out."""
    for net in logins:
        def go(e, net=net):
            open_login(net)

        def out(e, net=net):
            login_note[net] = "Logging out\u2026"
            logins[net].logout()
            draw()
        app.on("login_" + net.lower())(go)
        app.on("logout_" + net.lower())(out)


login_buttons()


looked = {"WhatsApp": -1e9, "Telegram": -1e9, "Discord": -1e9, "stamp": 0}


def read_whatsapp():
    """Its own chat list, read by a program of its own (webchats.py)."""
    if not settings["quick_whatsapp"]:
        book.set_whatsapp([])
        return
    stamp = webchats.stamp()
    if not stamp or stamp == looked["stamp"] or time.monotonic() - looked["WhatsApp"] < 300:
        return
    looked["WhatsApp"], looked["stamp"] = time.monotonic(), stamp
    try:
        r = subprocess.run([sys.executable, os.path.join(HERE, "webchats.py")], capture_output=True, timeout=90, cwd=HERE,
                           stdin=subprocess.DEVNULL,  # not Fenn's: Python would wait for that one forever
                           creationflags=0x08000000 | 0x00004000)  # no window, below normal priority
        if r.returncode:
            app.log("WhatsApp's chat list: " + r.stderr.decode("utf-8", "replace").strip()[-200:], "warn")
            return
        book.set_whatsapp(json.loads(r.stdout.decode("utf-8")))
        app._inbox.put({"type": "book"})
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as e:
        app.log(f"WhatsApp's chat list: {type(e).__name__}", "warn")


def show_welcome():
    """The welcome window: what the plugin does, and the first choices. Also from Options."""
    here = "on" if beeper.connected else "here" if os.path.isfile(chats.BEEPER_DB) else "no"
    tones = welcome_tones()
    window.send("|".join(["welcome", "1" if app.dark else "0", settings["style"], settings["quick_key"], quick.e64(quick.RS.join(quick.KEYS)), here,
                          settings["send_way"], "1" if settings["hide_banners"] else "0",
                          "no" if not own_app("Discord") else "on" if settings["quick_discord_send"] else "off",
                          "".join("1" if way.on else "0" for way in logins.values()), "0" if fresh_install or not welcome_due() else "1",
                          "1" if settings["sound_on"] else "0", "1" if settings["mute_windows_sounds"] else "0", "1" if settings["ring_on"] else "0",
                          quick.e64(quick.RS.join(sound_name(k) for k in tones)), str(tones.index(settings["sound"]) if settings["sound"] in tones else -1)]))


def welcome_tones():
    """The first few notification sounds, for the welcome window; the chosen one is always there."""
    keys = [k for k, _, _ in sound_library() if k != "none"]
    return (keys[:5] if settings["sound"] in keys[:5] or settings["sound"] not in keys else keys[:4] + [settings["sound"]])


welcome_shown = False


def welcome_soon():
    """Once, when nobody is in the middle of a game or a film."""
    global welcome_shown
    if welcome_due() and not welcome_shown and window.proc and not fullscreen_app_running() and not vm_in_front():
        welcome_shown = True
        show_welcome()


def beeper_came():
    """After "Get Beeper": looks for it now and then, so the window can go on."""
    for _ in range(300):
        time.sleep(4)
        if os.path.isfile(chats.BEEPER_DB):
            window.send("wstate|here")
            return


def on_welcome(f):
    """A choice made in the welcome window: the same as in the settings."""
    what, value = f[1], f[2] if len(f) > 2 else ""
    if what == "style" and value in STYLES:
        on_style({"value": {"index": STYLES.index(value)}})
    elif what == "key" and value in quick.KEYS:
        on_quick_key({"value": {"index": list(quick.KEYS).index(value)}})
    elif what == "way":
        if value in SEND_WAYS:
            settings["send_way"] = value
            save_settings()
            draw()
    elif what == "sound":
        on_sound_on({"value": value == "1"})
    elif what == "tone":
        tones = welcome_tones()
        if value.isdigit() and int(value) < len(tones):
            settings["sound"], settings["sound_on"] = tones[int(value)], True
            save_settings()
            play(sound_path(settings["sound"]))
            draw()
    elif what == "winsound":
        on_mute_windows_sounds({"value": value == "1"})
    elif what == "calls":
        on_ring_on({"value": value == "1"})
    elif what == "banners":
        on_hide_banners({"value": value == "1"})
    elif what == "discord":
        on_quick_discord_send({"value": value == "1"})
    elif what == "connect":
        connect_beeper()
    elif what == "login" and value in logins:
        open_login(value)
    elif what == "getbeeper":
        app.open("https://www.beeper.com/download")
        threading.Thread(target=beeper_came, daemon=True).start()
    elif what == "try":
        window.send("toggle")
    elif what == "done" and welcome_due():
        settings["welcomed"] = WELCOME
        save_settings()
        refresh_book()
        quick_update()          # stops its program again if the search is switched off


@app.on("show_welcome")
def on_show_welcome(e):
    if settings["quick_on"]:
        show_welcome()
    else:                       # it lives in the search bar's program: switched on again for it
        settings["quick_on"] = True
        save_settings()
        quick_update()
        threading.Timer(4, lambda: app._inbox.put({"type": "quick", "line": "tour"})).start()


def refresh_book():
    """The lists again, where something changed; the open bar gets the news."""
    if welcome_due():
        return                  # nothing is read before the welcome window told what is
    def go():
        if book.refresh():
            app._inbox.put({"type": "book"})
        read_whatsapp()
    threading.Thread(target=go, daemon=True).start()
    for net, way in logins.items():
        if way.on and time.monotonic() - looked.get(net + " login", -1e9) > 45:
            looked[net + " login"] = time.monotonic()
            threading.Thread(target=way.chats, daemon=True).start()
    if not settings["quick_discord"]:
        book.set_discord([])
    elif quick_open_now and own_app("Discord") and time.monotonic() - looked["Discord"] > (3600 if book.discord else 60):
        looked["Discord"] = time.monotonic()
        window.send("dcread")       # says nothing unless Discord runs
    if not settings["quick_telegram"]:
        book.set_telegram([])
    elif own_app("Telegram") and time.monotonic() - looked["Telegram"] > (60 if book.telegram or not quick_open_now else 5):
        looked["Telegram"] = time.monotonic()
        # In the tray its window is empty: with the bar open, it may open unseen for half a second.
        folder = wn.app_folder(own_app("Telegram"))
        window.send("tgread|" + quick.e64(os.path.join(folder, "Telegram.exe")) if folder and quick_open_now and not book.telegram else "tgread")


@app.on_message("book")
def on_book(msg):
    window.send("chips|" + quick.table([["unread", "Unread"]] + [[n, n] for n, _ in book.networks()[:8]]))
    tell_search()
    if quick_open_now and last_query and not last_query[3]:   # not while results are on the screen
        quick_query(*last_query)


quick_open_now = False


@app.on_message("quick")
def on_quick(msg):
    global quick_state, quick_open_now
    f = msg["line"].split("|")
    if f[0] == "q" and len(f) >= 5:
        quick_query(int(f[1]), f[2] == "1", quick.d64(f[3]), quick.d64(f[4]))
    elif f[0] == "open":
        quick_open_now = True
        refresh_book()
    elif f[0] == "closed":
        quick_open_now = False
    elif f[0] == "go":
        quick_open(quick.d64(f[1]), len(f) > 2 and f[2] == "1")
    elif f[0] == "delivered":
        on_delivered(f)
    elif f[0] == "dc" and len(f) > 2 and f[1] == "rows":
        found = [r.split(quick.FS) for r in quick.d64(f[2]).split(quick.RS) if r]
        book.set_discord([(r[0], r[1]) for r in found if len(r) == 2])
        on_book(None)
    elif f[0] == "tg" and len(f) > 1:
        on_telegram(f)
    elif f[0] == "send" and len(f) >= 3:
        quick_send(quick.d64(f[1]), quick.d64(f[2]))
    elif f[0] == "hotkey":
        if f[1] == "taken" and time.time() - search_left < 20:      # Island Search is still letting go of it
            threading.Timer(1.0, lambda: app._inbox.put({"type": "key_again"})).start()
        if quick_state != ("taken" if f[1] == "taken" else ""):
            quick_state = "taken" if f[1] == "taken" else ""
            draw()
    elif f[0] == "ready":
        on_book(None)
        welcome_soon()
    elif f[0] == "tour":
        show_welcome()
    elif f[0] == "w" and len(f) > 1:
        on_welcome(f)
    elif f[0] == "l" and len(f) > 2:
        on_login_window(f)
    elif f[0] == "failed":
        quick_state = quick.d64(f[1])
        app.log(f"quick search: {quick_state}", "error")
        draw()
    elif f[0] == "error":
        app.log("quick search: " + msg["line"][6:], "warn")


def search_settings():
    parts = ([fenn.text("Island Search is installed: its bar opens with this shortcut now, right at the messages.", size="small", color="accent", wrap=True)] if search_there else []) + [
        fenn.toggle("quick_on", settings["quick_on"], label="Quick search: find any chat with a shortcut"),
        fenn.row([
            fenn.text("Shortcut", color="dim"),
            fenn.chips("quick_key", list(quick.KEYS), list(quick.KEYS).index(settings["quick_key"]) if settings["quick_key"] in quick.KEYS else 0),
        ], gap=8),
    ]
    if settings["quick_on"] and quick_state:
        parts.append(fenn.text(f"{settings['quick_key']} is already used by another program. Pick another one."
                               if quick_state == "taken" else f"The search bar isn't running: {quick_state}.", size="small", color="accent", wrap=True))
    parts += [
        fenn.text("Enter opens the chat, Tab writes a message to it, Esc closes. Ctrl+1, 2, \u2026 filters by app.",
                  size="small", color="faint", wrap=True),
        fenn.row([
            fenn.text("Open chats in", color="dim"),
            fenn.chips("quick_own", ["Their own app", "Beeper"], 0 if settings["quick_own"] else 1),
        ], gap=8),
        fenn.text("Shift+Enter opens the other one. An app that isn\u2019t here, or can\u2019t open that chat directly "
                  "(WhatsApp groups, Snapchat), leaves it to Beeper.", size="small", color="faint", wrap=True),
        fenn.row([
            fenn.text("Send with", color="dim"),
            fenn.chips("send_way", ["Beeper (recommended)", "My logins", "Only my apps"], SEND_WAYS.index(settings["send_way"]) if settings["send_way"] in SEND_WAYS else 0),
        ], gap=8),
        fenn.text("Also for replies in the bubble. What the chosen way doesn\u2019t have goes through the apps themselves.",
                  size="small", color="faint", wrap=True),
        fenn.toggle("quick_preview", settings["quick_preview"], label="Show each chat\u2019s last message"),
    ]
    parts.append(fenn.text("Writing: WhatsApp, Telegram and Instagram send it unseen. An app whose notification has a reply field gets "
                           "it as a reply.",
                           size="small", color="faint", wrap=True))
    if webchats.folder():
        parts.append(fenn.toggle("quick_whatsapp", settings["quick_whatsapp"], label="Chats from WhatsApp\u2019s own app"))
    if own_app("Telegram"):
        parts.append(fenn.toggle("quick_telegram", settings["quick_telegram"], label="Chats from Telegram\u2019s own app (while it runs)"))
    if own_app("Discord"):
        parts.append(fenn.toggle("quick_discord", settings["quick_discord"], label="Chats from Discord\u2019s own app (while it runs)"))
        parts.append(fenn.toggle("quick_discord_send", settings["quick_discord_send"], label="Send in Discord unseen too (at your own risk)"))
        parts.append(fenn.text("Discord\u2019s rules don\u2019t allow programs to act for a normal account, and it can close accounts for it. "
                               "Off: the chat opens with your text copied, and you paste it with Ctrl+V.", size="small", color="faint", wrap=True))
    parts.append(fenn.divider())
    for net, way in logins.items():
        if way.on:
            parts.append(fenn.row([fenn.icon("check-circle", size=16, color="accent"), fenn.text(f"{net}: logged in as {way.name}", wrap=True), fenn.spacer(),
                                   fenn.button("logout_" + net.lower(), label="Log out")], gap=8))
        if login_note.get(net):
            parts.append(fenn.text(login_note[net], size="small", color="faint", wrap=True))
    left = [net for net, way in logins.items() if not way.on]
    if left and settings["quick_on"]:           # its window lives in the search bar's program
        parts.append(fenn.text("Log in right here (optional)"))
        for i in range(0, len(left), 3):
            parts.append(fenn.row([fenn.button("login_" + net.lower(), label=net) for net in left[i:i + 3]], gap=8))
    parts.append(fenn.text("Every chat with pictures, and sending while the app is closed. All of these logins are unofficial and at your own risk: only Telegram "
                           "officially allows them, the others can restrict or ban an account. The window tells you more before anything happens.", size="small", color="faint", wrap=True))
    parts.append(fenn.divider())
    if not os.path.isfile(chats.BEEPER_DB):
        parts.append(fenn.text("Other apps\u2019 chats are found once a notification of them came by. With Beeper it finds "
                               "every chat of the apps connected there, and can send.", size="small", color="faint", wrap=True))
    elif beeper.connected:
        parts += [fenn.row([fenn.icon("check-circle", size=16, color="accent"), fenn.text("Sending through Beeper is on"), fenn.spacer(),
                            fenn.button("beeper_off", label="Disconnect")], gap=8)]
    else:
        parts += [
            fenn.row([fenn.text("Send through Beeper too"), fenn.spacer(), fenn.button("beeper_on", label="Allow in Beeper")], gap=8),
            fenn.text(connect_state or "Opens Beeper\u2019s own page, where you allow it once. Finding and opening chats works without it.",
                      size="small", color="faint", wrap=True)]
    if book.seen:
        parts.append(fenn.row([fenn.text(f"{len(book.seen)} chats remembered from other apps\u2019 notifications (names only)", size="small", color="faint", wrap=True),
                               fenn.spacer(), fenn.button("quick_forget", label="Forget")], gap=8))
    return parts


@app.on("quick_on")
def on_quick_on(e):
    settings["quick_on"] = bool(e.get("value"))
    save_settings()
    tell_search()
    quick_update()
    draw()


@app.on("quick_key")
def on_quick_key(e):
    settings["quick_key"] = list(quick.KEYS)[e["value"]["index"]]
    save_settings()
    tell_search()
    quick_update()
    draw()


SEND_WAYS = ["beeper", "login", "native"]


@app.on("send_way")
def on_send_way(e):
    settings["send_way"] = SEND_WAYS[e["value"]["index"]]
    save_settings()
    draw()


@app.on("quick_own")
def on_quick_own(e):
    settings["quick_own"] = e["value"]["index"] == 0
    save_settings()
    draw()


@app.on("quick_discord_send")
def on_quick_discord_send(e):
    settings["quick_discord_send"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("quick_whatsapp")
@app.on("quick_telegram")
@app.on("quick_discord")
def on_quick_source(e):
    settings[e["id"]] = bool(e.get("value"))
    save_settings()
    looked.update(WhatsApp=-1e9, Telegram=-1e9, Discord=-1e9, stamp=0)
    refresh_book()
    draw()


@app.on("quick_preview")
def on_quick_preview(e):
    settings["quick_preview"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("quick_forget")
def on_quick_forget(e):
    book.forget()
    draw()


@app.on("beeper_on")
def on_beeper_on(e):
    connect_beeper()


@app.on("beeper_off")
def on_beeper_off(e):
    def go():
        beeper.disconnect()
        app._inbox.put({"type": "connected", "error": None})
    threading.Thread(target=go, daemon=True).start()


other = link.Link(app.data_dir, lambda q, answer: app._inbox.put({"type": "search_asks", "q": q, "answer": answer}), lambda n: app._inbox.put({"type": "search_here", "n": n}))
window = quick.Window(app.data_dir, lambda line: app._inbox.put({"type": "quick", "line": line}))


@app.on("clear")
def on_clear(e):
    notes.clear()
    draw()


@app.on("popup")
def on_popup(e):
    settings["popup"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("style")
def on_style(e):
    settings["style"] = STYLES[e["value"]["index"]]
    save_settings()
    bubble.send(config_line())
    window.send(f"look|{settings['style']}")
    draw()


@app.on("tint")
def on_tint(e):
    settings["tint"] = e["value"]["index"]
    save_settings()
    bubble.send(config_line())
    draw()


@app.on("size")
def on_size(e):
    settings["size"] = e["value"]["index"]
    save_settings()
    bubble.send(config_line())
    draw()


@app.on("marker")
def on_marker(e):
    settings["marker"] = e["value"]["index"]
    save_settings()
    draw()


@app.on("pill_badge")
def on_pill_badge(e):
    settings["pill_badge"] = e["value"]["index"]
    save_settings()
    draw()


@app.on("photos")
def on_photos(e):
    settings["photos"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("sound_on")
def on_sound_on(e):
    settings["sound_on"] = bool(e.get("value"))
    save_settings()
    if settings["sound_on"]:
        play(sound_path(settings["sound"]))
    draw()


@app.on("sound_next")
def on_sound_next(e):
    keys = [k for k, _, _ in sound_library()]
    i = keys.index(settings["sound"]) if settings["sound"] in keys else -1
    settings["sound"] = keys[(i + 1) % len(keys)]
    save_settings()
    play(sound_path(settings["sound"]))
    draw()


@app.on("sound_test")
def on_sound_test(e):
    play(sound_path(settings["sound"]))


@app.on("volume")
def on_volume(e):
    settings["volume"] = int(e.get("value") or 0)
    if e.get("kind") == "commit":
        save_settings()
        play(sound_path(settings["sound"]))


@app.on("mute_windows_sounds")
def on_mute_windows_sounds(e):
    settings["mute_windows_sounds"] = bool(e.get("value"))
    settings["saved_sounds"] = wn.mute_windows_sounds(settings["mute_windows_sounds"], settings["saved_sounds"])
    save_settings()
    draw()


@app.on("ring_on")
def on_ring_on(e):
    settings["ring_on"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("ring_next")
def on_ring_next(e):
    keys = [k for k, _, _ in ring_library()]
    i = keys.index(settings["ringtone"]) if settings["ringtone"] in keys else -1
    settings["ringtone"] = keys[(i + 1) % len(keys)]
    save_settings()
    if settings["ringtone"] != "app":
        preview_ring(settings["ringtone"])
    draw()


@app.on("ring_test")
def on_ring_test(e):
    global preview_until
    if preview_until:
        preview_until = 0.0
        bubble.send("ringstop")
    else:
        key = settings["ringtone"]
        sample = next((n["aumid"] for n in notes if n.get("call")), None) if key == "app" else None
        preview_ring("w:ring01" if key == "app" and not sample else key, sample)
    draw()


@app.on("ring_volume")
def on_ring_volume(e):
    settings["ring_volume"] = int(e.get("value") or 0)
    if e.get("kind") == "commit":
        save_settings()


@app.on("ring_seconds")
def on_ring_seconds(e):
    settings["ring_seconds"] = RING_SECONDS[e["value"]["index"]]
    save_settings()
    draw()


@app.on_message("files")
def on_files(msg):
    """Dropped sound files become choices; the last one is the new default."""
    import shutil
    added = None
    for path in msg.get("paths", []):
        if not path.lower().endswith(wn.SOUND_FILE_TYPES) or not os.path.isfile(path):
            continue
        os.makedirs(SOUNDS_DIR, exist_ok=True)
        dst = os.path.join(SOUNDS_DIR, os.path.basename(path))
        if os.path.abspath(path) != os.path.abspath(dst):
            shutil.copyfile(path, dst)
        name = os.path.splitext(os.path.basename(path))[0][:24]
        settings["custom_sounds"] = [c for c in settings["custom_sounds"] if c["path"] != dst]
        settings["custom_sounds"].append({"name": name, "path": dst})
        added = "f:" + dst
    if added:
        if settings_tab == 3:  # dropped on the Calls tab: the new ringtone
            settings["ringtone"] = added
            save_settings()
            preview_ring(added)
        else:
            settings["sound"] = added
            save_settings()
            play(sound_path(added))
        draw()


@app.on("color_emoji")
def on_color_emoji(e):
    settings["color_emoji"] = bool(e.get("value"))
    save_settings()
    bubble.send(emoji_line())
    draw()


@app.on("tab")
def on_tab(e):
    global settings_tab
    settings_tab = e["value"]["index"]
    draw()


@app.on("fullscreen")
def on_fullscreen(e):
    settings["fullscreen"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("vm_quiet")
def on_vm_quiet(e):
    settings["vm_quiet"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("nc_click")
def on_nc_click(e):
    settings["nc_click"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("quick_switch")
def on_quick_switch(e):
    settings["quick_switch"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("apps_show_all")
def on_apps_show_all(e):
    settings["apps_show_all"] = bool(e.get("value"))
    save_settings()
    draw()


@app.on("seconds")
def on_seconds(e):
    settings["seconds"] = DURATIONS[e["value"]["index"]]
    save_settings()
    draw()


@app.on("hide_banners")
def on_hide_banners(e):
    settings["hide_banners"] = bool(e.get("value"))
    if settings["hide_banners"]:
        for aumid in wn.known_apps():
            hide_banner_for(aumid)
    else:
        for aumid in settings["banner_changed"]:
            wn.set_banner(aumid, True)
        settings["banner_changed"] = []
    save_settings()
    draw()


def hide_banner_for(aumid):
    if aumid in settings["banner_changed"] or wn.banner_state(aumid) == 0:
        return
    if wn.set_banner(aumid, False):
        settings["banner_changed"].append(aumid)
        save_settings()


@app.on_message("event")
def on_event(e):
    global mute_menu_for
    eid = e.get("id", "")
    if eid.startswith("n:"):
        n = find(eid[2:])
        value = e.get("value") if isinstance(e.get("value"), dict) else e
        x = value.get("x") if isinstance(value, dict) else None
        y = value.get("y") if isinstance(value, dict) else None
        if n and n.get("ringing") and x is not None and (y is None or y >= 16):
            hit = next((what for x0, x1, what, _, _ in call_pills(n, row_width) if x0 - 3 <= x <= x1 + 3), None)
            if hit:
                call_action(n, hit)
                return
        convs = conversations()
        header = next(((l, g) for l, g in convs if l is n), None)
        # The x at the far right of the message line (a header's second line).
        if n and not n.get("ringing") and x is not None and x >= row_width - X_W and (not header or y is None or y >= 17):
            delete_note(n)
            return
        if n and header and len(header[1]) > 1 and x is not None and row_width - X_W - CHEVRON_W <= x < row_width - X_W:
            key = conv_key(n)  # the chevron: show or hide the older messages
            expanded.symmetric_difference_update({key})
            draw()
            return
        if n:
            for latest, group in convs:
                if n in group:
                    for m in group:
                        m["unread"] = False
            open_note(n)
            app.close_page()
    elif eid.startswith("snd:"):
        # Per-app sound: Default -> No sound -> each sound in the library -> Default ...
        aumid = eid[4:]
        keys = ["default", "none"] + [k for k, _, _ in sound_library()]
        cur = settings["app_sounds"].get(aumid, "default")
        nxt = keys[(keys.index(cur) + 1) % len(keys)] if cur in keys else "none"
        if nxt == "default":
            settings["app_sounds"].pop(aumid, None)
        else:
            settings["app_sounds"][aumid] = nxt
        save_settings()
        play(sound_path(nxt) if nxt not in ("default", "none") else
             sound_path(settings["sound"]) if nxt == "default" else None, app_volume(aumid))
        draw()
    elif eid.startswith("ringapp:"):
        # Per-app ringtone: Default -> No ringtone -> each ringtone -> Default ...
        aumid = eid[8:]
        keys = ["default", "none"] + [k for k, _, _ in ring_library()]
        cur = settings["app_rings"].get(aumid, "default")
        nxt = keys[(keys.index(cur) + 1) % len(keys)] if cur in keys else "none"
        if nxt == "default":
            settings["app_rings"].pop(aumid, None)
        else:
            settings["app_rings"][aumid] = nxt
        save_settings()
        if nxt == "none":
            bubble.send("ringstop")
        else:
            preview_ring(app_ring_key(aumid), aumid, ring_volume(aumid))
        draw()
    elif eid == "report_bug":
        app.open(bug_url())
    elif eid == "open_readme":
        app.open(REPO + "#readme")
    elif eid.startswith("support:"):
        aumid = eid[8:]
        name = all_apps().get(aumid) or wn.app_name(aumid, feed)
        app.open(support_url(aumid, name, settings["click_kinds"].get(aumid)))
    elif eid.startswith("callmute:"):
        aumid = eid[9:]
        if aumid in settings["calls_muted"]:
            settings["calls_muted"].remove(aumid)
        else:
            settings["calls_muted"].append(aumid)
            for n in notes[:10]:  # a call of that app ringing right now stops and goes away
                if n["aumid"] == aumid and n.get("ringing"):
                    end_ring(n)
                    n["unread"] = False
                    if showing is n:
                        bubble.send("hide")
        save_settings()
        draw()
    elif eid.startswith("ringvol:"):
        aumid = eid[8:]
        settings["app_ring_volumes"][aumid] = int(e.get("value") or 0)
        if e.get("kind") == "commit":
            save_settings()
            preview_ring(app_ring_key(aumid), aumid, ring_volume(aumid))
    elif eid.startswith("ringtest:"):
        aumid = eid[9:]
        preview_ring(app_ring_key(aumid), aumid, ring_volume(aumid))
        draw()
    elif eid.startswith("bell:"):
        aumid = eid[5:]
        mute_menu_for = None if mute_menu_for == aumid else aumid
        draw()
    elif eid.startswith("mute:"):
        mode, _, aumid = eid[5:].partition(":")
        set_mute(aumid, mode)
        mute_menu_for = None
        draw()
    elif eid.startswith("vol:"):
        aumid = eid[4:]
        settings["app_volumes"][aumid] = int(e.get("value") or 0)
        if e.get("kind") == "commit":
            save_settings()
            key = settings["app_sounds"].get(aumid, "default")
            if key != "none":
                play(sound_path(settings["sound"] if key == "default" else key), app_volume(aumid))
    elif eid.startswith("app:"):
        aumid = eid[4:]
        muted = settings["muted"]
        if e.get("value"):
            if aumid in muted:
                muted.remove(aumid)
        elif aumid not in muted:
            muted.append(aumid)
        save_settings()
        draw()


@app.on_message("page_open")
def on_page_open(msg):
    draw()  # unread dots stay visible while you look


@app.on_message("page_close")
def on_page_close(msg):
    # Seen now: clear the dots (and the pill marker) once the page closes.
    if any(n["unread"] for n in notes):
        for n in notes:
            n["unread"] = False
        draw()


@app.on_message("layout")
def on_layout(msg):
    global page_width
    if msg.get("target") == "page" and msg.get("width") and abs(msg["width"] - page_width) > 1:
        page_width = msg["width"]
        draw()


@app.on_message("theme")
def on_theme(msg):
    bubble.send(f"theme|{'dark' if app.dark else 'light'}|{app.accent}")
    draw()


@app.on_message("hello")
def on_hello(msg):
    bubble.send(f"theme|{'dark' if app.dark else 'light'}|{app.accent}")


@app.on_message("shutdown")
def on_shutdown(msg):
    bubble.stop()
    window.stop()
    other.close()
    for way in logins.values():
        way.quit()


threading.Thread(target=wn._shortcut_activators, daemon=True).start()  # warm the click path
threading.Thread(target=lambda: bubble.send("hide"), daemon=True).start()  # start the window early

app.every(0.35, poll)
memtrim.start()  # an idle bubble.ps1 gives its memory back
app.every(1.0, check_fenn_config)  # Fenn's settings: follow moves, margin and shape changes
check_fenn_config(force=True)


def seed_known_apps():
    """List the apps that already have notifications in Windows, so their
    sound and volume can be set before the next one arrives."""
    added = False
    for aumid in feed.apps_with_toasts():
        if aumid not in settings["known_apps"] and aumid not in settings["muted"]:
            settings["known_apps"][aumid] = wn.app_name(aumid, feed)
            added = True
    if added:
        save_settings()


def seed_click_kinds():
    """Learn how each app's clicks work (the Apps tab) from the notifications
    Windows still has, instead of waiting for each app's next one."""
    try:
        rows = feed._connect().execute(
            "select h.PrimaryId, n.Payload from Notification n join NotificationHandler h "
            "on n.HandlerId = h.RecordId where n.Type = 'toast' and n.Payload is not null "
            "order by n.ArrivalTime").fetchall()
    except Exception:
        return
    changed = False
    for aumid, payload in rows:  # oldest first: the newest of each app wins
        try:
            info = wn.parse_toast(payload.decode("utf-8", "replace") if isinstance(payload, bytes) else payload)
        except Exception:
            continue
        changed = learn_app(aumid, info) or changed
    if changed:
        save_settings()


seed_known_apps()
seed_click_kinds()
quick_update()
refresh_book()
threading.Thread(target=read_contacts, daemon=True).start()
app.every(30, draw)  # keeps "2m ago" labels fresh

_stamps = {f: os.path.getmtime(os.path.join(HERE, f)) for f in os.listdir(HERE) if f.endswith((".py", ".ps1", ".cs", ".hlsl"))}


def check_code():
    """Restarts (Fenn starts the plugin again after it exits) when its code
    changes, e.g. after a git pull, at most every 25 seconds. The bubble
    window closes with it (run's finally) and opens again."""
    for f, t in _stamps.items():
        try:
            if os.path.getmtime(os.path.join(HERE, f)) != t:
                mark = os.path.join(app.data_dir, "reloaded")
                if os.path.exists(mark) and time.time() - os.path.getmtime(mark) < 25:
                    return
                open(mark, "w").close()
                app.stop()
                return
        except OSError:
            pass


app.every(2, check_code)
app.every(5, welcome_soon)
poll()  # sets the starting point; old toasts are not replayed
draw()
try:
    app.run()
finally:
    bubble.stop()
    window.stop()
    other.close()
    for way in logins.values():
        way.quit()
