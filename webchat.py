"""The logins for Discord, Instagram, Messenger and Slack (optional). None of
them offers a way in for programs like this one, so webchat.cs shows their own
website in a window with a profile of its own, and you sign in there."""

import base64
import hashlib
import io
import os
import re
import shutil
import subprocess
import time
import urllib.request
import zipfile

import netlogin
import secretbox

# Microsoft's parts for showing a website (WebView2); the browser itself comes with Windows 11 and nearly every Windows 10.
PACKAGE = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.4402.50/microsoft.web.webview2.1.0.4402.50.nupkg"
SHA512 = "424rmGU0W+m74G3HM6s+MvPDZa8hGdIsU87vRgVDkzKg67q5Hp2t7quzdEXWqh1KkofUHkcgwHj2dZts1fDR0Q=="
PARTS = {"Microsoft.Web.WebView2.Core.dll": r"lib/net4\d+/Microsoft\.Web\.WebView2\.Core\.dll", "Microsoft.Web.WebView2.WinForms.dll": r"lib/net4\d+/Microsoft\.Web\.WebView2\.WinForms\.dll",
         "WebView2Loader.dll": r"(?:runtimes/win-x64/native|build/native/x64)/WebView2Loader\.dll", "LICENSE.txt": r"LICENSE\.txt"}
REFS = ("System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll", "System.Web.Extensions.dll")


class Web(netlogin.Account):
    """One network. Its key file only says that you are logged in; the login itself is in the browser profile web-<network>."""

    def __init__(self, data_dir, tell):
        netlogin.Account.__init__(self, data_dir, tell)
        self.parts = os.path.join(data_dir, "lib", "webview2")
        self.profile = os.path.join(data_dir, "web-" + self.short)
        with open(os.path.join(netlogin.HERE, "webchat.cs"), "rb") as f:
            self.exe = os.path.join(self.parts, "webchat-%s.exe" % hashlib.sha1(f.read()).hexdigest()[:10])
        if self.on and not os.path.isdir(self.profile):
            self.key = {}

    def command(self):
        if not os.path.isfile(self.exe):
            self.build()
        return [self.exe, self.data, self.net, netlogin.HERE]

    def heard(self, m):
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

    def ended(self):
        if not self.on:         # logged out, or never logged in: nothing of it stays
            for _ in range(20):
                shutil.rmtree(self.profile, ignore_errors=True)
                if not os.path.isdir(self.profile):
                    break
                time.sleep(0.5)     # the browser is still closing its files

    def installed(self):
        return all(os.path.isfile(os.path.join(self.parts, f)) for f in PARTS if f.endswith(".dll"))

    def install(self):
        if self.installed():
            return
        with urllib.request.urlopen(urllib.request.Request(PACKAGE, headers={"User-Agent": "python"}), timeout=60) as r:
            data = r.read(64 << 20)
        if base64.b64encode(hashlib.sha512(data).digest()).decode() != SHA512:
            raise ValueError("The downloaded file wasn\u2019t the expected one")
        z = zipfile.ZipFile(io.BytesIO(data))
        os.makedirs(self.parts, exist_ok=True)
        for name, where in PARTS.items():
            found = next((n for n in z.namelist() if re.fullmatch(where, n)), None)
            if not found:
                raise ValueError("The downloaded file had other contents than expected")
            with open(os.path.join(self.parts, name + ".new"), "wb") as f:
                f.write(z.read(found))
            os.replace(os.path.join(self.parts, name + ".new"), os.path.join(self.parts, name))

    def build(self):
        """Compiles webchat.cs with the compiler that comes with Windows, once per version of it."""
        base = os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Microsoft.NET", "Framework64", "v4.0.30319")
        tmp = self.exe[:-4] + "." + self.short + ".new.exe"
        args = [os.path.join(base, "csc.exe"), "-nologo", "-target:winexe", "-optimize+", "-platform:x64", "-warn:0", "-out:" + tmp]
        args += ["-r:" + os.path.join(base, r) for r in REFS] + ["-r:" + os.path.join(self.parts, f) for f in PARTS if f.endswith("Core.dll") or f.endswith("Forms.dll")]
        try:
            r = subprocess.run(args + [os.path.join(netlogin.HERE, "webchat.cs")], capture_output=True, timeout=90, creationflags=0x08000000, cwd=self.parts, stdin=subprocess.DEVNULL)
        except subprocess.SubprocessError:
            raise OSError("it could not be compiled")
        if r.returncode or not os.path.isfile(tmp):
            raise OSError("it could not be compiled")
        os.replace(tmp, self.exe)
        for f in os.listdir(self.parts):
            if f.startswith("webchat-") and f.endswith(".exe") and f != os.path.basename(self.exe) and ".new" not in f:
                try:
                    os.remove(os.path.join(self.parts, f))
                except OSError:
                    pass


class Discord(Web):
    net, short, host = "Discord", "discord", "discord.com"


class Instagram(Web):
    net, short, host = "Instagram", "instagram", "instagram.com"


class Messenger(Web):
    net, short, host = "Messenger", "messenger", "facebook.com"


class Slack(Web):
    net, short, host = "Slack", "slack", "slack.com"
