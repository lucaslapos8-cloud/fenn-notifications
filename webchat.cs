// The logins for Discord, Instagram, Messenger and Slack: the network's own website in a window of ours, with its
// own separate profile. You sign in there yourself. Afterwards the window works unseen: it reads the chat list the
// page shows (webnets.js) and types what you send into the page's own field. The page is not changed, no official
// app is imitated, and your keyboard and mouse stay with you. It is started by webchat.py while it is needed.
// webchat.exe <data folder> <network> <folder of webnets.js>; JSON lines in, JSON lines out, like tgclient.py.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: System.Reflection.AssemblyTitle("Fenn Notifications")]

sealed class Net {
    public string Name, Host, Home, Login; public string[] Hosts, Pictures;
    public static readonly Net[] All = {
        new Net { Name = "Discord", Host = "https://discord.com", Home = "/channels/@me", Login = "/login", Hosts = new[] { "discord.com" }, Pictures = new[] { "cdn.discordapp.com", "media.discordapp.net" } },
        new Net { Name = "Instagram", Host = "https://www.instagram.com", Home = "/direct/inbox/", Login = "/accounts/login/?next=%2Fdirect%2Finbox%2F", Hosts = new[] { "instagram.com" }, Pictures = new[] { "cdninstagram.com", "fbcdn.net" } },
        // The page for a new message shows the list without opening (and so reading) anybody's chat.
        new Net { Name = "Messenger", Host = "https://www.facebook.com", Home = "/messages/new", Login = "/login/?next=https%3A%2F%2Fwww.facebook.com%2Fmessages%2Fnew", Hosts = new[] { "facebook.com", "messenger.com" }, Pictures = new[] { "fbcdn.net", "fbsbx.com" } },
        new Net { Name = "Slack", Host = "https://app.slack.com", Home = "/client", Login = "https://slack.com/signin", Hosts = new[] { "slack.com" }, Pictures = new[] { "slack-edge.com", "gravatar.com" } } };
    public static bool Of(string url, string[] hosts) { Uri u; return Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == "https" && hosts.Any(h => u.Host == h || u.Host.EndsWith("." + h)); }
}

sealed class Win : Form {
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr p);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
    public bool Seen;                                      // the login; otherwise it works far outside of the screen
    public bool Quiet;                                     // never the active window (and so never with your keyboard)
    protected override bool ShowWithoutActivation { get { return Quiet; } }
    protected override void WndProc(ref Message m) {
        if (Quiet && m.Msg == 0x21) { m.Result = new IntPtr(4); return; }      // WM_MOUSEACTIVATE: no, and eat it
        base.WndProc(ref m);
    }
    protected override CreateParams CreateParams { get { var p = base.CreateParams; if (Quiet) { p.ExStyle |= 0x08000080; p.Style |= 0x08000000; } return p; } }   // disabled, never active, not in the taskbar or Alt+Tab
    public void Front() {
        TopMost = true; Activate();
        IntPtr f = GetForegroundWindow(); uint me = GetCurrentThreadId(), other = GetWindowThreadProcessId(f, IntPtr.Zero);
        bool tied = f != Handle && other != 0 && other != me && AttachThreadInput(me, other, true);
        BringWindowToTop(Handle); SetForegroundWindow(Handle); if (tied) AttachThreadInput(me, other, false);
        Activate(); TopMost = false;
    }
    public void Dark(bool on) { int v = on ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref v, 4); }
}

static class Program {
    static readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 64 << 20 };
    static readonly object gate = new object();
    static StreamWriter to;
    static Net net; static string dir, js, root = "", site; static bool testing, dry, quiet;
    static Win win; static WebView2 web; static Label strip; static CoreWebView2Environment env;
    static readonly SemaphoreSlim turn = new SemaphoreSlim(1, 1);      // one thing at a time on the page
    static DateTime heard = DateTime.UtcNow; static int busy; static bool wanted, leaving; static int tries; static List<DateTime> sentAt = new List<DateTime>();
    static readonly Dictionary<string, Dictionary<string, object>> known = new Dictionary<string, Dictionary<string, object>>();
    static readonly HashSet<string> twice = new HashSet<string>();     // names that are in the list more than once

    static void Say(params object[] kv) { var d = new Dictionary<string, object>(); for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1]; lock (gate) { to.Write(json.Serialize(d) + "\n"); to.Flush(); } }
    static string S(Dictionary<string, object> m, string k) { object v; return m.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }
    static bool B(object m, string k) { var d = m as Dictionary<string, object>; object v; return d != null && d.TryGetValue(k, out v) && v is bool && (bool)v; }

    [STAThread] static void Main(string[] a) {
        to = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)); 
        net = a.Length > 2 ? Net.All.FirstOrDefault(n => n.Name == a[1]) : null; if (net == null) return;
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        dir = a[0]; js = File.ReadAllText(Path.Combine(a[2], "webnets.js")); js = js.Substring(js.IndexOf("(function")).TrimEnd();
        dry = Environment.GetEnvironmentVariable("FENN_WEB_DRY") != null;                 // tests stop right before sending
        string t = Environment.GetEnvironmentVariable("FENN_WEB_TEST"); testing = t != null; quiet = testing || Environment.GetEnvironmentVariable("FENN_WEB_QUIET") != null; // tests: imitation pages on this PC
        site = net.Host; if (testing) { root = "/" + net.Name.ToLower(); site = t + root; }
        Application.EnableVisualStyles();
        CoreWebView2Environment.SetLoaderDllFolderPath(AppDomain.CurrentDomain.BaseDirectory);
        var pump = new Control(); pump.CreateControl(); var h = pump.Handle;
        new Thread(() => {
            var r = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8); string line;
            while ((line = r.ReadLine()) != null) { Dictionary<string, object> m; try { m = json.Deserialize<Dictionary<string, object>>(line); } catch { continue; } if (m != null) try { pump.BeginInvoke(new Action(() => Do(m))); } catch { return; } }
            try { pump.BeginInvoke(new Action(Quit)); } catch { }
        }) { IsBackground = true }.Start();
        var idle = new System.Windows.Forms.Timer { Interval = 5000 };
        idle.Tick += (s, e) => { if (busy == 0 && !wanted && DateTime.UtcNow - heard > TimeSpan.FromMinutes(3)) Quit(); }; idle.Start();
        Say("is", "ready");
        Application.Run();
    }
    static async void Quit() {
        if (leaving) return; leaving = true;
        for (int i = 0; i < 40 && busy > 0 && !wanted; i++) await Task.Delay(100);
        Shut(); await Task.Delay(300); Application.Exit(); Environment.Exit(0);
    }
    static void Shut() { try { if (web != null) web.Dispose(); } catch { } try { if (win != null) win.Dispose(); } catch { } web = null; win = null; env = null; }

    static async void Do(Dictionary<string, object> m) {
        heard = DateTime.UtcNow; string what = S(m, "do");
        if (what == "quit") { Quit(); return; }
        if (what == "stop") { if (wanted) { wanted = false; tries++; Shut(); } return; }
        busy++; int mine = what == "login" ? ++tries : 0;      // a login that was closed or started again says nothing any more
        try {
            if (what == "login") { await Login(); return; }
            await turn.WaitAsync();
            try {
                if (what == "chats") await Chats();
                else if (what == "send") await Send(m);
                else if (what == "faces") await Faces(m);
                else if (what == "logout") await Logout();
                else if (what == "picture" && quiet) { using (var f = File.Create(S(m, "to"))) await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f); Say("is", "picture", "url", web.CoreWebView2.Source, "state", await Ask("state"), "look", await Ask("look")); }
            } finally { turn.Release(); }
        } catch (Exception e) {
            if (what == "send") Say("is", "sent", "n", m["n"], "ok", false, "why", net.Name + "\u2019s page didn\u2019t answer. Look in the chat before you send it again", "unsent", false);
            else if (what == "login") { if (mine == tries) { wanted = false; Shut(); Say("is", "failed", "why", Reason(e)); } }
            else Say("is", "trouble", "what", what, "why", Reason(e));
        } finally { busy--; heard = DateTime.UtcNow; }
    }
    static string Reason(Exception e) { return e is WebView2RuntimeNotFoundException ? "Windows\u2019 web view (WebView2) is missing on this PC" : "Its window didn\u2019t work (" + e.GetType().Name + ")"; }

    // ---- the window
    static async Task Open(bool seen) {
        if (web != null && win.Seen == seen) return;
        for (int i = 0; ; i++) {
            Shut(); MakeWindow(seen); int mine = tries;
            try { await Load(); break; }
            catch (Exception e) {      // the browser of the window before may still be on its way out
                if (e is WebView2RuntimeNotFoundException || i > 7 || mine != tries) throw;
            }
            await Task.Delay(400); if (mine != tries) throw new OperationCanceledException();
        }
        Prepare(web.CoreWebView2, seen);
        if (seen && !quiet) win.Front();
    }
    static Win MakeWindow(bool seen) {
        win = new Win { Seen = seen, Quiet = !seen || quiet, Text = seen ? "Log in to " + net.Name : "Fenn Notifications", BackColor = Color.FromArgb(28, 28, 31), StartPosition = seen ? FormStartPosition.CenterScreen : FormStartPosition.Manual, ShowInTaskbar = seen, ShowIcon = false };
        if (quiet && seen) { win.StartPosition = FormStartPosition.Manual; win.Location = new Point(-20000, 0); win.ShowInTaskbar = false; }
        if (seen) win.ClientSize = new Size(1060, 760); else { win.FormBorderStyle = FormBorderStyle.None; win.Location = new Point(-20000, 0); win.Size = new Size(1280, 900); }
        web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(28, 28, 31) }; win.Controls.Add(web);
        if (seen) {
            // Which website this is, always in sight: you are about to type a password.
            strip = new Label { Dock = DockStyle.Top, Height = 34, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.FromArgb(200, 200, 206), BackColor = Color.FromArgb(38, 38, 42), Font = new Font("Segoe UI", 9.5f), Text = "" };
            win.Controls.Add(strip); win.Dark(true); var w0 = win;
            win.FormClosing += (s, e) => { if (win == w0 && wanted) { wanted = false; tries++; Say("is", "failed", "why", "The window was closed before you were logged in"); w0.BeginInvoke(new Action(Shut)); e.Cancel = true; w0.Hide(); } };
        }
        win.Show(); return win;
    }
    static async Task Load() {
        if (env == null) {
            // It works outside of the screen: without this the browser would stop drawing there.
            env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(dir, "web-" + net.Name.ToLower()), new CoreWebView2EnvironmentOptions("--disable-features=CalculateNativeWinOcclusion"));
        }
        await web.EnsureCoreWebView2Async(env);
    }
    static void Prepare(CoreWebView2 c, bool seen) {
        c.IsMuted = true; var o = c.Settings; o.AreDevToolsEnabled = false; o.IsStatusBarEnabled = false; o.AreHostObjectsAllowed = false; o.IsWebMessageEnabled = false; o.IsPasswordAutosaveEnabled = false; o.IsGeneralAutofillEnabled = false;
        if (!seen) o.AreDefaultScriptDialogsEnabled = false;
        c.PermissionRequested += (s, e) => e.State = CoreWebView2PermissionState.Deny;
        c.DownloadStarting += (s, e) => e.Cancel = true;
        c.LaunchingExternalUriScheme += (s, e) => e.Cancel = true;              // "Open the app?" isn't wanted here
        c.NavigationStarting += (s, e) => { if (!seen && !Mine(e.Uri)) e.Cancel = true; };
        c.SourceChanged += (s, e) => { if (seen && strip != null && web != null && c == web.CoreWebView2) { Uri u; if (Uri.TryCreate(c.Source, UriKind.Absolute, out u)) strip.Text = (u.Scheme == "https" ? "\uD83D\uDD12 " : "\u26A0 not secure: ") + u.Host + (Net.Of(c.Source, net.Hosts) ? "   \u00B7   the real " + net.Name + " website" : ""); } };
        c.NewWindowRequested += async (s, e) => {
            if (!seen) { e.Handled = true; return; }
            var d = e.GetDeferral();                                            // "Continue with ..." opens a window of its own
            try {
                var f = new Win { Seen = true, Quiet = false, Text = "Log in to " + net.Name, ClientSize = new Size(560, 700), StartPosition = FormStartPosition.CenterParent, ShowIcon = false, ShowInTaskbar = false }; var bar = new Label { Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.MiddleCenter, Font = strip.Font, ForeColor = strip.ForeColor, BackColor = strip.BackColor };
                var v = new WebView2 { Dock = DockStyle.Fill }; f.Controls.Add(v); f.Controls.Add(bar); f.Show(win); f.Dark(true); await v.EnsureCoreWebView2Async(env);
                v.CoreWebView2.SourceChanged += (s2, e2) => { Uri u; if (Uri.TryCreate(v.CoreWebView2.Source, UriKind.Absolute, out u)) bar.Text = u.Host; };
                v.CoreWebView2.WindowCloseRequested += (s2, e2) => f.Close(); v.CoreWebView2.DownloadStarting += (s2, e2) => e2.Cancel = true;
                e.NewWindow = v.CoreWebView2; e.Handled = true;
            } catch { e.Handled = true; } finally { d.Complete(); }
        };
    }
    static bool Mine(string url) { return testing ? url.StartsWith(site) || url == "about:blank" : Net.Of(url, net.Hosts) || url == "about:blank"; }
    static string Full(string path) { return path.StartsWith("https:") ? testing ? site + "/signin" : path : site + path; }

    static async Task<object> Ask(string what, string arg = "") {
        string r = await web.CoreWebView2.ExecuteScriptAsync(js + "(" + json.Serialize(net.Name) + "," + json.Serialize(what) + "," + json.Serialize(arg) + "," + json.Serialize(root) + ")");
        return r == null || r == "null" ? null : json.DeserializeObject(r);
    }
    static async Task<bool> Until(int ms, Func<Task<bool>> ok) {
        var w = Stopwatch.StartNew();
        while (true) { if (web == null) return false; if (await ok()) return true; if (w.ElapsedMilliseconds > ms) return false; await Task.Delay(120); }
    }
    static async Task Go(string path) {
        var done = new TaskCompletionSource<bool>(); EventHandler<CoreWebView2NavigationCompletedEventArgs> f = (s, e) => done.TrySetResult(e.IsSuccess);
        var c = web.CoreWebView2; c.NavigationCompleted += f; c.Navigate(Full(path)); await Task.WhenAny(done.Task, Task.Delay(20000)); try { c.NavigationCompleted -= f; } catch { }
    }

    /// Unseen, at the list, logged in. Otherwise says what is wrong.
    static async Task<string> Ready() {
        if (wanted) return "The login isn\u2019t finished yet";
        bool fresh = web == null; await Open(false);
        if (fresh) await Go(net.Home);
        object st = null; string lost = null;
        await Until(20000, async () => { st = await Ask("state"); if (B(st, "check")) { lost = "check"; return true; } if (B(st, "outside")) { lost = "out"; return true; } return B(st, "inside"); });
        if (lost == "check") { Say("is", "trouble", "what", "blocked", "why", net.Name + " wants to check your account. Open its website or app, then log in here again"); return net.Name + " wants to check your account first"; }
        if (lost == "out") { Forget(); Say("is", "out", "left", false); return net.Name + " is no longer logged in here"; }
        if (B(st, "inside")) return null;
        Say("is", "log", "text", "not the page that was expected " + json.Serialize(await Ask("look")));
        return net.Name + "\u2019s page didn\u2019t open as expected";
    }

    // ---- logging in: you do it, on the real page
    static async Task Login() {
        wanted = true; int mine = tries; known.Clear(); Shut(); await Open(true);
        Say("is", "website"); await Go(net.Login);
        var until = DateTime.UtcNow.AddMinutes(15); object st = null;
        while (DateTime.UtcNow < until) {
            await Task.Delay(700); if (mine != tries || !wanted || web == null) return;
            if (!Mine(web.CoreWebView2.Source)) continue;                          // somewhere else, e.g. "Continue with Google"
            try { st = await Ask("state"); } catch { continue; }
            if (B(st, "inside")) break;
            // Logged in, but on another page (its home page, or "open in the app"): to the messages.
            if (!B(st, "outside") && !B(st, "check") && await Cookie()) { await Go(net.Home); await Until(8000, async () => { st = await Ask("state"); return B(st, "inside") || B(st, "outside"); }); if (B(st, "inside")) break; }
        }
        if (mine != tries || !wanted) return;
        if (!B(st, "inside")) { wanted = false; Shut(); Say("is", "failed", "why", "The login took too long"); return; }
        await Task.Delay(1500); st = await Ask("state"); string me = st is Dictionary<string, object> ? S((Dictionary<string, object>)st, "me") : "";
        wanted = false; Say("is", "in", "name", me == "" ? "your account" : me); Shut();
        await turn.WaitAsync(); try { await Chats(); } finally { turn.Release(); }
    }
    static async Task<bool> Cookie() {
        string n = net.Name == "Instagram" ? "sessionid" : net.Name == "Messenger" ? "c_user" : net.Name == "Slack" ? "d" : null; if (n == null || testing) return false;
        return (await web.CoreWebView2.CookieManager.GetCookiesAsync(net.Host)).Any(c => c.Name == n && c.Value != "");
    }

    // ---- the chat list
    static async Task Chats() {
        string why = await Ready(); if (why != null) { Say("is", "trouble", "what", "chats", "why", why); return; }
        await Until(9000, async () => Rows(await Ask("list", "top")).Count > 0);
        var found = new List<Dictionary<string, object>>(); var had = new HashSet<string>(); twice.Clear(); int still = 0;
        for (int i = 0; i < 16 && still < 2; i++) {
            var r = await Ask("list", "on"); int before = found.Count; var here = new HashSet<string>();
            foreach (var c in Rows(r)) { string id = S(c, "id"); if (!here.Add(id)) twice.Add(id); if (had.Add(id)) found.Add(c); }
            still = found.Count == before ? still + 1 : 0; if (B(r, "end")) break; await Task.Delay(320);
        }
        await Ask("list", "top");
        double now = (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds; int k = 0; var rows = new List<object>(); known.Clear();
        foreach (var c in found) {
            string id = S(c, "id"); if (twice.Contains(id) && id.StartsWith("n:")) continue;      // two of one name can't be told apart
            known[id] = c;
            rows.Add(new Dictionary<string, object> { { "id", id }, { "hash", "" }, { "name", S(c, "name") }, { "last", S(c, "last") }, { "at", now - 3600 * 5 * k++ }, { "unread", c["unread"] }, { "pinned", false }, { "archived", false }, { "group", c["group"] }, { "readonly", false }, { "user", "" }, { "phone", "" }, { "photo", S(c, "photo") == "" ? "" : Hash(S(c, "photo")) }, { "alias", "" } });
        }
        if (rows.Count == 0) { var l = await Ask("look"); Say("is", "log", "text", "no chats found on the page " + json.Serialize(l)); }
        Say("is", "chats", "rows", rows);
    }
    static List<Dictionary<string, object>> Rows(object r) { var d = r as Dictionary<string, object>; object v; return d != null && d.TryGetValue("rows", out v) && v is object[] ? ((object[])v).OfType<Dictionary<string, object>>().ToList() : new List<Dictionary<string, object>>(); }
    static string Hash(string s) { s = s.Split('?')[0]; using (var h = SHA1.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 16).ToLower(); }

    static async Task Faces(Dictionary<string, object> m) {
        var all = m.ContainsKey("faces") ? m["faces"] as System.Collections.ArrayList : null; if (all == null) return;
        string to = Path.Combine(dir, net.Name.ToLower() + "-faces"); Directory.CreateDirectory(to);
        foreach (var f in all.OfType<Dictionary<string, object>>()) {
            string id = S(f, "id"), path = ""; Dictionary<string, object> c;
            if (known.TryGetValue(S(f, "chat"), out c)) {
                string url = S(c, "photo"), file = Path.Combine(to, Hash(url) + ".img");
                if (File.Exists(file)) path = file;
                else if (Net.Of(url, net.Pictures)) try {
                    var q = (HttpWebRequest)WebRequest.Create(url); q.Timeout = 9000;      // without your login: these addresses are open
                    using (var a = await q.GetResponseAsync()) using (var s = a.GetResponseStream()) using (var o = new MemoryStream()) { await s.CopyToAsync(o); if (o.Length > 100 && o.Length < 2 << 20) { File.WriteAllBytes(file, o.ToArray()); path = file; } }
                } catch { }
            }
            Say("is", "face", "id", id, "path", path);
        }
    }

    // ---- sending: into the page's own field, checked before and after
    static string Plain(string s) { return Regex.Replace((s ?? "").Replace("\uFEFF", "").Replace("\u200B", ""), @"\s+", " ").Trim(); }
    /// The same text? A page may show emoji as pictures it has no words for, so those don't count.
    static string Letters(string s) { var o = new StringBuilder(); foreach (char c in Plain(s)) if (!char.IsSurrogate(c) && c != '\uFE0F' && c != '\u200D' && !(c >= 0x2190 && c <= 0x2BFF)) o.Append(c); return Plain(o.ToString()); }
    static bool Same(string a, string b) { return Letters(a) == Letters(b) && (Letters(b) != "" || Plain(a) != ""); }
    static async Task Cdp(string what, string how) { await web.CoreWebView2.CallDevToolsProtocolMethodAsync(what, how); }
    static async Task Send(Dictionary<string, object> m) {
        string id = S(m, "chat"), text = Plain(S(m, "text")); object n = m["n"];
        Action<bool, string, bool> answer = (ok, why, unsent) => Say("is", "sent", "n", n, "ok", ok, "why", why, "unsent", unsent);
        if (text == "") { answer(false, "There is nothing to send", false); return; }
        if (!Regex.IsMatch(id, @"^(\d{5,}|[A-Z0-9]+/[CDG][A-Z0-9]+|n:.+)$")) { answer(false, "This chat can\u2019t be written to", false); return; }
        // The page would open a list of suggestions or commands, and Enter would choose from that instead of sending.
        if (Regex.IsMatch(text, @"^/|(^|\s)[@#:+]\S*$")) { answer(false, net.Name + " would offer suggestions for this text", true); return; }
        var now = DateTime.UtcNow; sentAt.RemoveAll(t => now - t > TimeSpan.FromMinutes(1));
        if (sentAt.Count >= 10) { answer(false, "That\u2019s a lot of messages at once. Wait a minute, to keep your account safe", false); return; }
        string bad = await Ready(); if (bad != null) { answer(false, bad, true); return; }
        went = false; string wrong;
        try { wrong = await Put(id, text); } catch (Exception e) { wrong = went ? net.Name + "\u2019s page didn\u2019t answer. Look in the chat before you send it again" : "Its page didn\u2019t answer (" + e.GetType().Name + ")"; }
        if (went) sentAt.Add(now);
        answer(wrong == null, wrong ?? "", !went && !dry);
        if (wrong != null && !went && web != null) try { Say("is", "log", "text", "not sent, the page had " + json.Serialize(await Ask("look"))); } catch { }
        Away();
    }
    static bool went;       // Enter was pressed: from there on it may be on its way, and nothing is ever tried a second time
    /// null: sent. Otherwise what was wrong.
    static async Task<string> Put(string id, string text) {
        // Opens the chat: in the list if it is there, else by its address.
        var o = await Ask("open", id) as Dictionary<string, object>; int many = o == null ? 0 : Convert.ToInt32(o["many"]); string url = o == null ? "" : S(o, "url");
        for (int i = 0; i < 14 && many == 0 && url == ""; i++) { var r = await Ask("list", i == 0 ? "top" : "on"); await Task.Delay(300); o = await Ask("open", id) as Dictionary<string, object>; many = o == null ? 0 : Convert.ToInt32(o["many"]); if (i > 0 && B(r, "end")) break; }
        if (many != 1 && url == "") return many > 1 ? "There are several chats of this name" : "The chat isn\u2019t in the list any more";
        if (many != 1) await Go(url);
        Dictionary<string, object> h = null; Func<Task<bool>> look = async () => { h = await Ask("here", id) as Dictionary<string, object>; return B(h, "here") && B(h, "field"); };
        if (!await Until(many == 1 ? 7000 : 14000, look)) { if (many == 1 && url != "") { await Go(url); await Until(14000, look); } if (!B(h, "here")) return "It wasn\u2019t certain that this is the right chat"; if (!B(h, "field")) return "There is no field to write in"; }
        await Task.Delay(350); await look();
        if (!B(h, "here")) return "It wasn\u2019t certain that this is the right chat";
        if (S(h, "text") != "") return "There is an unfinished message in that chat";
        await Cdp("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");      // for the page only; your keyboard stays where it is
        if (!Yes(await Ask("focus"))) return "The field could not be reached";
        await Cdp("Input.insertText", json.Serialize(new Dictionary<string, object> { { "text", text } }));
        await Until(2500, async () => { await look(); return Same(S(h, "text"), text); });
        if (dry || !B(h, "here") || !Same(S(h, "text"), text)) {
            string was = "dry run: text there " + Same(S(h, "text"), text) + ", chat right " + B(h, "here");
            await Key("a", "KeyA", 65, 2, false); await Key("Backspace", "Backspace", 8, 0, false); await Until(800, async () => { await look(); return S(h, "text") == ""; });      // takes it out again
            return dry ? was + ", empty again " + (S(h, "text") == "") : "The text did not arrive in the field";
        }
        went = true;
        if (!Yes(await Ask("press"))) await Key("Enter", "Enter", 13, 0, true);     // Slack has a button; there Enter may only start a new line
        if (!await Until(7000, async () => { await look(); return B(h, "field") && S(h, "text") == ""; })) return net.Name + " didn\u2019t take it for certain. Look in the chat before you send it again";
        await Task.Delay(900);
        return Yes(await Ask("bad")) ? net.Name + " says it couldn\u2019t be delivered. Look in the chat" : null;
    }
    static bool Yes(object o) { return o is bool && (bool)o; }
    /// Back to the list a moment later, so what arrives next isn't marked as read by an open chat.
    static async void Away() {
        busy++;
        try { await Task.Delay(1800); await turn.WaitAsync(); try { if (web != null && !wanted) { await Cdp("Emulation.setFocusEmulationEnabled", "{\"enabled\":false}"); await Go(net.Home); } } finally { turn.Release(); } } catch { } finally { busy--; }
    }
    static async Task Key(string key, string code, int vk, int mod, bool enter) {
        string k = "\"key\":\"" + key + "\",\"code\":\"" + code + "\",\"windowsVirtualKeyCode\":" + vk + ",\"nativeVirtualKeyCode\":" + vk + ",\"modifiers\":" + mod;
        await Cdp("Input.dispatchKeyEvent", "{\"type\":\"" + (enter ? "keyDown" : "rawKeyDown") + "\"," + k + (enter ? ",\"text\":\"\\r\"" : "") + (mod == 2 ? ",\"commands\":[\"selectAll\"]" : "") + "}");
        await Cdp("Input.dispatchKeyEvent", "{\"type\":\"keyUp\"," + k + "}");
    }

    // ---- logging out: the whole profile goes. The network may still list the login for a while.
    static void Forget() { known.Clear(); Shut(); }
    static async Task Logout() {
        try { await Open(false); await web.CoreWebView2.Profile.ClearBrowsingDataAsync(); } catch { }
        Forget(); Say("is", "out", "left", true); Quit();
    }
}
