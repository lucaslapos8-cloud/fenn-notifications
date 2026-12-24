# Notifications for Fenn

Windows notifications pop out of Fenn's island instead of the corner of the
screen. Click one to open the chat it came from, reply right in the bubble,
take calls, and keep a messages-style history in the island.

> **New in 1.6.0:** press **Alt+S** to find any chat, open it or write to it ·
> replies in the bubble say whether they were sent · a **welcome window** with
> everything the plugin can do · three ways to send: through **Beeper**
> (recommended), only through your own apps, or with optional logins.
> The logins are unofficial and at your own risk; the Telegram one uses the
> Telegram API. See [Privacy and network](#privacy-and-network).
>
> **New in 1.5.0:** a redesigned, macOS-style bubble with an **Options** menu ·
> the reply field opens on hover · older messages of a chat **stack** under it ·
> **Glass** bends light and is live, so is Tinted (Windows 11) · Solid is true
> black · quiet while a virtual machine is in front.
>
> **New in 1.4.3:** delete a single message from the history with its **x**.
>
> **New in 1.4.2:** much lighter while idle: about 40 MB less in Task Manager.
>
> **New in 1.4.1:** the bubble no longer blinks under Fenn's pill when the
> pill is always on top and doesn't auto-hide.
>
> **New in 1.4.0:** every notification opens its own chat, however old and
> however often clicked · apps come up instantly · Discord chats open through
> Windows' notification center or Discord's quick switcher · an **Apps** tab
> shows how each chat app opens · **Report a bug** and **Help** buttons.
> Coming from 1.3.1? Calls, ringtones and WhatsApp replies arrived in 1.3.2.
> See the [changelog](#changelog).

## Contents

- [Quick start](#quick-start)
- [What it does](#what-it-does)
- [Quick search](#quick-search)
- [Opening the right chat](#opening-the-right-chat)
- [App notes (Discord, Beeper, WhatsApp, ...)](#app-notes)
- [Settings](#settings)
- [Known limits](#known-limits)
- [Report a bug or ask for an app](#report-a-bug-or-ask-for-an-app)
- [Privacy and network](#privacy-and-network)
- [How it works (for developers)](#how-it-works-for-developers)
- [Requirements and install](#requirements-and-install)
- [Changelog](#changelog)

## Quick start

After the installation a **welcome window** shows what the plugin does and asks for
the main choices: the look, the sounds, the search shortcut, and how messages are
sent (through Beeper, through your own logins, or only through your own apps). It
comes up once more after an update that has something new to show. It reads no
chat lists before you are through or skip it. **Options > Welcome tour** shows it again.

1. Install it from Fenn's plugin list (**Install in Fenn**), or by hand (see
   [Requirements and install](#requirements-and-install)).
2. Open the plugin's page in Fenn (click its tile). The settings are below
   the notification list, in tabs: **Bubble · Search · Options · Sounds · Calls · Apps**.
3. **No double pop-ups:** in **Options**, turn on **Hide Windows banners**.
   Windows then stops showing its own banner in the corner; notifications
   still reach the notification center, where the plugin reads them.
4. **Using Discord?** Read [Discord](#discord) below: it behaves differently
   from other apps, and one option (**quick switcher**) is off by default.
5. Something not working? **Options > Report a bug**.

## What it does

- **Quick search:** press **Alt+S** (another shortcut in the **Search** tab) and
  a search bar drops out of the island. Type a name: **Enter** opens the chat,
  **Tab** writes a message to it, **Esc** closes. See [Quick search](#quick-search).
- **The bubble:** a small bubble grows out of Fenn's pill with the sender's
  photo (the app's icon on it), the name and the message, then shrinks back
  after a few seconds. **Click** it to open the chat. **Hover** to keep it
  open and get the **reply field**. **Options** has the app's own buttons (e.g.
  *Mark as Read*, or WhatsApp's *Mute chat for 8 hours*). The small arrow opens
  the message with all of them listed, and **...** there mutes the app.
  Older unread messages of the same chat wait **under the bubble**: click their
  edge (or *+2 more*) to lay them out, and any of them to open it, or its
  **✕** to delete it.
  **Right-click** or **✕** to dismiss.
- **Replies** go the best way there is (**Search > Send with**): through Beeper or
  a login if you have one for that chat, else through the notification's own reply
  field, else through the app itself while its window stays unseen (Discord if you
  switched that on, Instagram). The bubble says *Sending*, then *Sent*. If it
  didn't work it says why and keeps your text, and the keyboard goes back to the
  window you were in. An answer is only offered when the exact chat is certain.
- **Calls** from any app (WhatsApp, Phone Link, Beeper, ...) show as calls: a
  green phone with the app's icon, the caller's name, and **Accept**,
  **Decline** and **Mute** in the bubble and in the list. Mute silences only
  that call. Optional **ringtones**: each app's own, Windows' or your own file.
- **History** like a messages list: one row per sender with their photo, the
  latest message, the time and an unread dot. The arrow on a row shows that
  sender's older messages. **Every message stays clickable**, however old.
  The **x** at the end of a message deletes just that one (the broom clears
  them all).
- **Sounds:** your own notification sound instead of Windows', a sound and
  volume per app, and **mute an app** for 15 minutes, 1 hour or until you
  unmute. Muted apps still go into the history.
- **Unread marker** in Fenn's clock pill (a dot or a count), or Fenn's own badge.
- **Looks:** Tinted (four strengths), Glass or Solid, in five sizes (XS to XL).
  **Glass** is modelled on Apple's Liquid Glass: the rim bends what is behind it
  and catches the light, and the tint adapts to how bright it is there. On
  Windows 11, Glass and Tinted are live: they move with what is behind them.
  **Solid** is true black in the dark theme, for OLED screens.
  Layout, menus and corners follow Apple's macOS notifications.
  The bubble follows Fenn's notch settings (position, monitor, shape, auto-hide).
- Stays quiet over full-screen games, videos and presentations (optional).
- Notifications you dismiss in Windows disappear here too.

## Quick search

- **Which chats:** WhatsApp's, Telegram's and Discord's own apps are read
  directly (Telegram and Discord while they run). With Beeper on this PC, every chat of the apps
  connected in it too (Instagram, Snapchat, ...); a chat both have
  shows once. Other apps don't give out their chat list: of those it knows the
  chats whose notifications came by since the search was switched on.
- **Where they open:** in their own app or in Beeper (**Search > Open chats
  in**), and **Shift+Enter** opens the other one. WhatsApp groups and Snapchat
  can't be opened directly from outside, so those open in Beeper.
- **Finding:** accents don't matter (*ziga* finds *Žiga*), first letters of
  first and last name in any order, people inside of groups, and phone numbers.
  The chats you use most come first.
- **Keys:** arrows to choose, Enter to open, Ctrl+1, 2, ... for the app buttons
  (**Unread** is the first).
- **Sending:** Tab on a chat, or type *send* and choose the person after the
  message. How it gets there depends on the app:
  - **WhatsApp** and **Telegram** (direct chats, and Telegram's own list) and
    **Instagram** (its app from the Microsoft Store, signed in; the chats Beeper
    knows) send it themselves while their window stays unseen. Send is only
    pressed when the app itself confirms the chat and its field holds exactly
    your text; otherwise nothing is sent and the app opens for you to check.
  - **Apps whose notification has a reply field** (Teams and others) get it as a
    reply, while Windows still has the notification.
  - **Discord** opens at the chat with your text copied: paste it with Ctrl+V.
    **Search > Send in Discord unseen too** (off) makes it send like the ones
    above. Discord's rules don't allow programs to act for a normal account, and
    it can close accounts for it: your decision, at your own risk.
  - Other apps open with your text copied.
  - **Beeper**, if you allow it once (**Search > Allow in Beeper**), sends to
    every chat it has. **Disconnect** takes it back.

## Opening the right chat

A click on a message (in the bubble or the history) tries, in this order:

| | Step | Used for |
|---|---|---|
| 1 | **The app's chat link**, worked out from the app's own data | Beeper |
| 2 | **Windows' notification center**: the plugin opens it for a moment and clicks the notification, like you would | Apps whose notifications don't say which chat (Discord), and already-clicked ones of apps that forget them |
| 3 | **The notification's own click data**, sent the way Windows does | Most apps: WhatsApp, Telegram, Teams, Signal, Slack, ... |
| 4 | **Discord's quick switcher** (Ctrl+K, name or #channel, Enter), *option, off by default* | Discord messages Windows no longer has |
| 5 | **The app itself**, or a list the chat is in (Discord: Direct Messages) | Anything the steps above can't reach |

Whatever happens, the app's window comes up **at once**: out of the tray, the
taskbar or from behind other windows, without starting a second copy. An app
that isn't running is started and brought up as soon as its window appears.

The **Apps** tab shows how this works for each chat app you use:
**green** = the exact chat every time, **yellow** = the exact chat while
Windows still has the notification, **orange** = the app only.

## App notes

| App | Click opens | Notes |
|---|---|---|
| **WhatsApp** | the exact chat | Replies from the bubble are sent directly. Its ringtone is used for calls. |
| **Telegram, Teams, Signal, Slack, most others** | the exact chat | Their notifications carry the chat. |
| **Beeper** | the exact chat, every time | Found in Beeper's local database (read-only), opened with Beeper's own chat link. |
| **Phone Link** | the conversation / call | Calls show the caller and Accept/Decline. |
| **Discord** | see below | Discord needs extra care. |

### Discord

Discord's notifications don't say which chat they're from, so only Windows'
own click can open the exact chat. The plugin does that click for you in the
notification center (**Options > Open the exact chat through Windows'
notification center**, on by default). But:

- **DMs:** Discord deletes a DM's notification from Windows after about
  **2.5 seconds**. Click the bubble quickly and the exact DM opens; later
  clicks open the **Direct Messages list** (newest DM on top).
- **Server messages** stay in Windows until clicked, so the first click opens
  the exact channel; later clicks open Discord.
- **Quick switcher (optional, off by default):** turn on **Options > Open
  Discord chats through Discord's quick switcher** and later clicks open the
  exact chat too: the plugin presses Ctrl+K in Discord, types the sender's
  name (a DM) or `#channel` (a server message) and presses Enter, but only
  after checking that Discord's switcher has the text and the highlighted
  result is that chat. Any doubt and it stops (Esc) instead of guessing.
  - Channel names used in several of your servers (like `#general`) can't be
    told apart: it stops and opens Discord.
  - A bot or app posting inside someone else's DM (e.g. Wordle via /share)
    is titled with its own name, so its own DM opens.
  - If Discord moves focus at the wrong moment, the typed name can end up as
    **unsent** text in the open chat's message box. Enter is never pressed
    then; just delete the text.

## Settings

**Bubble:** pop out when one arrives · collapse after 4/6/10/20 s · look
(Solid, Glass, Tinted) and tint strength · size XS-XL · unread marker (dot,
count or Fenn's badge) and how long it shows.

**Options:**
- **Sender photos** (Beeper: from its local contact list)
- **Color emoji** in the bubble (Twemoji pictures, downloaded once each)
- **Also pop out over full-screen apps and games**
- **Stay quiet while a virtual machine is in front** (on): while a VM's window
  (QEMU, so also reims-go's macOS, VMware, VirtualBox, Hyper-V) is the one in
  front, new notifications go into the history already read, with no bubble,
  sound or ringing: the system inside shows its own. Back on Windows, they pop
  out again.
- **Open the exact chat through Windows' notification center** (on)
- **Open Discord chats through Discord's quick switcher** (off)
- **Hide Windows banners**: only the island shows notifications. Switching it
  off restores the banners for exactly the apps it changed. If an app keeps
  showing banners, sign out and in once, or turn on Do not disturb.
- **Report a bug** and **Help** buttons

**Sounds:** play a sound with each notification · the sound (Windows' or your
own MP3/WAV, dropped on the page) · volume · mute Windows' own notification
sounds (alarms and calls keep ringing) · per app: mute (15 min, 1 hour, until
unmuted), its own sound and volume.

**Calls:** ring for incoming calls (off by default) · ringtone (the app's own,
Windows' or your own MP3/WAV/M4A) · volume · ring for 20 s to 1 min · per app:
calls on/off (off = no bubble, no ringtone, still in the history), its own
ringtone and volume. For a quieter app, use its volume slider.

**Apps:** each chat app that has sent a message and how a click opens it, with
**Request support** for apps that can't open the exact chat every time.
**Show all apps** lists the non-chat apps too (without **Request support**:
they have no chat to open).

## Known limits

- **Discord DMs** open exactly only within about 2.5 seconds, or with the
  quick-switcher option; see [Discord](#discord).
- **Apps whose notifications don't name the chat** (like Discord) open the
  exact chat only while Windows still has the notification. The plugin
  then shows the notification center for about a second, moves the mouse
  pointer there and back, and presses Win+N. A Windows update that changes
  the notification center can make this miss; clicks then open the app.
- **Apps that forget a notification after one click** (many Electron apps)
  open the exact chat again only while another notification of that chat is
  left, unless they have a helper (Beeper does).
- If Beeper changes its database in an update, Beeper clicks fall back to
  the steps above.
- Apps with notifications switched off in Windows Settings don't reach the
  island. Turn them back on (banners can stay off).
- On Windows 10 and in energy saver, Glass and Tinted show a snapshot from when
  the bubble opened (video behind it doesn't move in the blur). So does Tinted
  with transparency effects off, over Remote Desktop or with a contrast theme.
- Live Glass follows app windows and the desktop. Apps that block screenshots
  (and maybe some animated wallpapers) stay as they were when the bubble opened.
- On mixed-DPI multi-monitor setups the bubble can sit a few pixels off on a
  secondary monitor.

## Report a bug or ask for an app

- **Bug:** **Options > Report a bug** opens a new GitHub issue with the plugin
  and Windows version filled in. Or open one at
  [github.com/lucaslapos8-cloud/fenn-notifications/issues](https://github.com/lucaslapos8-cloud/fenn-notifications/issues).
  Fenn's log (`%APPDATA%\Fenn\fenn.log`, lines with `[plugin:notifications]`)
  helps; check it for names or message text before pasting.
- **An app that doesn't open the exact chat:** **Apps > Request support**
  opens an issue with that app's name and id filled in. Nothing is sent until
  you submit it yourself. If the app has a "Copy link" option for chats,
  mention what such a link looks like (with names and numbers replaced).

## Privacy and network

- The plugin keeps message text in memory only and never writes it to disk (the
  website logins below have a browser cache of their own). The data
  folder (`FENN_DATA_DIR`) holds settings, cached app icons and an empty
  `reloaded` marker (the plugin restarts itself when its files change, at
  most every 25 seconds).
- **Island Search** (our other plugin, if installed) can ask this one for the chat
  list and to send a message, over a pipe on this PC. It needs a key that is in
  `link.json` in the data folder, which only your Windows user can read.
- Without a login there are only two kinds of downloads, both cached in the data folder: a
  notification's picture when an app sends it as a web address, and color
  emoji from `cdn.jsdelivr.net/gh/jdecked/twemoji` (only the emoji's code is
  sent, never the message; switch off **Color emoji** to skip it).
- **Beeper**, read-only from `%APPDATA%\BeeperTexts\index.db`: sender photos
  (contacts; switch off **Sender photos** to skip) and, on a click, the
  messages from around the notification's arrival time, the chat list and the
  chat members' names, to find the chat. Nothing is copied or sent; Beeper's
  sign-in data is never read.
- **Telegram login**, only if you log in under **Search**. This plugin uses the
  Telegram API; it is unofficial and not made or approved by Telegram.
  - You log in with a code your phone scans and, if your account has one, your
    second password, which is used once and never saved. You need your own
    `api_id` and `api_hash` from [my.telegram.org](https://my.telegram.org).
  - The login **gives access to your whole account**. It is kept in
    `telegram.key` in the data folder, encrypted by Windows for your user
    account. Other programs running as you could still misuse it. **Log out**
    in Search, or on your phone under Settings > Devices ("Fenn Notifications").
  - It connects only to Telegram's servers, reads the chat list (names, user
    names, phone numbers, the last message; in memory only), fetches the small
    pictures of chats you see (kept in `telegram-faces`, deleted when you log
    out) and sends what you send. It never marks anything as read, never writes
    on its own, and nothing is used for AI training.
  - The first login downloads the open source library Telethon and three small
    ones it needs (1 MB) from `files.pythonhosted.org`, checked by SHA-256.
  - Telegram says accounts that log in through unofficial apps are put under
    observation, and it bans for spam. You use this at your own risk.
- **WhatsApp login**, only if you log in under **Search**. It is unofficial and not
  made or approved by WhatsApp. **WhatsApp's rules don't allow unofficial apps,
  and it can restrict or ban your number for using one**, more likely with a new
  number or when you write to people who don't know you. At your own risk;
  Beeper or your WhatsApp app are the safer ways.
  - It links this PC like WhatsApp Web, with a code your phone scans. The login
    **opens all your chats**. Its keys are in `whatsapp.keys` in the data folder,
    encrypted by Windows for your user account; other programs running as you
    could still misuse them. **Log out** in Search, or on your phone under
    Settings > Linked devices ("Fenn Notifications").
  - `whatsapp.keys` also holds your chats' names, numbers, times and unread
    counts, encrypted. Message texts are never written to disk. Pictures of chats
    you see are kept in `whatsapp-faces`. Logging out deletes all of it.
  - It connects only to WhatsApp's servers. It never marks anything as read,
    never shows you as online, never writes on its own, only sends to chats you
    already have, and stops at 15 messages a minute.
  - The first login downloads its program (`fennwa.exe`, 5 MB) from this
    plugin's GitHub releases, checked by SHA-256. Its source is in
    [`whatsapp/`](whatsapp), under the GPL-3.0; the rest of the plugin is MIT.
- **Discord, Instagram, Messenger and Slack logins**, only if you log in under
  **Search**. Unofficial, and not made or approved by any of them. **Discord's
  and Meta's rules don't allow programs that act for a normal account; they can
  lock or ban accounts for it.** With a work account in Slack, ask your company
  first. At your own risk.
  - `webchat.cs` shows the network's **own website** (for Messenger
    facebook.com) with Windows' web view. You sign in there yourself; the plugin
    never sees your password. No official app is imitated and the page isn't
    changed.
  - The login **opens your whole account**. It stays in a browser profile of its
    own (`web-<network>` in the data folder); other programs running as you could
    misuse it. As in any browser, the website keeps cookies and a cache there,
    which can hold messages. **Log out** deletes that profile; the network may list the login
    for a while longer, so end it in its settings too.
  - While it works, the website runs in an unseen window for up to three minutes
    after the last use, with a few hundred MB of memory. The network may show you
    as online then. The chat you write to is opened, so its messages may be marked
    as read; other chats aren't opened on purpose.
  - It reads the chat list the page shows (names, last line, pictures; in memory
    only, pictures in `<network>-faces`) and sends what you send: at most 10
    messages a minute, only after checking that the right chat is open and the
    field holds exactly your text.
  - The first login downloads Microsoft's WebView2 parts (10 MB) from
    `api.nuget.org`, checked by SHA-512.
- **Quick search** reads Beeper's chat list from the same file: names, members,
  the last message's text (switch it off in **Search**), and how often you open
  a chat. Once you allowed Beeper, it also asks it for user names and phone
  numbers, which the links into WhatsApp and Telegram need. From **WhatsApp's own
  app** it reads names, phone numbers, times and unread counts in the app's local
  database (its messages are encrypted there and are left alone, like its keys
  and sign-in); from **Telegram's** and **Discord's own apps** the chat list their
  windows offer to screen readers. Each can be switched off. All of that stays in memory. For
  other apps it writes the chat's
  name, the app and what a click needs to `chat-list.json` in the data folder,
  never a message; **Forget** deletes it. The bar takes pictures of what is
  behind it like the bubble does, only while it is open.
- **Sending** and opening through Beeper use its own interface on this PC
  (`http://localhost:23373`), only after you allowed it on Beeper's page. The
  key for it is stored encrypted for your Windows account (`beeper.key`).
- **The Glass and Tinted looks** need the picture behind the bubble: a photo of
  that part of the screen when it opens and, for Glass on Windows 11, live
  pictures of the app windows there while it is out. They stay in memory, only
  the part behind the bubble is read, and nothing is saved or sent. Solid takes
  no pictures.
- **App ringtones** are looked up in the app's install folder (read-only); one
  inside an Electron app's `app.asar` is copied into the cache.
- **Sending through WhatsApp, Telegram, Instagram or Discord** uses their own windows the
  way a screen reader does: it fills their text field and presses their Send
  button. Instagram and Discord only take typed text, so their unseen window
  gets the keyboard for a moment, while the bar says "Sending".
  The window is see-through meanwhile, and goes back into the tray after it.
- **Keyboard and mouse:** only on your click, and only for the
  notification-center click (Win+N, a click on the notification, the pointer
  put back) and Discord's quick switcher (Ctrl+K, the name, Enter, Esc).
- **Hide Windows banners** writes `ShowBanner` values under
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings`;
  **Mute Windows' own notification sounds** sets the sound events under
  `HKCU\AppEvents\Schemes\Apps\.Default` to "(None)". Both are undone when
  switched off.
- **Report a bug** and **Request support** only open a page in your browser;
  they send nothing themselves.

## How it works (for developers)

- **Reading:** polls Windows' notification database
  (`%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db`) read-only,
  a few times a second. Toasts that fill in their text from data (Phone Link's
  calls) get their values from its NotificationData table.
- **The bubble** is a separate, focus-free WPF window (`bubble.ps1`) drawn
  over Fenn's pill, so Fenn's notch never opens or pins. While it is out, a
  low-level mouse hook routes clicks on it to the bubble only. It also does the
  notification-center click and the quick switcher (UI Automation, `ncclick`
  and `qswitch` commands).
- **The live blur** (`liveblur.cs`, compiled on your PC when the bubble starts)
  is a click-through window right under the bubble, filled by Windows' own
  compositor (`CreateHostBackdropBrush`). The graphics card blurs what is
  behind it; nothing is captured. If it can't start, the snapshot stays.
- **Glass** (`glass.hlsl`, a pixel shader): a flat sheet with a convex squircle
  rim, refracted with Snell's law at an index of 1.5, a slightly different one
  for red and blue (the faint colour fringe), and a highlight where the rim faces
  the light. `liveglass.cs` feeds it: the app windows behind the bubble through
  Windows.Graphics.Capture, at most 90 times a second, only while it is out.
- **Quick search:** `quick.cs` is the bar (WPF for the text, Direct3D for the
  glass in `quick.hlsl`), compiled on your PC by `quick.py`; `chats.py` finds
  the chats, `beeperapi.py` talks to Beeper, `webchats.py` and `leveldb.py` read
  WhatsApp's list.
- **Logins:** `netlogin.py` is the common part; each network runs as a program of
  its own that ends when it isn't needed. `telegram.py` and `tgclient.py` use the
  Telegram API through Telethon, `whatsapp.py` starts the Go program in
  [`whatsapp/`](whatsapp) (GPL-3.0), and `webchat.py`, `webchat.cs` and
  `webnets.js` show a network's own website. `secretbox.py` encrypts the keys
  (DPAPI), `qr.py` draws the codes.
- **Clicks** go to the app's toast activator (found through its package
  manifest or Start menu shortcut), a protocol link, or a packaged-app launch,
  with the notification's arguments and any reply text. The app's main window
  is found through its install folder and brought to the front directly.
- **Calls** are recognised by the toast's call scenario or ringtone, call
  buttons, a call tag, or words like "Incoming call". Ringtones play in the
  bubble window (WPF MediaPlayer).
- **Memory:** `memtrim.py` gives the plugin's and the bubble's idle memory back
  to Windows after 30 quiet seconds (`EmptyWorkingSet`); Windows hands it
  straight back when a notification comes in.
- **Helpers for more apps** live in `deeplinks.py`:
  - `HELPERS`: exact chat links, tried first (Beeper);
  - `FALLBACKS`: a link that gets close, used when nothing exact works
    (Discord's Direct Messages list);
  - `SWITCHERS`: what to type into an app's quick switcher (Discord).

  Each takes the notification (app id, title, text, arrival time), only
  reads, and returns None when unsure. List it under the app's
  AppUserModelID.

## Requirements and install

- Windows 10 2004 or later, or Windows 11
- Python 3.8+ (Fenn offers to download it if it's missing), standard library only
- Windows PowerShell 5.1, which ships with Windows

Use **Install in Fenn** on the marketplace listing, or by hand:

```powershell
git clone https://github.com/lucaslapos8-cloud/fenn-notifications.git "$env:APPDATA\Fenn\plugins\notifications"
```

To update by hand, replace the files in that folder (or `git pull`); the
plugin restarts itself.

## License

MIT, see [LICENSE](LICENSE). `fenn.py` is Fenn's plugin helper (MIT, © The
Nook contributors). Color emoji are [Twemoji](https://github.com/jdecked/twemoji)
graphics (CC-BY 4.0, © Twitter, Inc. and other contributors), downloaded at runtime.

## Changelog

**1.7.0**
- **Works together with our Island Search plugin:** with both installed there is one bar
  for everything. Alt+S opens it right at the messages, and it sends the way you
  chose here. Without it nothing changes.
- **The search stays above the island.** Fenn sometimes put its own window in front
  of the search bar.
- **The unread dot stays on the island,** under an open search, and keeps its place.
- **It comes out of the island like the bubbles do:** from its exact shape and place
  (left, centre, right, any monitor, size and length, also while music makes it longer),
  and back into it. With Fenn's notch shape the bar is a notch too.

**1.6.0**
- **Quick search:** a shortcut (Alt+S) drops a search bar out of the island that
  finds any chat, opens it, and can send a message: through WhatsApp, Telegram or
  Instagram themselves without a login, through Discord if you switch it on, or
  through Beeper.
- **Three ways to send**, for the search and for replies in the bubble: Beeper
  (recommended), your own logins, or only your own apps. What the chosen way
  doesn't have goes through the apps themselves.
- **WhatsApp login** (optional, against WhatsApp's rules, off until you accept the
  risk and log in): every chat and group in the search, and sending while
  WhatsApp is closed.
- **Logins for Discord, Instagram, Messenger and Slack** (optional, at your own
  risk): you sign in on the network's own website in a separate window, and the
  search reads and writes there, unseen.
- **Better replies in the bubble:** it says whether the message was sent, keeps
  your text if it wasn't, gives the keyboard back, and also works for some apps
  whose notifications have no reply field. A message that arrives while you are
  writing waits and no longer wipes your text.
- **Telegram login** (optional, unofficial, off until you log in): every chat with
  its picture in the search, and sending while Telegram is closed.
- **Welcome window** after the installation and after this update, with previews,
  the main choices and everything else the plugin can do.

**1.5.1**
- Fixed: with Fenn's **Notch** shape and the Glass look, the bubble's edge ran
  straight up at the top corners. It curves out into the screen edge now, like
  Fenn's own notch.

**1.5.0**
- New: **a macOS-style bubble.** Layout, menus and corners follow Apple's macOS
  notifications: the close button sits on the corner, **Options** opens a glass
  menu with all of the app's own buttons (up to five, it used to be one), and
  the small arrow opens the whole message with everything listed.
- New: **reply on hover.** The reply field opens when you point at a message,
  and a half-written reply keeps the bubble open for a while.
- New: **stacks.** Older unread messages of the same chat wait under the bubble;
  click their edge (or **+2 more**) to lay them out, one of them to open it, or
  its **x** to delete it.
- New: **Glass bends light**, modelled on Apple's Liquid Glass, and its tint
  adapts to the background. Buttons and menus are glass too.
- New: **live blur** on Windows 11 for Glass and Tinted. Glass also shows Fenn's
  own panel when it is open.
- New: **Solid is true black** in the dark theme, for OLED screens.
- New: **quiet while a virtual machine is in front** (Options, on by default).
- New motion: springs that keep their momentum, and everything in the bubble
  moves as one piece.
- **+N more** counts the unread messages of that chat, not of every app; muting
  from the bubble moved into the **...** menu.
- Fixed: a longer second message was cut off in an open bubble.

**1.4.3**
- New: **delete a single message.** Every message in the history has a small
  **x** at the end of its line that deletes just that one; the broom still
  clears them all.
- Fixed: with **Show all apps** on, the Apps tab offered **Request support**
  for apps that aren't chat apps (launchers, editors, ...) and have no chat
  to open. Only chat apps show it now, and Instagram counts as one.

**1.4.2**
- Much lighter while idle: the plugin and its bubble window give memory they
  aren't using back to Windows after 30 quiet seconds. In Task Manager it
  drops from about 40 MB to about 5 MB; the bubble shows just as fast.

**1.4.1**
- Fixed: with Fenn's pill **always on top** and **not auto-hidden**, a new
  bubble could blink for up to a second, with the pill drawn over it. Fenn
  puts itself back on top whenever a fullscreen window opens or closes
  (e.g. the Snipping Tool's overlay, just as its "copied" notification
  comes in); the bubble and the unread marker now go straight back over
  it instead of waiting for their once-a-second check.

**1.4.0**
- **Every notification opens its own chat**, however old and however often
  clicked, from the bubble and the history:
  - apps come up **instantly** (out of the tray, the taskbar or from behind
    other windows) instead of after seconds, and are never started twice;
  - an app that isn't running is started and brought to the front;
  - Beeper chats open through Beeper's own chat link, every time;
  - apps that forget a notification after one click get one of the same chat
    they still remember;
  - apps whose notifications don't say which chat (Discord) get Windows' own
    click through the notification center (Options, on by default).
- **Discord:** exact DMs and channels through the notification center; DMs
  clicked later open the Direct Messages list; new option to open DMs and
  channels through Discord's quick switcher (off by default), with checks so
  it never opens or types into the wrong place.
- **New Apps tab:** how a click opens each chat app (green/yellow/orange),
  with **Request support** for apps that can't open the exact chat. Lists chat
  apps after their first message; **Show all apps** for the rest.
- **Report a bug** and **Help** buttons in Options.
- Fixed: clicking an older message was slow, did nothing, or opened the chat
  that was open last.
- Includes 1.3.3 (published on GitHub only).

**1.3.3**
- Fixed: clicking an older notification was slow or did nothing; apps now
  come up at once. Repeat clicks open the right chat (Beeper's chat link;
  other apps get a notification of the same chat they still remember).

**1.3.2**
- Calls from any app show as calls: a green phone, the app's icon and the
  caller's name, with Accept, Decline and Mute in the bubble and the list.
- Ringtones for calls: each app's own, Windows' or your own file, volume,
  ring length, per-app ringtones and volumes; calls on/off per app.
- Fixed: Phone Link calls showed `{contactName}` and `{incomingCallLabel}`.
- Fixed: replying to WhatsApp (and other Store apps) only opened the app and
  dropped the text (issue #2).
- Apps that keep their extra actions in the notification's right-click menu
  (WhatsApp: "Mute chat for 8 hours") get the first one as a bubble button;
  items that would turn notifications off are never offered.
- The reply box gets its own line in the bubble.
- The plugin restarts itself after an update (e.g. `git pull`).

**1.3.1**
- Mute an app for 15 minutes, 1 hour or until you unmute, from the bubble or
  the Sounds tab.

**1.3.0**
- Notification sounds: Windows' or your own, volume, and per-app sounds;
  optionally mutes Windows' own notification sounds.
- Color emoji in the bubble. Settings in tabs.

**1.2.2**
- Fixed: older messages didn't open their chat in apps that remove their
  notifications once a chat is read (like Beeper).
- Sender photos from packaged apps (WhatsApp, Phone Link, ...); Beeper group
  pictures and new contacts' photos.

**1.2.1**
- Follows Fenn's notch settings live (position, monitor, margin, shape,
  auto-hide); notch shape for the bubble; the unread marker finds the gap
  between the time and the date.

**1.2.0**
- Fixed: notifications stopped popping up after Windows cleared old ones.
- Sender photos, the unread marker, the messages-style history, the Tinted look.

**1.1.0**
- First release.
