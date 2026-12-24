# The notification bubble: a small borderless WPF window that grows out of
# Fenn's pill, shows the message and shrinks back into the pill. It never
# takes focus (until you click the reply box) and is click-through outside the
# bubble, so Fenn underneath keeps working. Keep this file ASCII: Windows
# PowerShell reads scripts without a BOM as ANSI.
#
# main.py drives it over stdin, one command per line:
#   theme|dark|#RRGGBB
#   config|<solid|glass|tinted>|<size 0..4>|<tint 0..3>
#   show|id|b64 app|b64 title|b64 body|b64 image|more|seconds|b64 when|b64 reply hint|b64 labels (0x1F separated)|b64 app icon badge|muted 0/1|call 0/1|silent call 0/1|b64 older messages (id 0x1F text 0x1F when, separated by 0x1E)
#   ring|b64 sound file|volume 0..100|loop 0/1   (a call's ringtone; WPF plays MP3, WAV, M4A, WMA...)
#   ringstop
#   marker|<none|dot|count>|<unread>
#   emoji|<0/1>|b64 cache folder
#   layout|<left|center|right>|<primary|secondary|cursor>|<margin>|<pill|notch>|<autohide 0/1>
#   hide
#   replied|id|<ok|no>|b64 what to say   (how an answer went; "no" keeps the text in the field)
#   ncclick|id|b64 app|b64 title|b64 body   (click that notification in Windows' notification center)
#   qswitch|id|hwnd|b64 name|b64 within   (open a chat through the app's quick switcher: Ctrl+K, name,
#                                          the result that also names "within" (a server), Enter)
# and it answers on stdout: ready, click|id, dismiss|id, hidden|id,
# delete|id, history, reply|id|b64 text|window that had the keyboard before, action|id|index, mute|id|<15|60|forever|off>, call|id|<accept|decline|mute>,
# ncclick|id|<ok|miss|reason>, qswitch|id|<ok|miss|reason>

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
Add-Type -ReferencedAssemblies PresentationFramework, PresentationCore, WindowsBase, System.Xaml, System.Drawing, UIAutomationClient, UIAutomationTypes -TypeDefinition @'
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace FennNotify {

// Clicks a notification in Windows' notification center, exactly like a user
// would: for apps whose notifications don't say which chat they belong to
// (Discord, ...), only Windows' own click reaches the running app's handler
// that knows the chat. The center has to be open for its list to exist, so
// it is opened with Win+N, the notification is invoked (which closes it),
// and it is closed again if nothing matched.
public static class NotificationCenter {
    [DllImport("user32.dll")] static extern void keybd_event(byte v, byte s, uint f, UIntPtr e);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
    static int busy;
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);

    public static void Click(string id, string app, string title, string body) {
        var t = new Thread(() => {
            // Physical pixels for both the notification's position and the cursor.
            try { SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { }  // per-monitor aware v2
            bool ok = false;
            why = "busy";
            if (Interlocked.Exchange(ref busy, 1) == 0) {
                try { ok = Run(app, title, body); } catch (Exception e) { ok = false; why = "error " + e.GetType().Name; }
                busy = 0;
            }
            Bubble.Say("ncclick|" + id + "|" + (ok ? "ok" : "miss|" + why));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    static uint shellPid;
    static string why = "";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);

    // Windows.UI.Core.CoreWindow windows of ShellExperienceHost (the center is one of them).
    // EnumWindows skips the shell's own layer of windows; FindWindowEx doesn't.
    static System.Collections.Generic.List<IntPtr> ShellWindows() {
        var list = new System.Collections.Generic.List<IntPtr>();
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, "Windows.UI.Core.CoreWindow", null)) != IntPtr.Zero) {
            uint pid; GetWindowThreadProcessId(h, out pid);
            try {
                if (string.Equals(System.Diagnostics.Process.GetProcessById((int)pid).ProcessName, "ShellExperienceHost",
                                  StringComparison.OrdinalIgnoreCase)) { list.Add(h); shellPid = pid; }
            } catch { }
        }
        return list;
    }

    static bool Shown(IntPtr h) {
        int cloaked;
        return DwmGetWindowAttribute(h, 14, out cloaked, 4) != 0 || cloaked == 0;  // DWMWA_CLOAKED
    }

    static System.Windows.Automation.AutomationElement OpenList() {
        foreach (var h in ShellWindows()) {
            if (!Shown(h)) continue;
            try {
                var w = System.Windows.Automation.AutomationElement.FromHandle(h);
                var l = w.FindFirst(System.Windows.Automation.TreeScope.Descendants,
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.AutomationIdProperty, "MainListView"));
                if (l != null) return l;
            } catch { }
        }
        return null;
    }

    static void Key(params byte[] keys) {
        foreach (var k in keys) keybd_event(k, 0, 0, UIntPtr.Zero);
        for (int i = keys.Length - 1; i >= 0; i--) keybd_event(keys[i], 0, 2, UIntPtr.Zero);
    }

    // Esc only while the center itself is in front, so no other app gets it.
    static void Close() {
        var fg = GetForegroundWindow();
        uint pid; GetWindowThreadProcessId(fg, out pid);
        if (shellPid != 0 && pid == shellPid) Key(0x1B);
    }

    static string Norm(string s) {
        // Discord wraps names in invisible direction marks; they don't count.
        s = System.Text.RegularExpressions.Regex.Replace(s ?? "", "[\u200e\u200f\u202a-\u202e\u2066-\u2069]", "");
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
    }

    static string Child(System.Windows.Automation.AutomationElement e, string aid) {
        var c = e.FindFirst(System.Windows.Automation.TreeScope.Children,
            new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.AutomationIdProperty, aid));
        return c == null ? "" : Norm(c.Current.Name);
    }

    static System.Windows.Automation.AutomationElementCollection Items(System.Windows.Automation.AutomationElement under) {
        return under.FindAll(System.Windows.Automation.TreeScope.Descendants,
            new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,
                System.Windows.Automation.ControlType.ListItem));
    }

    static System.Windows.Automation.AutomationElement Best(System.Windows.Automation.AutomationElementCollection items,
                                                           string title, string body) {
        System.Windows.Automation.AutomationElement best = null;
        int bestScore = 0;
        foreach (System.Windows.Automation.AutomationElement it in items) {
            string t = Child(it, "Title"), c = Child(it, "Content");
            if (t != title && !(t.Length > 0 && title.StartsWith(t)) && !(title.Length > 0 && t.StartsWith(title))) continue;
            int score = t == title ? 2 : 1;
            if (body.Length == 0) score += 1;
            else if (c == body) score += 3;
            else if (c.Length > 0 && (body.StartsWith(c.TrimEnd('.', (char)0x2026)) || c.StartsWith(body) || c.Contains(body))) score += 2;
            else continue;
            if (score > bestScore) { best = it; bestScore = score; }  // the list is newest first
        }
        return best;
    }

    static bool Run(string app, string title, string body) {
        title = Norm(title); body = Norm(body);
        var list = OpenList();
        bool opened = false;
        if (list == null) {
            Key(0x5B, 0x4E);  // Win+N
            opened = true;
            var until = DateTime.Now.AddMilliseconds(2500);
            while (list == null && DateTime.Now < until) { Thread.Sleep(60); list = OpenList(); }
            if (list == null) { why = "the notification center didn't open"; return false; }
        }
        // The list fills in a moment after the center opens.
        var filled = DateTime.Now.AddMilliseconds(1500);
        while (Items(list).Count == 0 && DateTime.Now < filled) Thread.Sleep(60);
        Thread.Sleep(120);
        // The app's group: expand "+N notifications" so older ones are in the list too.
        System.Windows.Automation.AutomationElement scope = list;
        foreach (System.Windows.Automation.AutomationElement g in list.FindAll(System.Windows.Automation.TreeScope.Children,
                     new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,
                         System.Windows.Automation.ControlType.Group))) {
            if (!string.Equals(Child(g, "Title"), Norm(app), StringComparison.OrdinalIgnoreCase)) continue;
            scope = g;
            var more = g.FindFirst(System.Windows.Automation.TreeScope.Descendants,
                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.AutomationIdProperty, "SeeMoreLessButton"));
            if (Best(Items(g), title, body) == null && more != null && Items(g).Count <= 1) {
                try { ((System.Windows.Automation.InvokePattern)more.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)).Invoke(); } catch { }
                Thread.Sleep(350);
            }
            break;
        }
        var hit = Best(Items(scope), title, body) ?? Best(Items(list), title, body);
        if (hit == null) {
            why = "no match among " + Items(list).Count + " notifications (" + (scope == list ? "no" : "found the") + " app group)";
            if (opened) Close();
            return false;
        }
        // A real click on it: the center's own Invoke only selects a notification.
        object scroll;
        if (hit.TryGetCurrentPattern(System.Windows.Automation.ScrollItemPattern.Pattern, out scroll)) {
            try { ((System.Windows.Automation.ScrollItemPattern)scroll).ScrollIntoView(); Thread.Sleep(150); } catch { }
        }
        var r = hit.Current.BoundingRectangle;
        if (r.IsEmpty || r.Width < 20 || r.Height < 20) {
            why = "it isn't on screen";
            if (opened) Close();
            return false;
        }
        POINT old; GetCursorPos(out old);
        // Left part of the card, off its buttons (expand, settings, close sit on the right).
        int cx = (int)(r.Left + Math.Min(60, r.Width / 3)), cy = (int)(r.Top + r.Height / 2);
        SetCursorPos(cx, cy);
        Thread.Sleep(40);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);  // left down
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);  // left up
        Thread.Sleep(60);
        SetCursorPos(old.X, old.Y);
        Thread.Sleep(400);
        if (OpenList() != null) Close();  // usually it closes itself
        return true;
    }
}

// Opens a chat through an app's quick switcher (Discord: Ctrl+K, the name,
// Enter), for chats nothing else can reach. It types only after checking
// that the switcher has focus (a combo box inside a dialog of the app's own
// window), and presses Enter only once that box holds exactly the name, so
// the name can never end up in a message box. Any failed check: Esc (only
// while the switcher has focus) and a miss.
public static class QuickSwitcher {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern void keybd_event(byte v, byte s, uint f, UIntPtr e);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public UNION u; }
    static int busy;
    static string why = "";

    public static void Open(string id, string hwnd, string name, string within) {
        var t = new Thread(() => {
            bool ok = false;
            why = "busy";
            if (Interlocked.Exchange(ref busy, 1) == 0) {
                try { long h; ok = long.TryParse(hwnd, out h) && Run(new IntPtr(h), name, within); }
                catch (Exception e) { ok = false; why = "error " + e.GetType().Name; }
                busy = 0;
            }
            Bubble.Say("qswitch|" + id + "|" + (ok ? "ok" : "miss|" + why));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    static void Key(params byte[] keys) {
        foreach (var k in keys) keybd_event(k, 0, 0, UIntPtr.Zero);
        for (int i = keys.Length - 1; i >= 0; i--) keybd_event(keys[i], 0, 2, UIntPtr.Zero);
    }

    static void Type(string text) {
        var list = new System.Collections.Generic.List<INPUT>();
        foreach (char c in text) {
            foreach (uint f in new uint[] { 4, 4 | 2 }) {  // KEYEVENTF_UNICODE, then with KEYUP
                var i = new INPUT { type = 1 };
                i.u.ki = new KEYBDINPUT { wScan = c, dwFlags = f };
                list.Add(i);
            }
        }
        SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf(typeof(INPUT)));
    }

    static string Norm(string s) {
        s = System.Text.RegularExpressions.Regex.Replace(s ?? "", BIDI, "");
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
    }

    // The switcher: a combo box inside a dialog, in the app's own process.
    static System.Windows.Automation.AutomationElement Switcher(uint pid) {
        try { return SwitcherNow(pid); } catch { return null; }  // the page rebuilds elements as it opens
    }

    static System.Windows.Automation.AutomationElement SwitcherNow(uint pid) {
        System.Windows.Automation.AutomationElement e;
        try { e = System.Windows.Automation.AutomationElement.FocusedElement; } catch { return null; }
        if (e == null || e.Current.ProcessId != (int)pid) return null;
        if (e.Current.ControlType != System.Windows.Automation.ControlType.ComboBox) return null;
        object v;
        if (!e.TryGetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern, out v)) return null;
        var w = System.Windows.Automation.TreeWalker.ControlViewWalker;
        var p = w.GetParent(e);
        for (int i = 0; p != null && i < 6; i++, p = w.GetParent(p)) {
            if (p.Current.ControlType == System.Windows.Automation.ControlType.Document) return null;  // reached the page
            if (p.Current.ControlType == System.Windows.Automation.ControlType.Window) return e;  // a dialog
        }
        return null;
    }

    // The switcher's text box, found again each time (the page rebuilds it).
    static string BoxText(uint pid) {
        try {
            var e = System.Windows.Automation.AutomationElement.FocusedElement;
            if (e == null || e.Current.ProcessId != (int)pid) return null;
            var w = System.Windows.Automation.TreeWalker.ControlViewWalker;
            var p = e;
            for (int i = 0; p != null && i < 10; i++, p = w.GetParent(p)) {
                if (p.Current.ControlType == System.Windows.Automation.ControlType.Document) return null;
                if (p.Current.ControlType == System.Windows.Automation.ControlType.Window) {
                    var box = p.FindFirst(System.Windows.Automation.TreeScope.Descendants,
                        new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,
                            System.Windows.Automation.ControlType.ComboBox));
                    return box == null ? null : Value(box);
                }
            }
        } catch { }
        return null;
    }

    static string Value(System.Windows.Automation.AutomationElement e) {
        try { return ((System.Windows.Automation.ValuePattern)e.GetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern)).Current.Value; }
        catch { return null; }
    }

    // The highlighted result in the switcher's list (Discord moves focus to it).
    static string Highlighted(uint pid) {
        try {
            var e = System.Windows.Automation.AutomationElement.FocusedElement;
            if (e == null || e.Current.ProcessId != (int)pid) return "";
            if (e.Current.ControlType == System.Windows.Automation.ControlType.ComboBox) return "";
            return Norm(e.Current.Name);
        } catch { return ""; }
    }

    // Esc until the switcher is gone (after arrow keys, Discord's first Esc
    // only clears the text), only while the app is in front.
    static void CloseSwitcher(uint pid, IntPtr hwnd) {
        for (int i = 0; i < 3 && BoxText(pid) != null && GetForegroundWindow() == hwnd; i++) {
            Key(0x1B);
            Thread.Sleep(200);
        }
    }

    // The texts of the switcher's results (the highlighted one's siblings).
    static System.Collections.Generic.List<string> Results(uint pid) {
        var list = new System.Collections.Generic.List<string>();
        try {
            var e = System.Windows.Automation.AutomationElement.FocusedElement;
            if (e == null || e.Current.ProcessId != (int)pid) return list;
            var parent = System.Windows.Automation.TreeWalker.ControlViewWalker.GetParent(e);
            if (parent == null) return list;
            foreach (System.Windows.Automation.AutomationElement it in parent.FindAll(System.Windows.Automation.TreeScope.Children,
                         new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,
                             System.Windows.Automation.ControlType.ListItem)))
                list.Add(Norm(it.Current.Name));
        } catch { }
        return list;
    }

    // Does a result's text name it? (a DM: the name; a channel: "channel, kind, server")
    static bool Names(string result, string name, string within) {
        string key = name.TrimStart('#');
        if (result.IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0) return false;
        return within.Length == 0 || result.IndexOf(within, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    static bool Run(IntPtr hwnd, string name, string within) {
        name = Norm(name);
        within = Norm(within);
        if (name.Length == 0) { why = "no name"; return false; }
        var until = DateTime.Now.AddMilliseconds(900);
        while (GetForegroundWindow() != hwnd && DateTime.Now < until) Thread.Sleep(30);
        if (GetForegroundWindow() != hwnd) { why = "the app isn't in front"; return false; }
        uint pid; GetWindowThreadProcessId(hwnd, out pid);
        if (BoxText(pid) != null) { CloseSwitcher(pid, hwnd); Thread.Sleep(100); }  // one left open: Ctrl+K would close it
        Key(0x11, 0x4B);  // Ctrl+K
        until = DateTime.Now.AddMilliseconds(1500);
        while (Switcher(pid) == null && DateTime.Now < until) Thread.Sleep(40);
        if (Switcher(pid) == null) { why = "the quick switcher didn't open"; return false; }  // nothing typed
        // It settles for a moment as it opens: check again right before typing.
        Thread.Sleep(150);
        if (Switcher(pid) == null || GetForegroundWindow() != hwnd) { why = "the quick switcher lost focus before typing"; return false; }
        if (!string.IsNullOrEmpty(BoxText(pid))) { Key(0x11, 0x41); Thread.Sleep(30); }  // Ctrl+A: replace old text
        Type(name);
        until = DateTime.Now.AddMilliseconds(1000);
        while (Norm(BoxText(pid)) != name && DateTime.Now < until) Thread.Sleep(30);
        if (Norm(BoxText(pid)) != name) {
            why = BoxText(pid) == null ? "the quick switcher closed while typing (nothing was sent)"
                                       : "the name didn't land in the quick switcher";
            CloseSwitcher(pid, hwnd);
            return false;
        }
        // The highlighted result has to be that chat, or Enter would open
        // something else. A DM: the result names it. A channel: exactly one
        // result is a channel of that name (results read "channel, kind,
        // server"); several: the one that also names "within", else stop.
        string top = "";
        until = DateTime.Now.AddMilliseconds(900);
        while (DateTime.Now < until) {
            Thread.Sleep(60);
            top = Highlighted(pid);
            if (top.Length > 0) break;
        }
        string want = null;
        if (name.StartsWith("#")) {
            string key = name.Substring(1).Trim();
            var same = new System.Collections.Generic.List<string>();
            foreach (var r in Results(pid)) {
                string first = Norm(r.Split(',')[0]).TrimStart('#').Trim();
                if (string.Equals(first, key, StringComparison.OrdinalIgnoreCase)) same.Add(r);
            }
            if (same.Count > 1 && within.Length > 0) {
                var inside = same.FindAll(r => r.IndexOf(within, StringComparison.OrdinalIgnoreCase) >= 0);
                if (inside.Count >= 1) same = inside;
            }
            if (same.Count == 1) want = same[0];
            else {
                why = same.Count == 0 ? "no channel named like that" : same.Count + " channels named like that";
                CloseSwitcher(pid, hwnd);
                return false;
            }
        }
        for (int step = 0; step < 15 && !(want != null ? top == want : Names(top, name, within)); step++) {
            if (Norm(BoxText(pid)) != name || GetForegroundWindow() != hwnd) break;
            Key(0x28);  // Down: the next result
            string next = top;
            var wait = DateTime.Now.AddMilliseconds(400);
            while (next == top && DateTime.Now < wait) { Thread.Sleep(30); next = Highlighted(pid); }
            if (next == top) break;  // the end of the list
            top = next;
        }
        if (!(want != null ? top == want : Names(top, name, within))) {
            why = "no result named like that";
            CloseSwitcher(pid, hwnd);
            return false;
        }
        if (Norm(BoxText(pid)) != name || GetForegroundWindow() != hwnd) {
            why = "the quick switcher lost focus";
            CloseSwitcher(pid, hwnd);
            return false;
        }
        Key(0x0D);  // Enter: open that result
        until = DateTime.Now.AddMilliseconds(800);
        while (BoxText(pid) != null && DateTime.Now < until) Thread.Sleep(40);
        if (BoxText(pid) != null) { why = "it didn't open"; CloseSwitcher(pid, hwnd); return false; }
        return true;
    }

    const string BIDI = "[\u200e\u200f\u202a-\u202e\u2066-\u2069]";
}

/// A damped spring as an easing: from 0 to 1 over `seconds`, starting at speed `v`.
public class SpringEase : EasingFunctionBase {
    static DependencyProperty Reg(string n) { return DependencyProperty.Register(n, typeof(double), typeof(SpringEase)); }
    static readonly DependencyProperty ResponseProperty = Reg("Response"), DampingProperty = Reg("Damping"), SecondsProperty = Reg("Seconds"), SpeedProperty = Reg("Speed");
    public SpringEase() { EasingMode = EasingMode.EaseIn; }  // as it is, not mirrored
    public SpringEase(double response, double damping, double seconds, double speed) : this() {
        SetValue(ResponseProperty, response); SetValue(DampingProperty, damping); SetValue(SecondsProperty, seconds); SetValue(SpeedProperty, speed);
    }
    protected override Freezable CreateInstanceCore() { return new SpringEase(); }
    protected override double EaseInCore(double part) {
        if (part >= 1) return 1;
        double t = part * (double)GetValue(SecondsProperty), w = 2 * Math.PI / (double)GetValue(ResponseProperty), z = (double)GetValue(DampingProperty), v = (double)GetValue(SpeedProperty);
        if (z >= 1) return 1 - Math.Exp(-w * t) * (1 + (w - v) * t);
        double wd = w * Math.Sqrt(1 - z * z);
        return 1 - Math.Exp(-z * w * t) * (Math.Cos(wd * t) + (z * w - v) / wd * Math.Sin(wd * t));
    }
}

public class Bubble : Window {
    // Device-independent pixels. The pill matches Fenn's collapsed notch.
    const double PillW = FennLayout.PillW, PillH = FennLayout.PillH, Wide = 344, CompactW = 340, Pad = 34;
    // Size 0 is the compact, pill-high bubble; 1..4 scale the full bubble.
    // Everything keeps Apple's proportions; S is Apple's own size, M 400 wide.
    static readonly double[] Scales = { 1.0, 1.0, 1.163, 1.34, 1.51 };
    const int GrowMs = 520, ShrinkMs = 380;

    readonly Border card, sendBtn, replyBox, optionsBtn, chevronBtn, dotsBtn;
    readonly Grid glassHost, softHost, inner, content, face, mainArea, compact, replyRow, tintLayers;
    readonly Canvas backCanvas, shadeHost, below, above;
    readonly System.Windows.Shapes.Path shade;
    readonly Effect cardShadow;
    readonly Image backdrop;
    readonly Border tintBase, tintColor, sheen;
    readonly Ellipse avatar, cAvatar;
    readonly Border appBadge, cAppBadge;
    readonly TextBlock initial, cInitial, whenText, moreText, titleText, bodyText, cText, replyHint;
    readonly TextBox reply;
    readonly StackPanel buttons, list;
    readonly System.Windows.Shapes.Path closeGlyph;
    readonly Pane closePane, menuPane, shelfPane, shelf2Pane, cardClose;
    readonly System.Windows.Shapes.Path cardCloseGlyph;
    readonly Border stackGround;
    readonly DispatcherTimer tick;


    // ---- color emoji
    // WPF (on .NET Framework) draws emoji fonts in one color only, so emoji
    // become small pictures: Twemoji PNGs, downloaded once each into the
    // plugin's data folder (EmojiDir) and drawn inline with the text.
    public static string EmojiDir = "";
    public static bool ColorEmoji = true;
    const string EmojiUrl = "https://cdn.jsdelivr.net/gh/jdecked/twemoji@15.1.0/assets/72x72/";
    static readonly System.Collections.Generic.HashSet<string> emojiPending = new System.Collections.Generic.HashSet<string>();
    static readonly System.Collections.Generic.HashSet<string> emojiFailed = new System.Collections.Generic.HashSet<string>();
    string lastApp = "", lastTitle = "", lastBody = "";
    int lastMore;

    static bool IsEmojiStart(int cp) {
        return (cp >= 0x1F000 && cp <= 0x1FAFF) || (cp >= 0x2600 && cp <= 0x27BF) || (cp >= 0x2300 && cp <= 0x23FF)
            || (cp >= 0x2B00 && cp <= 0x2BFF) || cp == 0x203C || cp == 0x2049 || cp == 0x2934 || cp == 0x2935
            || cp == 0x3030 || cp == 0x303D || cp == 0x3297 || cp == 0x3299 || cp == 0x00A9 || cp == 0x00AE || cp == 0x2122;
    }

    static bool IsEmojiJoiner(int cp) {
        return cp == 0xFE0F || cp == 0x20E3 || (cp >= 0x1F3FB && cp <= 0x1F3FF) || (cp >= 0xE0020 && cp <= 0xE007F);
    }

    /// Splits text into plain parts and whole emoji sequences (ZWJ families,
    /// skin tones, flags, keycaps stay together).
    static System.Collections.Generic.List<string[]> SplitEmoji(string text) {
        var parts = new System.Collections.Generic.List<string[]>();
        var plain = new StringBuilder();
        int i = 0;
        while (i < text.Length) {
            int cp = char.ConvertToUtf32(text, i);
            int len = char.IsSurrogatePair(text, i) ? 2 : 1;
            bool keycap = (cp == '#' || cp == '*' || (cp >= '0' && cp <= '9')) && i + len < text.Length
                          && (text[i + len] == '\u20E3' || (text[i + len] == '\uFE0F' && i + len + 1 < text.Length && text[i + len + 1] == '\u20E3'));
            bool flag = cp >= 0x1F1E6 && cp <= 0x1F1FF;
            if (!IsEmojiStart(cp) && !keycap) { plain.Append(text, i, len); i += len; continue; }
            if (plain.Length > 0) { parts.Add(new[] { "t", plain.ToString() }); plain.Clear(); }
            int start = i;
            i += len;
            if (flag && i < text.Length) {
                int next = char.ConvertToUtf32(text, i);
                if (next >= 0x1F1E6 && next <= 0x1F1FF) i += char.IsSurrogatePair(text, i) ? 2 : 1;
            }
            while (i < text.Length) {
                int c = char.ConvertToUtf32(text, i);
                int l = char.IsSurrogatePair(text, i) ? 2 : 1;
                if (IsEmojiJoiner(c)) { i += l; continue; }
                if (c == 0x200D && i + 1 < text.Length) {
                    i += 1;
                    int c2 = char.ConvertToUtf32(text, i);
                    i += char.IsSurrogatePair(text, i) ? 2 : 1;
                    continue;
                }
                break;
            }
            parts.Add(new[] { "e", text.Substring(start, i - start) });
        }
        if (plain.Length > 0) parts.Add(new[] { "t", plain.ToString() });
        return parts;
    }

    /// Twemoji file name: code points in hex joined by "-", without the
    /// FE0F variation selector unless the sequence has a ZWJ in it.
    static string EmojiName(string seq) {
        bool zwj = seq.IndexOf('\u200D') >= 0;
        var cps = new System.Collections.Generic.List<string>();
        for (int i = 0; i < seq.Length; i += char.IsSurrogatePair(seq, i) ? 2 : 1) {
            int cp = char.ConvertToUtf32(seq, i);
            if (cp == 0xFE0F && !zwj) continue;
            cps.Add(cp.ToString("x"));
        }
        return string.Join("-", cps);
    }

    ImageSource EmojiImage(string seq) {
        if (!ColorEmoji || string.IsNullOrEmpty(EmojiDir)) return null;
        string name = EmojiName(seq);
        string path = System.IO.Path.Combine(EmojiDir, name + ".png");
        if (File.Exists(path)) {
            try {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            } catch { return null; }
        }
        if (emojiFailed.Contains(name) || !emojiPending.Add(name)) return null;
        string id = current;
        System.Threading.Tasks.Task.Run(() => {
            try {
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                Directory.CreateDirectory(EmojiDir);
                using (var wc = new System.Net.WebClient()) {
                    wc.Headers.Add("User-Agent", "fenn-notifications");
                    wc.DownloadFile(EmojiUrl + name + ".png", path + ".tmp");
                }
                if (File.Exists(path)) File.Delete(path + ".tmp"); else File.Move(path + ".tmp", path);
                // Draw the message again with the picture, if it's still the one showing.
                Dispatcher.BeginInvoke(new Action(() => { emojiPending.Remove(name); if (current == id && expanded) RenderTexts(); }));
            } catch {
                try { if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp"); } catch { }
                Dispatcher.BeginInvoke(new Action(() => { emojiPending.Remove(name); emojiFailed.Add(name); }));
            }
        });
        return null;
    }

    /// Fills a TextBlock with text whose emoji are color pictures (or the
    /// font's glyph while a picture is still being fetched).
    void AddRich(InlineCollection inlines, string text, double size, Brush color, FontWeight weight) {
        foreach (var part in SplitEmoji(text ?? "")) {
            ImageSource img = part[0] == "e" ? EmojiImage(part[1]) : null;
            if (img != null) {
                var pic = new Image { Source = img, Width = size * 1.2, Height = size * 1.2, Margin = new Thickness(0.5, 0, 0.5, 0) };
                RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
                inlines.Add(new InlineUIContainer(pic) { BaselineAlignment = BaselineAlignment.Center });
            } else {
                var run = new Run(part[1]) { FontWeight = weight };
                if (color != null) run.Foreground = color;
                inlines.Add(run);
            }
        }
    }

    void RenderTexts() {
        string title = string.IsNullOrEmpty(lastTitle) ? lastApp : lastTitle;
        titleText.Inlines.Clear();
        AddRich(titleText.Inlines, title, titleText.FontSize, null, FontWeights.Bold);
        bodyText.Inlines.Clear();
        AddRich(bodyText.Inlines, lastBody, bodyText.FontSize, null, FontWeights.Normal);
        bodyText.Visibility = string.IsNullOrEmpty(lastBody) ? Visibility.Collapsed : Visibility.Visible;
        cText.Inlines.Clear();
        AddRich(cText.Inlines, title, cText.FontSize, null, FontWeights.SemiBold);
        if (!string.IsNullOrEmpty(lastBody)) AddRich(cText.Inlines, "  " + lastBody.Replace("\n", " "), cText.FontSize, bodyText.Foreground, FontWeights.Normal);
        if (lastMore > 0) cText.Inlines.Add(new Run("  +" + lastMore) { Foreground = moreText.Foreground, FontWeight = FontWeights.SemiBold });
    }

    // ---- what can be done with the message: the Options menu, the expanded list and the "..." menu
    class Choice { public string Text; public Action Run; }
    System.Collections.Generic.List<Choice> choices = new System.Collections.Generic.List<Choice>(), muteChoices = new System.Collections.Generic.List<Choice>();

    void BuildMute(bool muted) {
        muteChoices.Clear();
        if (muted) muteChoices.Add(new Choice { Text = "Unmute", Run = () => Mute("off") });
        muteChoices.Add(new Choice { Text = "Mute for 15 Minutes", Run = () => Mute("15") });
        muteChoices.Add(new Choice { Text = "Mute for 1 Hour", Run = () => Mute("60") });
        muteChoices.Add(new Choice { Text = "Mute Until I Unmute", Run = () => Mute("forever") });
    }

    void Mute(string mode) {
        Say("mute|" + current + "|" + mode);
        whenText.Text = mode == "off" ? "unmuted" : "muted";
        bool own = choices.Count > 0 && ReferenceEquals(choices[0], muteChoices[0]);
        BuildMute(mode != "off");
        if (own) { choices = new System.Collections.Generic.List<Choice>(muteChoices); BuildList(); }
        listOpen = false;
        Relayout(true);
        collapseAt = DateTime.Now.AddSeconds(1.6);
    }

    /// A separate piece next to the card in the bubble's look: the close button, the menu, the
    /// shelf of a stack. On Glass it is a small sheet of the same glass.
    class Pane {
        const double Edge = 16;    // of the picture around it, for the blur
        readonly Bubble b;
        public readonly Grid Root, Content;
        readonly Grid body, glassHost, softHost;
        readonly Canvas clip;
        readonly System.Windows.Shapes.Rectangle picture;
        readonly Border fill;
        readonly System.Windows.Shapes.Path rim, shade;
        readonly ImageBrush brush = new ImageBrush { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        GlassEffect glass;
        SoftEffect softX, softY;
        Geometry hole;
        bool on;
        int kind;
        public double X, Y, W, H, R;
        public Rect Last;          // where the live blur saw it last
        readonly Border gloss;
        bool see;                  // see-through, over the live blur

        public Pane(Bubble owner) {
            b = owner;
            Root = new Grid { Visibility = Visibility.Collapsed };
            shade = new System.Windows.Shapes.Path { Fill = Brushes.Black, IsHitTestVisible = false };  // casts the shadow: an effect on the text would soften it
            Root.Children.Add(shade);
            body = new Grid();
            Root.Children.Add(body);
            fill = new Border();
            body.Children.Add(fill);
            gloss = new Border { Visibility = Visibility.Collapsed };
            body.Children.Add(gloss);
            picture = new System.Windows.Shapes.Rectangle { Fill = brush };
            softHost = new Grid();
            softHost.Children.Add(picture);
            clip = new Canvas { ClipToBounds = true };
            clip.Children.Add(softHost);
            Canvas.SetLeft(softHost, -Edge); Canvas.SetTop(softHost, -Edge);
            glassHost = new Grid();
            glassHost.Children.Add(clip);
            body.Children.Add(glassHost);
            rim = new System.Windows.Shapes.Path { StrokeThickness = 2, IsHitTestVisible = false };
            body.Children.Add(rim);
            Content = new Grid();
            Root.Children.Add(Content);
        }

        /// Moves or scales the glass without what is written on it.
        public void Plate(Transform t, Point origin) { shade.RenderTransformOrigin = body.RenderTransformOrigin = origin; shade.RenderTransform = body.RenderTransform = t; }

        /// 0 a shelf, 1 the menu, 2 the close button, 3 an older message.
        public void Look(bool glassy, string style, int which) {
            kind = which;
            on = glassy;
            if (on && glass == null) { try { glass = new GlassEffect(); softX = new SoftEffect(); softY = new SoftEffect(); } catch { on = false; } }
            glassHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            glassHost.Effect = on ? glass : null;
            picture.Effect = on ? softX : null;
            softHost.Effect = on ? softY : null;
            fill.Visibility = rim.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            bool d = b.dark, tinted = style != "solid";
            fill.Background = kind == 3 ? (tinted ? (d ? B(0xF0, 0x20, 0x22, 0x27) : B(0xEC, 0xF3, 0xF3, 0xF6)) : (d ? B(0xFF, 0, 0, 0) : B(0xFF, 0xF7, 0xF7, 0xFA)))
                : kind == 0 ? (tinted ? (d ? B(0xD8, 0x14, 0x15, 0x19) : B(0xD8, 0xEC, 0xEC, 0xF0)) : (d ? B(0xFF, 0x0C, 0x0C, 0x0D) : B(0xFF, 0xEA, 0xEA, 0xEE)))
                : kind == 1 ? (tinted ? (d ? B(0xF2, 0x22, 0x23, 0x28) : B(0xF4, 0xF6, 0xF6, 0xF9)) : (d ? B(0xFF, 0x1C, 0x1C, 0x1E) : B(0xFF, 0xF6, 0xF6, 0xF8)))
                : (d ? B(0xFF, 0x3A, 0x3A, 0x3D) : B(0xFF, 0xE2, 0xE2, 0xE6));
            rim.Stroke = d ? B(0x2E, 0xFF, 0xFF, 0xFF) : B(0x20, 0, 0, 0);
            // Tinted: the edges and the older messages are made of what the bubble is made of.
            bool same = style == "tinted" && (kind == 0 || kind == 3);
            see = same && b.LiveSeen;
            if (same) {
                if (see) {
                    var tone = ((SolidColorBrush)b.tintBase.Background).Color;
                    // The bubble's shadow lies on the edges already: half the tint makes them match.
                    fill.Background = B((byte)(kind == 0 ? tone.A * 0.45 : tone.A), tone.R, tone.G, tone.B);
                }
                rim.Stroke = b.card.BorderBrush;
                gloss.Background = b.sheen.Background;
            }
            gloss.Visibility = same ? Visibility.Visible : Visibility.Collapsed;
            // The menu and the close button have more tint than the bubble, so what is written on them is always clear.
            if (on && kind == 1) Tint(d ? new Point4D(0.115, 0.118, 0.13, 0.74) : new Point4D(0.97, 0.97, 0.98, 0.80), TimeSpan.Zero);
            if (on && kind == 2) Tint(d ? new Point4D(0.2, 0.2, 0.22, 0.62) : new Point4D(0.93, 0.93, 0.95, 0.72), TimeSpan.Zero);
            shade.Visibility = kind == 0 ? Visibility.Collapsed : Visibility.Visible;
            shade.Effect = kind == 0 ? null : new DropShadowEffect { BlurRadius = kind == 2 ? 7 : 22, ShadowDepth = kind == 2 ? 1 : 5, Direction = 270, Opacity = d ? 0.42 : 0.24, Color = Colors.Black };
            if (W > 0) Layout(X, Y, W, H, R);
            Picture();
        }

        public void Tint(Point4D c, TimeSpan time) {
            if (glass == null) return;
            glass.Colour(c);
            glass.BeginAnimation(GlassEffect.TintAmountProperty, new DoubleAnimation(c.W, time));
        }

        public void Layout(double x, double y, double w, double h, double r) {
            X = x; Y = y; W = w; H = h; R = r;
            Canvas.SetLeft(Root, x); Canvas.SetTop(Root, y);
            Root.Width = w; Root.Height = h;
            var g = Rounded(w, h, r);
            rim.Data = shade.Data = Content.Clip = g;  // the content too: a highlight has the same corners
            body.Clip = hole == null ? g : new CombinedGeometry(GeometryCombineMode.Exclude, g, hole);
            // See-through: its shadow is drawn only around it.
            shade.Clip = see ? new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(-60, -60, w + 120, h + 120)), g) : null;
            if (!on) return;
            double rr = Math.Min(r, Math.Min(w, h) / 2);
            glass.Shape(w, h, rr, Smoothing(rr, Math.Min(w, h) / 2), 0);
            picture.Width = w + 2 * Edge; picture.Height = h + 2 * Edge;
            softX.SetValue(SoftEffect.StepProperty, new Point(GlassBlur / 3 / picture.Width, 0));
            softY.SetValue(SoftEffect.StepProperty, new Point(0, GlassBlur / 3 / picture.Height));
            double k = FennLayout.Scale();
            brush.Viewbox = new Rect(GlassPad + (x - Edge) * k, GlassPad + (y - Edge) * k, picture.Width * k, picture.Height * k);
        }

        public void Hole(Geometry g) {
            hole = g;
            body.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, Rounded(W, H, R), g);
        }

        public void Picture() { if (on) brush.ImageSource = b.PaneImage; }
    }

    public Marker marker;
    public bool IsOut { get { return IsVisible && (expanded || collapsing); } }
    string current = "", style = "tinted";
    int tint = 0; // Tinted strength: 0 full (almost black) .. 3 light (more see-through)
    static readonly byte[] TintAlpha = { 0xC4, 0xA6, 0x86, 0x66 };
    int size = 2;
    bool expanded, hovering, collapsing, hoverOpen, typing, sending, noting;
    bool pinned;          // a ringing call: its buttons stay out until answered, declined or it stops
    MediaPlayer ringer;   // the call's ringtone
    DateTime collapseAt;
    Color accent = Color.FromRgb(0x7C, 0x5C, 0xFF);
    bool dark = true;
    IntPtr hwnd;

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    // Fenn tracks the cursor itself (not the window under it), so a click on
    // the bubble right over its pill would also open Fenn's notch. While the
    // bubble is out, a low-level mouse hook takes those clicks: Fenn never
    // sees them and they are handed straight to the bubble instead.
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
    delegate IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, MouseProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    MouseProc mouseProc;
    IntPtr mouseHook;
    int swallowedButton;      // the button whose press we took, so its release goes the same way
    const double FennHalfWidth = 125, FennDepth = 62; // Fenn's pill plus its hover growth, in DIPs

    void HookMouse(bool on) {
        if (on && mouseHook == IntPtr.Zero) {
            if (mouseProc == null) mouseProc = OnMouse;
            mouseHook = SetWindowsHookEx(14, mouseProc, GetModuleHandle(null), 0); // WH_MOUSE_LL
        } else if (!on && mouseHook != IntPtr.Zero) {
            UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
            swallowedButton = 0;
        }
    }

    IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam) {
        if (code >= 0 && hwnd != IntPtr.Zero) {
            int msg = wParam.ToInt32();
            bool down = msg == 0x201 || msg == 0x204 || msg == 0x207;
            bool up = msg == 0x202 || msg == 0x205 || msg == 0x208;
            if (down || up) {
                var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                int button = msg == 0x201 || msg == 0x202 ? 1 : msg == 0x204 || msg == 0x205 ? 2 : 3;
                bool take = up ? swallowedButton == button : (expanded && !collapsing && OverFennPill(info.pt));
                if (take) {
                    swallowedButton = down ? button : 0;
                    var c = info.pt;
                    ScreenToClient(hwnd, ref c);
                    int keys = down ? (button == 1 ? 0x1 : button == 2 ? 0x2 : 0x10) : 0;
                    PostMessage(hwnd, msg, new IntPtr(keys), new IntPtr((c.Y << 16) | (c.X & 0xFFFF)));
                    return new IntPtr(1);
                }
            }
        }
        return CallNextHookEx(mouseHook, code, wParam, lParam);
    }

    static bool Over(FrameworkElement el, POINT pt) {
        var p = el.PointFromScreen(new Point(pt.X, pt.Y));
        return p.X >= 0 && p.Y >= 0 && p.X <= el.ActualWidth && p.Y <= el.ActualHeight;
    }

    bool OverFennPill(POINT pt) {
        try {
            if (!Over(card, pt) && !(menuShown && Over(menuPane.Root, pt)) && !(stackOpen && (Over(stackGround, pt) || Over(cardClose.Root, pt))) && !(hovering && Over(closePane.Root, pt))) return false;
            // Fenn's pill (plus the room it grows into on hover), wherever Fenn put it.
            double sc = FennLayout.Scale(), x = pt.X / sc, y = pt.Y / sc;
            return x >= pill.Left - 30 && x <= pill.Right + 30 && y <= pill.Bottom + 28;
        } catch { return false; }
    }

    Rect pill = FennLayout.Pill();
    readonly TranslateTransform slide = new TranslateTransform();

    // In notch shape the top corners flare out into the screen edge with small
    // concave curves ("ears"), like Fenn's open notch. EarW is their width.
    const double Ear = 11;
    static double EarW { get { return FennLayout.Notch ? Ear : 0; } }
    readonly System.Windows.Shapes.Path rimPath = new System.Windows.Shapes.Path {
        StrokeThickness = 2, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    // Corners like Apple's: the curve eases in from the straight side and out again
    // instead of jumping to a circle, so it starts earlier (up to 1.6 radiuses from the
    // corner). It needs that room: a pill has none and stays a plain half circle, like
    // Fenn's, and the corners turn into this shape as the bubble grows.
    static double Smoothing(double r, double room) { return r <= 0 ? 0 : Math.Max(0, Math.Min(0.6, room / r - 1)); }

    /// The next corner of an outline: `c` is where the two sides would meet, `u` the way
    /// towards it and `v` the way on, clockwise. Two Bezier curves with an arc between.
    static void Corner(StreamGeometryContext g, Point c, Vector u, Vector v, double r, double smooth, bool move) {
        double p = (1 + smooth) * r, turn = Math.PI / 2 * (1 - smooth), side = Math.Sin(turn / 2) * r * Math.Sqrt(2);
        double q = r * Math.Tan((Math.PI / 2 - turn) / 4), lean = Math.PI / 4 * smooth, x = q * Math.Cos(lean), y = x * Math.Tan(lean);
        double b = (p - side - x - y) / 3, near = p - 3 * b, tip = near - x;
        if (move) g.BeginFigure(c - u * p, true, true); else g.LineTo(c - u * p, true, true);
        if (smooth > 0.001) g.BezierTo(c - u * (p - 2 * b), c - u * near, c - u * tip + v * y, true, true);
        g.ArcTo(c - u * y + v * tip, new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
        if (smooth > 0.001) g.BezierTo(c + v * near, c + v * (p - 2 * b), c + v * p, true, true);
    }

    // A message is 66 high instead of Apple's 56, with the photo and the space around it to
    // match. The corners keep Apple's share of the height (20 of 56), and with it their curve.
    const double Tall = 66, Photo = 40, Beside = 13, TextAt = 64, CornerShare = 20.0 / 56;
    static double cornerSize = Tall * CornerShare;

    static double NotchRadius(double h) { return Math.Max(0, Math.Min((h - Ear) / 2 + 4, cornerSize)); }
    static double NotchSmoothing(double w, double h) {
        // At rest it matches Fenn's own notch.
        return Smoothing(NotchRadius(h), Math.Min(w / 2 - Ear, h - Ear)) * Math.Max(0, Math.Min(1, (h - PillH) / 24));
    }

    /// Outline of the notch: hangs from the top edge, ears at the top, rounded bottom.
    static Geometry NotchGeometry(double w, double h) {
        const double e = Ear;
        double r = Math.Max(0, Math.Min(NotchRadius(h), Math.Min(w / 2 - e, h - e))), k = NotchSmoothing(w, h);
        var g = new StreamGeometry();
        using (var c = g.Open()) {
            c.BeginFigure(new Point(0, 0), true, true);
            c.LineTo(new Point(w, 0), false, false);  // it meets the screen edge there: no rim
            c.ArcTo(new Point(w - e, e), new Size(e, e), 0, false, SweepDirection.Counterclockwise, true, true);
            Corner(c, new Point(w - e, h), new Vector(0, 1), new Vector(-1, 0), r, k, false);
            Corner(c, new Point(e, h), new Vector(-1, 0), new Vector(0, -1), r, k, false);
            c.LineTo(new Point(e, e), true, true);
            c.ArcTo(new Point(0, 0), new Size(e, e), 0, false, SweepDirection.Counterclockwise, true, true);
        }
        g.Freeze();
        return g;
    }

    /// A rectangle with Apple's corners, for the menu, the close button, ...
    static Geometry Rounded(double w, double h, double r) {
        r = Math.Min(r, Math.Min(w, h) / 2);
        double k = Smoothing(r, Math.Min(w, h) / 2);
        var g = new StreamGeometry();
        using (var c = g.Open()) {
            Corner(c, new Point(w, 0), new Vector(1, 0), new Vector(0, 1), r, k, true);
            Corner(c, new Point(w, h), new Vector(0, 1), new Vector(-1, 0), r, k, false);
            Corner(c, new Point(0, h), new Vector(-1, 0), new Vector(0, -1), r, k, false);
            Corner(c, new Point(0, 0), new Vector(0, -1), new Vector(1, 0), r, k, false);
        }
        g.Freeze();
        return g;
    }

    static double CardRadius(double h) { return Math.Max(0, Math.Min(h / 2, cornerSize)); }
    static double CardSmoothing(double w, double h) { return Smoothing(CardRadius(h), Math.Min(w, h) / 2); }

    static Geometry CardGeometry(double w, double h) {
        double r = Math.Min(CardRadius(h), w / 2), k = CardSmoothing(w, h);
        var g = new StreamGeometry();
        using (var c = g.Open()) {
            Corner(c, new Point(w, 0), new Vector(1, 0), new Vector(0, 1), r, k, true);
            Corner(c, new Point(w, h), new Vector(0, 1), new Vector(-1, 0), r, k, false);
            Corner(c, new Point(0, h), new Vector(-1, 0), new Vector(0, -1), r, k, false);
            Corner(c, new Point(0, 0), new Vector(0, -1), new Vector(1, 0), r, k, false);
        }
        g.Freeze();
        return g;
    }

    /// Puts the window where Fenn's pill is: the card grows out of the pill,
    /// away from the screen edge when the notch sits in a corner.
    void Place() {
        pill = FennLayout.Pill();
        string pl = FennLayout.Placement;
        card.HorizontalAlignment = pl == "left" ? HorizontalAlignment.Left : pl == "right" ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        Left = pl == "left" ? pill.Left - Pad - EarW : pl == "right" ? pill.Right + Pad + EarW - Width : pill.Left + pill.Width / 2 - Width / 2;
        double line = FennLayout.Notch || glassOn ? 0 : 1;
        content.Margin = compact.Margin = new Thickness(EarW + line, line, 0, 0);
        Top = pill.Top;
    }

    double CardLeft() { return LeftFor(card.ActualWidth); }

    public Bubble() {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = Wide * Scales[4] + Pad * 2 + Ear * 2;  // the notch's ears need room at XL too
        Height = 780;  // room below for the menus, the list and the older messages; only what shows costs anything
        Left = SystemParameters.PrimaryScreenWidth / 2 - Width / 2;
        Top = 0;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var root = new Grid();
        card = new Border {
            Width = PillW, Height = PillH,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            SnapsToDevicePixels = true,
            Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 5, Direction = 270, Opacity = 0.45, Color = Colors.Black },
            Margin = new Thickness(Pad, 0, Pad, 0),
            RenderTransform = slide,
        };
        // With the live blur the card is see-through, and a shadow cast by the card
        // itself would darken it from inside: this one is drawn only around it.
        shade = new System.Windows.Shapes.Path { Fill = Brushes.Black, Effect = card.Effect };
        shadeHost = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed, RenderTransform = slide };
        shadeHost.Children.Add(shade);
        cardShadow = card.Effect;
        root.Children.Add(shadeHost);
        below = new Canvas { RenderTransform = slide };
        above = new Canvas { RenderTransform = slide };
        root.Children.Add(below);
        root.Children.Add(card);
        root.Children.Add(above);
        Content = root;

        // Layers inside the card, bottom to top: blurred backdrop, tint, sheen, content.
        inner = new Grid { ClipToBounds = true };
        card.Child = inner;
        backCanvas = new Canvas { ClipToBounds = true };
        backdrop = new Image { Stretch = Stretch.Fill, Effect = photoBlur };
        RenderOptions.SetBitmapScalingMode(backdrop, BitmapScalingMode.HighQuality);
        softHost = new Grid();
        softHost.Children.Add(backdrop);
        backCanvas.Children.Add(softHost);
        glassHost = new Grid();  // an effect is applied before its own element's clip: the glass needs the clipped picture
        glassHost.Children.Add(backCanvas);
        inner.Children.Add(glassHost);
        tintLayers = new Grid();
        tintBase = new Border();
        tintColor = new Border();
        tintLayers.Children.Add(tintBase);
        tintLayers.Children.Add(tintColor);
        inner.Children.Add(tintLayers);
        sheen = new Border();
        inner.Children.Add(sheen);

        card.SizeChanged += (s, e) => Reshape();

        // ---- full layout: Apple's, from the notification in its macOS 27 design file
        content = new Grid { Width = Wide, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Opacity = 0 };
        for (int i = 0; i < 4; i++) content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.Children.Add(content);

        mainArea = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand, MinHeight = Tall };
        mainArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TextAt) });
        mainArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(mainArea);

        face = new Grid { Width = Photo, Height = Photo, Margin = new Thickness(Beside, Beside, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        avatar = new Ellipse();
        initial = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
                                  HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        face.Children.Add(avatar);
        face.Children.Add(initial);
        // The app's icon on the sender's photo: a small rounded square.
        appBadge = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4.5), HorizontalAlignment = HorizontalAlignment.Right,
                                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -2), Visibility = Visibility.Collapsed };
        face.Children.Add(appBadge);
        mainArea.Children.Add(face);

        var text = new Grid { Margin = new Thickness(0, 14, 16, 14), VerticalAlignment = VerticalAlignment.Center };
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        text.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        text.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        mainArea.Children.Add(text);
        titleText = new TextBlock { FontSize = 13, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
        bodyText = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, LineHeight = 16,
                                   LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 32 };
        Grid.SetRow(bodyText, 1);
        Grid.SetColumnSpan(bodyText, 2);
        var time = new StackPanel { Orientation = Orientation.Horizontal, Height = 15, Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        moreText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Padding = new Thickness(6, 3, 7, 4), Margin = new Thickness(0, -3, 0, -4), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        moreText.RenderTransform = moreLift;
        moreText.MouseEnter += (s, e) => Peek(true);
        moreText.MouseLeave += (s, e) => Peek(false);
        moreText.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleStack(); };
        whenText = new TextBlock { FontSize = 11 };
        time.Children.Add(moreText);
        time.Children.Add(whenText);
        Grid.SetColumn(time, 1);
        text.Children.Add(titleText);
        text.Children.Add(bodyText);
        text.Children.Add(time);
        mainArea.MouseLeftButtonUp += (s, e) => { if (menuShown) CloseMenu(); else Open(); };  // the edges below open the stack instead

        // ---- on hover: the arrow and "..." at the top right, Options at the bottom right
        chevron = Stroke("M0,0 L4.5,4.5 L0,9", 1.7);
        chevron.RenderTransformOrigin = new Point(0.5, 0.5);
        chevron.RenderTransform = turn;
        chevronBtn = Corner(chevron, 8, () => { listOpen = !listOpen; CloseMenu(); CloseStack(); Relayout(true); });
        var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++) dots.Children.Add(new Ellipse { Width = 2.8, Height = 2.8, Margin = new Thickness(1, 0, 1, 0) });
        dotsBtn = Corner(dots, 28, () => { if (menuShown) CloseMenu(); else OpenMenu(muteChoices, lastApp + " Notifications", dotsBtn, 2); });
        mainArea.Children.Add(chevronBtn);
        mainArea.Children.Add(dotsBtn);
        var op = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(13, 0, 11, 1) };
        op.Children.Add(new TextBlock { Text = "Options", FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center });
        optionsArrow = Stroke("M0,0 L3.5,3.5 L7,0", 1.7);
        optionsArrow.Margin = new Thickness(6, 2, 0, 0);
        op.Children.Add(optionsArrow);
        optionsBtn = new Border { Height = 22, CornerRadius = new CornerRadius(11), Child = op, Cursor = Cursors.Arrow, HorizontalAlignment = HorizontalAlignment.Right,
                                  VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 30, 12, 0), Opacity = 0, IsHitTestVisible = false, BorderThickness = new Thickness(0) };
        Grid.SetColumnSpan(optionsBtn, 2);
        optionsBtn.MouseEnter += (s, e) => optionsBtn.Background = ButtonFill(true);
        optionsBtn.MouseLeave += (s, e) => optionsBtn.Background = ButtonFill(false);
        optionsBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (menuShown) CloseMenu(); else OpenMenu(choices, null, optionsBtn, 6); };
        mainArea.Children.Add(optionsBtn);

        // ---- a call's buttons
        buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(Beside, 0, Beside, Beside), Visibility = Visibility.Collapsed };
        Grid.SetRow(buttons, 1);
        content.Children.Add(buttons);

        // ---- the reply field
        replyRow = new Grid { Margin = new Thickness(Beside, 0, Beside, Beside), Visibility = Visibility.Collapsed };
        replyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        replyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(replyRow, 2);
        replyRow.RenderTransform = replyMove;
        content.Children.Add(replyRow);
        replyBox = new Border { Height = 30, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(1) };
        var rg = new Grid();
        replyHint = new TextBlock { Margin = new Thickness(13, 0, 8, 1), VerticalAlignment = VerticalAlignment.Center, FontSize = 13, IsHitTestVisible = false };
        reply = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 13,
                              VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(9, 0, 9, 1) };
        reply.TextChanged += (s, e) => { replyHint.Visibility = reply.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; caretStill = 0; };
        reply.SelectionChanged += (s, e) => caretStill = 0;
        reply.PreviewMouseLeftButtonDown += (s, e) => StartTyping();
        reply.PreviewKeyDown += (s, e) => {
            // The reason it failed is showing: any key brings your text back at once.
            if (noting && !sending && reply.Text.Length > 0) { if (replyWait != null) replyWait.Stop(); Note(null); if (e.Key == Key.Enter) e.Handled = true; }
        };
        reply.KeyDown += (s, e) => {
            if (e.Key == Key.Enter) { e.Handled = true; SendReply(); }
            else if (e.Key == Key.Escape && !sending) { e.Handled = true; reply.Text = ""; StopTyping(); }
        };
        replyNote = new TextBlock { Margin = new Thickness(13, 0, 8, 1), VerticalAlignment = VerticalAlignment.Center, FontSize = 13, IsHitTestVisible = false, Opacity = 0, TextTrimming = TextTrimming.CharacterEllipsis };
        rg.Children.Add(replyHint);
        rg.Children.Add(reply);
        rg.Children.Add(replyNote);
        rg.Children.Add(caret);
        replyBox.Child = rg;
        replyRow.Children.Add(replyBox);
        sendBtn = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = "Send",
            Child = new System.Windows.Shapes.Path { Data = Geometry.Parse("M4.5,10.5 L4.5,0.5 M0,5 L4.5,0.5 L9,5"), Stroke = Brushes.White, StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        sendBtn.MouseEnter += (s, e) => { if (!glassOn) sendBtn.Opacity = 0.88; else sendBtn.Background = Overlay(0x22); };
        sendBtn.MouseLeave += (s, e) => { sendBtn.Opacity = 1; if (glassOn) sendBtn.Background = Brushes.Transparent; };
        sendBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; SendReply(); };
        Grid.SetColumn(sendBtn, 1);
        replyRow.Children.Add(sendBtn);

        // ---- the expanded bubble's list
        list = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 5) };
        Grid.SetRow(list, 3);
        list.RenderTransform = listMove;
        content.Children.Add(list);

        // ---- pieces of their own around the card
        // Behind everything of an open stack: next to nothing to see (1/255), but the mouse is still "inside" between the cards.
        stackGround = new Border { Background = B(1, 0, 0, 0), Visibility = Visibility.Collapsed };
        below.Children.Add(stackGround);
        shelf2Pane = new Pane(this);
        shelfPane = new Pane(this);
        foreach (var p in new[] { shelf2Pane, shelfPane }) {
            below.Children.Add(p.Root);
            p.Root.Background = B(1, 0, 0, 0);
            p.Root.Cursor = Cursors.Hand;
            p.Root.RenderTransform = shelfDrop;
            p.Root.MouseEnter += (s, e) => Peek(true);
            p.Root.MouseLeave += (s, e) => Peek(false);
            p.Root.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleStack(); };
        }
        menuPane = new Pane(this);
        above.Children.Add(menuPane.Root);
        closePane = new Pane(this);
        above.Children.Add(closePane.Root);
        closeGlyph = Stroke("M0,0 L6.4,6.4 M6.4,0 L0,6.4", 1.5);
        closePane.Content.Children.Add(closeGlyph);
        closePane.Root.Opacity = 0;
        closePane.Root.Visibility = Visibility.Visible;
        closePane.Root.IsHitTestVisible = false;
        closePane.Root.ToolTip = "Dismiss";
        // One more of them for the older messages: it goes to the one under the mouse.
        cardClose = new Pane(this);
        above.Children.Insert(0, cardClose.Root);
        cardCloseGlyph = Stroke("M0,0 L6.4,6.4 M6.4,0 L0,6.4", 1.5);
        cardClose.Content.Children.Add(cardCloseGlyph);
        cardClose.Root.Opacity = 0;
        cardClose.Root.IsHitTestVisible = false;
        cardClose.Root.Visibility = Visibility.Visible;
        cardClose.Root.ToolTip = "Delete";
        cardClose.Root.MouseLeftButtonUp += (s, e) => { e.Handled = true; DeleteOlder(overCard); };
        cardLeave.Tick += (s, e) => { cardLeave.Stop(); if (!cardClose.Root.IsMouseOver && !onCard) HideCardClose(); };
        cardClose.Root.MouseLeave += (s, e) => { cardLeave.Stop(); cardLeave.Start(); };
        closePane.Root.MouseLeftButtonUp += (s, e) => { e.Handled = true; Dismiss(); };

        // ---- compact layout (size 0): pill high, one line
        compact = new Grid { Height = PillH, Width = CompactW, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                             Opacity = 0, Visibility = Visibility.Collapsed, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        compact.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var cFace = new Grid { Width = 21, Height = 21, Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        cAvatar = new Ellipse();
        cInitial = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
                                   HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        cFace.Children.Add(cAvatar);
        cFace.Children.Add(cInitial);
        cAppBadge = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Right,
                                 VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1), Visibility = Visibility.Collapsed };
        cFace.Children.Add(cAppBadge);
        compact.Children.Add(cFace);
        cText = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 14, 0) };
        Grid.SetColumn(cText, 1);
        compact.Children.Add(cText);
        compact.MouseLeftButtonUp += (s, e) => Open();
        inner.Children.Add(compact);
        inner.Children.Add(rimPath);

        ApplyTheme();

        // The card, the close button and an open menu count as one: leaving means leaving all of them.
        foreach (var el in new UIElement[] { card, closePane.Root, menuPane.Root, shelfPane.Root, shelf2Pane.Root, stackGround, cardClose.Root }) {
            el.MouseEnter += (s, e) => { leave.Stop(); if (!hovering) HoverIn(); };
            el.MouseLeave += (s, e) => { leave.Stop(); leave.Start(); };
        }
        leave.Tick += (s, e) => {
            leave.Stop();
            bool inside = card.IsMouseOver || closePane.Root.IsMouseOver || menuPane.Root.IsMouseOver || shelfPane.Root.IsMouseOver || shelf2Pane.Root.IsMouseOver || stackGround.IsMouseOver || cardClose.Root.IsMouseOver;
            foreach (var p in cards) inside |= p.Root.IsMouseOver;
            if (hovering && !inside) HoverOut();
        };
        card.MouseRightButtonUp += (s, e) => Dismiss();
        Deactivated += (s, e) => {
            typing = false;
            before = IntPtr.Zero;      // you went somewhere else yourself
            NoActivate(true);
            if (!pinned && !hovering && !sending && !noting && reply.Text.Length == 0 && expanded && !collapsing) { hoverOpen = false; Relayout(); }
        };

        tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        int n = 0;
        tick.Tick += (s, e) => {
            // A message that came while you were writing waits until your answer is on its way.
            if (held != null && !Answering && !noting && !(expanded && typing)) { var h = held; held = null; Handle(h); }
            if (!IsVisible) return;
            if (expanded && !collapsing && !hovering && !typing && !sending && !noting && !menuShown && !stackOpen && DateTime.Now >= collapseAt.AddSeconds(reply.Text.Length > 0 ? 30 : 0)) Collapse();  // a half-written reply isn't thrown away so soon
            if (++n % 10 == 0 && !typing) KeepOnTop(); // Fenn re-asserts its own topmost now and then
        };
        tick.Start();

        SourceInitialized += (s, e) => {
            hwnd = new WindowInteropHelper(this).Handle;
            NoActivate(true);
        };

        // Fenn just raised itself over us: back on top, the bubble last.
        FennWatch.Raised += () => {
            if (marker != null) marker.KeepOnTop();
            if (IsVisible) KeepOnTop();
        };
    }

    System.Windows.Shapes.Path chevron, optionsArrow;
    readonly RotateTransform turn = new RotateTransform();
    readonly DispatcherTimer leave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };

    static System.Windows.Shapes.Path Stroke(string data, double width) {
        return new System.Windows.Shapes.Path { Data = Geometry.Parse(data), StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    /// A small button in the top right corner, `right` from the edge.
    Border Corner(UIElement child, double right, Action click) {
        var b = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Child = child, Background = Brushes.Transparent, Cursor = Cursors.Arrow, Opacity = 0, IsHitTestVisible = false,
                             HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, right, 0) };
        Grid.SetColumnSpan(b, 2);
        b.MouseEnter += (s, e) => b.Background = Overlay(0x1E);
        b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (s, e) => { e.Handled = true; click(); };
        return b;
    }

    void HoverIn() {
        hovering = true;
        if (!expanded || collapsing) return;
        bool pill = !FullLayout;
        hoverOpen = true;
        // The reply field opens with it, when the app takes replies.
        if (pill || ReplyOpen) Relayout(!pill); else ShowControls();
    }

    void HoverOut() {
        hovering = false;
        if (collapseAt < DateTime.Now.AddSeconds(1.5)) collapseAt = DateTime.Now.AddSeconds(1.5);
        CloseMenu();
        CloseStack();
        if (!expanded || collapsing) return;
        if (pinned || typing || sending || noting || reply.Text.Length > 0) { ShowControls(); return; }
        hoverOpen = listOpen = false;
        Relayout();
    }

    /// What only shows under the mouse. The time makes room for the arrow, like on a Mac.
    void ShowControls() {
        bool on = hovering && expanded && !collapsing && FullLayout, more = on && !pinned && choices.Count > 0;
        bool options = more && !listOpen;
        Show(chevronBtn, more); Show(dotsBtn, on && !pinned && listOpen);
        optionsBtn.IsHitTestVisible = options;
        Fade(optionsBtn, options ? 1 : 0, options ? 170 : 110, options && listShown != listOpen ? 90 : 0);
        Fade(whenText, more ? 0 : 1, 140);
        Fade(moreText, listOpen ? 0 : 1, 140);
        moreText.IsHitTestVisible = !listOpen;
        moreLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(more ? 17 - TimeCentre() : 0, TimeSpan.FromSeconds(0.4)) { EasingFunction = new SpringEase(0.28, 1, 0.4, 0) });  // in line with the arrow, clear of Options
        MaskBody(options);
        Show(closePane.Root, on || (hovering && expanded && !collapsing));
        turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(listOpen ? 90 : 0, TimeSpan.FromSeconds(0.6)) { EasingFunction = new SpringEase(0.36, 1, 0.6, 0) });
        // More messages behind this one: the edge of the next card shows below it.
        bool shelf = lastMore > 0 && expanded && !collapsing && FullLayout && !listOpen && !pinned && !stackOpen;
        ShowShelf(shelfPane, shelf);
        ShowShelf(shelf2Pane, shelf && lastMore > 1);
    }

    void ShowShelf(Pane p, bool on) {
        if (on) p.Root.Visibility = Visibility.Visible;
        p.Root.IsHitTestVisible = on;
        Fade(p.Root, on ? 1 : 0, on ? 240 : 90, on ? 220 : 0);
    }

    // ---- the stack: older messages of the same chat. Their edges show below the bubble; a click
    // on those (or on "+2 more") lays them out as cards of their own, like on a Mac. A click on a
    // message, the newest or an older one, opens it.
    class Older { public string Id, Text, When; }
    readonly System.Collections.Generic.List<Older> older = new System.Collections.Generic.List<Older>();
    readonly System.Collections.Generic.List<Pane> cards = new System.Collections.Generic.List<Pane>();
    readonly TranslateTransform shelfDrop = new TranslateTransform(), moreLift = new TranslateTransform();
    bool stackOpen;
    int stackTurn;
    double stackBottom;

    void Peek(bool on) {
        double to = on && !stackOpen ? 3 * Scales[size] : 0;
        shelfDrop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(to, TimeSpan.FromSeconds(0.4)) { EasingFunction = new SpringEase(0.28, 1, 0.4, 0) });
    }

    void ToggleStack() {
        if (stackOpen) { CloseStack(); ShowControls(); NeedRows(); }
        else if (older.Count > 0) OpenStack();
        else if (lastMore > 0) { Say("history"); Collapse(); }  // the shown ones are deleted, the rest is in Fenn
    }

    void OpenStack() {
        CloseMenu();
        if (listOpen) { listOpen = false; Relayout(true); }
        stackOpen = true;
        onCard = false;
        HideCardClose();
        int turnNow = ++stackTurn;
        Peek(false);
        moreText.Text = "Show less";
        double s = Scales[size], w = Math.Round(Wide * s), left = LeftFor(w + 2 * EarW) + EarW, y = toH, k = FennLayout.Scale();
        int left_ = lastMore - older.Count, n = older.Count + (left_ > 0 ? 1 : 0);
        while (cards.Count < n) {
            var p = new Pane(this);
            below.Children.Insert(3, p.Root);   // over the shelves, under the card
            p.Root.MouseEnter += (o, e) => { leave.Stop(); if (!hovering) HoverIn(); };
            p.Root.MouseLeave += (o, e) => { leave.Stop(); leave.Start(); };
            cards.Add(p);
        }
        for (int i = 0; i < n; i++) {
            var p = cards[i];
            bool rest = i >= older.Count;   // "3 more in Fenn"
            p.Content.Children.Clear();
            var el = rest ? RestLine(left_) : CardLine(older[i]);
            el.LayoutTransform = new ScaleTransform(s, s);
            p.Content.Children.Add(el);
            el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double h = Math.Ceiling(el.DesiredSize.Height), pw = rest ? Math.Ceiling(el.DesiredSize.Width) : w;
            y += 8 * s;
            double x = left + (w - pw) / 2;
            p.Look(glassOn, style, 3);
            if (glassOn && glassTo.W > 0) p.Tint(glassTo, TimeSpan.Zero);
            p.Layout(Math.Round(x * k) / k, Math.Round(y * k) / k, pw, h, rest ? h / 2 : cornerSize);
            // Out from behind the bubble: small and high up at first, then to its place. No bounce.
            // (See-through ones over each other would make dark bands: those only come a short way.)
            double from = LiveSeen ? -26 * s : toH - h - y;
            var size_ = new ScaleTransform(LiveSeen ? 0.86 : 0.72, LiveSeen ? 0.86 : 0.72);
            var move = new TranslateTransform(0, from);
            var both = new TransformGroup();
            both.Children.Add(size_); both.Children.Add(move);
            p.Root.RenderTransformOrigin = new Point(0.5, 0.5);
            p.Root.RenderTransform = both;
            p.Root.Visibility = Visibility.Visible;
            p.Root.IsHitTestVisible = true;
            var go = new DoubleAnimation(1, TimeSpan.FromSeconds(0.7)) { EasingFunction = new SpringEase(0.4, 1, 0.7, 0) };
            size_.BeginAnimation(ScaleTransform.ScaleXProperty, go);
            size_.BeginAnimation(ScaleTransform.ScaleYProperty, go);
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromSeconds(0.7)) { EasingFunction = new SpringEase(0.4, 1, 0.7, 0) });
            p.Root.BeginAnimation(OpacityProperty, null);
            p.Root.Opacity = 0;
            Fade(p.Root, 1, 170, 20 + 15 * i);
            p.Content.BeginAnimation(OpacityProperty, null);
            p.Content.Opacity = 0;   // once the cards are clear of each other
            Fade(p.Content, 1, 190, 100 + 20 * i);
            y += h;
        }
        for (int i = n; i < cards.Count; i++) cards[i].Root.Visibility = Visibility.Collapsed;
        stackBottom = y;
        Canvas.SetLeft(stackGround, left); Canvas.SetTop(stackGround, toH - 20);
        stackGround.Width = w; stackGround.Height = y - toH + 20;
        stackGround.Visibility = Visibility.Visible;
        ShowControls();
        NeedRows();
    }

    void CloseStack() {
        if (!stackOpen) return;
        stackOpen = false;
        int turnNow = ++stackTurn;
        moreText.Text = lastMore > 0 ? "+" + lastMore + " more" : "";
        stackGround.Visibility = Visibility.Collapsed;
        onCard = false;
        HideCardClose();
        foreach (var p in cards) {
            var card_ = p;
            p.Root.IsHitTestVisible = false;
            var both = p.Root.RenderTransform as TransformGroup;
            if (both != null && !both.IsFrozen) {
                var back = new SpringEase(0.3, 1, 0.4, 0);
                foreach (var pr in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                    both.Children[0].BeginAnimation(pr, new DoubleAnimation(0.78, TimeSpan.FromSeconds(0.4)) { EasingFunction = back });
                both.Children[1].BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(LiveSeen ? -26 * Scales[size] : toH - p.H - p.Y, TimeSpan.FromSeconds(0.4)) { EasingFunction = back });
            }
            FadeAway(p.Root, 150, () => turnNow == stackTurn && !stackOpen);
        }
    }

    /// An older message, laid out like the bubble itself.
    FrameworkElement CardLine(Older m) {
        var g = new Grid { Width = Wide, MinHeight = Tall, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TextAt) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var f = new Grid { Width = Photo, Height = Photo, Margin = new Thickness(Beside, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        f.Children.Add(new Ellipse { Fill = avatar.Fill });
        if (initial.Text.Length > 0) f.Children.Add(new TextBlock { Text = initial.Text, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (appBadge.Visibility == Visibility.Visible) f.Children.Add(new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4.5), Background = appBadge.Background, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -2) });
        g.Children.Add(f);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 14, 16, 14) };
        var name = new TextBlock { FontSize = 13, Foreground = Ink(1), TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
        AddRich(name.Inlines, string.IsNullOrEmpty(lastTitle) ? lastApp : lastTitle, 13, null, FontWeights.Bold);
        text.Children.Add(name);
        var body = new TextBlock { FontSize = 13, Foreground = Ink(1), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 32 };
        AddRich(body.Inlines, m.Text, 13, null, FontWeights.Normal);
        text.Children.Add(body);
        Grid.SetColumn(text, 1);
        Grid.SetColumnSpan(text, 2);
        g.Children.Add(text);
        var when = new TextBlock { Text = m.When, FontSize = 11, Foreground = whenText.Foreground, Margin = new Thickness(8, 18, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        body.Measure(new Size(Wide - TextAt - 16, 100));
        if (body.DesiredSize.Height > 17) when.Margin = new Thickness(8, 15, 16, 0);  // level with the name
        Grid.SetColumn(when, 2);
        g.Children.Add(when);
        // At rest it looks like the bubble; under the mouse a little darker. (Black can't get darker: Solid gets lighter.)
        g.MouseEnter += (s, e) => { g.Background = style == "solid" && dark ? Overlay(0x16) : B(dark ? (byte)0x38 : (byte)0x12, 0, 0, 0); OverCard(m); };
        g.MouseLeave += (s, e) => { g.Background = Brushes.Transparent; onCard = false; cardLeave.Stop(); cardLeave.Start(); };
        g.MouseLeftButtonUp += (s, e) => { e.Handled = true; Say("click|" + m.Id); Collapse(); };
        return g;
    }

    readonly DispatcherTimer cardLeave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
    Older overCard;
    bool onCard;

    void OverCard(Older m) {
        int i = older.IndexOf(m);
        if (!stackOpen || i < 0) return;
        cardLeave.Stop();
        onCard = true;
        if (overCard == m && cardClose.Root.IsHitTestVisible) return;
        overCard = m;
        var p = cards[i];
        double s = Scales[size];
        cardClose.Layout(p.X + 4 * s - 10 * s, p.Y + 5.5 * s - 10 * s, 20 * s, 20 * s, 10 * s);
        cardClose.Root.BeginAnimation(OpacityProperty, null);
        cardClose.Root.Opacity = 0;
        cardClose.Root.IsHitTestVisible = true;
        Fade(cardClose.Root, 1, 150);
    }

    void HideCardClose() {
        overCard = null;
        cardClose.Root.IsHitTestVisible = false;
        Fade(cardClose.Root, 0, 110);
    }

    /// Takes one older message out: it fades, the ones below move up.
    void DeleteOlder(Older m) {
        int i = m == null ? -1 : older.IndexOf(m);
        if (!stackOpen || i < 0) return;
        Say("delete|" + m.Id);
        onCard = false;
        HideCardClose();
        var gone = cards[i];
        older.RemoveAt(i);
        cards.RemoveAt(i);
        lastMore = Math.Max(0, lastMore - 1);
        gone.Root.IsHitTestVisible = false;
        var both = gone.Root.RenderTransform as TransformGroup;
        if (both != null && !both.IsFrozen)
            foreach (var pr in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                both.Children[0].BeginAnimation(pr, new DoubleAnimation(0.92, TimeSpan.FromMilliseconds(180)));
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
        a.Completed += (s, e) => below.Children.Remove(gone.Root);
        gone.Root.BeginAnimation(OpacityProperty, a);
        if (older.Count == 0) { CloseStack(); ShowControls(); NeedRows(); return; }
        double up = gone.H + 8 * Scales[size];
        for (int n = i; n < cards.Count; n++) {
            var p = cards[n];
            if (p.Root.Visibility != Visibility.Visible) continue;
            double y = Math.Round((p.Y - up) * FennLayout.Scale()) / FennLayout.Scale(), from = p.Y - y;
            p.Layout(p.X, y, p.W, p.H, p.R);
            var t = p.Root.RenderTransform as TransformGroup;
            if (t != null && !t.IsFrozen) t.Children[1].BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, TimeSpan.FromSeconds(0.6)) { EasingFunction = new SpringEase(0.34, 1, 0.6, 0) });
        }
        stackBottom -= up;
        stackGround.Height = Math.Max(0, stackGround.Height - up);
    }

    FrameworkElement RestLine(int n) {
        var b = new Border { Height = 24, Background = Brushes.Transparent, Cursor = Cursors.Hand, Padding = new Thickness(13, 0, 13, 1),
            Child = new TextBlock { Text = n + " more in Fenn", FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Ink(0.85), VerticalAlignment = VerticalAlignment.Center } };
        b.MouseLeftButtonUp += (s, e) => { e.Handled = true; Say("history"); Collapse(); };
        return b;
    }

    double TimeCentre() {
        try { return titleText.TransformToVisual(mainArea).Transform(new Point(0, 8.5)).Y; } catch (InvalidOperationException) { return 25; }
    }

    static void Show(UIElement el, bool on) {
        el.IsHitTestVisible = on;
        Fade(el, on ? 1 : 0, on ? 160 : 110);
    }

    // The last line of the message runs out before the Options button instead of under it.
    void MaskBody(bool on) {
        if (!on) {
            if (bodyFade == null) return;
            var back = new ColorAnimation(Colors.Black, TimeSpan.FromMilliseconds(120));
            var mine = bodyFade;
            back.Completed += (s, e) => { if (bodyFade == mine) { bodyText.OpacityMask = null; bodyFade = null; } };
            if (listOpen) { bodyText.OpacityMask = null; bodyFade = null; }  // it may get more lines now
            else bodyFade.BeginAnimation(GradientStop.ColorProperty, back);
            return;
        }
        double w = bodyText.ActualWidth, h = bodyText.ActualHeight, end = w + 16 - 12 - optionsBtn.ActualWidth - 4;
        if (w < 1 || h < 1 || end < 20) return;
        bodyFade = new GradientStop(Colors.Black, end / w);
        var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        fade.GradientStops.Add(new GradientStop(Colors.Black, Math.Max(0, (end - 26) / w)));
        fade.GradientStops.Add(bodyFade);
        var d = new DrawingGroup();
        if (h > 17) d.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0, 0, w, h - 16))));
        d.Children.Add(new GeometryDrawing(fade, null, new RectangleGeometry(new Rect(0, Math.Max(0, h - 16), w, Math.Min(16, h)))));
        lines = new SolidColorBrush(Colors.Black);
        d.Children.Add(new GeometryDrawing(lines, null, new RectangleGeometry(new Rect(0, h, w, 140))));  // lines still being covered
        bodyText.OpacityMask = new DrawingBrush(d) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h + 140), ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, w, h + 140), Stretch = Stretch.Fill };
        bodyFade.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.FromArgb(0, 0, 0, 0), TimeSpan.FromMilliseconds(160)));
    }
    GradientStop bodyFade;
    SolidColorBrush lines;   // the lines a closed message doesn't have

    // ---- the menu: a separate piece of glass, 24 high entries, blue under the mouse
    bool menuShown;

    void OpenMenu(System.Collections.Generic.List<Choice> items, string title, FrameworkElement at, double gap) {
        if (items.Count == 0) return;
        double s = Scales[size];
        var col = new StackPanel { Margin = new Thickness(5, 5, 5, 5) };
        var ink = Ink(1);
        if (title != null) col.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ink(0.38), Height = 24, Padding = new Thickness(10, 3, 10, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 250 });
        foreach (var c in items) {
            var choice = c;
            var t = new TextBlock { Text = c.Text, FontSize = 13, Foreground = ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 14, 1), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230 };
            var b = new Border { Height = 24, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = t, Cursor = Cursors.Arrow };
            b.MouseEnter += (o, e) => { b.Background = Blue(true); t.Foreground = Brushes.White; };
            b.MouseLeave += (o, e) => { b.Background = Brushes.Transparent; t.Foreground = ink; };
            b.MouseLeftButtonUp += (o, e) => { e.Handled = true; CloseMenu(); choice.Run(); };
            col.Children.Add(b);
        }
        menuPane.Content.Children.Clear();
        menuPane.Content.Children.Add(col);
        col.LayoutTransform = new ScaleTransform(s, s);
        col.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = Math.Ceiling(Math.Max(col.DesiredSize.Width, 120 * s)), h = Math.Ceiling(col.DesiredSize.Height);
        var p = at.TransformToVisual(card).Transform(new Point(at.ActualWidth, at.ActualHeight));
        double cardW = card.ActualWidth, right = LeftFor(cardW) + cardW - EarW + (FennLayout.Placement == "right" ? 0 : 10 * s);
        double k = FennLayout.Scale();  // on whole pixels, for sharp text
        menuPane.Layout(Math.Round((right - w) * k) / k, Math.Round((p.Y + gap * s) * k) / k, w, h, 12 * s);
        menuShown = true;
        NeedRows();
        // The glass opens, the text is simply there: it doesn't move or stretch with it.
        var grow = new ScaleTransform(0.9, 0.82);
        menuPane.Plate(grow, new Point(0.85, 0));
        menuPane.Root.Visibility = Visibility.Visible;
        menuPane.Root.IsHitTestVisible = true;
        var pop = new DoubleAnimation(1, TimeSpan.FromSeconds(0.5)) { EasingFunction = new SpringEase(0.3, 1, 0.5, 0) };
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        Fade(menuPane.Root, 1, 110);
        menuPane.Content.BeginAnimation(OpacityProperty, null);
        menuPane.Content.Opacity = 0;
        Fade(menuPane.Content, 1, 150, 50);
    }

    void CloseMenu() {
        if (!menuShown) return;
        menuShown = false;
        menuPane.Root.IsHitTestVisible = false;
        FadeAway(menuPane.Root, 140, () => !menuShown);
    }

    // ---- the expanded bubble: every choice on a line of its own
    void BuildList() {
        list.Children.Clear();
        for (int i = 0; i < choices.Count; i++) {
            var choice = choices[i];
            list.Children.Add(new Border { Height = 1, Background = Overlay(dark ? (byte)0x22 : (byte)0x1C), Margin = new Thickness(i == 0 ? 12 : 16, 0, i == 0 ? 12 : 16, i == 0 ? 3 : 0) });
            var t = new TextBlock { Text = choice.Text, FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Ink(1), HorizontalAlignment = HorizontalAlignment.Center,
                                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var b = new Border { Height = 28, Margin = new Thickness(9, 0, 9, 0), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = t, Cursor = Cursors.Arrow };
            b.MouseEnter += (s, e) => b.Background = Overlay(0x1C);
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; CloseMenu(); choice.Run(); };
            list.Children.Add(b);
        }
    }

    // Apple's colours for text and buttons (macOS 27 design file)
    SolidColorBrush Ink(double a) { return dark ? B((byte)(0xF5 * a), 0xF5, 0xF5, 0xF5) : B((byte)(0xFF * a), 0x1A, 0x1A, 0x1A); }
    SolidColorBrush Blue(bool menu) { return new SolidColorBrush(BlueColor(menu)); }
    Color BlueColor(bool menu) { return menu ? Color.FromRgb(0x00, 0x69, 0xF9) : dark ? Color.FromRgb(0x00, 0x91, 0xFF) : Color.FromRgb(0x00, 0x88, 0xFF); }

    // ------------------------------------------------------------------ window bits

    void NoActivate(bool on) {
        if (hwnd == IntPtr.Zero) return;
        int ex = GetWindowLong(hwnd, -20) | 0x80; // WS_EX_TOOLWINDOW: no taskbar or Alt+Tab entry
        ex = on ? ex | 0x08000000 : ex & ~0x08000000; // WS_EX_NOACTIVATE: never steal focus
        SetWindowLong(hwnd, -20, ex);
    }

    void KeepOnTop() {
        if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    // ---- answering: the bubble says how it went, keeps the text if it didn't, and gives the keyboard back

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    TextBlock replyNote;
    IntPtr before;                  // the window that had the keyboard before you clicked the reply field
    string sentId, held;            // held: the command of a message that waits
    DispatcherTimer replyWait;
    bool Answering { get { return sending || (typing && reply.Text.Length > 0); } }

    void After(double ms, Action a) {
        if (replyWait != null) replyWait.Stop();
        var t = replyWait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (s, e) => { t.Stop(); a(); };
        t.Start();
    }

    void Note(string text) {
        noting = text != null;
        if (noting) { replyNote.Text = text; replyNote.ToolTip = text; }
        Fade(replyNote, noting ? 1 : 0, 140); Fade(reply, noting ? 0 : 1, 140); Fade(replyHint, noting ? 0 : 1, 140);
        sendBtn.IsHitTestVisible = !noting;
    }

    void GiveBack() {
        if (typing && before != IntPtr.Zero && before != hwnd && GetForegroundWindow() == hwnd) SetForegroundWindow(before);
        before = IntPtr.Zero;
    }

    void AnswerReset() {
        if (replyWait != null) replyWait.Stop();
        sending = false; reply.IsReadOnly = false; Note(null);
    }

    void Replied(string id, bool ok, string why) {
        if (!sending || id != sentId) return;
        sending = false; reply.IsReadOnly = false;
        if (ok) {
            reply.Text = "";
            Note(why.Length > 0 ? why : "Sent \u2713");
            After(why.Length > 0 ? 1700 : 620, () => { noting = false; if (current == id) Collapse(); });
        } else {
            Note(why.Length > 0 ? why : "It wasn't sent");
            After(2800, () => { Note(null); collapseAt = DateTime.Now.AddSeconds(8); });
        }
    }

    // The cursor in the reply field: glowing and gliding, like the one in the search bar.
    readonly Canvas caret = new Canvas { IsHitTestVisible = false, Opacity = 0 };
    Rectangle caretBar; double caretX, caretStill; TimeSpan caretLast; bool caretOn;

    void CaretFrame(object s, EventArgs e) {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = Math.Min(0.05, (now - caretLast).TotalSeconds); caretLast = now;
        if (dt <= 0) return;
        bool show = typing && !sending && !noting && reply.IsKeyboardFocused;
        if (!typing && !sending) { CompositionTarget.Rendering -= CaretFrame; caretOn = false; caret.Opacity = 0; return; }
        Rect r = Rect.Empty;
        try { r = reply.GetRectFromCharacterIndex(reply.CaretIndex); } catch { }
        if (!show || r.IsEmpty || double.IsInfinity(r.X) || reply.SelectionLength > 0) { caret.Opacity = 0; return; }
        caretX += (r.X - caretX) * (1 - Math.Exp(-dt * 34));
        caretStill += dt;
        caret.Opacity = caretStill < 0.5 ? 1 : 0.5 + 0.5 * Math.Cos((caretStill - 0.5) * 5.6);
        caretBar.Fill = reply.Foreground;
        foreach (UIElement c in caret.Children) Canvas.SetLeft(c, caretX + (double)((FrameworkElement)c).Tag);
    }

    void CaretStart() {
        if (caretBar == null) {
            Action<double, double, double, Color> glow = (x, w, h, c) => {
                var g = new Ellipse { Width = w, Height = h, Tag = x - w / 2, Fill = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B)) };
                Canvas.SetTop(g, 14 - h / 2); caret.Children.Add(g);
            };
            glow(3, 17, 24, Color.FromArgb(0x78, 0x5A, 0xA8, 0xFF));
            glow(-2, 14, 21, Color.FromArgb(0x70, 0xFF, 0xC4, 0x6A));
            caretBar = new Rectangle { Width = 1.6, Height = 16, RadiusX = 0.8, RadiusY = 0.8, Tag = 0.0 };
            Canvas.SetTop(caretBar, 6); caret.Children.Add(caretBar);
        }
        caretStill = 0;
        if (!caretOn) { caretOn = true; caretX = 11; CompositionTarget.Rendering += CaretFrame; }
    }

    void StopTyping() {
        GiveBack();
        typing = false;
        NoActivate(true);
        if (!hovering) hoverOpen = false;
        if (expanded && !collapsing) Relayout();
    }

    void StartTyping() {
        if (sending || noting) return;
        var front = GetForegroundWindow();
        if (front != hwnd) before = front;
        typing = true;
        CaretStart();
        NoActivate(false);
        Activate();
        reply.Focus();
    }

    // ------------------------------------------------------------------ look

    static SolidColorBrush B(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
    SolidColorBrush Overlay(byte a) { return dark ? B(a, 0xFF, 0xFF, 0xFF) : B(a, 0, 0, 0); }

    void ApplyTheme() {
        bool glassy = style != "solid";
        SolidColorBrush strong;
        var dim = dark ? B(0xA8, 0xFF, 0xFF, 0xFF) : B(0x99, 0, 0, 0);
        whenText.Foreground = dim; closeGlyph.Stroke = cardCloseGlyph.Stroke = Ink(0.9);
        titleText.Foreground = bodyText.Foreground = strong = Ink(1);
        chevron.Stroke = optionsArrow.Stroke = Ink(0.85);
        ((TextBlock)((StackPanel)optionsBtn.Child).Children[0]).Foreground = Ink(0.9);
        foreach (Ellipse d in ((StackPanel)dotsBtn.Child).Children) d.Fill = Ink(0.7);
        optionsBtn.Background = ButtonFill(false);
        BuildList();
        moreText.Foreground = new SolidColorBrush(dark ? Lighten(BlueColor(false), 0.22) : BlueColor(false));
        cText.Foreground = strong;
        replyHint.Foreground = dim;
        reply.Foreground = strong; reply.CaretBrush = Brushes.Transparent; replyNote.Foreground = strong;
        // On Glass the shader draws all of these as glass of their own.
        replyBox.Background = glassOn ? Brushes.Transparent : Overlay(0x1C); replyBox.BorderBrush = glassOn ? Brushes.Transparent : Overlay(0x26);
        sendBtn.Background = glassOn ? Brushes.Transparent : Blue(false);
        foreach (Border b in buttons.Children) StyleButton(b);
        LookPanes();

        if (!live) card.Effect = glassOn ? glassShadow : cardShadow;
        glassHost.Effect = glassOn ? glass : null;
        tintLayers.Visibility = glassOn ? Visibility.Collapsed : Visibility.Visible;
        backCanvas.Visibility = glassy ? Visibility.Visible : Visibility.Collapsed;
        backdrop.Effect = glassOn ? (Effect)softX : photoBlur;
        softHost.Effect = glassOn ? softY : null;
        photoBlur.Radius = style == "tinted" ? 40 : 26;
        sheen.Visibility = glassy && !glassOn ? Visibility.Visible : Visibility.Collapsed;
        if (!glassy) {
            tintBase.Background = dark ? B(0xFF, 0, 0, 0) : B(0xFF, 0xF7, 0xF7, 0xFA);  // true black: OLED pixels are off
            tintColor.Background = null;
            card.BorderBrush = dark ? B(0x2A, 0xFF, 0xFF, 0xFF) : B(0x22, 0, 0, 0);
            content.Effect = null; compact.Effect = null;
            return;
        }
        if (glassOn) TintGlass(false);
        // Liquid glass: blurred desktop, a light tint, a top sheen and a bright rim.
        if (style == "tinted") {
            // Smoked glass: almost black, heavily blurred, a touch see-through, like the notch itself.
            byte ta = TintAlpha[Math.Max(0, Math.Min(3, tint))];
            tintBase.Background = dark ? B(ta, 0x0D, 0x0E, 0x12) : B(ta, 0xF3, 0xF3, 0xF6);
            tintColor.Background = null;
        } else {
            tintBase.Background = dark ? B(0x5C, 0x0C, 0x0E, 0x14) : B(0x8C, 0xFF, 0xFF, 0xFF);
            tintColor.Background = null;
        }
        bool smoked = style == "tinted";
        var sh = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        // A soft top-lit sheen that eases out (smoothstep-like), no hard band.
        double top = smoked ? 0x12 : 0x2C;
        double[] at = { 0, 0.12, 0.25, 0.4, 0.55, 0.7, 0.85, 1 };
        double[] k = { 1, 0.86, 0.62, 0.36, 0.17, 0.07, 0.03, 0.04 };
        for (int i = 0; i < at.Length; i++)
            sh.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(top * k[i]), 0xFF, 0xFF, 0xFF), at[i]));
        sheen.Background = sh;
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        rim.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(smoked ? 0x48 : 0xA0), 0xFF, 0xFF, 0xFF), 0));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(smoked ? 0x1C : 0x22), 0xFF, 0xFF, 0xFF), 0.32));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(smoked ? 0x12 : 0x14), 0xFF, 0xFF, 0xFF), 0.68));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(smoked ? 0x30 : 0x70), 0xFF, 0xFF, 0xFF), 1));
        card.BorderBrush = rim;
        if (dark) {
            // A soft shadow keeps text readable on bright wallpapers.
            content.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.45, Color = Colors.Black };
            compact.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.45, Color = Colors.Black };
        } else { content.Effect = null; compact.Effect = null; }
    }

    static Color Lighten(Color c, double t) {
        return Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
    }

    SolidColorBrush ButtonFill(bool hover) { return glassOn ? (hover ? Overlay(0x1E) : Brushes.Transparent) : Overlay(hover ? (byte)0x3A : (byte)0x24); }

    /// Tells the glass where the buttons and the reply field are, every frame while they show.
    void GlassPills(object sender, EventArgs e) {
        int n = 0;
        if (glassOn && content.Visibility == Visibility.Visible && content.Opacity > 0.01) {
            // Grey like Apple's over something dark; over something bright more tint instead, so white text stays clear.
            byte grey = (byte)(dark ? 0x14 + 0x58 * Math.Max(0, 1 - glassLight * 1.9) : 0x90);
            Color plain = dark ? Color.FromRgb(grey, (byte)(grey + 1), (byte)(grey + 4)) : Color.FromRgb(grey, grey, grey);
            double more = dark ? 0.42 : 0.22, solid = 0.94;
            AddPill(ref n, optionsBtn, plain, more, optionsBtn, 1);
            if (replyRow.Visibility == Visibility.Visible) {
                AddPill(ref n, replyBox, plain, dark ? 0.3 : 0.14, replyRow, 1);
                AddPill(ref n, sendBtn, BlueColor(false), solid, replyRow, 1);
            }
            if (buttons.Visibility == Visibility.Visible)
                foreach (Border b in buttons.Children) AddPill(ref n, b, b.Tag is Color ? (Color)b.Tag : plain, b.Tag is Color ? solid : more, buttons, b.Opacity);
        }
        for (int i = n; i < glassPills; i++) glass.NoPill(i);
        glassPills = n;
    }
    int glassPills;

    void AddPill(ref int n, Border b, Color c, double amount, UIElement row, double visible) {
        if (n >= GlassEffect.Pills || b.Visibility != Visibility.Visible || b.ActualWidth <= 0 || row.Opacity < 0.01) return;
        try { glass.Pill(n, b.TransformToVisual(inner).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight)), c, amount, row.Opacity * content.Opacity * visible); n++; }
        catch (InvalidOperationException) { }  // not laid out yet
    }

    void StyleButton(Border b) {
        if (b.Tag is Color) {  // a call's Accept (green) or Decline (red)
            var c = (Color)b.Tag;
            b.Background = b.BorderBrush = glassOn ? Brushes.Transparent : new SolidColorBrush(c);
            ((TextBlock)b.Child).Foreground = Brushes.White;
            return;
        }
        b.Background = ButtonFill(false);
        b.BorderBrush = glassOn ? Brushes.Transparent : Overlay(0x22);
        ((TextBlock)b.Child).Foreground = dark ? Brushes.White : B(0xFF, 0x15, 0x15, 0x1A);
    }

    void Reshape() {
        double w = card.ActualWidth, h = card.ActualHeight;
        if (w <= 0 || h <= 0) return;
        // The card draws its own outline (a Border's corners are plain circles). Fenn's "Notch"
        // shape hangs from the top edge, flaring into it with ears.
        var outline = FennLayout.Notch ? NotchGeometry(w, h) : CardGeometry(w, h);
        inner.Clip = outline;
        rimPath.Data = outline;
        rimPath.Stroke = card.BorderBrush;
        rimPath.Visibility = glassOn ? Visibility.Collapsed : Visibility.Visible;  // the glass draws its own light
        if (glassOn) {
            if (FennLayout.Notch) glass.Shape(w, h, NotchRadius(h), NotchSmoothing(w, h), Ear);
            else glass.Shape(w, h, CardRadius(h), CardSmoothing(w, h), 0);
        }
        // Keep the blurred snapshot lined up with the real desktop behind the card.
        // The snapshot carries a border of repeated edge pixels (padX/padY) so
        // the heavy blur never pulls in transparency at the edges.
        backdrop.Width = Width + padX * 2;
        backdrop.Height = Height + padY * 2;
        if (glassOn) {
            softX.SetValue(SoftEffect.StepProperty, new Point(GlassBlur / 3 / backdrop.Width, 0));
            softY.SetValue(SoftEffect.StepProperty, new Point(0, GlassBlur / 3 / backdrop.Height));
        }
        Canvas.SetLeft(softHost, -CardLeft() - padX);
        Canvas.SetTop(softHost, -padY);
        if (live) ShapeShade();
        if (LiveSeen) ClipBelow();
        double s = Scales[size], left = CardLeft();
        // The close button sits on the corner, half outside. At the very top of the screen it moves down to stay whole.
        double cx = left + EarW + 4 * s, cy = Math.Max(5.5 * s, 10 * s + 1.5 - (pill.Top - FennLayout.Work().Top));
        closePane.Layout(cx - 10 * s, cy - 10 * s, 20 * s, 20 * s, 10 * s);
        double sw = w - 2 * EarW - 32 * s;
        if (sw > 60) {
            shelfPane.Layout(left + EarW + 16 * s, h - 32 * s, sw, 40 * s, cornerSize);
            var hole = outline.Clone();
            hole.Transform = new TranslateTransform(-EarW - 16 * s, -h + 32 * s);
            shelfPane.Hole(hole);
            if (sw > 100) {   // a third message: one more edge
                shelf2Pane.Layout(left + EarW + 31 * s, h - 25 * s, sw - 30 * s, 40 * s, cornerSize);
                hole = outline.Clone();
                hole.Transform = new TranslateTransform(-EarW - 31 * s, -h + 25 * s);
                // Without the part under the first edge: see-through on see-through would be darker.
                var first = Rounded(shelfPane.W, shelfPane.H, shelfPane.R).Clone();
                first.Transform = new TranslateTransform(-15 * s, -7 * s);
                shelf2Pane.Hole(new CombinedGeometry(GeometryCombineMode.Union, hole, first));
            }
        }
    }

    double padX, padY;

    // ---- Glass: the picture behind the bubble goes through glass.hlsl. It starts with a
    // photo and, on Windows 11, goes on with live pictures of the windows (liveglass.cs).
    bool glassOn, liveGlass;
    GlassEffect glass;
    SoftEffect softX, softY;
    readonly BlurEffect photoBlur = new BlurEffect { Radius = 26, KernelType = KernelType.Gaussian };
    readonly DropShadowEffect glassShadow = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 5, Direction = 270, Opacity = 0.4, Color = Colors.Black };
    const double GlassBlur = 2.6;  // DIPs (standard deviation)
    const int GlassPad = 24;       // pixels of repeated edge around the picture, for the blur
    byte[] glassPhoto, glassNext;  // the newest live picture, until the UI thread takes it
    int glassTurn;
    Point4D glassTo;
    double glassLight = 0.5, glassTinted = -1;
    WriteableBitmap glassImage;
    readonly object glassLock = new object();

    /// Whether this bubble gets the refracting glass (its shader may not be compiled yet).
    void PickGlass() {
        bool on = style == "glass" && GlassEffect.Usable;
        if (on && glass == null) { try { softX = new SoftEffect(); softY = new SoftEffect(); glass = new GlassEffect(); } catch { on = false; } }
        if (on == glassOn) return;
        glassOn = on;
        glassTinted = -1;
        ApplyTheme();
        Reshape();
    }
    WriteableBitmap PaneImage { get { return glassImage; } }

    void GlassPicture(byte[] px, int w, int h, int rows) {
        if (glassImage == null || glassImage.PixelWidth != w || glassImage.PixelHeight != h) {
            glassImage = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
            backdrop.Source = glassImage;
            foreach (var p in new[] { shelfPane, shelf2Pane, menuPane, closePane, cardClose }) p.Picture();
            foreach (var p in cards) p.Picture();
        }
        glassImage.WritePixels(new Int32Rect(0, 0, w, Math.Min(h, rows)), px, w * 4, 0);
        // How bright it is behind the card.
        double s = Width / (w - 2 * GlassPad), sum = 0, wide = Math.Min(Wide, Width - 2 * Pad);  // the same part while it grows
        int n = 0, x0 = GlassPad + (int)(LeftFor(wide) / s), x1 = Math.Min(w, x0 + (int)(wide / s)), y1 = Math.Min(h, GlassPad + (int)(96 / s));
        for (int y = GlassPad; y < y1; y += 6)
            for (int x = x0; x < x1; x += 6) {
                int i = (y * w + x) * 4;
                sum += px[i] * 0.0722 + px[i + 1] * 0.7152 + px[i + 2] * 0.2126;
                n++;
            }
        if (n > 0) glassLight = sum / n / 255;
        TintGlass(liveGlass);
    }

    void LookPanes() {
        shelfPane.Look(glassOn, style, 0);
        shelf2Pane.Look(glassOn, style, 0);
        if (glassOn && glassTo.W > 0) { shelfPane.Tint(glassTo, TimeSpan.Zero); shelf2Pane.Tint(glassTo, TimeSpan.Zero); }
        foreach (var p in cards) p.Look(glassOn, style, 3);
        menuPane.Look(glassOn, style, 1);
        closePane.Look(glassOn, style, 2);
        cardClose.Look(glassOn, style, 2);
    }

    /// Like Apple's: more tint where the text would get hard to read, a lighter
    /// shadow over something bright and even.
    void TintGlass(bool smooth) {
        if (glass == null || Math.Abs(glassLight - glassTinted) < 0.012) return;
        glassTinted = glassLight;
        var to = dark ? new Point4D(0.045, 0.05, 0.07, Math.Min(0.515, 0.27 + 0.29 * glassLight)) : new Point4D(1, 1, 1, 0.66 - 0.24 * glassLight);
        var time = TimeSpan.FromMilliseconds(smooth ? 900 : 0);  // slowly: passing lines of text must not make the bubble pulse
        glass.Colour(to);
        glassTo = to;
        shelfPane.Tint(to, time);
        shelf2Pane.Tint(to, time);
        foreach (var p in cards) p.Tint(to, time);
        glass.BeginAnimation(GlassEffect.TintAmountProperty, new DoubleAnimation(to.W, time));
        glassShadow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(0.5 - 0.18 * glassLight, time));
    }

    /// The photo with its edge pixels repeated around it.
    static byte[] Padded(byte[] src, int w, int h, int pad) {
        int pw = w + pad * 2, ph = h + pad * 2;
        var d = new byte[pw * ph * 4];
        for (int y = 0; y < ph; y++) {
            int from = Math.Max(0, Math.Min(h - 1, y - pad)) * w * 4, to = y * pw * 4;
            Buffer.BlockCopy(src, from, d, to + pad * 4, w * 4);
            for (int x = 0; x < pad; x++) {
                Buffer.BlockCopy(src, from, d, to + x * 4, 4);
                Buffer.BlockCopy(src, from + (w - 1) * 4, d, to + (pad + w + x) * 4, 4);
            }
        }
        return d;
    }

    void GlassPhoto(System.Drawing.Bitmap full) {
        int w = full.Width, h = full.Height;
        var bits = full.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        glassPhoto = new byte[w * h * 4];
        try { Marshal.Copy(bits.Scan0, glassPhoto, 0, glassPhoto.Length); } finally { full.UnlockBits(bits); }
        padX = GlassPad * Width / w;
        padY = GlassPad * Height / h;
        glassImage = null;
        glassTinted = -1;
        GlassPicture(Padded(glassPhoto, w, h, GlassPad), w + GlassPad * 2, h + GlassPad * 2, h + GlassPad * 2);
    }

    void GlassLive() {
        double dpi = FennLayout.Scale();
        int turn = ++glassTurn;
        liveGlass = LiveBlur.GlassStart((int)Math.Round(Left * dpi), (int)Math.Round(Top * dpi), (int)Math.Round(Width * dpi), (int)Math.Round(Height * dpi),
            GlassPad, glassPhoto, (px, w, rows) => {
                bool waiting;
                lock (glassLock) { waiting = glassNext != null; glassNext = px; }
                if (waiting) return;
                Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => {
                    byte[] now;
                    lock (glassLock) { now = glassNext; glassNext = null; }
                    if (now != null && liveGlass && turn == glassTurn) GlassPicture(now, w, glassImage.PixelHeight, rows);
                }));
            });
        glassPhoto = null;
        NeedRows();
    }

    /// Only the rows behind something visible are read back from the graphics card.
    void NeedRows() {
        if (!liveGlass) return;
        double down = Math.Max(toH, card.ActualHeight) + (lastMore > 0 ? 22 : 4) * Scales[size];
        if (stackOpen) down = Math.Max(down, stackBottom);
        if (menuShown) down = Math.Max(down, menuPane.Y + menuPane.H);
        LiveBlur.GlassRows((int)Math.Ceiling((down + 30) * FennLayout.Scale()));
    }

    // ---- the live blur (Tinted on Windows 11): see liveblur.cs. The photographed
    // blur is still what the bubble opens with; it fades out over the live one
    // once the bubble has grown, so nothing blinks, and simply stays when there is none.
    bool live, liveSettled;
    DateTime liveMoved;
    readonly System.Collections.Generic.Queue<double[]> liveSizes = new System.Collections.Generic.Queue<double[]>();

    const int LiveTrail = 60;  // ms

    void LiveStart() {
        LiveStop();
        if (glassOn) {
            CompositionTarget.Rendering += GlassPills;
            if (glassPhoto != null) GlassLive();
            return;
        }
        if (style != "tinted" || !LiveBlur.Usable()) return;
        double dpi = FennLayout.Scale();
        if (!LiveBlur.Show(hwnd, (int)Math.Round(Left * dpi), (int)Math.Round(Top * dpi),
                           (int)Math.Round(Width * dpi), (int)Math.Round(Height * dpi))) return;
        live = true;
        liveSettled = false;
        liveMoved = DateTime.UtcNow;
        liveSizes.Clear();
        card.Effect = null;
        shadeHost.Visibility = Visibility.Visible;
        Reshape();
        CompositionTarget.Rendering += LiveFrame;
    }

    void LiveStop() {
        CompositionTarget.Rendering -= GlassPills;
        if (liveGlass) { liveGlass = false; LiveBlur.GlassStop(); }
        if (!live) return;
        live = false;
        CompositionTarget.Rendering -= LiveFrame;
        LiveBlur.Hide();
        backCanvas.BeginAnimation(OpacityProperty, null);
        backCanvas.Opacity = 1;
        shadeHost.Visibility = Visibility.Collapsed;
        card.Effect = cardShadow;
        liveSettled = false;
        LookPanes();
        ClipBelow();
    }

    /// With the live blur the bubble is see-through: what slides out from behind it must not show in it.
    void ClipBelow() {
        if (!LiveSeen) { below.Clip = null; return; }
        var hole = (FennLayout.Notch ? NotchGeometry(card.ActualWidth, card.ActualHeight) : CardGeometry(card.ActualWidth, card.ActualHeight)).Clone();
        hole.Transform = new TranslateTransform(CardLeft(), 0);
        below.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(-50, -300, Width + 100, Height + 600)), hole);
    }
    bool LiveSeen { get { return live && liveSettled; } }

    void LiveFrame(object sender, EventArgs e) {
        // Two windows are never drawn at exactly the same moment, and the bubble can be a
        // few frames behind. So the blur takes the smallest size of the last moments: it
        // can't stick out of the card, and only trails it by a sliver while it moves.
        var now = DateTime.UtcNow;
        double w = Math.Min(card.ActualWidth, card.Width), h = Math.Min(card.ActualHeight, card.Height);
        double lastW = w, lastH = h;
        foreach (var z in liveSizes) { lastW = z[1]; lastH = z[2]; }
        if (Math.Abs(lastW - w) > 0.05 || Math.Abs(lastH - h) > 0.05 || liveSizes.Count == 0) liveMoved = now;
        double lastY = slide.Y;
        foreach (var z in liveSizes) lastY = z[3];
        liveSizes.Enqueue(new[] { (double)now.Ticks, w, h, slide.Y });
        while (liveSizes.Count > 1 && now.Ticks - liveSizes.Peek()[0] > LiveTrail * TimeSpan.TicksPerMillisecond) liveSizes.Dequeue();
        if (!liveSettled) {
            // Still growing: the photographed blur is shown.
            if (slide.Y != 0 || (now - liveMoved).TotalMilliseconds < 100) return;
            liveSettled = true;
            LookPanes();
            ClipBelow();
            Fade(backCanvas, 0, 200, 40);
        }
        // The newest sizes aren't on screen yet: what the bubble shows now is about 13 ms old. Going
        // by that one, the blur neither runs ahead of a closing edge nor sticks out of a growing one.
        bool seen_ = false;
        foreach (var z in liveSizes) {
            if (seen_ && (now.Ticks - z[0]) / TimeSpan.TicksPerMillisecond < 13) break;
            lastW = z[1]; lastH = z[2]; lastY = z[3];
            w = seen_ ? Math.Min(w, lastW) : lastW; h = seen_ ? Math.Min(h, lastH) : lastH;
            seen_ = true;
        }
        w = Math.Min(w, lastW); h = Math.Min(h, lastH);
        if (!FennLayout.Notch) w = Math.Min(w, Width - 2 * Pad);
        double dpi = FennLayout.Scale(), left = LeftFor(w), top = lastY;
        double r = CardRadius(h), inset = 0.35;  // its corners are plain circles, up to a third of a pixel wider than ours
        if (FennLayout.Notch) {
            // Hangs from the edge: the top corners are above the window. The ears keep only the tint.
            r = NotchRadius(h);
            left += Ear; w -= 2 * Ear; top -= 40; h += 40; inset = 0;
        }
        if (!LiveBlur.Shape(hwnd, (left + inset) * dpi, (top + inset) * dpi, (w - 2 * inset) * dpi, (h - 2 * inset) * dpi, (r - inset) * dpi, Opacity)) {
            LiveStop();
            return;
        }
        // The edges below and the older messages: where they were a frame ago, like the bubble.
        int n = 1;
        foreach (var p in Behind()) {
            var now_ = new Rect();
            double o = 0;
            if (p.Root.Visibility == Visibility.Visible && p.Root.Opacity > 0.02) {
                try { now_ = p.Root.TransformToAncestor(this).TransformBounds(new Rect(0, 0, p.W, p.H)); o = p.Root.Opacity * Opacity; } catch (InvalidOperationException) { }
            }
            var at = p.Last.Width > 0 && now_.Width > 0 ? p.Last : now_;
            p.Last = now_;
            if (o <= 0) continue;
            double k_ = at.Width / p.W;
            LiveBlur.Extra(n++, (at.X + inset) * dpi, (at.Y + inset) * dpi, (at.Width - 2 * inset) * dpi, (at.Height - 2 * inset) * dpi, (p.R * k_ - inset) * dpi, o);
        }
        for (int m = n; m < liveExtras; m++) LiveBlur.Extra(m, 0, 0, 0, 0, 0, 0);
        liveExtras = n;
    }
    int liveExtras;

    System.Collections.Generic.IEnumerable<Pane> Behind() {
        yield return shelf2Pane;
        yield return shelfPane;
        foreach (var p in cards) yield return p;
    }

    double LeftFor(double w) {
        string pl = FennLayout.Placement;
        return pl == "left" ? Pad : pl == "right" ? Width - Pad - w : (Width - w) / 2;
    }

    void ShapeShade() {
        // At XL the closing bounce is wider than the window has room for: WPF cuts the card there.
        double w = FennLayout.Notch ? card.ActualWidth : Math.Min(card.ActualWidth, Width - 2 * Pad), h = card.ActualHeight;
        var outline = FennLayout.Notch ? NotchGeometry(w, h) : CardGeometry(w, h);
        shade.Data = outline;
        Canvas.SetLeft(shade, LeftFor(w));
        var hole = outline.Clone();
        hole.Transform = new TranslateTransform(LeftFor(w), 0);
        shadeHost.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, -200, Width, Height + 400)), hole);
    }

    void CaptureBackdrop() {
        if (style == "solid") return;
        try {
            double dpi = FennLayout.Scale();
            int x = (int)Math.Round(Left * dpi), y = (int)Math.Round(Top * dpi);
            int w = (int)Math.Round(Width * dpi), h = (int)Math.Round(Height * dpi);
            using (var full = new System.Drawing.Bitmap(w, h)) {
                using (var g = System.Drawing.Graphics.FromImage(full)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
                if (glassOn) { GlassPhoto(full); return; }
                // Shrinking the shot a lot is most of the blur; the BlurEffect smooths it out.
                int k = style == "tinted" ? 28 : 18, pad = 6;
                int sw = Math.Max(6, w / k), shh = Math.Max(4, h / k);
                using (var small = new System.Drawing.Bitmap(sw + pad * 2, shh + pad * 2)) {
                    using (var g = System.Drawing.Graphics.FromImage(small)) {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.DrawImage(full, new System.Drawing.Rectangle(pad, pad, sw, shh));
                    }
                    // Repeat the edge pixels into the border.
                    for (int yy = 0; yy < small.Height; yy++)
                        for (int xx = 0; xx < small.Width; xx++)
                            if (xx < pad || yy < pad || xx >= pad + sw || yy >= pad + shh)
                                small.SetPixel(xx, yy, small.GetPixel(Math.Min(pad + sw - 1, Math.Max(pad, xx)), Math.Min(pad + shh - 1, Math.Max(pad, yy))));
                    padX = pad * Width / sw;
                    padY = pad * Height / shh;
                    IntPtr hb = small.GetHbitmap();
                    try {
                        var src = Imaging.CreateBitmapSourceFromHBitmap(hb, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        backdrop.Source = src;
                    } finally { DeleteObject(hb); }
                }
            }
        } catch { }
    }

    // ------------------------------------------------------------------ layout

    bool FullLayout { get { return size != 0 || hoverOpen; } }

    bool ReplyOpen { get { return hasReply && hoverOpen && !pinned; } }
    bool hasReply, listOpen, listShown, replyShown, callShown, fullShown = true;

    Size Target() {
        if (!FullLayout) return new Size(CompactW + 2 * EarW, PillH);
        double s = Scales[size];
        buttons.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
        replyRow.Visibility = ReplyOpen ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = listOpen ? Visibility.Visible : Visibility.Collapsed;
        bodyText.MaxHeight = listOpen || pinned ? 96 : 32;
        bodyText.Margin = new Thickness(0);
        content.LayoutTransform = new ScaleTransform(s, s);
        UpdateLayout();  // a changed text only reaches the measurements above it here
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // The photo sits in the middle of the closed message, and stays right there when it opens.
        double closed = Math.Max(Tall, 28 + 16 + Math.Min(bodyText.DesiredSize.Height, 32));
        face.Margin = new Thickness(Beside, (closed - Photo) / 2, 0, 0);
        optionsBtn.Margin = new Thickness(0, closed - 22 - (bodyText.DesiredSize.Height > 17 ? 8 : 14), 12, 0);  // on the last line, clear of the one above
        return new Size(Math.Round(Wide * s) + 2 * EarW, Math.Ceiling(content.DesiredSize.Height));
    }

    // ---- what is below the message travels with the bubble's edge: the reply field and the list start
    // from where they were seen last, and the lines of a long message are covered and uncovered, all on
    // the very same spring as the card.
    readonly TranslateTransform replyMove = new TranslateTransform(), listMove = new TranslateTransform();
    int flowTurn;

    double SeenAt(FrameworkElement row) {
        if (row.Visibility != Visibility.Visible || row.Opacity < 0.02) return double.NaN;
        try { return row.TransformToVisual(content).Transform(new Point(0, 0)).Y; } catch (InvalidOperationException) { return double.NaN; }
    }

    double BodySeen() {
        var c = bodyText.Clip as RectangleGeometry;
        return c != null ? c.Rect.Bottom : bodyText.ActualHeight;
    }

    void Flow(double replyWas, double listWas, double bodyWas) {
        int turnNow = ++flowTurn;
        double to = bodyText.DesiredSize.Height;
        bool shrinks = bodyWas > to + 1;
        bodyText.Clip = null;
        if (shrinks) {
            // Its lines are still there until they are covered, but take no room any more.
            bodyText.MaxHeight = 96;
            bodyText.Measure(new Size(bodyText.ActualWidth, 200));
            bodyText.Margin = new Thickness(0, 0, 0, to - bodyText.DesiredSize.Height);
        }
        foreach (var m in new[] { replyMove, listMove }) { m.BeginAnimation(TranslateTransform.YProperty, null); m.Y = 0; }
        content.UpdateLayout();
        var time = TimeSpan.FromSeconds(moveSeconds);
        Travel(replyRow, replyMove, replyWas, time);
        // A list that just appears comes along with the field above it, as it leaves with it.
        if (double.IsNaN(listWas) && listOpen) { double at = SeenAtRest(list); listWas = at + bodyWas - to; }
        Travel(list, listMove, listWas, time);
        if (Math.Abs(bodyWas - to) > 1 && bodyWas > 1 && to > 1) {
            // Letters aren't cut by an edge: the lines fade while they are covered or uncovered.
            double keep = Math.Min(bodyWas, to), wide = Math.Max(1, bodyText.ActualWidth);
            bool own = bodyText.OpacityMask == null;
            if (own) {
                lines = new SolidColorBrush(Colors.Black);
                var d = new DrawingGroup();
                d.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0, 0, wide, keep))));
                d.Children.Add(new GeometryDrawing(lines, null, new RectangleGeometry(new Rect(0, keep, wide, 140))));
                bodyText.OpacityMask = new DrawingBrush(d) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, wide, keep + 140), ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, wide, keep + 140), Stretch = Stretch.Fill };
            }
            var mask = bodyText.OpacityMask;
            lines.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(shrinks ? 1 : 0, shrinks ? 0 : 1, TimeSpan.FromMilliseconds(shrinks ? 130 : 240)) {
                BeginTime = TimeSpan.FromMilliseconds(shrinks ? 0 : 60), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            if (!shrinks) lines.Opacity = 0;
            var cover = new RectangleGeometry(new Rect(-10, -4, 1000, bodyWas + 4));
            bodyText.Clip = cover;
            var a = new RectAnimation(new Rect(-10, -4, 1000, to + 4), time) { EasingFunction = moveEase };
            a.Completed += (s, e) => {
                if (turnNow != flowTurn) return;
                bodyText.Clip = null;
                if (own && bodyText.OpacityMask == mask) bodyText.OpacityMask = null;
                if (shrinks) { bodyText.MaxHeight = 32; bodyText.Margin = new Thickness(0); }
            };
            cover.BeginAnimation(RectangleGeometry.RectProperty, a);
        }
    }

    void Travel(FrameworkElement row, TranslateTransform move, double was, TimeSpan time) {
        double now = SeenAtRest(row);
        if (double.IsNaN(was) || double.IsNaN(now) || Math.Abs(was - now) < 0.5) return;
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(was - now, 0, time) { EasingFunction = moveEase });
    }

    double SeenAtRest(FrameworkElement row) {
        if (row.Visibility != Visibility.Visible) return double.NaN;
        try { return row.TransformToVisual(content).Transform(new Point(0, 0)).Y; } catch (InvalidOperationException) { return double.NaN; }
    }

    void FlowReset() {
        flowTurn++;
        bodyText.Clip = null;
        bodyText.Margin = new Thickness(0);
        foreach (var m in new[] { replyMove, listMove }) { m.BeginAnimation(TranslateTransform.YProperty, null); m.Y = 0; }
    }

    void ShowLayout() {
        fullShown = FullLayout;
        content.Visibility = fullShown ? Visibility.Visible : Visibility.Collapsed;
        compact.Visibility = fullShown ? Visibility.Collapsed : Visibility.Visible;
        content.IsHitTestVisible = compact.IsHitTestVisible = true;
    }

    /// Hover (at XS), the list, the reply field: the card springs to its new size and what is in it
    /// comes and goes with it.
    void Relayout(bool calm = false) {
        double before = card.ActualHeight, replyWas = SeenAt(replyRow), listWas = SeenAt(list), bodyWas = BodySeen();
        if (FullLayout) content.Visibility = Visibility.Visible;
        var t = Target();
        bool grows = t.Height > before;
        // The pill opening has a hint of bounce. The list, the reply field and everything that closes just settle.
        Spring(t.Width, t.Height, grows ? 0.42 : 0.38, grows && !calm ? 0.8 : 1);
        ShowRows(true);
        ShowControls();
        NeedRows();
        Flow(replyWas, listWas, bodyWas);
        if (fullShown == FullLayout) return;
        fullShown = FullLayout;
        UIElement now = fullShown ? (UIElement)content : compact, old = fullShown ? (UIElement)compact : content;
        now.Visibility = Visibility.Visible;
        now.IsHitTestVisible = true;
        old.IsHitTestVisible = false;
        Fade(now, 1, 220, 50);
        FadeAway(old, 130, () => old != (fullShown ? (UIElement)content : compact));
    }

    /// The rows below the message, after Target() measured with or without them.
    void ShowRows(bool smooth) {
        ShowRow(buttons, pinned, ref callShown, smooth, () => !pinned);
        ShowRow(replyRow, ReplyOpen, ref replyShown, smooth, () => !ReplyOpen);
        ShowRow(list, listOpen, ref listShown, smooth, () => !listOpen);
    }

    void ShowRow(FrameworkElement row, bool show, ref bool shown, bool smooth, Func<bool> gone) {
        bool was = shown;
        shown = show;
        row.IsHitTestVisible = show;
        if (show) {
            if (!smooth) {
                row.BeginAnimation(OpacityProperty, null); row.Opacity = 1;
                return;
            }
            if (!was && row.Opacity > 0.99) { row.BeginAnimation(OpacityProperty, null); row.Opacity = 0; }
            Fade(row, 1, 240, was ? 0 : 50);  // where it belongs from the start: text that moves with the edge is hard on the eyes
        } else if (was && smooth && FullLayout) {
            row.Visibility = Visibility.Visible;  // still there while the card closes over it
            FadeAway(row, row == list ? 200 : 150, gone);
        } else row.Visibility = Visibility.Collapsed;
    }

    static void FadeAway(UIElement el, int ms, Func<bool> gone) {
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        a.Completed += (s, e) => { if (gone()) el.Visibility = Visibility.Collapsed; };
        el.BeginAnimation(OpacityProperty, a);
    }

    // ------------------------------------------------------------------ show / hide

    public void Pop(string id, string app, string title, string body, string image, int more, double seconds, string when, string hint, string[] labels, string badge, bool muted, bool call, bool silent, string stack) {
        current = id;
        AnswerReset();
        CloseStack();
        older.Clear();
        foreach (var m in stack.Split((char)0x1E)) {
            var q = m.Split((char)0x1F);
            if (q.Length == 3) older.Add(new Older { Id = q[0], Text = q[1], When = q[2] });
        }
        whenText.Text = when;
        moreText.Text = more > 0 ? "+" + more + " more" : "";
        lastApp = app; lastTitle = title; lastBody = body ?? ""; lastMore = more;
        RenderTexts();
        SetAvatar(image, app);
        var badgeBrush = LoadBrush(badge, 48);
        appBadge.Visibility = cAppBadge.Visibility = badgeBrush != null ? Visibility.Visible : Visibility.Collapsed;
        appBadge.Background = cAppBadge.Background = badgeBrush;

        // The toast's own buttons go into the Options menu and the expanded list; the reply field opens on hover.
        hasReply = !call && !string.IsNullOrEmpty(hint);
        CloseMenu();
        replyHint.Text = hint;
        reply.Text = "";
        buttons.Children.Clear();
        choices = new System.Collections.Generic.List<Choice>();
        pinned = call;
        if (call) {
            // A call: Accept, Decline and Mute (the ringtone), out until one is used.
            buttons.Children.Add(CallPill("Accept", "accept", dark ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0x34, 0xC7, 0x59)));
            buttons.Children.Add(CallPill("Decline", "decline", dark ? Color.FromRgb(0xFF, 0x42, 0x45) : Color.FromRgb(0xFF, 0x38, 0x3C)));
            buttons.Children.Add(CallPill(silent ? "Muted" : "Mute", "mute", null));
        } else {
            for (int i = 0; i < labels.Length; i++) {
                if (labels[i].Length == 0) continue;
                int index = i;
                choices.Add(new Choice { Text = labels[i], Run = () => { Say("action|" + current + "|" + index); Collapse(); } });
            }
            BuildMute(muted);
            if (choices.Count == 0) choices = new System.Collections.Generic.List<Choice>(muteChoices);  // nothing of its own: straight to muting
        }
        BuildList();
        FlowReset();
        listOpen = false;
        bodyText.OpacityMask = null;
        bodyFade = null;
        collapseAt = DateTime.Now.AddSeconds(Math.Max(2, seconds));

        if (expanded && !collapsing) {
            // Already open: a small bounce and a cross-fade to the new message.
            hoverOpen = pinned || hoverOpen;
            ShowLayout();
            var t2 = Target();
            Spring(t2.Width, t2.Height, 0.42, 0.72);
            ShowRows(true);
            UpdateLayout();
            ShowControls();
            NeedRows();
            UIElement shown = FullLayout ? (UIElement)content : compact;
            shown.Opacity = 0.15;
            Fade(shown, 1, 220);
            return;
        }
        collapsing = false;
        expanded = true;
        hoverOpen = pinned;
        hovering = typing = false;
        PickGlass();
        Place();
        CaptureBackdrop();
        card.BeginAnimation(WidthProperty, null);
        card.BeginAnimation(HeightProperty, null);
        card.Width = PillW + 2 * EarW; card.Height = PillH;
        ShowLayout();
        content.BeginAnimation(OpacityProperty, null); content.Opacity = 0;
        compact.BeginAnimation(OpacityProperty, null); compact.Opacity = 0;
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        FennWatch.Ensure();
        if (!IsVisible) Show();
        KeepOnTop();
        LiveStart();
        HookMouse(true);
        moveEase = null;
        var t = Target();
        toH = t.Height;
        ShowRows(false);
        ShowControls();
        NeedRows();
        if (FennLayout.AutoHide) {
            // Fenn's notch is tucked away: a pill flies down from the top edge
            // and grows into the bubble on the way, like the notch coming out.
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-(PillH + 36), 0, TimeSpan.FromMilliseconds(300)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            var ease = new BackEase { Amplitude = size == 0 ? 0.2 : 0.32, EasingMode = EasingMode.EaseOut };
            card.BeginAnimation(WidthProperty, new DoubleAnimation(t.Width, TimeSpan.FromMilliseconds(GrowMs)) { EasingFunction = ease, BeginTime = TimeSpan.FromMilliseconds(110) });
            card.BeginAnimation(HeightProperty, new DoubleAnimation(t.Height, TimeSpan.FromMilliseconds(GrowMs)) { EasingFunction = ease, BeginTime = TimeSpan.FromMilliseconds(110) });
            Fade(FullLayout ? (UIElement)content : compact, 1, 260, 260);
        } else {
            slide.BeginAnimation(TranslateTransform.YProperty, null);
            slide.Y = 0;
            Grow(t.Width, t.Height, GrowMs, new BackEase { Amplitude = size == 0 ? 0.2 : 0.32, EasingMode = EasingMode.EaseOut });
            Fade(FullLayout ? (UIElement)content : compact, 1, 260, 170);
        }
    }

    static ImageBrush LoadBrush(string path, int px) {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.DecodePixelWidth = px;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
        } catch { return null; }
    }

    void SetAvatar(string path, string app) {
        initial.Text = cInitial.Text = "";
        var brush = LoadBrush(path, 128);
        if (brush != null) { avatar.Fill = brush; cAvatar.Fill = brush; return; }
        avatar.Fill = cAvatar.Fill = new SolidColorBrush(accent);
        initial.Text = cInitial.Text = string.IsNullOrEmpty(app) ? "?" : app.Substring(0, 1).ToUpper();
    }

    void Open() {
        if (!expanded || collapsing) return;
        Say("click|" + current);
        Collapse();
    }

    void SendReply() {
        string t = reply.Text.Trim();
        if (t.Length == 0 || sending || noting) return;
        sending = true; sentId = current; reply.IsReadOnly = true;
        Note("Sending\u2026");
        AllowSetForegroundWindow(-1);      // an app that has to type it needs the front for a moment (quick.cs)
        Say("reply|" + current + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(t)) + "|" + (before == IntPtr.Zero ? "" : before.ToInt64().ToString()));
        After(50000, () => Replied(sentId, false, "No answer. Look in the chat before you send it again"));
    }

    public void Dismiss() {
        if (!expanded || collapsing) return;
        Say("dismiss|" + current);
        Collapse();
    }

    Border CallPill(string label, string what, Color? fill) {
        var t = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
        var b = new Border { CornerRadius = new CornerRadius(15), Height = 30, Padding = new Thickness(17, 0, 17, 1), Margin = new Thickness(6, 0, 0, 0),
                             BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Child = t };
        if (fill.HasValue) b.Tag = fill.Value;
        StyleButton(b);
        b.MouseEnter += (s, e) => { if (fill.HasValue) b.Opacity = 0.85; else b.Background = ButtonFill(true); };
        b.MouseLeave += (s, e) => { if (fill.HasValue) b.Opacity = 1; else b.Background = ButtonFill(false); };
        b.MouseLeftButtonUp += (s, e) => {
            e.Handled = true;
            Say("call|" + current + "|" + what);
            StopRing();
            if (what == "mute") { t.Text = "Muted"; return; }
            pinned = false;
            Collapse();
        };
        return b;
    }

    public void Ring(string path, double volume, bool loop) {
        StopRing();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        var p = new MediaPlayer();
        p.Volume = Math.Max(0, Math.Min(1, volume));
        if (loop) p.MediaEnded += (s, e) => { p.Position = TimeSpan.Zero; p.Play(); };
        p.Open(new Uri(path));
        p.Play();
        ringer = p;
    }

    public void StopRing() {
        if (ringer == null) return;
        try { ringer.Stop(); ringer.Close(); } catch { }
        ringer = null;
    }

    public void Collapse() {
        if (!expanded || collapsing) return;
        pinned = false;
        collapsing = true;
        GiveBack();
        typing = false;
        NoActivate(true);
        CloseMenu();
        CloseStack();
        leave.Stop();
        hovering = false;
        ShowControls();
        if (FennLayout.AutoHide) {
            // The fly-in played backwards: the content fades, the bubble shrinks
            // back to a notch (the same bounce, reversed) and, overlapping the
            // end of that, flies up out of sight. Same timings as coming in.
            Fade(content, 0, 260);
            Fade(compact, 0, 260);
            var back = new BackEase { Amplitude = size == 0 ? 0.2 : 0.32, EasingMode = EasingMode.EaseIn };
            card.BeginAnimation(WidthProperty, new DoubleAnimation(PillW + 2 * EarW, TimeSpan.FromMilliseconds(GrowMs)) { EasingFunction = back });
            card.BeginAnimation(HeightProperty, new DoubleAnimation(PillH, TimeSpan.FromMilliseconds(GrowMs)) { EasingFunction = back });
            var up = new DoubleAnimation(-(PillH + 36), TimeSpan.FromMilliseconds(300)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                BeginTime = TimeSpan.FromMilliseconds(GrowMs + 110 - 300) };
            up.Completed += (s2, e2) => {
                if (!collapsing) return;
                collapsing = false; expanded = false; hoverOpen = listOpen = false;
                HookMouse(false);
                LiveStop();
                Hide();
                slide.BeginAnimation(TranslateTransform.YProperty, null);
                slide.Y = 0;
                Say("hidden|" + current);
            };
            slide.BeginAnimation(TranslateTransform.YProperty, up);
            return;
        }
        Fade(content, 0, 140);
        Fade(compact, 0, 140);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var w = new DoubleAnimation(PillW + 2 * EarW, TimeSpan.FromMilliseconds(ShrinkMs)) { EasingFunction = ease, BeginTime = TimeSpan.FromMilliseconds(60) };
        var h = new DoubleAnimation(PillH, TimeSpan.FromMilliseconds(ShrinkMs)) { EasingFunction = ease, BeginTime = TimeSpan.FromMilliseconds(60) };
        h.Completed += (s, e) => {
            if (!collapsing) return;
            // Melt into Fenn's own pill.
            var f = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
            f.Completed += (s2, e2) => {
                if (!collapsing) return;
                collapsing = false; expanded = false; hoverOpen = listOpen = false;
                HookMouse(false);
                LiveStop();
                Hide();
                Say("hidden|" + current);
            };
            BeginAnimation(OpacityProperty, f);
        };
        card.BeginAnimation(WidthProperty, w);
        card.BeginAnimation(HeightProperty, h);
    }

    // The card's running size animation, to hand its speed on to the next one.
    IEasingFunction moveEase;
    double moveSeconds, fromW, fromH, toW, toH;
    readonly System.Diagnostics.Stopwatch moveClock = new System.Diagnostics.Stopwatch();

    void Move(double w, double h, double seconds, IEasingFunction easeW, IEasingFunction easeH) {
        fromW = card.ActualWidth; fromH = card.ActualHeight; toW = w; toH = h;
        moveEase = easeH; moveSeconds = seconds;
        moveClock.Restart();
        card.BeginAnimation(WidthProperty, new DoubleAnimation(w, TimeSpan.FromSeconds(seconds)) { EasingFunction = easeW });
        card.BeginAnimation(HeightProperty, new DoubleAnimation(h, TimeSpan.FromSeconds(seconds)) { EasingFunction = easeH });
    }

    void Grow(double w, double h, int ms, IEasingFunction ease) { Move(w, h, ms / 1000.0, ease, ease); }

    /// Like Apple's springs: `response` is about how long it takes, in seconds, `damping` 1 has
    /// no bounce. Turning around half way keeps the speed instead of stopping and starting over.
    void Spring(double w, double h, double response, double damping) {
        double vw = 0, vh = 0, t = moveClock.Elapsed.TotalSeconds, d = 0.004;
        if (moveEase != null && t > d && t < moveSeconds) {
            double v = (moveEase.Ease(t / moveSeconds) - moveEase.Ease((t - d) / moveSeconds)) / d;
            vw = v * (toW - fromW); vh = v * (toH - fromH);
        }
        double seconds = response * 1.9;
        Move(w, h, seconds, new SpringEase(response, damping, seconds, Part(vw, w - card.ActualWidth)), new SpringEase(response, damping, seconds, Part(vh, h - card.ActualHeight)));
    }

    // Speed as a share of the way still to go, within reason when there is hardly any left.
    static double Part(double speed, double way) { return Math.Abs(way) < 1 ? 0 : Math.Max(-25, Math.Min(25, speed / way)); }

    static void Fade(UIElement el, double to, int ms, int delay = 0) {
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) {
            BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }

    // ------------------------------------------------------------------ protocol

    static readonly object outLock = new object();
    public static void Say(string line) {
        lock (outLock) { Console.Out.WriteLine(line); Console.Out.Flush(); }
    }

    static string D(string b64) {
        if (string.IsNullOrEmpty(b64)) return "";
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); } catch { return ""; }
    }

    // For the tests only: writes and sends without the real mouse and keyboard.
    void Test(string[] f) {
        if (f[1] == "type") { hoverOpen = true; Relayout(); typing = true; CaretStart(); reply.Text = D(f[2]); }
        else if (f[1] == "enter") SendReply();
        else if (f[1] == "stop") StopTyping();
        else if (f[1] == "before") before = new IntPtr(long.Parse(f[2]));
        else if (f[1] == "click") StartTyping();
        else if (f[1] == "state") Say("state|" + (expanded && !collapsing) + "|" + sending + "|" + noting + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(replyNote.Text)) + "|" + replyNote.Opacity.ToString("0.0") + "|" + reply.Text.Length + "|" + (held != null) + "|" + current + "|" + reply.IsKeyboardFocused);
        else if (f[1] == "pic") {
            var b = new RenderTargetBitmap((int)(card.ActualWidth * 2), (int)(card.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32); var v = new DrawingVisual();
            using (var d = v.RenderOpen()) { d.DrawRectangle(new SolidColorBrush(Color.FromRgb(30, 34, 60)), null, new Rect(0, 0, card.ActualWidth, card.ActualHeight)); d.DrawRectangle(new VisualBrush(card), null, new Rect(0, 0, card.ActualWidth, card.ActualHeight)); }
            b.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var s = File.Create(D(f[2]))) e.Save(s);
        }
    }

    public void Handle(string line) {
        var f = line.Split('|');
        switch (f[0]) {
            case "theme":
                if (f.Length >= 3) {
                    dark = f[1] == "dark";
                    try { accent = (Color)ColorConverter.ConvertFromString(f[2]); } catch { }
                    ApplyTheme();
                }
                break;
            case "config":
                if (f.Length >= 3) {
                    string was = style;
                    style = f[1] == "glass" || f[1] == "tinted" ? f[1] : "solid";
                    int sz; if (int.TryParse(f[2], out sz)) size = Math.Max(0, Math.Min(4, sz));
                    cornerSize = Math.Round(Tall * CornerShare * Scales[size]);
                    Reshape();
                    int tl; if (f.Length >= 4 && int.TryParse(f[3], out tl)) tint = Math.Max(0, Math.Min(3, tl));
                    if (style != was) { LiveStop(); if (glassOn) { glassOn = false; backdrop.Source = null; } }
                    ApplyTheme();
                }
                break;
            case "replied":
                if (f.Length >= 4) Replied(f[1], f[2] == "ok", D(f[3]));
                break;
            case "show":
                // You are writing an answer: it isn't pushed away. A call is.
                if (Answering && expanded && !collapsing && f.Length > 13 && f[13] != "1" && f[1] != current) { held = line; break; }
                if (f.Length >= 9) {
                    int more; int.TryParse(f[6], out more);
                    double secs; double.TryParse(f[7], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out secs);
                    string hint = f.Length > 9 ? D(f[9]) : "";
                    string[] labels = f.Length > 10 && f[10].Length > 0 ? D(f[10]).Split((char)0x1F) : new string[0];
                    Pop(f[1], D(f[2]), D(f[3]), D(f[4]), D(f[5]), more, secs, D(f[8]), hint, labels, f.Length > 11 ? D(f[11]) : "",
                        f.Length > 12 && f[12] == "1", f.Length > 13 && f[13] == "1", f.Length > 14 && f[14] == "1", f.Length > 15 ? D(f[15]) : "");
                }
                break;
            case "emoji":
                // emoji|<1 = color pictures, 0 = font glyphs>|b64 folder to cache them in
                if (f.Length >= 3) {
                    ColorEmoji = f[1] == "1";
                    EmojiDir = D(f[2]);
                }
                break;
            case "layout":
                // layout|<left|center|right>|<primary|secondary|cursor>|<margin>|<pill|notch>|<autohide 0/1>
                if (f.Length >= 6) {
                    FennLayout.Placement = f[1] == "left" || f[1] == "right" ? f[1] : "center";
                    FennLayout.MonitorMode = f[2] == "secondary" || f[2] == "cursor" ? f[2] : "primary";
                    double mg;
                    if (double.TryParse(f[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out mg))
                        FennLayout.Margin = Math.Max(0, Math.Min(64, mg));
                    FennLayout.Notch = f[4] == "notch";
                    FennLayout.AutoHide = f[5] == "1";
                    if (marker != null) marker.Relayout();
                    if (!IsOut) Place();
                    Reshape();
                }
                break;
            case "marker":
                if (marker != null && f.Length >= 3) {
                    int count; int.TryParse(f[2], out count);
                    marker.Set(f[1], count, accent, dark);
                }
                break;
            case "hide":
                if (!Answering && !noting) Collapse();
                break;
            case "ring":
                if (f.Length >= 3) {
                    double vol; double.TryParse(f[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out vol);
                    Ring(D(f[1]), vol / 100.0, f.Length < 4 || f[3] != "0");
                }
                break;
            case "ringstop":
                StopRing();
                break;
            case "qswitch":
                // qswitch|id|hwnd|b64 name|b64 within -> answers qswitch|id|<ok|miss|reason>
                if (f.Length >= 4) QuickSwitcher.Open(f[1], f[2], D(f[3]), f.Length > 4 ? D(f[4]) : "");
                break;
            case "ncclick":
                // ncclick|id|b64 app|b64 title|b64 body -> answers ncclick|id|<ok|miss>
                if (f.Length >= 5) NotificationCenter.Click(f[1], D(f[2]), D(f[3]), D(f[4]));
                break;
            case "test":
                if (Environment.GetEnvironmentVariable("FENN_BUBBLE_TEST") != null) Test(f);
                break;
            case "quit":
                Application.Current.Shutdown();
                break;
        }
    }

    public static void Run() {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var bubble = new Bubble();
        bubble.marker = new Marker(bubble);
        var reader = new Thread(() => {
            string line;
            try {
                while ((line = Console.In.ReadLine()) != null) {
                    string l = line.Trim();
                    if (l.Length > 0) app.Dispatcher.BeginInvoke(new Action(() => bubble.Handle(l)));
                }
            } catch { }
            app.Dispatcher.BeginInvoke(new Action(() => app.Shutdown()));
        });
        reader.IsBackground = true;
        reader.Start();
        app.Startup += (s, e) => Say("ready");
        app.Run();
    }
}

// The glass itself: glass.hlsl, a pixel shader over the picture of what is behind
// the bubble. Windows' own compiler turns it into code when the bubble starts.
public class GlassEffect : ShaderEffect {
    [DllImport("d3dcompiler_47.dll")] static extern int D3DCompile(byte[] src, IntPtr len, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defs, IntPtr inc,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint f1, uint f2, out IntPtr code, out IntPtr errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr BlobFn(IntPtr self);
    static IntPtr Call(IntPtr o, int i) {
        return ((BlobFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), i * IntPtr.Size), typeof(BlobFn)))(o);
    }
    static volatile byte[] code;

    public static void Compile(string file) {
        var src = File.ReadAllBytes(file);
        SoftEffect.Code = Build(src, "soft");
        code = Build(src, "main");
    }

    static byte[] Build(byte[] src, string entry) {
        IntPtr blob, err;  // not fully optimised: that takes 6 seconds instead of 0.1, and the driver does it again anyway
        int hr = D3DCompile(src, new IntPtr(src.Length), null, IntPtr.Zero, IntPtr.Zero, entry, "ps_3_0", 0, 0, out blob, out err);
        if (hr < 0) throw new Exception("glass.hlsl: " + (err == IntPtr.Zero ? hr.ToString("X") : Marshal.PtrToStringAnsi(Call(err, 3))));
        var c = new byte[Call(blob, 4).ToInt64()];
        Marshal.Copy(Call(blob, 3), c, 0, c.Length);
        Marshal.Release(blob);
        if (err != IntPtr.Zero) Marshal.Release(err);
        return c;
    }

    /// Needs a graphics card WPF can use; without one Glass keeps its simple look.
    public static bool Usable { get { return code != null && RenderCapability.IsPixelShaderVersionSupported(3, 0); } }

    static DependencyProperty Reg(string name, Type t, object def, int register) {
        return DependencyProperty.Register(name, t, typeof(GlassEffect), new UIPropertyMetadata(def, PixelShaderConstantCallback(register)));
    }
    static readonly DependencyProperty BackProperty = RegisterPixelShaderSamplerProperty("Back", typeof(GlassEffect), 0);
    static readonly DependencyProperty SizeProperty = Reg("Size", typeof(Point), new Point(100, 100), 0);
    static readonly DependencyProperty ShapeProperty = Reg("Shape", typeof(Point4D), new Point4D(), 1);
    static readonly DependencyProperty SideProperty = Reg("Side", typeof(Point4D), new Point4D(), 2);
    static readonly DependencyProperty OpticsProperty = Reg("Optics", typeof(Point4D), new Point4D(1.5, 0.05, 0.9, 1.3), 3);
    static readonly DependencyProperty TintProperty = Reg("Tint", typeof(Point4D), new Point4D(), 4);
    public static readonly DependencyProperty TintAmountProperty = Reg("TintAmount", typeof(double), 0.4, 5);

    public GlassEffect() {
        var ps = new PixelShader();
        ps.SetStreamSource(new MemoryStream(code));
        PixelShader = ps;
        foreach (var p in new[] { BackProperty, SizeProperty, ShapeProperty, SideProperty, OpticsProperty, TintProperty, TintAmountProperty }) UpdateShaderValue(p);
        for (int i = 0; i < Pills; i++) { UpdateShaderValue(PillProperties[i]); UpdateShaderValue(PillTintProperties[i]); }
    }

    public void Colour(Point4D c) { SetValue(TintProperty, c); }

    public const int Pills = 10;
    static readonly DependencyProperty[] PillProperties = PillRegs("Pill", 10), PillTintProperties = PillRegs("PillTint", 20);
    static DependencyProperty[] PillRegs(string name, int first) {
        var d = new DependencyProperty[Pills];
        for (int i = 0; i < Pills; i++) d[i] = Reg(name + i, typeof(Point4D), new Point4D(), first + i);
        return d;
    }
    /// A pill of glass on the bubble: middle and half size, colour, how much of it, how visible.
    public void Pill(int i, Rect at, Color c, double amount, double visible) {
        SetValue(PillProperties[i], new Point4D(at.X + at.Width / 2, at.Y + at.Height / 2, at.Width / 2, at.Height / 2));
        SetValue(PillTintProperties[i], new Point4D(c.R / 255.0, c.G / 255.0, c.B / 255.0, Math.Round(amount * 100) + Math.Max(0, Math.Min(0.99, visible))));
    }
    public void NoPill(int i) { SetValue(PillProperties[i], new Point4D()); SetValue(PillTintProperties[i], new Point4D()); }

    /// A bigger bubble is a thicker piece of glass: a wider rim that bends more.
    public void Shape(double w, double h, double r, double smooth, double ears) {
        double rim = Math.Min(h * 0.3, Math.Max(9, Math.Min(22, h * 0.24)));
        SetValue(SizeProperty, new Point(w, h));
        SetValue(ShapeProperty, new Point4D(r, rim, rim * 3.6, ears > 0 ? 60 : 0));
        SetValue(SideProperty, new Point4D(ears, smooth, 0, 0));
    }
}

// One direction of the glass's blur (glass.hlsl, soft). WPF's own BlurEffect skips
// pixels to be quick, so text moving behind the bubble made all of it flicker.
public class SoftEffect : ShaderEffect {
    public static volatile byte[] Code;
    static readonly DependencyProperty BackProperty = RegisterPixelShaderSamplerProperty("Back", typeof(SoftEffect), 0);
    public static readonly DependencyProperty StepProperty = DependencyProperty.Register("Step", typeof(Point), typeof(SoftEffect),
        new UIPropertyMetadata(new Point(), PixelShaderConstantCallback(0)));
    public SoftEffect() {
        var ps = new PixelShader();
        ps.SetStreamSource(new MemoryStream(Code));
        PixelShader = ps;
        UpdateShaderValue(BackProperty);
        UpdateShaderValue(StepProperty);
    }
}

// Compiles liveblur.cs and liveglass.cs in the background and calls them. They are
// separate files so that a PC where they can't be compiled or run still gets the
// whole bubble.
public static class LiveBlur {
    static volatile Type type;
    static Action<IntPtr, int, int, int, int> show;
    static Action<IntPtr, double, double, double, double, double, double> shape;
    static int glassFails;
    static Action<int> glassRows;
    static Action<int, double, double, double, double, double, double> extra;
    static Action hide, glassStop;
    static volatile Action<int, int, int, int, int, byte[], int, Action<byte[], int, int>, Action<string>> glassStart;

    [StructLayout(LayoutKind.Sequential)] struct POWER { public byte Line, Battery, Percent, Saver; public int Life, Full; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out POWER p);

    static object Reg(Microsoft.Win32.RegistryKey root, string key, string name) {
        using (var k = root.OpenSubKey(key)) return k == null ? null : k.GetValue(name);
    }

    public static void Prepare(string folder) {
        var t = new Thread(() => {
            try { GlassEffect.Compile(System.IO.Path.Combine(folder, "glass.hlsl")); } catch (Exception e) { Note(e); }
            try {
                // Windows 11: the documented way to blur what is behind a window, and captures without a yellow frame.
                int build;
                int.TryParse(Reg(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild") as string, out build);
                if (build >= 22000) Compile(System.IO.Path.Combine(folder, "liveblur.cs"), System.IO.Path.Combine(folder, "liveglass.cs"));
            } catch (Exception e) { Note(e); }
        });
        t.IsBackground = true;
        t.Priority = ThreadPriority.BelowNormal;
        t.Start();
    }

    static void Note(Exception e) { Note(e.GetType().Name + " " + e.Message); }
    static void Note(string what) { Bubble.Say("debug|live glass: " + what.Replace('\r', ' ').Replace('\n', ' ')); }

    static void Compile(params string[] files) {
        string fw = RuntimeEnvironment.GetRuntimeDirectory();
        string wm = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WinMetadata");
        var p = new System.CodeDom.Compiler.CompilerParameters { GenerateInMemory = true, CompilerOptions = "/optimize+" };
        foreach (var r in new[] { "System.dll", "System.Core.dll", "System.Runtime.dll", "System.Runtime.WindowsRuntime.dll", "System.Runtime.InteropServices.WindowsRuntime.dll",
                                  "System.Numerics.dll", "System.Numerics.Vectors.dll", "System.ObjectModel.dll" })
            p.ReferencedAssemblies.Add(System.IO.Path.Combine(fw, r));
        foreach (var r in new[] { "Windows.Foundation.winmd", "Windows.UI.winmd", "Windows.Graphics.winmd", "Windows.System.winmd" })
            p.ReferencedAssemblies.Add(System.IO.Path.Combine(wm, r));
        using (var cs = new Microsoft.CSharp.CSharpCodeProvider()) {
            var res = cs.CompileAssemblyFromFile(p, files);
            if (res.Errors.HasErrors) throw new Exception(res.Errors[0].ToString());
            var ty = res.CompiledAssembly.GetType("FennNotify.LiveBlurWindow", true);
            show = (Action<IntPtr, int, int, int, int>)Delegate.CreateDelegate(typeof(Action<IntPtr, int, int, int, int>), ty, "Show");
            shape = (Action<IntPtr, double, double, double, double, double, double>)Delegate.CreateDelegate(typeof(Action<IntPtr, double, double, double, double, double, double>), ty, "Shape");
            hide = (Action)Delegate.CreateDelegate(typeof(Action), ty, "Hide");
            extra = (Action<int, double, double, double, double, double, double>)Delegate.CreateDelegate(typeof(Action<int, double, double, double, double, double, double>), ty, "Extra");
            var tg = res.CompiledAssembly.GetType("FennNotify.LiveGlass", true);
            glassStart = (Action<int, int, int, int, int, byte[], int, Action<byte[], int, int>, Action<string>>)Delegate.CreateDelegate(
                typeof(Action<int, int, int, int, int, byte[], int, Action<byte[], int, int>, Action<string>>), tg, "Start");
            glassStop = (Action)Delegate.CreateDelegate(typeof(Action), tg, "Stop");
            glassRows = (Action<int>)Delegate.CreateDelegate(typeof(Action<int>), tg, "Rows");
            type = ty;
        }
    }

    /// Windows doesn't blur behind windows with transparency effects off, in energy
    /// saver or over Remote Desktop: the photographed blur stays for those.
    public static bool Usable() {
        if (type == null) return false;
        try {
            if (SystemParameters.IsRemoteSession || SystemParameters.HighContrast) return false;
            var on = Reg(Microsoft.Win32.Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency");
            if (on is int && (int)on == 0) return false;
            POWER p;
            return !(GetSystemPowerStatus(out p) && p.Saver == 1);
        } catch { return false; }
    }

    static bool Try(Action a) {
        try { a(); return true; }
        catch (Exception e) {
            type = null;  // don't try again: the bubble works without it
            Note(e);
            return false;
        }
    }

    public static bool Show(IntPtr above, int x, int y, int w, int h) { return Try(() => show(above, x, y, w, h)); }
    public static bool Shape(IntPtr above, double x, double y, double w, double h, double r, double o) { return Try(() => shape(above, x, y, w, h, r, o)); }
    public static void Extra(int i, double x, double y, double w, double h, double r, double o) { if (type != null) Try(() => extra(i, x, y, w, h, r, o)); }
    public static void Hide() { if (hide != null) Try(() => hide()); }

    // ---- the live picture for Glass (liveglass.cs)
    public static bool GlassStart(int x, int y, int w, int h, int pad, byte[] photo, Action<byte[], int, int> picture) {
        if (glassStart == null) return false;
        try {
            POWER p;
            if (GetSystemPowerStatus(out p) && p.Saver == 1) return false;  // energy saver: the photo will do
            glassStart(x, y, w, h, pad, photo, FennWatch.Pid, picture, m => { if (++glassFails >= 3) glassStart = null; Note(m); });
            return true;
        } catch (Exception e) { glassStart = null; Note(e); return false; }
    }
    public static void GlassRows(int rows) { if (glassRows != null) glassRows(rows); }
    public static void GlassStop() { if (glassStop != null) try { glassStop(); } catch { } }
}

// Fenn puts its own windows back on top of every other topmost window when
// the foreground switches to or from a fullscreen window (it checks whether
// to hide in fullscreen): e.g. when the Snipping Tool's overlay closes, just
// as its "copied" notification comes in. Its pill then covered the bubble
// until our next once-a-second KeepOnTop. Each of those raises fires
// EVENT_OBJECT_REORDER from Fenn's process, so the bubble and the marker go
// straight back on top instead. Only Fenn's process is watched, and Fenn
// doesn't react to our raises, so the two never ping-pong.
public static class FennWatch {
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    static WinEventProc proc;  // kept alive while the hook may call it
    static IntPtr hook;
    static System.Diagnostics.Process fenn;
    public static event Action Raised;
    public static int Pid { get { try { return fenn == null ? 0 : fenn.Id; } catch { return 0; } } }

    /// Hooks Fenn's process, again when Fenn restarted. Call on the UI thread:
    /// the events arrive through its message loop. Cheap when nothing changed.
    public static void Ensure() {
        try {
            if (fenn != null && !fenn.HasExited) return;
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            if (fenn != null) fenn.Dispose();
            fenn = null;
            var all = System.Diagnostics.Process.GetProcessesByName("fenn");
            for (int i = 1; i < all.Length; i++) all[i].Dispose();
            if (all.Length == 0) return;
            fenn = all[0];
            if (proc == null) proc = (h, ev, w, obj, child, th, t) => { var r = Raised; if (r != null) r(); };
            // EVENT_OBJECT_REORDER, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS
            hook = SetWinEventHook(0x8004, 0x8004, IntPtr.Zero, proc, (uint)fenn.Id, 0, 0x0002);
        } catch { }
    }
}

// Where Fenn's notch is, from Fenn's own settings (sent by main.py from
// config.toml). Fenn spans its window across the top of the chosen monitor's
// work area and rests a 140 x 34 pill in it: left, centre or right, `margin`
// away from the edges. A "notch" shape hangs from the top edge instead.
public static class FennLayout {
    public static string Placement = "center", MonitorMode = "primary";
    public static double Margin = 0;
    public static bool Notch = false, AutoHide = false;
    public const double PillW = 140, PillH = 34;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    delegate bool MonitorProc(IntPtr mon, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

    /// Screen pixels per DIP in this process's coordinate space.
    public static double Scale() {
        double px = GetSystemMetrics(0); // SM_CXSCREEN
        return px > 0 ? px / SystemParameters.PrimaryScreenWidth : 1.0;
    }

    static MONITORINFO Info(IntPtr mon) {
        var mi = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
        GetMonitorInfo(mon, ref mi);
        return mi;
    }

    /// The work area of the monitor Fenn uses, in DIPs.
    public static Rect Work() {
        MONITORINFO pick = new MONITORINFO();
        bool found = false;
        if (MonitorMode == "cursor") {
            POINT p; GetCursorPos(out p);
            pick = Info(MonitorFromPoint(p, 2)); // nearest
            found = true;
        } else {
            MONITORINFO primary = new MONITORINFO(), other = new MONITORINFO();
            bool hasPrimary = false, hasOther = false;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, h, r, d) => {
                var mi = Info(m);
                if ((mi.Flags & 1) != 0) { primary = mi; hasPrimary = true; }
                else if (!hasOther) { other = mi; hasOther = true; }
                return true;
            }, IntPtr.Zero);
            if (MonitorMode == "secondary" && hasOther) { pick = other; found = true; }
            else if (hasPrimary) { pick = primary; found = true; }
        }
        double s = Scale();
        if (!found) return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        return new Rect(pick.Work.L / s, pick.Work.T / s, (pick.Work.R - pick.Work.L) / s, (pick.Work.B - pick.Work.T) / s);
    }

    /// Fenn's collapsed pill, in DIPs (screen coordinates).
    public static Rect Pill() {
        var work = Work();
        double frac = Placement == "left" ? 0 : Placement == "right" ? 1 : 0.5;
        double lo = work.Left + Margin, hi = Math.Max(lo, work.Right - Margin - PillW);
        double x = lo + (hi - lo) * frac;
        double y = work.Top + (Notch ? 0 : Margin);
        return new Rect(x, y, PillW, PillH);
    }
}

// The unread marker: a small dot or count drawn in the gap between the time
// and the date of Fenn's collapsed clock pill. Click-through, never focused.
// It finds the gap on screen, so it follows the pill wherever Fenn puts it.
public class Marker : Window {
    readonly Bubble bubble;
    readonly Grid holder;
    readonly Ellipse dot;
    readonly Border count;
    readonly TextBlock countText;
    readonly ScaleTransform pop = new ScaleTransform(1, 1);
    readonly DispatcherTimer tick;
    string style = "none";
    bool dark = true, shown, covered;
    double? gapX;          // centre of the time/date gap in DIPs, when the clock shows
    int n, checkIn;
    IntPtr hwnd;

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);

    public Marker(Bubble owner) {
        bubble = owner;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize;
        Width = 30; Height = 30; Top = 0; Left = 0;
        Opacity = 0;
        holder = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Height = 16,
                            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = pop };
        dot = new Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        countText = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                                    Margin = new Thickness(0, 0, 0, 0.5) };
        count = new Border { MinWidth = 15, Height = 15, CornerRadius = new CornerRadius(7.5), Padding = new Thickness(3, 0, 3, 0),
                             HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = countText };
        holder.Children.Add(dot);
        holder.Children.Add(count);
        Content = holder;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SourceInitialized += (s, e) => {
            hwnd = new WindowInteropHelper(this).Handle;
            // no activation, no taskbar entry, and clicks fall through to Fenn
            SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x08000000 | 0x80 | 0x20);
        };
        tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        int ticks = 0;
        tick.Tick += (s, e) => {
            bool cover = Covered(), back = covered && !cover; covered = cover;
            Update();
            if (back && shown) {        // the search went back into the pill: the dot comes up again, as softly as the first time
                KeepOnTop();
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
                Pop(0.4);
            }
            ticks++;
            // Fenn re-raises its own full-width window now and then; stay above it
            // (FennWatch catches those at once; this is the fallback).
            if (ticks % 4 == 0) { KeepOnTop(); FennWatch.Ensure(); }
            if (Environment.GetEnvironmentVariable("FENN_MARKER_DEBUG") == "1" && ticks % 7 == 0)
                Bubble.Say("debug|marker shown=" + shown + " style=" + style + " n=" + n + " gap=" + gapX + " pill=" + FennLayout.Pill());
        };
        tick.Start();
    }

    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);

    /// Right above Fenn's own window, and under everything else up there: it belongs to the pill, so a search bar covers both.
    public void KeepOnTop() {
        if (!shown || hwnd == IntPtr.Zero || Covered()) return;     // (a search bar opens above it, and stays there)
        IntPtr over = IntPtr.Zero; int n = 0; uint fenn = (uint)FennWatch.Pid, pid;
        for (IntPtr h = GetWindow(hwnd, 0); h != IntPtr.Zero && n++ < 500 && fenn != 0; h = GetWindow(h, 2)) {
            GetWindowThreadProcessId(h, out pid);
            if (pid == fenn && IsWindowVisible(h)) {
                if (over != hwnd) SetWindowPos(hwnd, over == IntPtr.Zero ? new IntPtr(-1) : over, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                return;
            }
            over = h;
        }
        SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    /// Our search bars (this plugin's and Island Search's) lie on the pill while they are open.
    static bool Covered() {
        foreach (var t in new[] { "Fenn quick search", "Fenn Island Search" }) { IntPtr h = FindWindow(null, t); if (h != IntPtr.Zero && IsWindowVisible(h)) return true; }
        return false;
    }

    public void Set(string newStyle, int number, Color accent, bool isDark) {
        bool grew = number > n;
        style = newStyle == "dot" || newStyle == "count" ? newStyle : "none";
        n = number; dark = isDark;
        var fill = new SolidColorBrush(accent);
        dot.Fill = fill;
        dot.Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.9, Color = accent };
        count.Background = fill;
        countText.Text = n > 99 ? "99+" : n.ToString();
        dot.Visibility = style == "dot" ? Visibility.Visible : Visibility.Collapsed;
        count.Visibility = style == "count" ? Visibility.Visible : Visibility.Collapsed;
        checkIn = 0;
        if (shown && grew) Pop(1.3); // a new message while it's showing: small bump
        Update();
    }

    /// Fenn's settings changed: look for the pill again right away.
    public void Relayout() { checkIn = 0; }

    bool Wanted() {
        // Tucked-away notch: there is no pill to put it on.
        if (style == "none" || n <= 0 || bubble.IsOut || FennLayout.AutoHide) return false;
        // It stays as it is, and doesn't take the bar's words for the clock.
        if (Covered()) { checkIn = 0; return shown; }
        double scale = FennLayout.Scale();
        var pill = FennLayout.Pill();
        POINT p; GetCursorPos(out p);
        double cx = p.X / scale, cy = p.Y / scale;
        // Fenn grows under the cursor.
        if (cx > pill.Left - 50 && cx < pill.Right + 50 && cy < pill.Bottom + 36) return false;
        if (--checkIn <= 0) { checkIn = 5; gapX = FindGap(pill, scale); }
        return gapX.HasValue;
    }

    bool IsText(System.Drawing.Color c) {
        int hi = Math.Max(c.R, Math.Max(c.G, c.B)), lo = Math.Min(c.R, Math.Min(c.G, c.B));
        return dark ? (lo > 140 && hi - lo < 50) : (hi < 95 && hi - lo < 50);
    }

    // The centre of the empty gap between the time and the date, in DIPs, or
    // null when the pill isn't showing its clock (music, open notch, ...).
    double? FindGap(Rect pill, double scale) {
        try {
            int x0 = (int)Math.Round((pill.Left + 6) * scale), w = (int)Math.Round((pill.Width - 12) * scale);
            int y0 = (int)Math.Round((pill.Top + 7) * scale), h = (int)Math.Round((pill.Height - 14) * scale);
            if (w < 10 || h < 4) return null;
            var cols = new bool[w];
            // Our own marker sits in the gap: don't mistake it for text.
            int skipA = int.MaxValue, skipB = int.MinValue;
            if (shown) { skipA = (int)((Left - 2) * scale) - x0; skipB = (int)((Left + Width + 2) * scale) - x0; }
            using (var bmp = new System.Drawing.Bitmap(w, h)) {
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x0, y0, 0, 0, new System.Drawing.Size(w, h));
                for (int x = 0; x < w; x++) {
                    if (x >= skipA && x <= skipB) continue;
                    for (int y = 0; y < h; y++) if (IsText(bmp.GetPixel(x, y))) { cols[x] = true; break; }
                }
            }
            // Runs of text columns; letters and words closer than 7 DIP belong together.
            var runs = new System.Collections.Generic.List<int[]>();
            int join = (int)(7 * scale);
            for (int x = 0; x < w; x++) {
                if (!cols[x]) continue;
                if (runs.Count > 0 && x - runs[runs.Count - 1][1] <= join) runs[runs.Count - 1][1] = x;
                else runs.Add(new[] { x, x });
            }
            if (runs.Count < 2) return null;
            int best = -1, bestW = 0;
            for (int i = 0; i + 1 < runs.Count; i++) {
                int gw = runs[i + 1][0] - runs[i][1];
                if (gw > bestW) { bestW = gw; best = i; }
            }
            if (bestW < 16 * scale) return null;
            return (x0 + (runs[best][1] + runs[best + 1][0]) / 2.0) / scale;
        } catch { return null; }
    }

    void Update() {
        bool want = Wanted();
        if (want && gapX.HasValue) {
            var pill = FennLayout.Pill();
            Left = gapX.Value - Width / 2;
            Top = pill.Top + pill.Height / 2 - Height / 2;
        }
        if (want == shown) return;
        shown = want;
        if (want) {
            if (!IsVisible) Show();
            FennWatch.Ensure(); KeepOnTop();
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
            Pop(0.4);
        } else {
            var f = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
            f.Completed += (s, e) => { if (!shown) Hide(); };
            BeginAnimation(OpacityProperty, f);
        }
    }

    void Pop(double from) {
        var a = new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
        pop.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        pop.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }
}
}
'@
[FennNotify.LiveBlur]::Prepare($here)
[FennNotify.Bubble]::Run()
