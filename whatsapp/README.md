# fennwa

The small program behind the optional WhatsApp login of the Fenn plugin
*Notifications*. It links the PC to WhatsApp like WhatsApp Web does, with the
open source library [whatsmeow](https://github.com/tulir/whatsmeow), and talks to
the plugin in JSON lines. It is not made or approved by WhatsApp, whose rules
don't allow unofficial apps.

**Licence:** GPL-3.0 (this folder only), because it contains
[libsignal](https://go.mau.fi/libsignal), which is GPL-3.0. The rest of the
plugin is a separate program under its own licence. `THIRD-PARTY.txt` lists
everything inside.

**Build** (Go 1.27.5, gives the same file everywhere):

```
set CGO_ENABLED=0
go test .
go build -trimpath -buildvcs=false -ldflags "-s -w -H windowsgui -buildid=" -o fennwa.exe .
```

The plugin only runs a file with the SHA-256 written in `whatsapp.py`.
