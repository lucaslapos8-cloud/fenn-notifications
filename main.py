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
import os
import re
import subprocess
import sys
import threading
import time
import urllib.parse

import deeplinks
import fenn
import memtrim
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
            "calls_muted": []}  # apps whose calls are off: no bubble, no ringtone (still in the history)
settings = {**DEFAULTS, **(app.load("settings", {}) or {})}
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
    hint = (inp["hint"] or "Reply") if inp else ""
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


TAB_NAMES = ["Bubble", "Options", "Sounds", "Calls", "Apps"]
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
        parts += option_settings()
    elif settings_tab == 2:
        parts += sound_settings()
    elif settings_tab == 3:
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
            if showing in gone:
                bubble.send("hide")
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
        oid, _, text = arg.partition("|")
        n = find(oid)
        inp = reply_input(n) if n else None
        if n and inp:
            text = base64.b64decode(text).decode("utf-8", "replace")
            acts = n["info"]["actions"]
            act = (next((a for a in acts if a["input"] == inp["id"]), None)
                   or next((a for a in acts if "reply" in (a["arguments"] + a["content"]).lower()), None))
            if act:
                run_action(n, act, {inp["id"]: text})
            else:
                app.log(f"{n['app']}: no send action for the reply box", "warn")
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
poll()  # sets the starting point; old toasts are not replayed
draw()
try:
    app.run()
finally:
    bubble.stop()
