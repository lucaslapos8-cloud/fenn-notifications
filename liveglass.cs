// The live picture behind the Glass bubble (Windows 11). Bending light needs the
// real pixels behind the bubble, so the app windows under it are captured with
// Windows.Graphics.Capture while it is out. Only the strip behind the bubble is
// ever read back, kept in memory and replaced by the next one.
// The windows are captured, not the screen: the bubble isn't in its own glass,
// and it still shows in screenshots.
//
// Compiled together with liveblur.cs by bubble.ps1 (C# 5 only).

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using WGC = Windows.Graphics.Capture;
using WDX = Windows.Graphics.DirectX;

namespace FennNotify {

[ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IGraphicsCaptureItemInterop {
    IntPtr CreateForWindow(IntPtr window, [In] ref Guid iid);
    IntPtr CreateForMonitor(IntPtr monitor, [In] ref Guid iid);
}
[ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDirect3DDxgiInterfaceAccess {
    IntPtr GetInterface([In] ref Guid iid);
}
[StructLayout(LayoutKind.Sequential)] struct TEX2D {
    public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
}
[StructLayout(LayoutKind.Sequential)] struct MAPPED { public IntPtr Data; public uint RowPitch, DepthPitch; }
[StructLayout(LayoutKind.Sequential)] struct BOX { public uint L, T, Front, R, B, Back; }

// The few Direct3D 11 calls needed, through their vtables.
static class Gpu {
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint nLevels, uint sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr inspectable);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTextureFn(IntPtr self, ref TEX2D d, IntPtr init, out IntPtr tex);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyFn(IntPtr self, IntPtr dst, uint dstSub, uint x, uint y, uint z, IntPtr src, uint srcSub, ref BOX box);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyAllFn(IntPtr self, IntPtr dst, uint dstSub, uint x, uint y, uint z, IntPtr src, uint srcSub, IntPtr box);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MapFn(IntPtr self, IntPtr res, uint sub, uint type, uint flags, out MAPPED m);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UnmapFn(IntPtr self, IntPtr res, uint sub);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UpdateFn(IntPtr self, IntPtr res, uint sub, IntPtr box, byte[] data, uint row, uint depth);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void DescFn(IntPtr self, out TEX2D d);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ProtectFn(IntPtr self, int on);
    static T Fn<T>(IntPtr obj, int i) where T : class {
        return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), i * IntPtr.Size), typeof(T)) as T;
    }

    static IntPtr dev, ctx;
    static CopyFn copy; static CopyAllFn copyAll; static MapFn map; static UnmapFn unmap; static UpdateFn update;
    public static WDX.Direct3D11.IDirect3DDevice Device;
    public static readonly object Lock = new object();  // the device context takes one caller at a time

    public static void Init() {
        if (Device != null) return;
        int lvl;
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out dev, out lvl, out ctx));
        // The capture uses this device from its own threads too: without this the two
        // trip over each other and the device is lost.
        Guid id = new Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0");  // ID3D10Multithread
        IntPtr multi;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dev, ref id, out multi));
        Fn<ProtectFn>(multi, 5)(multi, 1);
        Marshal.Release(multi);
        id = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        IntPtr dxgi, insp;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dev, ref id, out dxgi));
        int hr = CreateDirect3D11DeviceFromDXGIDevice(dxgi, out insp);
        Marshal.Release(dxgi);
        Marshal.ThrowExceptionForHR(hr);
        copy = Fn<CopyFn>(ctx, 46); copyAll = Fn<CopyAllFn>(ctx, 46); map = Fn<MapFn>(ctx, 14); unmap = Fn<UnmapFn>(ctx, 15);
        update = Fn<UpdateFn>(ctx, 48);
        Device = (WDX.Direct3D11.IDirect3DDevice)Marshal.GetObjectForIUnknown(insp);
        Marshal.Release(insp);
    }

    /// The device broke (a driver update, sleep, ...): the next bubble makes a new one.
    public static void Forget() {
        lock (Lock) {
            Device = null;
            if (ctx != IntPtr.Zero) Marshal.Release(ctx);
            if (dev != IntPtr.Zero) Marshal.Release(dev);
            ctx = dev = IntPtr.Zero;
        }
    }

    public static IntPtr Texture(int w, int h, uint levels, uint usage, uint bind, uint cpu, uint misc) {
        var d = new TEX2D { Width = (uint)w, Height = (uint)h, MipLevels = levels, ArraySize = 1, Format = 87, SampleCount = 1, Usage = usage, BindFlags = bind, CPUAccessFlags = cpu, MiscFlags = misc };
        IntPtr t;
        Marshal.ThrowExceptionForHR(Fn<CreateTextureFn>(dev, 5)(dev, ref d, IntPtr.Zero, out t));
        return t;
    }
    public static TEX2D Desc(IntPtr tex) { TEX2D d; Fn<DescFn>(tex, 10)(tex, out d); return d; }
    public static void Copy(IntPtr dst, int x, int y, IntPtr src, BOX box) { copy(ctx, dst, 0, (uint)x, (uint)y, 0, src, 0, ref box); }
    public static void CopyAll(IntPtr dst, IntPtr src, uint srcSub) { copyAll(ctx, dst, 0, 0, 0, 0, src, srcSub, IntPtr.Zero); }
    public static void Fill(IntPtr tex, byte[] px, int row) { update(ctx, tex, 0, IntPtr.Zero, px, (uint)row, 0); }
    public static void Map(IntPtr tex, out MAPPED m) { Marshal.ThrowExceptionForHR(map(ctx, tex, 0, 1, 0, out m)); }
    public static void Unmap(IntPtr tex) { unmap(ctx, tex, 0); }
    public static void Free(ref IntPtr p) { if (p != IntPtr.Zero) Marshal.Release(p); p = IntPtr.Zero; }
}

// One app window being captured: its latest frame, kept on the graphics card.
sealed class Layer {
    public readonly IntPtr Hwnd;
    public IntPtr Tex;
    public int W, H;
    public volatile bool Fresh;   // a new frame since it was last read
    public byte[] Px;             // Fenn's windows only: the part behind the bubble, with how see-through it is
    public bool Open;
    public readonly System.Diagnostics.Stopwatch Age = System.Diagnostics.Stopwatch.StartNew();
    readonly WGC.GraphicsCaptureItem item;
    readonly WGC.Direct3D11CaptureFramePool pool;
    readonly WGC.GraphicsCaptureSession session;
    readonly Action changed;
    Windows.Graphics.SizeInt32 size;
    bool closed;

    public Layer(IntPtr hwnd, Action onChanged) {
        Hwnd = hwnd; changed = onChanged;
        var interop = (IGraphicsCaptureItemInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(WGC.GraphicsCaptureItem));
        Guid id = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        IntPtr p = interop.CreateForWindow(hwnd, ref id);
        item = (WGC.GraphicsCaptureItem)Marshal.GetObjectForIUnknown(p);
        Marshal.Release(p);
        size = item.Size;
        pool = WGC.Direct3D11CaptureFramePool.CreateFreeThreaded(Gpu.Device, WDX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        session = pool.CreateCaptureSession(item);
        session.IsBorderRequired = false;  // no yellow frame around the app (Windows 11)
        try { session.IsCursorCaptureEnabled = false; } catch { }
        pool.FrameArrived += OnFrame;
        session.StartCapture();
    }

    void OnFrame(WGC.Direct3D11CaptureFramePool p, object o) {
        try {
            lock (Gpu.Lock) {
                if (closed) return;
                using (var frame = p.TryGetNextFrame()) {
                    if (frame == null) return;
                    var cs = frame.ContentSize;
                    object surface = frame.Surface;
                    var access = (IDirect3DDxgiInterfaceAccess)surface;
                    Guid id = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                    IntPtr tex = access.GetInterface(ref id);
                    try {
                        var d = Gpu.Desc(tex);
                        if (Tex == IntPtr.Zero || d.Width != W || d.Height != H) {
                            Gpu.Free(ref Tex);
                            W = (int)d.Width; H = (int)d.Height;
                            Tex = Gpu.Texture(W, H, 1, 0, 0x8, 0, 0);
                        }
                        Gpu.CopyAll(Tex, tex, 0);
                    } finally {
                        Marshal.Release(tex);
                        Marshal.ReleaseComObject(surface);  // or it holds on to the picture until .NET cleans up
                    }
                    if (cs.Width != size.Width || cs.Height != size.Height) {
                        size = cs;
                        pool.Recreate(Gpu.Device, WDX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                    }
                }
            }
            Fresh = true;
            changed();
        } catch { }  // the window closed meanwhile
    }

    public void Dispose() {
        lock (Gpu.Lock) { closed = true; Gpu.Free(ref Tex); Px = null; }
        try { pool.FrameArrived -= OnFrame; } catch { }  // or .NET keeps this object for good
        try { session.Dispose(); } catch { }
        try { pool.Dispose(); } catch { }
    }
}

public static class LiveGlass {
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);

    const int MaxLayers = 3, FrameMs = 11, LookMs = 200;

    static Session current;

    /// Starts sending pictures of what is behind the rectangle (screen pixels), first
    /// `photo` (BGRA, taken before the bubble showed) and then the live windows over it.
    /// `picture` gets BGRA pixels with `pad` repeated edge pixels around, on a worker thread.
    public static void Start(int x, int y, int w, int h, int pad, byte[] photo, int fennPid, Action<byte[], int, int> picture, Action<string> failed) {
        Stop();
        var s = new Session { X = x, Y = y, W = w, H = h, Pad = pad, Photo = photo, FennPid = (uint)fennPid, Picture = picture, Failed = failed };
        current = s;
        var t = new Thread(s.Run) { IsBackground = true, Name = "live glass" };
        t.Start();
    }

    /// How many rows from the top are needed: the rest is left as it is.
    public static void Rows(int rows) {
        var s = current;
        if (s == null || s.Need == rows) return;
        s.Need = rows;
        s.Changed();
    }

    public static void Stop() {
        var s = current;
        current = null;
        if (s != null) { s.Stopped = true; s.Wake.Set(); }
    }

    sealed class Session {
        public int X, Y, W, H, Pad;
        public byte[] Photo;
        public uint FennPid;
        public Action<byte[], int, int> Picture;
        public Action<string> Failed;
        public volatile bool Stopped;
        public readonly AutoResetEvent Wake = new AutoResetEvent(false);
        volatile bool dirty;
        public volatile int Need = int.MaxValue;
        public void Changed() { dirty = true; Wake.Set(); }
        bool broken;
        long looked;
        bool late;                                     // a picture is waiting for a window's first frame
        readonly uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        List<Layer> layers = new List<Layer>();        // the top one first
        readonly List<Layer> fenn = new List<Layer>(); // Fenn's own windows, over all of them
        double open;                                   // how much of Fenn's panel shows, 0 to 1
        long openAt;
        readonly Dictionary<IntPtr, long> refused = new Dictionary<IntPtr, long>();  // left out until this time
        readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        IntPtr basis, read, readFenn;
        // A megabyte each: used in turn, so the bubble is long done with one when it comes around.
        static readonly byte[][] ring = new byte[4][];
        int turn;

        public void Run() {
            try {
                lock (Gpu.Lock) {
                    Gpu.Init();
                    basis = Gpu.Texture(W, H, 1, 0, 0x8, 0, 0);
                    for (int i = 3; i < Photo.Length; i += 4) Photo[i] = 255;
                    Gpu.Fill(basis, Photo, W * 4);
                    read = Gpu.Texture(W, H, 1, 3, 0, 0x20000, 0);
                }
                Photo = null;
                var clock = Clock;
                long drawn = -FrameMs;
                looked = -LookMs;
                string where = "";
                while (!Stopped) {
                    if (clock.ElapsedMilliseconds - looked >= LookMs) { Look(); looked = clock.ElapsedMilliseconds; }
                    string now = Places();
                    if (now != where) { where = now; dirty = true; }  // a window moved
                    // In step with the app's frames, every second or third one on fast screens.
                    if ((dirty || late) && clock.ElapsedMilliseconds - drawn >= FrameMs) {
                        dirty = late = false;
                        drawn = clock.ElapsedMilliseconds;
                        Compose();
                    }
                    Wake.WaitOne(dirty ? 5 : 30);
                }
            } catch (Exception e) {
                broken = true;
                if (!Stopped) Failed(e.GetType().Name + " " + e.Message);
            } finally {
                foreach (var l in layers) l.Dispose();
                foreach (var l in fenn) l.Dispose();
                fenn.Clear();
                lock (Gpu.Lock) { Gpu.Free(ref basis); Gpu.Free(ref read); Gpu.Free(ref readFenn); }
                if (broken) Gpu.Forget();
                // Little is allocated, so .NET would let the captures of many bubbles pile up.
                layers.Clear();
                Photo = null;
                Thread.Sleep(400);
                if (current == null) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
            }
        }

        static bool Bounds(IntPtr h, out RECT r) { return DwmGetWindowAttribute(h, 9, out r, 16) == 0; }  // the frame you see, which is what is captured

        string Places() {
            var s = new StringBuilder();
            foreach (var l in layers) { RECT r; if (Bounds(l.Hwnd, out r)) s.Append(l.Hwnd).Append(' ').Append(r.L).Append(' ').Append(r.T).Append(';'); }
            return s.ToString();
        }

        /// Which app windows are behind the bubble, from the top one down to the first that covers it all.
        void Look() {
            var want = new List<IntPtr>();
            EnumWindows((h, l) => {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                RECT r;
                uint pid, a;
                GetWindowThreadProcessId(h, out pid);
                if (pid == FennPid) { LookFenn(h); return true; }
                if (!Bounds(h, out r) || r.L >= X + W || r.R <= X || r.T >= Y + H || r.B <= Y) return true;
                int v, ex = GetWindowLong(h, -20);
                if (DwmGetWindowAttribute(h, 14, out v, 4) == 0 && v != 0) return true;  // cloaked: another desktop, a sleeping Store app
                // Click-through or see-through overlays. NVIDIA's covers the whole screen all the time.
                if ((ex & 0x20) != 0 || ((ex & 0x00080000) != 0 && (ex & 0x08000088) != 0)) return true;
                if (pid == me) return true;
                if (GetWindowDisplayAffinity(h, out a) && a != 0) return true;            // asks not to be captured
                var c = new StringBuilder(64);
                GetClassName(h, c, 64);
                string cls = c.ToString();
                long until;
                bool no = refused.TryGetValue(h, out until) && Clock.ElapsedMilliseconds < until;
                if (cls == "Progman" || cls == "WorkerW") {  // the desktop; the photo has it too, if it can't be captured
                    if (!no) want.Add(h);
                    return false;
                }
                if (no) return true;
                want.Add(h);
                return want.Count < MaxLayers && !(r.L <= X && r.T <= Y && r.R >= X + W && r.B >= Y + H);
            }, IntPtr.Zero);

            bool same = want.Count == layers.Count;
            for (int i = 0; same && i < want.Count; i++) same = layers[i].Hwnd == want[i];
            if (same) return;
            var next = new List<Layer>();
            foreach (var h in want) {
                var have = layers.Find(l => l.Hwnd == h);
                if (have == null) {
                    try { have = new Layer(h, () => { dirty = true; Wake.Set(); }); }
                    catch { refused[h] = long.MaxValue; continue; }
                }
                next.Add(have);
            }
            foreach (var l in layers) if (!next.Contains(l)) l.Dispose();
            layers = next;
            dirty = true;
        }

        // Fenn's panel and its background are two see-through windows over the apps.
        void LookFenn(IntPtr h) {
            RECT r;
            if (fenn.Count >= 3 || fenn.Exists(l => l.Hwnd == h) || refused.ContainsKey(h)) return;
            if (!Bounds(h, out r) || r.L > X || r.T > Y || r.R < X + W || r.B <= Y) return;  // its small helper windows
            try { fenn.Add(new Layer(h, () => { dirty = true; Wake.Set(); })); } catch { refused[h] = long.MaxValue; }
        }

        /// Blends Fenn's panel over the picture while it is open. Its small pill always sits
        /// right under the bubble: that one is left out.
        void AddFenn(byte[] px, int pw, int rows) {
            bool any = false;
            foreach (var l in fenn) {
                if (l.Fresh) {
                    l.Fresh = false;
                    lock (Gpu.Lock) {
                        RECT r;
                        if (l.Tex == IntPtr.Zero || !Bounds(l.Hwnd, out r)) continue;
                        if (readFenn == IntPtr.Zero) readFenn = Gpu.Texture(W, H, 1, 3, 0, 0x20000, 0);
                        if (l.Px == null) l.Px = new byte[W * H * 4]; else Array.Clear(l.Px, 0, l.Px.Length);
                        int h = Math.Min(H, Math.Min(r.T + l.H, r.B) - Y), w = Math.Min(W, r.L + l.W - X);
                        if (h <= 0 || w <= 0) continue;
                        Gpu.Copy(readFenn, 0, 0, l.Tex, new BOX { L = (uint)(X - r.L), T = (uint)(Y - r.T), R = (uint)(X - r.L + w), B = (uint)(Y - r.T + h), Back = 1 });
                        MAPPED m;
                        Gpu.Map(readFenn, out m);
                        for (int y = 0; y < h; y++) Marshal.Copy(new IntPtr(m.Data.ToInt64() + y * m.RowPitch), l.Px, y * W * 4, w * 4);
                        Gpu.Unmap(readFenn);
                    }
                    // Wider than half of what is behind the bubble: not the pill.
                    l.Open = false;
                    for (int y = 4; y < H && !l.Open; y += 6) {
                        int wide = 0;
                        for (int x = 0; x < W; x += 6) if (l.Px[(y * W + x) * 4 + 3] > 60) wide += 6;
                        l.Open = wide > W / 2;
                    }
                }
                any |= l.Open;
            }
            // Comes and goes softly.
            long now = Clock.ElapsedMilliseconds;
            double step = Math.Min(50, now - openAt) / 140.0;
            openAt = now;
            open = any ? Math.Min(1, open + step) : Math.Max(0, open - step);
            if (open > 0 && open < 1) late = true;
            if (open <= 0) return;
            int f = (int)(open * 256);
            for (int n = fenn.Count - 1; n >= 0; n--) {   // the lowest one first
                var src = fenn[n].Px;
                if (src == null) continue;
                for (int y = 0; y < rows; y++) {
                    int s = y * W * 4, d = ((y + Pad) * pw + Pad) * 4;
                    for (int x = 0; x < W; x++, s += 4, d += 4) {
                        int a = src[s + 3];
                        if (a == 0) continue;
                        int k = 255 - ((a * f) >> 8);
                        px[d] = (byte)Math.Min(255, ((src[s] * f) >> 8) + px[d] * k / 255);
                        px[d + 1] = (byte)Math.Min(255, ((src[s + 1] * f) >> 8) + px[d + 1] * k / 255);
                        px[d + 2] = (byte)Math.Min(255, ((src[s + 2] * f) >> 8) + px[d + 2] * k / 255);
                    }
                }
            }
        }

        void Compose() {
            int w = W, h = Math.Max(1, Math.Min(H, Need)), pw = w + Pad * 2, ph = H + Pad * 2;
            turn = (turn + 1) % ring.Length;
            var px = ring[turn];
            if (px == null || px.Length != pw * ph * 4) px = ring[turn] = new byte[pw * ph * 4];
            lock (Gpu.Lock) {
                // A window's first frame is on the way: no half pictures. One that never sends any is left out.
                foreach (var l in layers) if (l.Tex == IntPtr.Zero && l.Age.ElapsedMilliseconds < 250) { late = true; return; }
                Gpu.Copy(read, 0, 0, basis, new BOX { R = (uint)W, B = (uint)h, Back = 1 });
                for (int i = layers.Count - 1; i >= 0; i--) {
                    var l = layers[i];
                    RECT r;
                    if (l.Tex == IntPtr.Zero || !Bounds(l.Hwnd, out r)) continue;
                    int x0 = Math.Max(X, r.L), y0 = Math.Max(Y, r.T), x1 = Math.Min(X + W, r.L + l.W), y1 = Math.Min(Y + h, r.T + l.H);
                    x1 = Math.Min(x1, r.R); y1 = Math.Min(y1, r.B);
                    if (x1 <= x0 || y1 <= y0) continue;
                    Gpu.Copy(read, x0 - X, y0 - Y, l.Tex, new BOX { L = (uint)(x0 - r.L), T = (uint)(y0 - r.T), R = (uint)(x1 - r.L), B = (uint)(y1 - r.T), Back = 1 });
                }
                MAPPED m;
                Gpu.Map(read, out m);
                for (int y = 0; y < h; y++)
                    Marshal.Copy(new IntPtr(m.Data.ToInt64() + y * m.RowPitch), px, ((y + Pad) * pw + Pad) * 4, w * 4);
                Gpu.Unmap(read);
            }
            if (Empty(px, pw, h)) { late = true; return; }
            AddFenn(px, pw, h);
            Extend(px, w, h, Pad);
            if (!Stopped) Picture(px, pw, h + (h == H ? Pad * 2 : Pad));
        }

        /// Whether a window turned out to be see-through (nothing drawn in it at all): it would be
        /// a black hole in the glass. It is left out for a while; what is under it shows instead.
        bool Empty(byte[] px, int pw, int rows) {
            for (int i = 0; i < layers.Count; i++) {
                RECT r;
                if (layers[i].Tex == IntPtr.Zero || !Bounds(layers[i].Hwnd, out r)) continue;
                // Some see-through windows are handed over as solid black.
                bool layered = (GetWindowLong(layers[i].Hwnd, -20) & 0x00080000) != 0;
                int seen = 0;
                bool drawn = false;
                for (int y = 2; y < rows && !drawn; y += 9)
                    for (int x = 2; x < W; x += 13) {
                        if (!Inside(r, x, y)) continue;
                        bool covered = false;
                        for (int j = 0; j < i && !covered; j++) { RECT o; covered = Bounds(layers[j].Hwnd, out o) && Inside(o, x, y); }
                        if (covered) continue;
                        int k = ((y + Pad) * pw + x + Pad) * 4;
                        seen++;
                        if (px[k] != 0 || px[k + 1] != 0 || px[k + 2] != 0 || (px[k + 3] != 0 && !layered)) { drawn = true; break; }
                    }
                if (drawn || seen < 20) continue;
                refused[layers[i].Hwnd] = Clock.ElapsedMilliseconds + 3000;
                layers[i].Dispose();
                layers.RemoveAt(i);
                looked = -LookMs;  // see what else is there now
                return true;
            }
            return false;
        }

        bool Inside(RECT r, int x, int y) { return X + x >= r.L && X + x < r.R && Y + y >= r.T && Y + y < r.B; }

        // Repeats the edge pixels into the border, so a blur never pulls in nothing.
        static void Extend(byte[] px, int w, int h, int pad) {
            int pw = w + pad * 2, row = pw * 4;
            for (int y = pad; y < pad + h; y++)
                for (int x = 0; x < pad; x++) {
                    Buffer.BlockCopy(px, (y * pw + pad) * 4, px, (y * pw + x) * 4, 4);
                    Buffer.BlockCopy(px, (y * pw + pad + w - 1) * 4, px, (y * pw + pad + w + x) * 4, 4);
                }
            for (int y = 0; y < pad; y++) {
                Buffer.BlockCopy(px, pad * row, px, y * row, row);
                Buffer.BlockCopy(px, (pad + h - 1) * row, px, (pad + h + y) * row, row);
            }
        }
    }
}
}
