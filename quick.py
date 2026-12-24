"""Builds and runs quick.exe, the search bar's window (quick.cs), and talks to it."""

import base64
import hashlib
import os
import subprocess
import sys
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
NO_WINDOW = 0x08000000
REFS = ["System.dll", "System.Core.dll", "System.Drawing.dll", "Accessibility.dll", "System.Windows.Forms.dll", "System.Xaml.dll", "System.Runtime.dll",
        "System.Runtime.WindowsRuntime.dll", "System.Runtime.InteropServices.WindowsRuntime.dll"]
WPF = ["PresentationFramework.dll", "PresentationCore.dll", "WindowsBase.dll", "UIAutomationClient.dll", "UIAutomationTypes.dll"]
WINMD = ["Windows.Foundation.winmd", "Windows.Graphics.winmd", "Windows.UI.winmd", "Windows.System.winmd"]
# name -> (modifiers, key) as Windows wants them: Alt 1, Ctrl 2, Shift 4, Win 8
KEYS = {"Alt+S": (1, 0x53), "Alt+C": (1, 0x43), "Alt+Q": (1, 0x51), "Ctrl+Space": (2, 0x20), "Ctrl+Shift+Space": (6, 0x20), "Alt+Space": (1, 0x20)}
FS, RS = "\x1f", "\x1e"


def e64(s):
    return base64.b64encode((s or "").encode("utf-8")).decode("ascii")


def d64(s):
    try:
        return base64.b64decode(s).decode("utf-8", "replace")
    except ValueError:
        return ""


def table(rows):
    """Rows of texts as one word. The separators can't come from a chat's name."""
    return e64(RS.join(FS.join(str(x or "").replace(FS, " ").replace(RS, " ") for x in r) for r in rows))


def build(data_dir):
    """Compiles quick.cs into <data>/bin/quick-<hash>.exe, once per version of it."""
    with open(os.path.join(HERE, "quick.cs"), "rb") as f:
        tag = hashlib.sha1(f.read()).hexdigest()[:10]
    bindir = os.path.join(data_dir, "bin")
    os.makedirs(bindir, exist_ok=True)
    exe = os.path.join(bindir, "quick-%s.exe" % tag)
    if os.path.exists(exe):
        return exe
    windir = os.environ.get("WINDIR", r"C:\Windows")
    base = os.path.join(windir, "Microsoft.NET", "Framework64", "v4.0.30319")
    if not os.path.exists(os.path.join(base, "csc.exe")):
        raise RuntimeError("Windows' C# compiler (.NET Framework 4) is missing")
    tmp = os.path.join(bindir, "quick-%s.new.exe" % tag)
    args = [os.path.join(base, "csc.exe"), "-nologo", "-target:winexe", "-optimize+", "-platform:x64", "-warn:0", "-out:" + tmp]
    args += ["-r:" + os.path.join(base, r) for r in REFS] + ["-r:" + os.path.join(base, "WPF", r) for r in WPF]
    args += ["-r:" + os.path.join(windir, "System32", "WinMetadata", m) for m in WINMD]
    r = subprocess.run(args + [os.path.join(HERE, "quick.cs")], capture_output=True, timeout=120, creationflags=NO_WINDOW, cwd=bindir)
    if r.returncode != 0 or not os.path.exists(tmp):
        sys.stderr.write("quick search: compile failed\n%s\n" % r.stdout.decode("mbcs", "replace")[-1500:])
        raise RuntimeError("the search bar could not be compiled")
    os.replace(tmp, exe)
    for name in os.listdir(bindir):
        if name.startswith("quick-") and name.endswith(".exe") and name != os.path.basename(exe):
            try:
                os.remove(os.path.join(bindir, name))
            except OSError:
                pass
    return exe


class Window(object):
    """quick.exe while the search is switched on. `got(line)` runs on another thread."""

    def __init__(self, data_dir, got):
        self.data_dir, self.got = data_dir, got
        self.lock = threading.RLock()
        self.proc = None
        self.on = False
        self.first = list     # what a new one is told first: asked for at that moment, so nothing is out of date
        self.fails = []
        self.busy = False

    def start(self, first):
        with self.lock:
            self.first, self.on = first, True
            if self.proc:
                for line in first():
                    self.send(line)
            elif not self.busy:
                self.busy = True
                threading.Thread(target=self._run, daemon=True).start()

    def stop(self):
        with self.lock:
            self.on = False
            p, self.proc = self.proc, None
        if p:
            try:
                p.stdin.write(b"quit\n")
                p.stdin.close()
            except (OSError, ValueError):
                pass

    def send(self, line):
        with self.lock:
            try:
                self.proc.stdin.write((line + "\n").encode("ascii"))
                self.proc.stdin.flush()
            except (OSError, ValueError, AttributeError):
                pass

    def _run(self):
        p = None
        try:
            exe = build(self.data_dir)
            with self.lock:
                if not self.on:
                    return
                p = self.proc = subprocess.Popen([exe, HERE], stdin=subprocess.PIPE, stdout=subprocess.PIPE, creationflags=NO_WINDOW)
                for line in self.first():       # (whatever changed while it was starting is in here)
                    self.send(line)
        except (OSError, RuntimeError, subprocess.SubprocessError) as e:
            self.got("failed|" + e64(str(e)))
            return
        finally:
            self.busy = False
        for raw in p.stdout:
            line = raw.decode("utf-8", "replace").strip()
            if line:
                self.got(line)
        p.wait()
        with self.lock:
            if self.proc is not p:
                return                       # switched off
            self.proc = None
            now = time.time()
            self.fails = [t for t in self.fails if now - t < 120] + [now]
            if len(self.fails) > 3:
                self.got("failed|" + e64("it keeps stopping"))
                return
        time.sleep(1.5)
        with self.lock:
            if self.on and self.proc is None and not self.busy:
                self.busy = True
                threading.Thread(target=self._run, daemon=True).start()
