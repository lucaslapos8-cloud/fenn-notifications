// The quick search: a bar that drops out of Fenn's island when its shortcut is pressed. It lists
// every chat main.py knows (chats.py), opens the chosen one, and can send a message right away.
// The glass is drawn by the graphics card in a window of its own, right below this one with the
// text. What is behind it is captured with Windows.Graphics.Capture while the bar is open, stays
// on the graphics card and is never saved.
//
// Compiled on this PC by quick.py with .NET Framework's own compiler (C# 5 only). One line per message:
// in:  look|glass|tinted|solid   place|left|center|right|primary|secondary|cursor|margin   hotkey|mods|key
//      chips|b64   rows|id|b64   img|b64 key|b64 path   sent|ok   sent|no|b64 why   can|0/1   toggle   close   quit
//      tgread   tgopen|b64 name
// out: tg|rows|b64   tg|opened|hwnd   tg|none   ready   hotkey|ok/taken   open   closed   q|id|people 0/1|b64 app|b64 text   go|b64 key|other 0/1   send|b64 key|b64 text   error|text
// Fields inside of a list: 0x1F between fields, 0x1E between entries.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using IAcc = Accessibility.IAccessible;
using WGC = Windows.Graphics.Capture;
using WDX = Windows.Graphics.DirectX;

namespace FennQuick {

[ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IGraphicsCaptureItemInterop {
    IntPtr CreateForWindow(IntPtr window, [In] ref Guid iid);
    IntPtr CreateForMonitor(IntPtr monitor, [In] ref Guid iid);
}
[ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDirect3DDxgiInterfaceAccess { IntPtr GetInterface([In] ref Guid iid); }

[StructLayout(LayoutKind.Sequential)] struct TEX2D { public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags; }
[StructLayout(LayoutKind.Sequential)] struct MAPPED { public IntPtr Data; public uint RowPitch, DepthPitch; }
[StructLayout(LayoutKind.Sequential)] struct BOX { public uint L, T, Front, R, B, Back; }
[StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
[StructLayout(LayoutKind.Sequential)] struct VIEWPORT { public float X, Y, W, H, MinZ, MaxZ; }
[StructLayout(LayoutKind.Sequential)] struct BUFFERD { public uint Bytes, Usage, Bind, Cpu, Misc, Stride; }
[StructLayout(LayoutKind.Sequential)] struct SAMPLER { public uint Filter, U, V, W; public float Bias; public uint Aniso, Compare; public float B0, B1, B2, B3, Min, Max; }
[StructLayout(LayoutKind.Sequential)] struct RASTER { public uint Fill, Cull, Ccw; public int Bias; public float Clamp, Slope; public uint DepthClip, Scissor, Multi, Lines; }
[StructLayout(LayoutKind.Sequential)] struct SWAPD { public uint Width, Height, Format, Stereo, Count, Quality, Usage, Buffers, Scaling, Effect, Alpha, Flags; }

// The Direct3D 11, DXGI and DirectComposition calls needed, through their vtables.
static class Gpu {
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint nLevels, uint sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr inspectable);
    [DllImport("dcomp.dll")] static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr device);
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)] static extern int D3DCompile(byte[] src, IntPtr len, string name, IntPtr defines, IntPtr include, string entry, string target, uint f1, uint f2, out IntPtr code, out IntPtr errors);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int F0(IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr FP(IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FO(IntPtr s, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int F1(IntPtr s, IntPtr a);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FI(IntPtr s, int a);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FGet(IntPtr s, ref Guid id, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FTex(IntPtr s, ref TEX2D d, IntPtr init, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FBuf(IntPtr s, ref BUFFERD d, IntPtr init, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FView(IntPtr s, IntPtr res, IntPtr desc, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FShader(IntPtr s, IntPtr code, IntPtr len, IntPtr link, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FSmp(IntPtr s, ref SAMPLER d, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FRas(IntPtr s, ref RASTER d, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FCopy(IntPtr s, IntPtr dst, uint ds, uint x, uint y, uint z, IntPtr src, uint ss, ref BOX b);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FCopyRes(IntPtr s, IntPtr dst, IntPtr src);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FMap(IntPtr s, IntPtr res, uint sub, uint type, uint flags, out MAPPED m);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FUnmap(IntPtr s, IntPtr res, uint sub);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FUpdate(IntPtr s, IntPtr res, uint sub, IntPtr box, float[] data, uint row, uint depth);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FDesc(IntPtr s, out TEX2D d);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FSetN(IntPtr s, uint start, uint n, IntPtr[] v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FSetSh(IntPtr s, IntPtr sh, IntPtr cls, uint n);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FTargets(IntPtr s, uint n, IntPtr[] v, IntPtr depth);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FV1(IntPtr s, IntPtr a);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FU1(IntPtr s, uint a);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FDraw(IntPtr s, uint n, uint start);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FPorts(IntPtr s, uint n, ref VIEWPORT v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FRects(IntPtr s, uint n, ref RECT r);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FClear(IntPtr s, IntPtr view, float[] c);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FSwap(IntPtr s, IntPtr dev, ref SWAPD d, IntPtr output, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FBack(IntPtr s, uint i, ref Guid id, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FPresent(IntPtr s, uint sync, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FTargetFor(IntPtr s, IntPtr hwnd, int top, out IntPtr o);

    static T Fn<T>(IntPtr o, int i) where T : class { return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), i * IntPtr.Size), typeof(T)) as T; }
    static void Ok(int hr) { Marshal.ThrowExceptionForHR(hr); }
    static readonly Guid TexId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    static IntPtr dev, ctx, dcomp, factory;
    static FCopy copy; static FCopyRes copyRes; static FMap map; static FUnmap unmap; static FUpdate update; static FDraw draw;
    static FSetN srv; static FSetSh ps; static FTargets targets; static FPorts ports; static FRects rects; static FClear clear;
    static IntPtr vsMain, cb, smp, ras;
    static readonly Dictionary<string, IntPtr> shaders = new Dictionary<string, IntPtr>();
    public static WDX.Direct3D11.IDirect3DDevice Device;
    public static readonly object Lock = new object();   // the device context takes one caller at a time

    static IntPtr Query(IntPtr o, string iid) { Guid id = new Guid(iid); IntPtr r; Ok(Marshal.QueryInterface(o, ref id, out r)); return r; }

    static IntPtr Compile(byte[] src, string entry, string target) {
        IntPtr code, err;
        int hr = D3DCompile(src, new IntPtr(src.Length), "quick", IntPtr.Zero, IntPtr.Zero, entry, target, 0, 0, out code, out err);
        if (hr < 0) throw new Exception(entry + ": " + (err != IntPtr.Zero ? Marshal.PtrToStringAnsi(Fn<FP>(err, 3)(err)) : hr.ToString("x")));
        if (err != IntPtr.Zero) Marshal.Release(err);
        return code;
    }

    public static void Init(byte[] shader) {
        int lvl;
        Ok(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out dev, out lvl, out ctx));
        // The captures use this device from their own threads too.
        IntPtr multi = Query(dev, "9B7E4E00-342C-4106-A19F-4F2704F689F0");
        Fn<FI>(multi, 5)(multi, 1);
        Marshal.Release(multi);
        IntPtr dxgi = Query(dev, "54ec77fa-1377-44e6-8c32-88fd5f44c84c"), insp, adapter;
        Ok(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out insp));
        Device = (WDX.Direct3D11.IDirect3DDevice)Marshal.GetObjectForIUnknown(insp);
        Marshal.Release(insp);
        Ok(Fn<FO>(dxgi, 7)(dxgi, out adapter));
        Guid fid = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
        Ok(Fn<FGet>(adapter, 6)(adapter, ref fid, out factory));
        Marshal.Release(adapter);
        Guid did = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
        Ok(DCompositionCreateDevice(dxgi, ref did, out dcomp));
        Marshal.Release(dxgi);

        copy = Fn<FCopy>(ctx, 46); copyRes = Fn<FCopyRes>(ctx, 47); map = Fn<FMap>(ctx, 14); unmap = Fn<FUnmap>(ctx, 15); update = Fn<FUpdate>(ctx, 48);
        draw = Fn<FDraw>(ctx, 13); srv = Fn<FSetN>(ctx, 8); ps = Fn<FSetSh>(ctx, 9); targets = Fn<FTargets>(ctx, 33);
        ports = Fn<FPorts>(ctx, 44); rects = Fn<FRects>(ctx, 45); clear = Fn<FClear>(ctx, 50);

        foreach (var name in new[] { "vs", "soft", "glass" }) {
            IntPtr code = Compile(shader, name, name == "vs" ? "vs_4_0" : "ps_4_0"), sh;
            Ok(Fn<FShader>(dev, name == "vs" ? 12 : 15)(dev, Fn<FP>(code, 3)(code), Fn<FP>(code, 4)(code), IntPtr.Zero, out sh));
            Marshal.Release(code);
            if (name == "vs") vsMain = sh; else shaders[name] = sh;
        }
        var bd = new BUFFERD { Bytes = 9 * 16, Bind = 4 };
        Ok(Fn<FBuf>(dev, 3)(dev, ref bd, IntPtr.Zero, out cb));
        var sd = new SAMPLER { Filter = 0x15, U = 3, V = 3, W = 3, Aniso = 1, Compare = 8, Max = float.MaxValue };
        Ok(Fn<FSmp>(dev, 23)(dev, ref sd, out smp));
        var rd = new RASTER { Fill = 3, Cull = 1, DepthClip = 1, Scissor = 1 };
        Ok(Fn<FRas>(dev, 22)(dev, ref rd, out ras));
        Fn<FU1>(ctx, 24)(ctx, 4);                       // triangles
        Fn<FSetSh>(ctx, 11)(ctx, vsMain, IntPtr.Zero, 0);
        Fn<FSetN>(ctx, 16)(ctx, 0, 1, new[] { cb });
        Fn<FSetN>(ctx, 10)(ctx, 0, 1, new[] { smp });
        Fn<FV1>(ctx, 43)(ctx, ras);
    }

    public static IntPtr Texture(int w, int h, uint usage, uint bind, uint cpu, uint format = 87) {
        var d = new TEX2D { Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = format, SampleCount = 1, Usage = usage, BindFlags = bind, CPUAccessFlags = cpu };
        IntPtr t; Ok(Fn<FTex>(dev, 5)(dev, ref d, IntPtr.Zero, out t)); return t;
    }
    public static IntPtr Read(IntPtr tex) { IntPtr v; Ok(Fn<FView>(dev, 7)(dev, tex, IntPtr.Zero, out v)); return v; }
    public static IntPtr Write(IntPtr tex) { IntPtr v; Ok(Fn<FView>(dev, 9)(dev, tex, IntPtr.Zero, out v)); return v; }
    public static TEX2D Desc(IntPtr tex) { TEX2D d; Fn<FDesc>(tex, 10)(tex, out d); return d; }
    public static void Copy(IntPtr dst, int x, int y, IntPtr src, int l, int t, int r, int b) {
        var box = new BOX { L = (uint)l, T = (uint)t, R = (uint)r, B = (uint)b, Back = 1 };
        copy(ctx, dst, 0, (uint)x, (uint)y, 0, src, 0, ref box);
    }
    public static void CopyAll(IntPtr dst, IntPtr src) { copyRes(ctx, dst, src); }
    public static MAPPED Map(IntPtr tex) { MAPPED m; Ok(map(ctx, tex, 0, 1, 0, out m)); return m; }
    public static void Unmap(IntPtr tex) { unmap(ctx, tex, 0); }
    public static void Free(ref IntPtr p) { if (p != IntPtr.Zero) Marshal.Release(p); p = IntPtr.Zero; }

    static readonly IntPtr[] none = new IntPtr[3];
    /// Draws one pass into `to` (w x h), only the pixels in `where`.
    public static void Pass(string shader, int slot, IntPtr to, int w, int h, RECT where, float[] values, params IntPtr[] from) {
        update(ctx, cb, 0, IntPtr.Zero, values, 0, 0);
        srv(ctx, 0, 3, none);
        targets(ctx, 1, new[] { to }, IntPtr.Zero);
        srv(ctx, (uint)slot, (uint)from.Length, from);
        var v = new VIEWPORT { W = w, H = h, MaxZ = 1 };
        ports(ctx, 1, ref v);
        rects(ctx, 1, ref where);
        ps(ctx, shaders[shader], IntPtr.Zero, 0);
        draw(ctx, 3, 0);
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FFill(IntPtr s, IntPtr res, uint sub, IntPtr box, IntPtr data, uint row, uint depth);
    public static void Fill(IntPtr tex, IntPtr px, int row) { Fn<FFill>(ctx, 48)(ctx, tex, 0, IntPtr.Zero, px, (uint)row, 0); }
    public static void Unshow() { if (target == IntPtr.Zero) return; Ok(Fn<F1>(visual, 15)(visual, IntPtr.Zero)); Ok(Fn<F0>(dcomp, 3)(dcomp)); }
    public static void Clear(IntPtr view) { clear(ctx, view, new float[4]); }

    public static IntPtr Swap(int w, int h) {
        var d = new SWAPD { Width = (uint)w, Height = (uint)h, Format = 87, Count = 1, Usage = 0x20, Buffers = 2, Effect = 3, Alpha = 1 };
        IntPtr s; Ok(Fn<FSwap>(factory, 24)(factory, dev, ref d, IntPtr.Zero, out s)); return s;
    }
    public static IntPtr Back(IntPtr swap) {
        Guid id = TexId; IntPtr t; Ok(Fn<FBack>(swap, 9)(swap, 0, ref id, out t));
        try { return Write(t); } finally { Marshal.Release(t); }
    }
    public static void Present(IntPtr swap) { Ok(Fn<FPresent>(swap, 8)(swap, 0, 0)); }

    static IntPtr target, visual;
    public static void Show(IntPtr hwnd, IntPtr swap) {
        if (target == IntPtr.Zero) {
            Ok(Fn<FTargetFor>(dcomp, 6)(dcomp, hwnd, 1, out target));
            Ok(Fn<FO>(dcomp, 7)(dcomp, out visual));
            Ok(Fn<F1>(target, 3)(target, visual));
        }
        Ok(Fn<F1>(visual, 15)(visual, swap));
        Ok(Fn<F0>(dcomp, 3)(dcomp));
    }
}

// One window being captured: its latest frame, kept on the graphics card.
sealed class Layer {
    public readonly IntPtr Hwnd;
    public IntPtr Tex;
    public int W, H;
    public long Count;
    public bool Checked;
    public readonly Stopwatch Age = Stopwatch.StartNew();
    readonly WGC.GraphicsCaptureItem item;
    readonly WGC.Direct3D11CaptureFramePool pool;
    readonly WGC.GraphicsCaptureSession session;
    readonly Action changed;
    Windows.Graphics.SizeInt32 size;
    bool closed;

    public Layer(IntPtr hwnd, Action onChanged) {
        Hwnd = hwnd; changed = onChanged;
        var interop = (IGraphicsCaptureItemInterop)System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeMarshal.GetActivationFactory(typeof(WGC.GraphicsCaptureItem));
        Guid id = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        IntPtr p = interop.CreateForWindow(hwnd, ref id);
        item = (WGC.GraphicsCaptureItem)Marshal.GetObjectForIUnknown(p);
        Marshal.Release(p);
        size = item.Size;
        pool = WGC.Direct3D11CaptureFramePool.CreateFreeThreaded(Gpu.Device, WDX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        session = pool.CreateCaptureSession(item);
        session.IsBorderRequired = false;   // no yellow frame around the app (Windows 11)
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
                    Guid id = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                    IntPtr tex = ((IDirect3DDxgiInterfaceAccess)surface).GetInterface(ref id);
                    try {
                        var d = Gpu.Desc(tex);
                        if (Tex == IntPtr.Zero || d.Width != W || d.Height != H) {
                            Gpu.Free(ref Tex);
                            W = (int)d.Width; H = (int)d.Height;
                            Tex = Gpu.Texture(W, H, 0, 0x8, 0);
                        }
                        Gpu.CopyAll(Tex, tex);
                        Count++;
                    } finally {
                        Marshal.Release(tex);
                        Marshal.ReleaseComObject(surface);
                    }
                    if (cs.Width != size.Width || cs.Height != size.Height) {
                        size = cs;
                        pool.Recreate(Gpu.Device, WDX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                    }
                }
            }
            changed();
        } catch { }   // the window closed meanwhile
    }

    public void Dispose() {
        lock (Gpu.Lock) { closed = true; Gpu.Free(ref Tex); }
        try { pool.FrameArrived -= OnFrame; } catch { }
        try { session.Dispose(); } catch { }
        try { pool.Dispose(); } catch { }
    }
}

struct Sheet { public double L, T, R, B, Rad, Show, Ear; }   // pixels in the window, radius in points

// The window with the glass, and what is behind it.
static class Glass {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WNDCLASS { public uint style; public WndProc proc; public int ce, we; public IntPtr inst, icon, cursor, brush; public string menu, name; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public int x, y; public uint p; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClass(ref WNDCLASS c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string c, string t, uint style, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int c);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);

    static readonly Stopwatch clock = Stopwatch.StartNew();
    static readonly double slow = double.Parse(Environment.GetEnvironmentVariable("FENN_TEST_SLOW") ?? "1", CultureInfo.InvariantCulture);     // tests look at the motion slowly
    public static double Now { get { return clock.Elapsed.TotalMilliseconds / slow; } }
    static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static WndProc proc;
    static IntPtr win, above;
    public static IntPtr Window { get { return win; } }
    static volatile bool open, dirty, frosted;
    static volatile int turn;
    public static volatile bool Works, Ready;
    public static Action<string> Failed;
    public static Action First;
    static readonly List<double> beats = new List<double>();
    public static string[] Beats(double from) { lock (beats) { var r = beats.Select(b => (b - from).ToString("0")).ToArray(); beats.Clear(); return r; } }
    static RECT at;
    static double scale = 1;
    static byte[] photo;
    static readonly List<KeyValuePair<double, Sheet[]>> states = new List<KeyValuePair<double, Sheet[]>>();

    /// Starts the graphics part; false: there is only the plain look.
    public static bool Init(string dir) {
        try {
            // (Environment.OSVersion says Windows 8 to programs without a manifest.)
            object build = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0");
            int b; if (!int.TryParse(build as string, out b) || b < 22000) return false;
            Gpu.Init(File.ReadAllBytes(System.IO.Path.Combine(dir, "quick.hlsl")));
        } catch (Exception e) { if (Failed != null) Failed(e.Message.Replace('\n', ' ').Replace('\r', ' ')); return false; }
        var made = new ManualResetEvent(false);
        new Thread(() => {
            proc = (h, m, w, l) => m == 0x21 ? new IntPtr(3) : DefWindowProc(h, m, w, l);
            var c = new WNDCLASS { proc = proc, name = "FennQuickGlass" };
            RegisterClass(ref c);
            // Click-through and disabled: never active, whatever else closes.
            win = CreateWindowEx(0x00200000 | 0x00080000 | 0x20 | 0x80 | 0x8 | 0x08000000, "FennQuickGlass", "Fenn quick search glass", 0x88000000, 0, 0, 16, 16, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            SetLayeredWindowAttributes(win, 0, 255, 2);
            made.Set();
            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref msg);
        }) { IsBackground = true }.Start();
        made.WaitOne(3000);
        new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        return Works = win != IntPtr.Zero;
    }

    /// `px`: the screen there right now (BGRA), shown until the live windows are in.
    public static void Open(IntPtr content, RECT where, double dpi, bool frost, byte[] px) {
        lock (states) states.Clear();
        above = content; at = where; scale = dpi; frosted = frost; photo = px;
        Ready = false; turn++; open = true; dirty = true;
        wake.Set();
    }
    public static void Set(Sheet bar, Sheet list) {
        lock (states) states.Add(new KeyValuePair<double, Sheet[]>(Now, new[] { bar, list }));
        dirty = true; wake.Set();
    }
    static volatile bool trim;
    public static void Trim() { trim = true; wake.Set(); }
    public static void Close() { open = false; wake.Set(); }
    /// The text window moved in the order of the windows: the glass goes along at once.
    public static void Follow() { wake.Set(); }

    static List<Layer> layers = new List<Layer>();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, bool> refused = new System.Collections.Concurrent.ConcurrentDictionary<IntPtr, bool>();
    static bool Bounds(IntPtr h, out RECT r) { return DwmGetWindowAttribute(h, 9, out r, 16) == 0; }

    static List<Layer> Look(List<Layer> have0) {
        uint fenn = 0, me = (uint)Process.GetCurrentProcess().Id;
        IntPtr fw = FindWindow("FennBackdrop", null);
        if (fw != IntPtr.Zero) GetWindowThreadProcessId(fw, out fenn);
        var want = new List<IntPtr>();
        RECT a = at;
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            RECT r; uint pid, aff; int v, ex = GetWindowLong(h, -20);
            GetWindowThreadProcessId(h, out pid);
            if (pid == me || (pid == fenn && (ex & 8) != 0)) return true;
            if (!Bounds(h, out r) || r.L >= a.R || r.R <= a.L || r.T >= a.B || r.B <= a.T) return true;
            if (DwmGetWindowAttribute(h, 14, out v, 4) == 0 && v != 0) return true;
            if ((ex & 0x20) != 0 || ((ex & 0x00080000) != 0 && (ex & 0x08000088) != 0)) return true;
            if (GetWindowDisplayAffinity(h, out aff) && aff != 0) return true;
            var c = new StringBuilder(64); GetClassName(h, c, 64);
            bool desk = c.ToString() == "Progman" || c.ToString() == "WorkerW";
            if (!refused.ContainsKey(h)) want.Add(h);
            return !desk && want.Count < 5 && !(r.L <= a.L && r.T <= a.T && r.R >= a.R && r.B >= a.B);
        }, IntPtr.Zero);
        if (want.Count == have0.Count && want.Zip(have0, (x, y) => x == y.Hwnd).All(x => x)) return null;
        var next = new List<Layer>();
        foreach (var h in want) {
            var have = have0.Find(l => l.Hwnd == h);
            if (have == null) try { have = new Layer(h, () => { dirty = true; wake.Set(); }); } catch { refused[h] = true; continue; }
            next.Add(have);
        }
        return next;
    }

    // Starting a capture takes a moment. It happens on the side, so the motion never waits for it.
    sealed class Found { public int Turn; public List<Layer> Next; }
    static volatile Found found;
    static volatile bool looking;
    static void LookAside(int forTurn) {
        looking = true;
        var have0 = new List<Layer>(layers);
        ThreadPool.QueueUserWorkItem(x => {
            List<Layer> next = null;
            try { next = Look(have0); } catch { }
            found = new Found { Turn = forTurn, Next = next };
            looking = false; wake.Set();
        });
    }
    static void TakeFound(int turnNow) {
        var f = found;
        if (f == null) return;
        found = null;
        if (f.Next == null) return;
        if (f.Turn != turnNow || !open) { foreach (var l in f.Next) if (!layers.Contains(l)) l.Dispose(); return; }   // closed meanwhile
        foreach (var l in layers) if (!f.Next.Contains(l)) l.Dispose();
        layers = f.Next; dirty = true;
    }

    /// Nothing drawn in it at all: a see-through window, it would be a black hole.
    static bool Hollow(Layer l) {
        if (l.Checked || l.Tex == IntPtr.Zero || l.Age.ElapsedMilliseconds < 400) return false;
        l.Checked = true;
        bool layered = (GetWindowLong(l.Hwnd, -20) & 0x00080000) != 0;
        IntPtr t = Gpu.Texture(l.W, 1, 3, 0, 0x20000);
        try {
            for (int k = 1; k < 8; k++) {
                int y = l.H * k / 8;
                Gpu.Copy(t, 0, 0, l.Tex, 0, y, l.W, y + 1);
                var m = Gpu.Map(t);
                bool drawn = false;
                for (int x = 0; x < l.W && !drawn; x += 7) { int v = Marshal.ReadInt32(m.Data, x * 4); drawn = (v & 0xFFFFFF) != 0 || (!layered && v != 0); }
                Gpu.Unmap(t);
                if (drawn) return false;
            }
        } finally { Gpu.Free(ref t); }
        return true;
    }

    const int Q = 4;
    static IntPtr swap, basis, scene, sceneR, a1, a1R, a1W, a2, a2R, a2W, b1, b1R, b1W, b2, b2R, b2W;
    static int picW, picH;

    static void Free() {
        Gpu.Free(ref sceneR); Gpu.Free(ref a1R); Gpu.Free(ref a1W); Gpu.Free(ref a2R); Gpu.Free(ref a2W); Gpu.Free(ref b1R); Gpu.Free(ref b1W); Gpu.Free(ref b2R); Gpu.Free(ref b2W);
        Gpu.Free(ref basis); Gpu.Free(ref scene); Gpu.Free(ref a1); Gpu.Free(ref a2); Gpu.Free(ref b1); Gpu.Free(ref b2); Gpu.Free(ref swap);
        picW = picH = 0;
    }
    static void Size(int w, int h) {
        if (w == picW && h == picH) return;
        Free();
        picW = w; picH = h;
        basis = Gpu.Texture(w, h, 0, 0x8, 0);
        scene = Gpu.Texture(w, h, 0, 0x8, 0); sceneR = Gpu.Read(scene);
        a1 = Gpu.Texture(w, h, 0, 0x28, 0); a1R = Gpu.Read(a1); a1W = Gpu.Write(a1);
        a2 = Gpu.Texture(w, h, 0, 0x28, 0); a2R = Gpu.Read(a2); a2W = Gpu.Write(a2);
        int qw = (w + Q - 1) / Q, qh = (h + Q - 1) / Q;
        b1 = Gpu.Texture(qw, qh, 0, 0x28, 0); b1R = Gpu.Read(b1); b1W = Gpu.Write(b1);
        b2 = Gpu.Texture(qw, qh, 0, 0x28, 0); b2R = Gpu.Read(b2); b2W = Gpu.Write(b2);
        swap = Gpu.Swap(w, h);
        Gpu.Show(win, swap);
    }

    static void Draw(Sheet[] s) {
        float S = (float)scale;
        lock (Gpu.Lock) {
            for (int i = layers.Count - 1; i >= 0; i--) if (Hollow(layers[i])) { refused[layers[i].Hwnd] = true; layers[i].Dispose(); layers.RemoveAt(i); }
            Size(at.R - at.L, at.B - at.T);
            if (photo != null) {
                var pin = GCHandle.Alloc(photo, GCHandleType.Pinned);
                try { Gpu.Fill(basis, pin.AddrOfPinnedObject(), picW * 4); } finally { pin.Free(); }
                photo = null;
            }
            // Only where there is glass, and what its blur and rim reach.
            double pad = 60 * scale, l0 = 1e9, t0 = 1e9, r0 = -1, b0 = -1;
            foreach (var x in s) if (x.Show > 0) { l0 = Math.Min(l0, x.L); t0 = Math.Min(t0, x.T); r0 = Math.Max(r0, x.R); b0 = Math.Max(b0, x.B); }
            IntPtr to;
            if (r0 < 0) { to = Gpu.Back(swap); Gpu.Clear(to); Gpu.Free(ref to); Gpu.Present(swap); return; }
            var a = new RECT { L = Math.Max(0, (int)(l0 - pad)), T = Math.Max(0, (int)(t0 - pad)), R = Math.Min(picW, (int)(r0 + pad)), B = Math.Min(picH, (int)(b0 + pad)) };
            Gpu.Copy(scene, a.L, a.T, basis, a.L, a.T, a.R, a.B);
            for (int i = layers.Count - 1; i >= 0; i--) {
                var l = layers[i]; RECT r;
                if (l.Tex == IntPtr.Zero || !Bounds(l.Hwnd, out r)) continue;
                int x0 = Math.Max(at.L + a.L, r.L), y0 = Math.Max(at.T + a.T, r.T), x1 = Math.Min(at.L + a.R, Math.Min(r.R, r.L + l.W)), y1 = Math.Min(at.T + a.B, Math.Min(r.B, r.T + l.H));
                if (x1 > x0 && y1 > y0) Gpu.Copy(scene, x0 - at.L, y0 - at.T, l.Tex, x0 - r.L, y0 - r.T, x1 - r.L, y1 - r.T);
            }
            var v = new float[36];
            float step = 1.6f * S / 3;
            v[32] = step / picW; v[33] = 0; Gpu.Pass("soft", 0, a1W, picW, picH, a, v, sceneR);
            v[32] = 0; v[33] = step / picH; Gpu.Pass("soft", 0, a2W, picW, picH, a, v, a1R);
            int qw = (picW + Q - 1) / Q, qh = (picH + Q - 1) / Q;
            var qa = new RECT { L = a.L / Q, T = a.T / Q, R = Math.Min(qw, a.R / Q + 1), B = Math.Min(qh, a.B / Q + 1) };
            step = 13f * S / 3;
            v[32] = step / picW; v[33] = 0; Gpu.Pass("soft", 0, b1W, qw, qh, qa, v, a2R);
            v[32] = 0; v[33] = step / picH; Gpu.Pass("soft", 0, b2W, qw, qh, qa, v, b1R);
            bool f = frosted;
            float[] g = {
                (float)s[0].L, (float)s[0].T, (float)s[0].R, (float)s[0].B, (float)s[1].L, (float)s[1].T, (float)s[1].R, (float)s[1].B,
                (float)s[0].Rad, (float)s[0].Show, 1, f ? 0.30f : 0.14f, (float)s[1].Rad, (float)s[1].Show, 0, f ? 0.50f : 0.40f,
                picW, picH, S, 0.6f,
                1.5f, 0.05f, f ? 0.7f : 0.9f, 1.3f,
                17, 3.2f, 12, 0.8f,
                f ? 0.32f : 0.40f, f ? 1 : 0.25f, f ? 1 : 0.62f, 0.34f,
                (float)s[0].Ear, 0, 0, 0 };
            to = Gpu.Back(swap);
            try {
                Gpu.Clear(to);
                Gpu.Pass("glass", 0, to, picW, picH, new RECT { L = Math.Max(0, (int)(l0 - 50 * S)), T = Math.Max(0, (int)(t0 - 50 * S)), R = Math.Min(picW, (int)(r0 + 50 * S)), B = Math.Min(picH, (int)(b0 + 60 * S)) }, g, a2R, b2R);
            } finally { Gpu.Free(ref to); }
            Gpu.Present(swap);
        }
    }

    static void Loop() {
        double looked = 0, drawn = 0, closed = 0;
        int seen = 0, fails = 0;
        bool shown = false;
        string where = "";
        Sheet[] s = null;
        while (true) {
            try {
                if (!open) {
                    TakeFound(-1);
                    if (shown) {
                        ShowWindowAsync(win, 0); shown = false; closed = Now;
                        foreach (var l in layers) l.Dispose();
                        layers.Clear(); s = null;
                    }
                    if (trim) { trim = false; lock (Gpu.Lock) { Gpu.Unshow(); Free(); } }
                    wake.WaitOne(5000);
                    continue;
                }
                if (seen != turn) { seen = turn; looked = Now + 260; s = null; refused.Clear(); }   // the photo first; the live windows once the bar has landed
                double now = Now;
                // The text's window shows its new size a moment after it was set: the glass waits for it.
                bool waiting = false;
                lock (states) {
                    int n = 0;
                    while (n < states.Count && (now - states[n].Key >= 10 || s == null)) { s = states[n].Value; n++; dirty = true; }
                    states.RemoveRange(0, n);
                    waiting = states.Count > 0;
                }
                if (s == null) { wake.WaitOne(20); continue; }
                TakeFound(seen);
                if (now - looked > 200 && !looking) { LookAside(seen); looked = now; }
                var p = new StringBuilder();
                foreach (var l in layers) { RECT r; if (Bounds(l.Hwnd, out r)) p.Append(r.L).Append(' ').Append(r.T).Append(';'); }
                if (p.ToString() != where) { where = p.ToString(); dirty = true; }
                if (dirty) {
                    if (now - drawn < 4) { Thread.Sleep(1); continue; }
                    dirty = false; drawn = now;
                    Draw(s);
                    lock (beats) if (beats.Count < 400) beats.Add(Now);
                    if (!shown) {
                        shown = true; Ready = true;
                        if (First != null) { First(); First = null; }
                        SetWindowPos(win, above, at.L, at.T, at.R - at.L, at.B - at.T, 0x0010 | 0x4000 | 0x0040);
                    }
                }
                if (shown && (GetWindow(above, 2) != win || IsIconic(win))) {
                    if (IsIconic(win)) ShowWindowAsync(win, 4);
                    SetWindowPos(win, above, at.L, at.T, at.R - at.L, at.B - at.T, 0x0010 | 0x4000);
                }
                fails = 0;
                wake.WaitOne(waiting ? 3 : 30);
            } catch (Exception e) {
                if (Failed != null) Failed(e.GetType().Name + " " + e.Message.Replace('\n', ' ').Replace('\r', ' '));
                if (++fails > 3) Environment.Exit(3);
                Thread.Sleep(200);
            }
        }
    }
}

// A value that moves like something with weight: response in seconds, damping 1: no bounce.
sealed class Spring {
    public double X, V, To, W, Z;
    public Spring(double x, double response, double damping) { X = To = x; Set(response, damping); }
    public void Set(double response, double damping) { W = 2 * Math.PI / response; Z = damping; }
    public void Jump(double x) { X = To = x; V = 0; }
    public bool Step(double dt) {
        if (X == To && V == 0) return false;
        for (int n = Math.Max(1, (int)Math.Ceiling(dt / 0.002)), i = 0; i < n; i++) { double h = dt / n; V += (W * W * (To - X) - 2 * Z * W * V) * h; X += V * h; }
        if (Math.Abs(To - X) < 0.02 && Math.Abs(V) < 0.5) { X = To; V = 0; }
        return true;
    }
}
sealed class Entry { public string Key, Kind, Name, Sub, Time, Img, Net; public bool Unread, CanSend, Draft, Ask; }

// One line of the list.
sealed class RowView {
    public const double H = 54, W = 584;
    public readonly Canvas Root = new Canvas { Width = W, Height = H, Background = Brushes.Transparent };
    public Entry E;
    public readonly Spring Y = new Spring(0, 0.30, 1), Op = new Spring(0, 0.22, 1);
    public bool Gone;
    readonly Ellipse face = new Ellipse { Width = 36, Height = 36 };
    readonly TextBlock letters = UI.Text("", 14, FontWeights.SemiBold, Colors.White), name = UI.Text("", 14.5, FontWeights.SemiBold, Colors.White),
        sub = UI.Text("", 12.5, FontWeights.Normal, UI.Dim), time = UI.Text("", 12, FontWeights.Normal, UI.Dim);
    readonly Grid badge = new Grid { Width = 17, Height = 17 };
    readonly Ellipse dot = new Ellipse { Width = 8, Height = 8, Fill = UI.Brush(UI.Blue) };
    readonly StackPanel hint = new StackPanel { Orientation = Orientation.Horizontal, Opacity = 0 };
    string shownImg, shownNet, shownFor;
    readonly LinearGradientBrush nameFade = new LinearGradientBrush(), subFade = new LinearGradientBrush();
    double hintX = W, nameEnd = W, subEnd = W, faded = -1;

    public RowView() {
        UI.Put(Root, face, 12, 9); UI.Put(Root, letters, 12, 17); letters.Width = 36; letters.TextAlignment = TextAlignment.Center;
        UI.Put(Root, badge, 34, 30); UI.Put(Root, name, 62, 8); UI.Put(Root, sub, 62, 28);
        time.TextAlignment = TextAlignment.Right; time.Width = 90; UI.Put(Root, time, W - 14 - 90, 11);
        UI.Put(Root, dot, W - 23, 33); UI.Put(Root, hint, 0, 0);
        foreach (var b in new[] { nameFade, subFade }) { b.MappingMode = BrushMappingMode.Absolute; b.GradientStops.Add(new GradientStop(Colors.Black, 0)); b.GradientStops.Add(new GradientStop(Colors.Transparent, 1)); }
        name.Width = sub.Width = W - 62 - 14; name.OpacityMask = nameFade; sub.OpacityMask = subFade;
        name.Background = sub.Background = Brushes.Transparent;   // or the fade is measured from the letters
    }
    public void Update(Entry e) {
        E = e;
        name.Text = e.Name; sub.Text = e.Sub; time.Text = e.Time;
        dot.Visibility = e.Unread ? Visibility.Visible : Visibility.Hidden;
        name.Foreground = UI.Brush(Colors.White);
        Picture(e.Img);
        if (shownNet != e.Net) { shownNet = e.Net; badge.Children.Clear(); if (e.Kind != "action") badge.Children.Add(Icons.Badge(e.Net, 17)); }
        hint.Children.Clear();
        if (e.Kind == "chat" && e.CanSend) { hint.Children.Add(UI.Cap("Tab")); hint.Children.Add(UI.Label("Message")); }
        hint.Children.Add(UI.Cap("\uE751", true)); hint.Children.Add(UI.Label(e.Kind == "chat" ? "Open" : e.Kind == "person" ? "Choose" : e.Kind == "send" ? e.Draft ? "Continue" : "Send" : "Go"));
        hint.Measure(new Size(400, 40));
        hintX = W - 14 - hint.DesiredSize.Width;
        time.Measure(new Size(200, 40));
        nameEnd = e.Time == "" ? W - 14 : W - 14 - UI.Width(e.Time, 12, FontWeights.Normal) - 12;
        subEnd = e.Unread ? W - 34 : W - 14;
        faded = -1;
        Canvas.SetLeft(hint, hintX); Canvas.SetTop(hint, (H - hint.DesiredSize.Height) / 2);
    }
    public void Picture(string path) {
        // (A line that is used again belongs to someone else now, also when neither has a picture.)
        if (path == shownImg && shownFor == E.Key + E.Name) return;
        shownImg = path; shownFor = E.Key + E.Name; E.Img = path;
        var b = UI.Image(path);
        letters.Text = "";
        if (b != null) { face.Fill = new ImageBrush(b) { Stretch = Stretch.UniformToFill }; return; }
        if (E.Kind == "action") { face.Fill = UI.Brush(Color.FromArgb(0x2E, 255, 255, 255)); letters.FontFamily = UI.Glyphs; letters.FontSize = 16; letters.Text = E.Key == "a:connect" ? "\uE71B" : E.Key.StartsWith("a:find") ? "\uE721" : "\uE724"; return; }
        letters.FontFamily = UI.Font; letters.FontSize = 14;
        var parts = E.Name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2).ToArray();
        letters.Text = string.Concat(parts.Select(w => char.ToUpper(w[0])));
        if (letters.Text == "") letters.Text = "#";
        int h = 7; foreach (char c in E.Name) h = h * 31 + c;
        var tone = UI.Tones[Math.Abs(h % UI.Tones.Length)];
        face.Fill = new LinearGradientBrush(Color.FromRgb((byte)Math.Min(255, tone.R + 38), (byte)Math.Min(255, tone.G + 38), (byte)Math.Min(255, tone.B + 38)), tone, 90);
    }
    // Chosen: what the keys do, in the place of the time.
    public void Chosen(double k) {
        if (k == faded) return;
        faded = k; hint.Opacity = k; time.Opacity = dot.Opacity = 1 - k;
        Fade(nameFade, nameEnd + (Math.Min(nameEnd, hintX - 10) - nameEnd) * k); Fade(subFade, subEnd + (hintX - 10 - subEnd) * k);
    }
    static void Fade(LinearGradientBrush b, double end) { b.StartPoint = new Point(end - 62 - 46, 0); b.EndPoint = new Point(end - 62, 0); }
}

// Small pictures for each app, drawn here: a colour and a simple sign.
static class Icons {
    static readonly Dictionary<string, string[]> all = new Dictionary<string, string[]> {
        { "WhatsApp", new[] { "#2BD46A", "#12A84A", "\uE717" } }, { "Telegram", new[] { "#4FB8F0", "#2292D6", "\uE724" } }, { "Instagram", new[] { "#F2598B", "#A23BC4", "\uE722" } },
        { "Discord", new[] { "#7C86F8", "#5560E8", "\uE7FC" } }, { "Snapchat", new[] { "#F7E233", "#E8C800", "\uE76E" } }, { "Messenger", new[] { "#5AA7FF", "#7A4BFF", "\uE945" } },
        { "Signal", new[] { "#5B8CFA", "#2F62E8", "\uE8BD" } }, { "Slack", new[] { "#8A4B8F", "#4A154B", "\uE8EC" } }, { "Beeper", new[] { "#6B7BFF", "#3D4BE0", "\uE8BD" } } };
    public static FrameworkElement Badge(string net, double size) {
        string[] d;
        if (!all.TryGetValue(net ?? "", out d)) d = new[] { "#8E939C", "#62666E", "\uE8BD" };
        var g = new Grid { Width = size, Height = size };
        g.Children.Add(new Rectangle { RadiusX = size * 0.3, RadiusY = size * 0.3, Fill = new LinearGradientBrush(UI.Hex(d[0]), UI.Hex(d[1]), 90), Stroke = UI.Brush(Color.FromArgb(0x55, 0, 0, 0)), StrokeThickness = 0.6 });
        g.Children.Add(new TextBlock { Text = d[2], FontFamily = UI.Glyphs, FontSize = size * 0.56, Foreground = UI.Brush(net == "Snapchat" ? Color.FromRgb(40, 36, 0) : Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return g;
    }
}

// The island itself, as it is right now: Fenn's lower window is a clean cut-out of its shape. So the bar can come out of exactly
// that, however it is set in Fenn (place, monitor, size, length, notch or pill, tucked away) and whatever it shows (music makes it longer).
static class Island {
    public sealed class Shape { public double L, T, R, B; public bool Notch; }      // pixels on the screen; in a notch without its ears
    // What is set in Fenn (from its config.toml), for when the island can't be seen.
    public static string Side = "center", Monitor = "primary"; public static bool Notch, Hides; static double margin, size = 1, length = 1;
    public const double Ear = 11;       // how far the notch flares out into the edge of the screen
    /// place|left/center/right|primary/secondary/cursor|margin|pill/notch|hides itself 0/1|size %|length %
    public static void Set(string[] f) {
        Func<int, double, double> n = (i, no) => { double v; return f.Length > i && double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : no; };
        if (f.Length > 3) { Side = f[1]; Monitor = f[2]; margin = n(3, 0); } Notch = f.Length > 4 && f[4] == "notch"; Hides = n(5, 0) == 1; size = n(6, 100) / 100; length = n(7, 100) / 100;
    }
    public static System.Windows.Forms.Screen Screen() {
        var s = System.Windows.Forms.Screen.PrimaryScreen;
        return Monitor == "cursor" ? System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position) : Monitor == "secondary" ? System.Windows.Forms.Screen.AllScreens.FirstOrDefault(x => !x.Primary) ?? s : s;
    }
    /// Where it rests by its settings: a pill of 140 x 34 points, in the work area of its monitor.
    public static Shape Rest(System.Windows.Forms.Screen s, double scale) {
        var a = s.WorkingArea; double w = 140 * size * length * scale, m = margin * scale, lo = a.Left + m, hi = Math.Max(lo, a.Right - m - w), x = lo + (hi - lo) * (Side == "left" ? 0 : Side == "right" ? 1 : 0.5), y = a.Top + (Notch ? 0 : m);
        return new Shape { L = x, T = y, R = x + w, B = y + 34 * size * scale, Notch = Notch };
    }
    /// Is this the island at rest on that monitor? Open it is much bigger, and tucked away only a thin line or nothing.
    public static bool Resting(Shape s, System.Windows.Forms.Screen on, double scale) { return s != null && s.B - s.T > 14 * scale && s.B - s.T < 80 * scale && on.Bounds.Contains((int)((s.L + s.R) / 2), (int)((s.T + s.B) / 2)); }
    public static bool Tucked(Shape s, double scale) { return s != null && s.B - s.T <= 14 * scale; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    public static IntPtr Window { get { return FindWindow("FennBackdrop", null); } }
    public static bool Where(out RECT r) { r = new RECT(); IntPtr h = Window; return h != IntPtr.Zero && IsWindowVisible(h) && GetWindowRect(h, out r); }

    /// Looks on another thread and then calls `got` there: null when there is nothing to see.
    public static void Look(Action<Shape> got) { ThreadPool.QueueUserWorkItem(x => { Shape s = null; try { s = Read(400); } catch { } got(s); }); }

    static Shape Read(int wait) {
        RECT at; IntPtr h = Window; if (!Glass.Works || !Where(out at) || Environment.GetEnvironmentVariable("FENN_TEST_BLIND") != null) return null;
        using (var news = new AutoResetEvent(false)) {
            Layer l = new Layer(h, () => { try { news.Set(); } catch { } }); IntPtr copy = IntPtr.Zero;
            try {
                if (!news.WaitOne(wait)) return null;
                lock (Gpu.Lock) {
                    if (l.Tex == IntPtr.Zero) return null;
                    int w = l.W, hh = Math.Min(l.H, 260); copy = Gpu.Texture(w, hh, 3, 0, 0x20000); Gpu.Copy(copy, 0, 0, l.Tex, 0, 0, w, hh);
                    var m = Gpu.Map(copy); var a = new byte[w * hh];
                    try { var row = new byte[w * 4]; for (int y = 0; y < hh; y++) { Marshal.Copy(new IntPtr(m.Data.ToInt64() + (long)y * m.RowPitch), row, 0, row.Length); for (int x = 0; x < w; x++) a[y * w + x] = row[x * 4 + 3]; } } finally { Gpu.Unmap(copy); }
                    var o = Outline(a, w, hh, new RECT()); double k = (at.R - at.L) / (double)w;      // (another monitor may have another scale)
                    return new Shape { L = at.L + o.L * k, R = at.L + o.R * k, T = at.T + o.T * k, B = at.T + o.B * k, Notch = o.Notch };
                }
            } finally { l.Dispose(); lock (Gpu.Lock) Gpu.Free(ref copy); }
        }
    }
    static Shape Outline(byte[] a, int w, int h, RECT at) {
        int most = 0; foreach (byte b in a) if (b > most) most = b; if (most < 8) return new Shape { L = at.L, R = at.L, T = at.T, B = at.T };      // nothing there: tucked away
        int cut = Math.Max(4, most / 2), l = w, r = -1, t = -1, bot = -1; var wide = new int[h];
        for (int y = 0; y < h; y++) {
            int x0 = -1, x1 = -1; for (int x = 0; x < w; x++) if (a[y * w + x] >= cut) { if (x0 < 0) x0 = x; x1 = x; }
            if (x0 < 0) { if (t >= 0) break; continue; }
            if (t < 0) t = y; bot = y; wide[y] = x1 - x0 + 1; l = Math.Min(l, x0); r = Math.Max(r, x1);
        }
                // A notch hangs from the edge, and its ears make it widest right there; a pill is widest in the middle.
        int mid = wide[(t + bot) / 2]; bool notch = t == 0 && bot > 8 && wide[0] > mid + 3; int ears = notch ? (r - l + 1 - mid) / 2 : 0;
        return new Shape { L = at.L + l + ears, R = at.L + r + 1 - ears, T = at.T + t, B = at.T + bot + 1, Notch = notch };
    }
}

// Fenn puts its own windows back in front once a second, and the bar would sit under the island. Going back above it takes a few
// milliseconds, and now and then the screen is drawn in between. So while the bar is open, its two windows belong to Fenn's: Windows
// then moves them together, in one step. Fenn is watched as well, as the message bubbles do it, should that ever not be enough: the bar
// goes back to right above it, under whatever else lies there, such as a bubble.
static class Above {
    delegate void Proc(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, Proc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    static IntPtr isle, had, glass;
    static readonly Proc proc = (k, e, h, o, c, t, m) => Check();       // kept here: Windows calls it as long as the hook is there
    static Process fenn; static uint pid; static IntPtr hook, me; static double looked = -1e9;

    /// On the bar's thread: the news come through its messages.
    public static void Watch(IntPtr bar) {
        Stop(); me = bar;
        try {
            if (fenn == null || fenn.HasExited) {
                pid = 0; fenn = null; var all = Process.GetProcessesByName(Environment.GetEnvironmentVariable("FENN_ISLAND_TEST") ?? "fenn");
                if (all.Length > 0) { fenn = all[0]; pid = (uint)fenn.Id; }
            }
            if (pid != 0) hook = SetWinEventHook(0x8004, 0x8004, IntPtr.Zero, proc, pid, 0, 2);     // the order of its windows changed
        } catch { }
        Check(); Join();
    }
    /// Fenn's upper window becomes the owner of both. Never of a hidden bar: with its owner Windows would hand Fenn the keyboard.
    static void Join() {
        if (pid == 0) return;
        for (IntPtr h = GetWindow(me, 0); h != IntPtr.Zero; h = GetWindow(h, 2)) {
            uint p; GetWindowThreadProcessId(h, out p); if (p != pid || !IsWindowVisible(h)) continue;
            isle = h; had = SetWindowLongPtr(me, -8, isle); glass = Glass.Window; if (glass != IntPtr.Zero) SetWindowLongPtr(glass, -8, isle); return;
        }
    }
    static void Part() {
        if (isle == IntPtr.Zero) return;
        SetWindowLongPtr(me, -8, had); if (glass != IntPtr.Zero) SetWindowLongPtr(glass, -8, IntPtr.Zero); isle = glass = IntPtr.Zero;
    }
    public static void Stop() { Part(); me = IntPtr.Zero; if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; } }
    /// With every picture, should some news not come: a handful of windows, no work.
    public static void Again() { if (Glass.Now - looked > 5) Check(); }
    static void Check() {
        looked = Glass.Now; if (me == IntPtr.Zero || pid == 0) return;
        IntPtr over = IntPtr.Zero; int n = 0;
        for (IntPtr h = GetWindow(me, 0); h != IntPtr.Zero && h != me && n++ < 500; h = GetWindow(h, 2)) {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid || !IsWindowVisible(h)) { over = h; continue; }
            SetWindowPos(me, over == IntPtr.Zero ? new IntPtr(-1) : over, 0, 0, 0, 0, 0x0613); Glass.Follow(); return;      // no move, no size, no focus
        }
    }
}

static class UI {
    public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI"), Big = new FontFamily("Segoe UI Variable Display, Segoe UI"), Glyphs = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly Color Dim = Color.FromArgb(0xA8, 255, 255, 255), Blue = Color.FromRgb(0x4C, 0xA6, 0xFF);
    public static readonly Color[] Tones = { Color.FromRgb(196, 88, 78), Color.FromRgb(200, 130, 50), Color.FromRgb(96, 150, 72), Color.FromRgb(50, 146, 150), Color.FromRgb(70, 118, 200), Color.FromRgb(124, 92, 196), Color.FromRgb(186, 80, 140), Color.FromRgb(110, 118, 132) };
    static readonly Dictionary<Color, SolidColorBrush> brushes = new Dictionary<Color, SolidColorBrush>();
    static readonly Dictionary<string, BitmapSource> images = new Dictionary<string, BitmapSource>();
    public static SolidColorBrush Brush(Color c) { SolidColorBrush b; if (!brushes.TryGetValue(c, out b)) { b = new SolidColorBrush(c); b.Freeze(); brushes[c] = b; } return b; }
    public static Color Hex(string s) { return (Color)ColorConverter.ConvertFromString(s); }
    public static TextBlock Text(string t, double size, FontWeight w, Color c) { return new TextBlock { Text = t, FontSize = size, FontWeight = w, Foreground = Brush(c), FontFamily = Font, IsHitTestVisible = false }; }
    public static void Put(Canvas on, UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); if (!on.Children.Contains(e)) on.Children.Add(e); }
    public static UIElement Cap(string t, bool sign = false) { var x = Text(t, sign ? 10.5 : 11, FontWeights.SemiBold, Colors.White); if (sign) x.FontFamily = Glyphs; x.VerticalAlignment = VerticalAlignment.Center; return new Border { Height = 18, Background = Brush(Color.FromArgb(0x2A, 255, 255, 255)), CornerRadius = new CornerRadius(5), Padding = new Thickness(5.5, 1, 5.5, 2), Margin = new Thickness(9, 0, 5, 0), Child = x }; }
    public static UIElement Label(string t) { var x = Text(t, 12, FontWeights.Normal, Color.FromArgb(0xC8, 255, 255, 255)); x.VerticalAlignment = VerticalAlignment.Center; return x; }
    public static BitmapSource Image(string path) {
        if (string.IsNullOrEmpty(path)) return null;
        BitmapSource b;
        if (images.TryGetValue(path, out b)) return b;
        try {
            var i = new BitmapImage(); i.BeginInit(); i.CacheOption = BitmapCacheOption.OnLoad; i.DecodePixelWidth = 72; i.UriSource = new Uri(path); i.EndInit(); i.Freeze(); b = i;
        } catch { b = null; }
        if (images.Count > 300) images.Clear();
        return images[path] = b;
    }
    public static double Width(string t, double size, FontWeight w) {
        var f = new FormattedText(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Big, FontStyles.Normal, w, FontStretches.Normal), size, Brushes.White);
        return f.WidthIncludingTrailingWhitespace;
    }
}

// A text box without a frame, with a glowing cursor that glides.
sealed class Field {
    public readonly TextBox Box;
    public readonly TextBlock Ghost;
    public readonly Canvas Root = new Canvas { ClipToBounds = false };
    readonly Canvas caret = new Canvas { IsHitTestVisible = false };
    readonly Spring cx = new Spring(0, 0.11, 1);
    double still;
    public Field(double size, FontWeight weight, Color color, string ghost) {
        Box = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), FontSize = size, FontWeight = weight, FontFamily = UI.Big, Foreground = UI.Brush(color),
            CaretBrush = Brushes.Transparent, SelectionBrush = UI.Brush(UI.Blue), SelectionOpacity = 0.45, MaxLines = 1, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null, UndoLimit = 50 };
        Box.ContextMenu = null;
        Ghost = UI.Text(ghost, size, weight, Color.FromArgb(0x80, 255, 255, 255)); Ghost.FontFamily = UI.Big;
        double h = size * 1.28;
        Action<double, double, double, Color> glow = (x, w, hh, c) => {
            var e = new Ellipse { Width = w, Height = hh, Fill = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B)) };
            UI.Put(caret, e, x - w / 2, h / 2 - hh / 2);
        };
        glow(4, 22, h * 1.5, Color.FromArgb(0x78, 0x5A, 0xA8, 0xFF));
        glow(-2.5, 18, h * 1.35, Color.FromArgb(0x70, 0xFF, 0xC4, 0x6A));
        UI.Put(caret, new Rectangle { Width = 2, Height = h, RadiusX = 1, RadiusY = 1, Fill = Brushes.White }, 0, 0);
        UI.Put(Root, Ghost, 0, 0); UI.Put(Root, Box, -2, 0); UI.Put(Root, caret, 0, 0);
        Box.TextChanged += (s, e) => { Ghost.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; still = 0; };
        Box.SelectionChanged += (s, e) => still = 0;
    }
    public void Width(double w) { Box.Width = w + 4; }
    /// True while the cursor moves or fades.
    public void Step(double dt) {
        bool on = Box.IsKeyboardFocused && Box.SelectionLength == 0;
        still += dt;
        Rect r = Rect.Empty;
        try { r = Box.GetRectFromCharacterIndex(Box.CaretIndex); } catch { }
        if (!r.IsEmpty && !double.IsInfinity(r.X)) {
            double x = r.X - 2;
            if (caret.Opacity == 0) cx.Jump(x); else cx.To = x;
            cx.Step(dt);
            Canvas.SetLeft(caret, cx.X - 1);
            Canvas.SetTop(caret, r.Y + (r.Height - Box.FontSize * 1.28) / 2);
        }
        double beat = still < 0.55 ? 1 : 0.5 + 0.5 * Math.Cos((still - 0.55) * Math.PI * 2 / 1.15);
        caret.Opacity = on ? Math.Max(0.02, Math.Pow(beat, 0.6)) : 0;
    }
}
// (Programs are started through the shell: started directly, they would write into the line to the plugin.)
// Sends what you wrote through the app itself, without it showing up: the app opens its chat, but its
// window stays see-through and out of the way of the mouse, and the keyboard stays here. The text goes
// into the app's own field and its own Send button is pressed, the way a screen reader does it.
// It is only pressed when the app itself says that this is the right chat and the field holds exactly
// the text. In every other case nothing is sent, and the plugin opens the app for you instead.
static class Courier {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool LockSetForegroundWindow(uint code);
    [StructLayout(LayoutKind.Sequential)] struct BASIC { public IntPtr a, b, c, d, id, parent; }
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr p, int what, ref BASIC info, int size, out int got);

    static readonly bool dry = Environment.GetEnvironmentVariable("FENN_QUICK_DRY") != null;   // tests stop right before Send
    static readonly object one = new object();
    static readonly System.Windows.Automation.Condition any = System.Windows.Automation.Condition.TrueCondition;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [StructLayout(LayoutKind.Sequential)] struct KEY { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEY key; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] a, int size);
    static void Letters(string t) { var l = new List<INPUT>(); foreach (char c in t) foreach (uint up in new uint[] { 0, 2 }) l.Add(new INPUT { type = 1, key = new KEY { scan = c, flags = 4 | up } }); SendInput((uint)l.Count, l.ToArray(), Marshal.SizeOf(typeof(INPUT))); }
    static void Keys(params ushort[] k) { var l = k.Select(v => new INPUT { type = 1, key = new KEY { vk = v } }).Concat(k.Reverse().Select(v => new INPUT { type = 1, key = new KEY { vk = v, flags = 2 } })).ToArray(); SendInput((uint)l.Length, l, Marshal.SizeOf(typeof(INPUT))); }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAcc a, int start, int n, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] kids, out int got);
    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr o); }
    /// Asks the way screen readers do: names and roles, some levels deep. Returns how many answered.
    static int Knock(IntPtr h) {
        Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71"); object o; int n = 0;
        if (AccessibleObjectFromWindow(h, 0xFFFFFFFC, ref iid, out o) != 0) return -1;
        var todo = new Queue<KeyValuePair<IAcc, int>>(); todo.Enqueue(new KeyValuePair<IAcc, int>((IAcc)o, 0));
        while (todo.Count > 0 && n < 40) {
            var x = todo.Dequeue(); n++;
            try { var nm = x.Key.get_accName(0); var rl = x.Key.get_accRole(0); var st = x.Key.get_accState(0); } catch { }
            try { var sp = x.Key as IServiceProvider; if (sp != null) { Guid a2 = new Guid("E89F726E-C4F4-4c19-BB19-B647D7FA8478"); IntPtr p; if (sp.QueryService(ref a2, ref a2, out p) == 0 && p != IntPtr.Zero) Marshal.Release(p); } } catch { }
            if (x.Value < 10) try { int c = Math.Min(8, x.Key.accChildCount), got; if (c > 0) { var k = new object[c]; AccessibleChildren(x.Key, 0, c, k, out got); for (int i = 0; i < got; i++) { var ch = k[i] as IAcc; if (ch != null) todo.Enqueue(new KeyValuePair<IAcc, int>(ch, x.Value + 1)); } } } catch { }
        }
        return n;
    }

    /// The keyboard is lent to an app for a moment: the bar doesn't take it back until this is over.
    public static volatile bool Lent;
    public static void Alt() { Keys(0x12); }

    static List<IntPtr> Windows(int pid, string cls) {
        var o = new List<IntPtr>();
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid) { var s = new StringBuilder(80); GetClassName(h, s, 80); if (s.ToString().Contains(cls)) o.Add(h); } return true; }, IntPtr.Zero);
        return o;
    }
    static int Parent(Process p) { var b = new BASIC(); int n; try { return NtQueryInformationProcess(p.Handle, 0, ref b, Marshal.SizeOf(typeof(BASIC)), out n) == 0 ? b.parent.ToInt32() : 0; } catch { return 0; } }

    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);
    [StructLayout(LayoutKind.Sequential)] struct PLACE { public int length, flags, show; public POINT min, max; public RECT normal; }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref PLACE p);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h, ref PLACE p);
    /// Whether other windows hide all of it (but for a corner here or there).
    static bool Covered(IntPtr h) {
        RECT r; if (!GetWindowRect(h, out r)) return false;
        int seen = 0;
        for (int i = 1; i < 10; i++) for (int j = 1; j < 10; j++) if (GetAncestor(WindowFromPoint(new POINT { X = r.L + (r.R - r.L) * i / 10, Y = r.T + (r.B - r.T) * j / 10 }), 2) == h) seen++;
        return seen < 4;
    }

    // An app's window while it works for us. Afterwards it is back where it was: open, minimised or in the tray.
    public sealed class Guest {
        public IntPtr H; bool hidden, small, unseen;
        uint pid;
        bool extra;
        /// extra: a window that was opened only for this, and is closed after it.
        public Guest(IntPtr h, bool extra = false) { H = h; this.extra = extra; GetWindowThreadProcessId(h, out pid); lock (guests) guests.Add(pid); hidden = extra || !IsWindowVisible(h); small = IsIconic(h); if (small) { was.length = 44; GetWindowPlacement(h, ref was); } covered = !hidden && !small && Covered(h); if (covered) behind = GetWindow(h, 3); if (hidden || small || covered) Unseen(); }
        bool covered; IntPtr behind; PLACE was;
        void Unseen() { unseen = true; SetWindowLong(H, -20, GetWindowLong(H, -20) | 0x80020); SetLayeredWindowAttributes(H, 0, 1, 2); Top(); }
        /// On top of everything: an app whose window is covered stops drawing it, and then there is nothing to read.
        public void Top() { if (unseen) SetWindowPos(H, new IntPtr(-1), 0, 0, 0, 0, 0x13); }
        /// Closing its window may end the whole program (Discord, with a call in it): it is only hidden again.
        public bool Hide;
        /// A minimised window has no page and no fields: it is opened, unseen, and minimised again at the end.
        public void Unfold() { if (unseen && IsIconic(H)) { ShowWindow(H, 4); Top(); } }
        public bool Seen { get { return !unseen; } }
        /// Back to how it was; `stay`: it is needed now, so it stays open.
        public void Leave(bool stay) {
            lock (guests) guests.Remove(pid);
            if (!unseen) return;
            if (!stay) {
                if (hidden && Hide) ShowWindow(H, 0);
                else if (hidden) { PostMessage(H, 0x10, IntPtr.Zero, IntPtr.Zero); for (int i = 0; i < 40 && IsWindowVisible(H); i++) Thread.Sleep(25); }   // its close button: into the tray
                else if (small) { was.show = 7; if (!SetWindowPlacement(H, ref was)) ShowWindow(H, 7); }   // minimised, and from there back to the size it had
            }
            SetWindowPos(H, new IntPtr(-2), 0, 0, 0, 0, 0x13);
            // It was open behind other windows: back behind the one that was in front of it.
            if (covered && !stay) SetWindowPos(H, behind != IntPtr.Zero && IsWindowVisible(behind) && (GetWindowLong(behind, -20) & 8) == 0 ? behind : new IntPtr(1), 0, 0, 0, 0, 0x13);
            SetLayeredWindowAttributes(H, 0, 255, 2);
            SetWindowLong(H, -20, GetWindowLong(H, -20) & ~0x80020);
        }
    }

    static AutomationElementCollection Kind(AutomationElement e, ControlType t) { return e.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, t)); }
    static ValuePattern Value(AutomationElement e) { object v; return e.TryGetCurrentPattern(ValuePattern.Pattern, out v) ? (ValuePattern)v : null; }
    static bool Press(AutomationElement e) { object v; if (!e.TryGetCurrentPattern(InvokePattern.Pattern, out v)) return false; ((InvokePattern)v).Invoke(); return true; }
    static string Plain(string s) { return System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim(); }
    /// The same text? Apps show emoji as pictures and leave them out here, so those don't count.
    static bool Same(string a, string b) { return Words(a) == Words(b) && (Words(b) != "" || (a ?? "").Length > 0); }
    static string Words(string s) {
        var o = new StringBuilder();
        foreach (char c in s ?? "") { var k = char.GetUnicodeCategory(c); if (k != UnicodeCategory.Surrogate && k != UnicodeCategory.OtherSymbol && k != UnicodeCategory.PrivateUse && k != UnicodeCategory.Format && k != UnicodeCategory.NonSpacingMark && c != '\uFFFC' && c != '\u20E3') o.Append(c); }
        return Plain(o.ToString());
    }
    /// Programs that work for us right now. When one of them grabs the keyboard, the bar takes it back.
    static readonly HashSet<uint> guests = new HashSet<uint>();
    public static bool IsGuest(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); lock (guests) return guests.Contains(p); }
    static string Digits(string s) { return new string((s ?? "").Where(char.IsDigit).ToArray()); }
    public static bool Until(int ms, Func<bool> ok) { var w = Stopwatch.StartNew(); while (true) { try { if (ok()) return true; } catch (ElementNotAvailableException) { } if (w.ElapsedMilliseconds > ms) return false; Thread.Sleep(60); } }

    /// The button at the end of the field's line: Send, once there is text (a microphone before that).
    static AutomationElement End(AutomationElement root, AutomationElement field) {
        var r = field.Current.BoundingRectangle; AutomationElement best = null; double x = 0;
        foreach (AutomationElement b in Kind(root, ControlType.Button)) {
            var q = b.Current.BoundingRectangle;
            if (q.IsEmpty || q.Left < r.Right - 8 || q.Left > r.Right + 260 || q.Top > r.Bottom + 30 || q.Bottom < r.Bottom - 50) continue;
            if (q.Left > x) { x = q.Left; best = b; }
        }
        return best;
    }

    public static void Send(string app, string name, string phone, string link, string exe, string text) {
        var t = new Thread(() => {
            string why;
            lock (one) try { why = app == "WhatsApp" ? WhatsApp(name, phone, link, text) : app == "Instagram" ? WebApp(link, exe, text) : app == "Discord" ? Discord(link, text) : TelegramApp(name, exe, text); } catch (Exception e) { why = e.GetType().Name; }
            LockSetForegroundWindow(2);
            if (Holder.On) Quick.Back();
            if (why != "") Quick.Say(why == null ? "delivered|ok" : "delivered|no|" + why);   // "": said already
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
    }

    static string WhatsApp(string name, string phone, string link, string text) {
        Func<Process> find = () => Process.GetProcessesByName("WhatsApp.Root").FirstOrDefault();
        var p = find(); Guest g = null;
        if (p != null) { var h = Windows(p.Id, "WinUIDesktopWin32WindowClass").FirstOrDefault(); if (h != IntPtr.Zero) g = new Guest(h); }
        Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
        bool done = false;
        try {
            if (g == null) {   // it is only starting now
                IntPtr h = IntPtr.Zero;
                var w = Stopwatch.StartNew();
                while (w.ElapsedMilliseconds < 15000 && h == IntPtr.Zero) { p = p ?? find(); if (p != null) h = Windows(p.Id, "WinUIDesktopWin32WindowClass").FirstOrDefault(); if (h == IntPtr.Zero) Thread.Sleep(4); }
                if (h == IntPtr.Zero) return "it did not start";
                g = new Guest(h);
            }
            if (!Until(9000, () => IsWindowVisible(g.H))) return "it did not open";
            g.Unfold();
            // Its contents are a web page, in a window of a program of its own.
            AutomationElement page = null, field = null;
            Until(20000, () => {
                if (page == null) foreach (var b in Process.GetProcessesByName("msedgewebview2")) if (Parent(b) == p.Id) { var x = Windows(b.Id, "Chrome_WidgetWin_1").FirstOrDefault(); if (x != IntPtr.Zero) page = AutomationElement.FromHandle(x); }
                if (page == null) return false;
                foreach (AutomationElement e in Kind(page, ControlType.Edit)) { var v = Value(e); if (v != null && !v.Current.IsReadOnly && Same(v.Current.Value, text)) { field = e; return true; } }
                return false;
            });
            if (field == null) return "the text did not arrive";
            // The field says who it writes to: a number or the name.
            string to = field.Current.Name;
            if (!(phone.Length > 6 && Digits(to).Contains(phone)) && !(name.Length > 1 && Plain(to).Contains(Plain(name)))) return "not sure about the chat";
            AutomationElement send = null;
            if (!Until(1500, () => (send = End(page, field)) != null && send.Current.IsEnabled)) return "no Send button";
            if (dry) return "dry run, would press '" + send.Current.Name + "'";
            if (!Same(Value(field).Current.Value, text) || !Press(send)) return "Send could not be pressed";
            done = true;   // from here on it may be on its way: never a second time
            Until(4000, () => { try { return !Same(Value(field).Current.Value, text); } catch { return true; } });
            Thread.Sleep(700);   // a moment to hand it over before the window goes away
            return null;
        } finally { if (g != null) g.Leave(!done && !dry); }
    }

    /// Its window, really open, but unseen if it wasn't open before. null: not running (and `start` is off) or it didn't open.
    public static Guest TelegramUnseen(string exe, bool start, out IntPtr win) {
        Func<IntPtr> find = () => { foreach (var q in Process.GetProcessesByName("Telegram")) { var h = Windows(q.Id, "QWindowIcon").FirstOrDefault(); if (h != IntPtr.Zero) return h; } return IntPtr.Zero; };
        IntPtr w = win = find();
        if (w == IntPtr.Zero) {
            if (!start) return null;
            Process.Start(new ProcessStartInfo(exe, "-startintray") { UseShellExecute = true });
            if (!Until(15000, () => (w = find()) != IntPtr.Zero)) return null;
            win = w; Thread.Sleep(1500);
        }
        var g = new Guest(w);
        if (!IsWindowVisible(w) || IsIconic(w)) {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            if (!Until(9000, () => IsWindowVisible(w) && !IsIconic(w))) { g.Leave(false); return null; }
        }
        return g;
    }

    /// Instagram: its app is a web page in a window of Edge. `link` is the chat's address, `start` the program
    /// and what opens that address in the app's window. Such pages only take text that is typed.
    static string WebApp(string link, string start, string text) {
        var parts = start.Split('\x1f');
        string prog = System.IO.Path.GetFileNameWithoutExtension(parts[0]), path = new Uri(link).AbsolutePath.Trim('/');
        Func<List<IntPtr>> all = () => Process.GetProcessesByName(prog).SelectMany(p => Windows(p.Id, "Chrome_WidgetWin_1")).ToList();
        var before = new HashSet<IntPtr>(all());
        Process.Start(new ProcessStartInfo(parts[0], string.Join(" ", parts.Skip(1).Select(x => "\"" + x + "\""))) { UseShellExecute = true });
        IntPtr win = IntPtr.Zero;
        var w = Stopwatch.StartNew();
        while (win == IntPtr.Zero && w.ElapsedMilliseconds < 12000) { win = all().FirstOrDefault(h => !before.Contains(h) && IsWindowVisible(h)); if (win == IntPtr.Zero) Thread.Sleep(3); }
        if (win == IntPtr.Zero) return "it did not open";
        var g = new Guest(win, true); bool done = false;
        try {
            var root = AutomationElement.FromHandle(win);
            string where = "";
            Func<bool> right = () => {   // the address says which chat this is
                foreach (AutomationElement d in Kind(root, ControlType.Document)) { var v = Value(d); Uri u; if (v != null && Uri.TryCreate(v.Current.Value, UriKind.Absolute, out u) && u.Host == new Uri(link).Host) { where = u.AbsolutePath.Trim('/'); if (where == path) return true; } }
                return false;
            };
            // Loading takes a while. Standing at another chat for 3 seconds doesn't get better, though.
            long other = -1; bool there = false; w.Restart();
            Until(15000, () => { if (there = right()) return true; if (where.StartsWith("direct/t/")) { if (other < 0) other = w.ElapsedMilliseconds; return w.ElapsedMilliseconds - other > 3000; } other = -1; return false; });
            if (!there) return "not sure about the chat";
            AutomationElement field = null;
            Until(8000, () => {
                double y = 0; field = null; var a = root.Current.BoundingRectangle;
                foreach (AutomationElement e in Kind(root, ControlType.Edit)) { var v = Value(e); var q = e.Current.BoundingRectangle; if (v != null && !v.Current.IsReadOnly && !q.IsEmpty && q.Top >= y && q.Top > a.Top + a.Height * 0.5) { y = q.Top; field = e; } }
                return field != null;
            });
            if (field == null) return "no field to write in";
            var box = Value(field);
            if (Plain(box.Current.Value).Trim('\uFEFF', '\u200B') != "") return "there is a draft in the field";
            var idle = new HashSet<string>(Beside(root, field).Select(b => b.Current.Name));
            text = Plain(text);
            string got = "";
            Holder.Note(); Lent = true;
            try {
                // The bar is waiting and takes no keys now, so the unseen window may have the keyboard: about 0.1 s.
                // A first letter shows whether the field listens; only then comes the text.
                AllowSetForegroundWindow(-1); LockSetForegroundWindow(2);
                Func<bool> has = () => GetForegroundWindow() == win;
                SetForegroundWindow(win); field.SetFocus();
                if (!Until(900, () => has() && field.Current.HasKeyboardFocus)) return "the field could not be reached";
                Letters("x");
                if (!Quickly(900, () => Plain(box.Current.Value) == "x") || !has()) { if (has()) { Keys(0x11, 0x41); Keys(0x08); } return "the field did not listen"; }
                Keys(0x08); Letters(text);
                Quickly(1500, () => !has() || Plain(got = box.Current.Value) == text);
                if (Plain(got) != text && has()) { Keys(0x11, 0x41); Keys(0x08); Thread.Sleep(150); }
            } finally { Lent = false; Quick.Back(); }
            if (Plain(got) != text) return "the text did not arrive";
            AutomationElement send = null;
            if (!Until(1500, () => (send = Beside(root, field).FirstOrDefault(b => !idle.Contains(b.Current.Name))) != null)) return "no Send button";
            if (!right() || Plain(box.Current.Value) != text) return "not sure about the chat";
            if (dry) return "dry run, would press '" + send.Current.Name + "', beside it before: " + idle.Count;
            if (!Press(send)) return "Send could not be pressed";
            done = true;
            Until(5000, () => { try { return Plain(box.Current.Value) != text; } catch { return true; } });
            Quick.Say("delivered|ok");
            Thread.Sleep(2500);   // the page still has to hand it over before its window goes away
            return "";
        } finally { g.Leave(false); if (!done) Thread.Sleep(50); }
    }
    // ---- Discord ------------------------------------------------------------------
    static IntPtr DiscordWindow() { foreach (var p in Process.GetProcessesByName("Discord")) foreach (var h in Windows(p.Id, "Chrome_WidgetWin_1")) if (GetWindowTextLength(h) > 0) return h; return IntPtr.Zero; }

    /// Its page only becomes readable once something asks like a screen reader does. Null: it stays silent.
    static AutomationElement Page(Func<IntPtr> window, Func<IntPtr, Guest> guest, int ms, Func<AutomationElement, bool> enough) {
        AutomationElement root = null; IntPtr at = IntPtr.Zero;
        return Until(ms, () => {
            var h = window(); if (h == IntPtr.Zero) return false;
            var g = guest(h); g.Unfold(); g.Top();   // while it starts, a small loading window comes first
            if (!IsWindowVisible(h)) return false;
            if (h != at) { at = h; root = null; }
            if (root == null) root = AutomationElement.FromHandle(h);
            if (enough(root)) return true;
            Knock(h); IntPtr r; SendMessageTimeout(h, 0x3D, IntPtr.Zero, new IntPtr(1), 2, 300, out r);
            return false;
        }) ? root : null;
    }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref POINT p);
    /// A click into the middle of a field, handed to that window only. The real mouse stays where it is.
    static void Click(IntPtr h, AutomationElement field) {
        var q = field.Current.BoundingRectangle; if (q.IsEmpty) return;
        var p = new POINT { X = (int)(q.Left + q.Width / 2), Y = (int)(q.Top + q.Height / 2) }; ScreenToClient(h, ref p);
        var at = new IntPtr((p.Y << 16) | (p.X & 0xFFFF));
        PostMessage(h, 0x200, IntPtr.Zero, at); PostMessage(h, 0x201, new IntPtr(1), at); PostMessage(h, 0x202, IntPtr.Zero, at);
        Thread.Sleep(120);
    }
    static string Diag(AutomationElement page) {   // tests only: which fields there are and what has the cursor. No contents.
        var o = new StringBuilder(); var w = page.Current.BoundingRectangle; o.Append("window " + (int)w.Width + "x" + (int)w.Height + " at " + (int)w.Left + "," + (int)w.Top + "; ");
        foreach (AutomationElement e in Kind(page, ControlType.Edit)) { var q = e.Current.BoundingRectangle; var v = Value(e); o.Append("edit at " + (int)(q.Left - w.Left) + "," + (int)(q.Top - w.Top) + " " + (int)q.Width + "x" + (int)q.Height + " holds " + (v == null ? -1 : Clean(v.Current.Value).Length) + " cursor " + e.Current.HasKeyboardFocus + " enabled " + e.Current.IsEnabled + "; "); }
        try { var f = AutomationElement.FocusedElement; o.Append("cursor in " + f.Current.ControlType.ProgrammaticName + " of " + Process.GetProcessById(f.Current.ProcessId).ProcessName + " class " + f.Current.ClassName); } catch (Exception x) { o.Append(x.GetType().Name); }
        return o.ToString();
    }
    static bool InDialog(IntPtr h) {
        try {
            uint pid; GetWindowThreadProcessId(h, out pid);
            var e = AutomationElement.FocusedElement;
            for (int i = 0; e != null && i < 40; i++, e = TreeWalker.ControlViewWalker.GetParent(e)) {
                if (e.Current.ProcessId != pid || e.Current.NativeWindowHandle == h.ToInt32()) return false;
                if (e.Current.ControlType == ControlType.Window) return true;   // a dialog inside of the page
            }
        } catch { }
        return false;
    }
    static string Trace(IntPtr h) {   // tests only: how much of the page is there. Numbers and names are masked.
        if (h == IntPtr.Zero) return "no window";
        try {
            var r = AutomationElement.FromHandle(h); int kids = 0; string at = "";
            foreach (AutomationElement d in Kind(r, ControlType.Document)) at += System.Text.RegularExpressions.Regex.Replace(Value(d) == null ? "?" : Value(d).Current.Value ?? "", @"\d{5,}", "#") + " ";
            EnumChildWindows(h, (c, l) => { var s = new StringBuilder(80); GetClassName(c, s, 80); if (s.ToString().Contains("RenderWidget")) kids++; return true; }, IntPtr.Zero);
            return r.FindAll(TreeScope.Descendants, any).Count + " elements, address " + at + ", inner windows " + kids + ", knock " + Knock(h) + ", covered " + Covered(h);
        } catch (Exception e) { return e.GetType().Name; }
    }
    static string Clean(string s) { return Plain((s ?? "").Replace("\uFEFF", "").Replace("\u200B", "")); }

    static string Discord(string link, string text) {
        text = Plain(text);
        // Enter would choose from a list of suggestions there instead of sending.
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^/|(^|\s)[@#:+]\S*$")) return "Discord would offer suggestions for this text";
        string path = new Uri(link).AbsolutePath.Trim('/'); bool trial = dry && !System.Text.RegularExpressions.Regex.IsMatch(path, @"\d{5,}$");   // tests: the friends search, nobody sees that
        Guest g = null; IntPtr mine = IntPtr.Zero, first = DiscordWindow();
        Func<IntPtr, Guest> guest = h => { if (h != mine) { if (g != null) g.Leave(true); g = new Guest(h, first == IntPtr.Zero) { Hide = first != IntPtr.Zero }; mine = h; } return g; };
        if (first != IntPtr.Zero) guest(first);
        Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); var since = Stopwatch.StartNew();
        bool done = false;
        try {
            Func<AutomationElement, bool> right = root => { foreach (AutomationElement d in Kind(root, ControlType.Document)) { var v = Value(d); Uri u; if (v != null && Uri.TryCreate(v.Current.Value, UriKind.Absolute, out u) && u.Host.EndsWith("discord.com") && u.AbsolutePath.Trim('/') == path) return true; } return false; };
            var page = Page(DiscordWindow, guest, first == IntPtr.Zero ? 25000 : 12000, right);
            if (page == null) return "not sure about the chat" + (dry ? "; " + Trace(mine) : "");
            AutomationElement field = null; int looks = 0;
            Until(8000, () => {
                double y = 0; field = null; var a = page.Current.BoundingRectangle; g.Top();
                if (++looks % 6 == 0) { Knock(mine); IntPtr r9; SendMessageTimeout(mine, 0x3D, IntPtr.Zero, new IntPtr(1), 2, 300, out r9); }   // the address can be there long before the rest
                foreach (AutomationElement e in Kind(page, ControlType.Edit)) { var v = Value(e); var q = e.Current.BoundingRectangle; if (v != null && !v.Current.IsReadOnly && !q.IsEmpty && q.Top >= y && (trial || q.Top > a.Top + a.Height * 0.5)) { y = q.Top; field = e; } }
                return field != null;
            });
            if (field == null) return "no field to write in" + (g.Seen ? " (window open)" : "");
            if (Environment.GetEnvironmentVariable("FENN_QUICK_LOOK") != null) return "only looked: chat right, field there, unseen " + !g.Seen;
            var box = Value(field);
            if (Clean(box.Current.Value) != "") return "there is a draft in the field";
            string got = ""; bool pressed = false;
            Holder.Note(); Lent = true;
            try {
                AllowSetForegroundWindow(-1); LockSetForegroundWindow(2);
                Func<bool> has = () => GetForegroundWindow() == mine;
                // Fresh out of the tray the first try can get lost, and what Discord says about its cursor isn't
                // always true. The letter in the field is the proof that the keyboard writes there.
                bool listens = false;
                for (int tries = 0; tries < 5 && !listens; tries++) {
                    if (!has()) SetForegroundWindow(mine);
                    if (!Quickly(500, has)) continue;
                    field.SetFocus(); Quickly(250, () => field.Current.HasKeyboardFocus);
                    // An announcement in front of the page keeps the cursor: Esc closes it, like you would.
                    if (InDialog(mine)) { Keys(0x1B); Quickly(700, () => !InDialog(mine)); continue; }
                    if (tries > 1) Click(mine, field);
                    if (Clean(box.Current.Value) == "") Letters("x");
                    listens = Quickly(500, () => Clean(box.Current.Value) == "x") && has();
                }
                if (!listens) { if (has() && Clean(box.Current.Value) != "") { Keys(0x11, 0x41); Keys(0x08); } return "the field did not listen (" + (has() ? "window yes" : "window no") + ", in it " + Clean(box.Current.Value).Length + (dry ? "; " + Diag(page) : "") + ")"; }
                Keys(0x08); Letters(text);
                Quickly(1500, () => !has() || Same(Clean(got = box.Current.Value), text));
                // There is no Send button, only Enter. Everything is looked at once more right before it.
                if (Same(Clean(got), text) && has() && right(page) && !dry) { Keys(0x0D); pressed = true; Quickly(1500, () => Clean(box.Current.Value) == ""); }
                else if (has()) { Keys(0x11, 0x41); Keys(0x08); Quickly(400, () => Clean(box.Current.Value) == ""); }
            } finally { Lent = false; Quick.Back(); }
            if (dry) return "dry run, text there exactly " + (Clean(got) == text) + ", apart from emoji " + Same(Clean(got), text) + ", field empty again " + (Clean(box.Current.Value) == "") + ", unseen " + !g.Seen;
            if (!pressed) return "the text did not arrive";
            done = true;
            Quick.Say("delivered|ok"); Thread.Sleep(1500);
            return "";
        } finally {
            // The link also makes Discord come forward, a moment later: only after that it goes back to its place.
            while (since.ElapsedMilliseconds < 1800) Thread.Sleep(50);
            if (g != null) g.Leave(!done && !dry);
        }
    }

    /// The direct chats in Discord's own list: number and name. Only while it runs; its window opens unseen for it.
    public static void DiscordList() {
        ThreadPool.QueueUserWorkItem(x => { lock (one) {
            Guest g = null; IntPtr h = DiscordWindow(); bool hidden = h != IntPtr.Zero && !IsWindowVisible(h), small = h != IntPtr.Zero && IsIconic(h);
            try {
                if (h == IntPtr.Zero) { Quick.Say("dc|none"); return; }
                g = new Guest(h) { Hide = true };
                // Out of the tray it has to come by itself, or it doesn't draw anything.
                if (hidden) Process.Start(new ProcessStartInfo("discord://-/channels/@me") { UseShellExecute = true }); else if (small) ShowWindow(h, 4);
                List<AutomationElement> found = null;
                var page = Page(() => h, y => g, 9000, root => { found = Kind(root, ControlType.Hyperlink).Cast<AutomationElement>().Where(l => { var v = Value(l); return v != null && System.Text.RegularExpressions.Regex.IsMatch(v.Current.Value ?? "", @"/channels/@me/\d+$"); }).ToList(); return found.Count > 0; });
                if (page == null) { Quick.Say("dc|none"); return; }
                Quick.Say("dc|rows|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\x1e", found.Select(l => Value(l).Current.Value.Split('/').Last() + "\x1f" + l.Current.Name)))));
            } catch (Exception e) { Quick.Say("dc|none|" + e.GetType().Name); }
            finally { if (g != null) g.Leave(false); LockSetForegroundWindow(2); }
        } });
    }

    static bool Quickly(int ms, Func<bool> ok) { var w = Stopwatch.StartNew(); while (!ok()) { if (w.ElapsedMilliseconds > ms) return false; Thread.Sleep(12); } return true; }
    static List<AutomationElement> Beside(AutomationElement root, AutomationElement field) {
        var r = field.Current.BoundingRectangle; var o = new List<AutomationElement>();
        foreach (AutomationElement b in Kind(root, ControlType.Button)) { var q = b.Current.BoundingRectangle; if (!q.IsEmpty && q.Left > r.Right - 12 && q.Top < r.Bottom + 30 && q.Bottom > r.Bottom - 50) o.Add(b); }
        return o;
    }

    static string TelegramApp(string name, string exe, string text) {
        IntPtr win;
        var g = TelegramUnseen(exe, true, out win); bool done = false;
        if (g == null) return "it did not open";
        try {
            var root = AutomationElement.FromHandle(win);
            AutomationElement row = null, before = null; int same = 0;
            Until(9000, () => {
                same = 0; before = null; row = null;
                foreach (var r in Telegram.Rows(root)) {
                    object s; if (r.TryGetCurrentPattern(SelectionItemPattern.Pattern, out s) && ((SelectionItemPattern)s).Current.IsSelected) before = r;
                    if (Telegram.Name(r) == name) { same++; row = r; }
                }
                return same > 0;
            });
            if (same != 1) return same == 0 ? "the chat is not in its list" : "several chats of that name";
            if (!Press(row)) return "the chat could not be opened";
            object sel;
            if (!row.TryGetCurrentPattern(SelectionItemPattern.Pattern, out sel) || !Until(3000, () => ((SelectionItemPattern)sel).Current.IsSelected && Telegram.Name(row) == name)) return "not sure about the chat";
            Thread.Sleep(200);
            AutomationElement field = null; string draft = null;
            Until(3000, () => {   // the lowest field; the others are for searching
                double y = 0; field = null;
                foreach (AutomationElement e in Kind(root, ControlType.Edit)) { var v = Value(e); var q = e.Current.BoundingRectangle; if (v != null && !v.Current.IsReadOnly && !q.IsEmpty && q.Top >= y) { y = q.Top; field = e; } }
                var all = root.Current.BoundingRectangle;
                if (field != null && y < all.Top + all.Height * 0.5) field = null;
                return field != null;
            });
            if (field == null) return "no field to write in";
            var box = Value(field); draft = box.Current.Value;
            var mic = End(root, field); string idle = mic == null ? "" : mic.Current.Name;
            box.SetValue(text);
            AutomationElement send = null;
            // The same place holds the microphone until there is text: pressed only once it changed.
            bool ready = Until(2500, () => Same(box.Current.Value, text) && (send = End(root, field)) != null && (Plain(draft) != "" || send.Current.Name != idle));
            if (!ready || !((SelectionItemPattern)sel).Current.IsSelected) { box.SetValue(draft ?? ""); return "no Send button"; }
            if (dry) { string b = send.Current.Name; box.SetValue(draft ?? ""); if (before != null) Press(before); return "dry run, would press '" + b + "' instead of '" + idle + "', field empty again " + (Plain(box.Current.Value) == Plain(draft)); }
            if (!Press(send)) { box.SetValue(draft ?? ""); return "Send could not be pressed"; }
            done = true;
            Until(4000, () => !Same(box.Current.Value, text));
            if (Plain(draft) != "") box.SetValue(draft);
            Thread.Sleep(500);
            if (before != null) Press(before);   // the chat that was open before
            return null;
        } finally { g.Leave(!done && !dry); }
    }
}

// An answer from the bubble that an unseen app has to send: for that moment a window of ours, one point small and
// invisible, has the front. Afterwards the window that had the keyboard before gets it back.
sealed class Holder : Window {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    static Holder one; static IntPtr mine, back;
    public static bool On { get { return back != IntPtr.Zero; } }
    Holder() { WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Opacity = 0; Width = Height = 1; Left = Top = 0; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; }
    public static void Take(IntPtr from) {
        if (one == null) { one = new Holder(); mine = new WindowInteropHelper(one).EnsureHandle(); }
        back = from; one.Show(); Quick.Fore(mine);
    }
    /// The keyboard is about to be lent: if you went somewhere else by now, it returns to there.
    public static void Note() { var f = GetForegroundWindow(); if (On && f != mine && f != IntPtr.Zero && !Courier.IsGuest(f)) back = f; }
    public static void Give() {
        if (!On) return;
        IntPtr f = GetForegroundWindow(), to = back; back = IntPtr.Zero;
        if ((f == mine || f == IntPtr.Zero || Courier.IsGuest(f)) && IsWindow(to)) Quick.Fore(to);
        one.Hide();
    }
}

// What the plugin's own windows share: colours for light and dark, text, buttons, round corners.
abstract class Pane : Window {
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
    protected readonly bool dark; protected readonly Color back, card, ink, soft, line, blue = UI.Hex("#2E7BF6");
    protected Pane(bool dark, string title, double w, double h) {
        this.dark = dark;
        back = dark ? UI.Hex("#1C1C1F") : UI.Hex("#F3F3F5"); card = dark ? UI.Hex("#2A2A2E") : Colors.White; ink = dark ? Colors.White : UI.Hex("#1B1B1F");
        soft = dark ? Color.FromArgb(0xA6, 255, 255, 255) : Color.FromArgb(0x99, 20, 20, 28); line = dark ? Color.FromArgb(0x1C, 255, 255, 255) : Color.FromArgb(0x16, 0, 0, 0);
        Title = title; Width = w; Height = h; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UI.Brush(back); ShowInTaskbar = true; UseLayoutRounding = true; FontFamily = UI.Font;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        SourceInitialized += (s, e) => { int round = 2; DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, 4); };
        MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
        if (Quick.Testing) { WindowStartupLocation = WindowStartupLocation.Manual; Left = -6000; Top = 0; ShowActivated = false; ShowInTaskbar = false; }
        shown = this;
    }
    /// In front of everything, with the keyboard. It is opened from Fenn, so Windows would rather only blink in the taskbar.
    public void Forward() {
        if (Quick.Testing && Environment.GetEnvironmentVariable("FENN_QUICK_FRONT") == null) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Topmost = true; Activate(); Quick.Fore(new WindowInteropHelper(this).Handle); Activate();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; t.Tick += (s, e) => { t.Stop(); Topmost = false; }; t.Start();
    }
    // For the tests only: presses what carries this text and fills the fields, without the real mouse and keyboard.
    static Pane shown;
    static IEnumerable<DependencyObject> Inside(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); yield return c; foreach (var x in Inside(c)) yield return x; } }
    public static void Press(string text) {
        var t = Inside(shown).OfType<TextBlock>().LastOrDefault(x => x.Text == text && x.IsVisible && x.Opacity > 0); DependencyObject b = t;
        while (b != null && !(b is FrameworkElement && ((FrameworkElement)b).Cursor == Cursors.Hand)) b = VisualTreeHelper.GetParent(b);
        var e = b as UIElement; if (e == null) { Quick.Say("nothing to press|" + Quick.E64(text)); return; }
        e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
    }
    public static void Fill(int n, string text) { var c = Inside(shown).OfType<System.Windows.Controls.Control>().Where(x => x.IsHitTestVisible && (x is TextBox || x is PasswordBox)).ElementAt(n); if (c is TextBox) ((TextBox)c).Text = text; else ((PasswordBox)c).Password = text; }
    protected TextBlock Say(string t, double size, FontWeight w, Color c, double width, TextAlignment a) { var x = UI.Text(t, size, w, c); x.TextWrapping = TextWrapping.Wrap; x.Width = width; x.TextAlignment = a; if (size > 17) x.FontFamily = UI.Big; x.LineHeight = size * 1.36; return x; }
    protected Border Button(string t, bool main, Action a) {
        var x = UI.Text(t, 13.5, FontWeights.SemiBold, main ? Colors.White : ink); x.HorizontalAlignment = HorizontalAlignment.Center; x.VerticalAlignment = VerticalAlignment.Center;
        var b = new Border { MinWidth = 104, Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(18, 0, 18, 1), Background = UI.Brush(main ? blue : dark ? Color.FromArgb(0x1F, 255, 255, 255) : Color.FromArgb(0x12, 0, 0, 0)), Cursor = Cursors.Hand, Child = x };
        b.MouseEnter += (s, e) => b.Opacity = 0.86; b.MouseLeave += (s, e) => b.Opacity = 1;
        b.MouseLeftButtonDown += (s, e) => e.Handled = true; b.MouseLeftButtonUp += (s, e) => { e.Handled = true; a(); };
        return b;
    }
    protected TextBlock Link(string t, Action a) { var x = UI.Text(t, 13, FontWeights.Normal, blue); x.IsHitTestVisible = true; x.Background = Brushes.Transparent; x.Cursor = Cursors.Hand; x.MouseLeftButtonDown += (s, e) => e.Handled = true; x.MouseLeftButtonUp += (s, e) => { e.Handled = true; a(); }; return x; }
    protected static double Ease(double x) { x = Math.Max(0, Math.Min(1, x)); return x * x * (3 - 2 * x); }
    /// 0 to 1 between two moments, softly; for things that arrive, a little past 1 and back.
    protected static double Pop(double t, double from, double time) { double x = Math.Max(0, Math.Min(1, (t - from) / time)); return x >= 1 ? 1 : 1 - Math.Exp(-6.2 * x) * Math.Cos(5.2 * x); }
}

// The welcome window, shown once after the plugin is installed (and again from Options). A few pages with
// small moving pictures of what the plugin does, and the choices worth making first. Everything is drawn here.
// in:  welcome|dark 0/1|style|shortcut|b64 shortcuts|beeper: no/here/on|way: beeper/login/native|banners 0/1|discord: no/off/on|logged in to Telegram, WhatsApp, Discord, Instagram, Messenger, Slack, like 010000|
//      an update 0/1|sounds 0/1|Windows' sounds muted 0/1|ringing 0/1|b64 sound names|which one     wstate|on/off/wait/here|b64 text     wlogin|network|0/1
// out: w|style|x  w|key|x  w|way|x  w|connect  w|getbeeper  w|login|network  w|banners|0/1  w|discord|0/1  w|sound|0/1  w|tone|n  w|winsound|0/1  w|calls|0/1  w|try  w|done
sealed class Welcome : Pane {
    const double W = 880, H = 660, Foot = 74, StageW = 700, StageH = 268;
    static Welcome open;
    public static void Open(string[] f) {
        if (open != null) { open.Forward(); return; }
        open = new Welcome(f); open.Closed += (s, e) => { open = null; };
        open.Show(); open.Forward();
    }
    public static void State(string s, string text) { if (open != null) open.Beeper(s, text); }

    string logged; bool update, sounds, winMuted, calls; string[] tones; int tone; string style, key, beeper, way, discord; bool banners; readonly string[] keys;
    readonly Canvas root = new Canvas(), hero = new Canvas(); readonly Border foot = new Border();
    readonly List<Page> pages = new List<Page>(); int at; readonly Spring slide = new Spring(0, 0.46, 1), heroOut = new Spring(0, 0.5, 1);
    readonly StackPanel dots = new StackPanel { Orientation = Orientation.Horizontal };
    Border next, prev; TextBlock nextText, skip; readonly Stopwatch clock = Stopwatch.StartNew(); double last;
    sealed class Page { public Canvas Root; public Action<double> Move; public double Since; public string Next = "Continue"; }

    Welcome(string[] f) : base(f[1] == "1", "Welcome to Notifications", W, H) {
        style = f[2]; key = f[3]; keys = Quick.D64(f[4]).Split('\x1e'); beeper = f[5]; way = f[6]; banners = f[7] == "1"; discord = f[8]; logged = f[9]; update = f[10] == "1"; sounds = f[11] == "1"; winMuted = f[12] == "1"; calls = f[13] == "1"; tones = Quick.D64(f[14]).Split('\x1e'); tone = int.Parse(f[15]);
        Content = root;
        PreviewKeyDown += (s, e) => {
            if (e.Key == Key.Escape) { Finish(); e.Handled = true; }
            else if (e.Key == Key.Right || e.Key == Key.Enter) { Go(at + 1); e.Handled = true; }
            else if (e.Key == Key.Left) { Go(at - 1); e.Handled = true; }
        };
        Hero(); Island(); Looks(); Sounds(); Search(); Sending(); More(); Last();
        Bottom(); Draw(0);
        EventHandler frame = (s, e) => { double t = clock.Elapsed.TotalSeconds; Draw(Math.Min(0.05, t - last)); last = t; };
        CompositionTarget.Rendering += frame;
        Closed += (s, e) => { CompositionTarget.Rendering -= frame; if (!told) Quick.Say("w|done"); };
    }
    bool told;
    void Finish() { if (!told) { told = true; Quick.Say("w|done"); } Close(); }

    // ---- moving between the pages ----------------------------------------------
    public void Go(int i) {
        if (i < 0) return;
        if (i >= pages.Count) { Finish(); return; }
        at = i; slide.To = i; heroOut.To = i == 0 ? 0 : 1; pages[i].Since = clock.Elapsed.TotalSeconds;
        nextText.Text = pages[i].Next;
        for (int k = 0; k < dots.Children.Count; k++) ((Ellipse)dots.Children[k]).Fill = UI.Brush(k == i - 1 ? ink : Color.FromArgb(0x33, ink.R, ink.G, ink.B));
        prev.Visibility = i > 1 ? Visibility.Visible : Visibility.Hidden; skip.Visibility = i < pages.Count - 1 ? Visibility.Visible : Visibility.Hidden;
    }
    void Draw(double dt) {
        slide.Step(dt); heroOut.Step(dt);
        double t = clock.Elapsed.TotalSeconds;
        for (int i = 0; i < pages.Count; i++) {
            double d = i - slide.X, o = Math.Max(0, 1 - Math.Abs(d) * 1.9);
            var p = pages[i]; p.Root.Visibility = o > 0.004 ? Visibility.Visible : Visibility.Collapsed;
            if (o <= 0.004) continue;
            p.Root.Opacity = o; Canvas.SetLeft(p.Root, i == 0 ? 0 : d * 130);
            if (p.Move != null) p.Move(t - p.Since);
        }
        double h = Math.Max(0, Math.Min(1, heroOut.X));
        hero.Opacity = 1 - h; hero.Visibility = h > 0.996 ? Visibility.Collapsed : Visibility.Visible;
        foot.Opacity = h; foot.IsHitTestVisible = h > 0.5;
        if (hero.Visibility == Visibility.Visible) Drift(hero, t);
    }
    /// A still picture of a page at a moment, for the tests: nothing appears on the screen.
    public static void Pictures(string[] f, string dir) {
        var w = new Welcome(f); w.root.Width = W; w.root.Height = H; w.root.Background = w.Background;
        for (int i = 0; i < w.pages.Count; i++) foreach (double t in new[] { 1.5, 3.6 }) {
            w.Go(i); w.slide.Jump(i); w.heroOut.Jump(i == 0 ? 0 : 1); w.Draw(0); if (w.pages[i].Move != null) w.pages[i].Move(t); if (i == 0) w.Drift(w.hero, t);
            w.root.Measure(new Size(W, H)); w.root.Arrange(new Rect(0, 0, W, H)); w.root.UpdateLayout(); if (w.pages[i].Move != null) w.pages[i].Move(t); w.root.UpdateLayout();
            var b = new RenderTargetBitmap((int)W, (int)H, 96, 96, PixelFormats.Pbgra32); b.Render(w.root);
            var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var s = File.Create(System.IO.Path.Combine(dir, (w.dark ? "dark" : "light") + i + (t < 2 ? "a" : "b") + ".png"))) e.Save(s);
        }
        Quick.Say("pictures|" + w.pages.Count);
    }

    // ---- small things -------------------------------------------------------------
    Page NewPage(string title, string words) {
        var p = new Page { Root = new Canvas { Width = W, Height = H - Foot } };
        if (title != null) {
            UI.Put(p.Root, Say(title, 28, FontWeights.Bold, ink, W, TextAlignment.Center), 0, 44);
            UI.Put(p.Root, Say(words, 14.5, FontWeights.Normal, soft, 600, TextAlignment.Center), (W - 600) / 2, 90);
        }
        pages.Add(p); root.Children.Add(p.Root); return p;
    }
    void Bottom() {
        foot.Width = W; foot.Height = Foot; foot.BorderBrush = UI.Brush(line); foot.BorderThickness = new Thickness(0, 1, 0, 0); foot.Background = UI.Brush(back);
        var c = new Canvas(); foot.Child = c; UI.Put(root, foot, 0, H - Foot);
        skip = Link("Skip", Finish); UI.Put(c, skip, 30, 27);
        next = Button("Continue", true, () => Go(at + 1)); nextText = (TextBlock)next.Child; Canvas.SetRight(next, 26); Canvas.SetTop(next, 18); c.Children.Add(next);
        prev = Button("Back", false, () => Go(at - 1)); Canvas.SetRight(prev, 142); Canvas.SetTop(prev, 18); c.Children.Add(prev); c.Width = W;
        for (int i = 1; i < pages.Count; i++) dots.Children.Add(new Ellipse { Width = 7, Height = 7, Margin = new Thickness(4, 0, 4, 0) });
        UI.Put(c, dots, W / 2 - (pages.Count - 1) * 7.5, 33);
        Go(0);
    }

    // Soft clouds of colour that drift. Ours, in the colours of a morning sky.
    static readonly string[] sky = { "#FF8A5C", "#FFC46B", "#5B7CFA", "#8E5BEF", "#36B6E8", "#F2689A", "#3E57D8" };
    void Clouds(Canvas on, double w, double h, string ground, double size) {
        on.Width = w; on.Height = h; on.ClipToBounds = true; on.Background = UI.Brush(UI.Hex(ground));
        for (int i = 0; i < sky.Length; i++) {
            var c = UI.Hex(sky[i]); double d = size * (0.8 + 0.12 * i);
            on.Children.Add(new Ellipse { Width = d, Height = d * 0.8, Tag = i, IsHitTestVisible = false, Fill = new RadialGradientBrush(new GradientStopCollection { new GradientStop(Color.FromArgb(0xE6, c.R, c.G, c.B), 0), new GradientStop(Color.FromArgb(0x80, c.R, c.G, c.B), 0.45), new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1) }) });
        }
    }
    void Drift(Canvas on, double t) {
        foreach (var e in on.Children.OfType<Ellipse>()) if (e.Tag is int) {
            int i = (int)e.Tag; double a = i * 2.4;
            Canvas.SetLeft(e, on.Width * (0.5 + 0.46 * Math.Cos(a + t * (0.05 + 0.011 * i))) - e.Width / 2); Canvas.SetTop(e, on.Height * (0.5 + 0.48 * Math.Sin(a * 1.7 + t * (0.06 + 0.009 * i))) - e.Height / 2);
        }
    }
    /// The little screen the previews play on.
    Canvas Stage(Page p, double y, double w, double h) {
        var s = new Canvas(); Clouds(s, w, h, "#2B3C8F", h * 2.1); s.ClipToBounds = false; s.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 24, 24); Drift(s, 20);
        UI.Put(p.Root, s, (W - w) / 2, y); return s;
    }
    static Border Glass(double w, double h, double r, string look) {
        Brush b = look == "solid" ? (Brush)UI.Brush(Colors.Black) : look == "tinted" ? (Brush)UI.Brush(Color.FromArgb(0xC4, 0x16, 0x17, 0x20)) :
            new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromArgb(0xD8, 8, 8, 14), 0), new GradientStop(Color.FromArgb(0x66, 14, 14, 24), 1) }, 90);
        return new Border { Width = w, Height = h, CornerRadius = new CornerRadius(r), Background = b, BorderThickness = new Thickness(look == "solid" ? 0 : 1),
            BorderBrush = new LinearGradientBrush(Color.FromArgb(look == "glass" ? (byte)0x50 : (byte)0x22, 255, 255, 255), Color.FromArgb(look == "glass" ? (byte)0xC0 : (byte)0x3A, 255, 255, 255), 90) };
    }
    static FrameworkElement Face(string letters, int tone, double d, string net) {
        var g = new Canvas { Width = d, Height = d }; var c = UI.Tones[tone];
        g.Children.Add(new Ellipse { Width = d, Height = d, Fill = new LinearGradientBrush(Color.FromRgb((byte)Math.Min(255, c.R + 40), (byte)Math.Min(255, c.G + 40), (byte)Math.Min(255, c.B + 40)), c, 90) });
        var t = UI.Text(letters, d * 0.38, FontWeights.SemiBold, Colors.White); t.Width = d; t.TextAlignment = TextAlignment.Center; UI.Put(g, t, 0, d * 0.23);
        if (net != null) UI.Put(g, Icons.Badge(net, d * 0.44), d * 0.62, d * 0.62);
        return g;
    }

    // ---- the pages ----------------------------------------------------------------
    void Hero() {
        var p = NewPage(null, null); p.Root.Height = H;
        root.Children.Insert(0, hero); Clouds(hero, W, H, "#1E2E86", 620);
        var g = new LinearGradientBrush(new GradientStopCollection { new GradientStop(UI.Hex("#D9F1FF"), 0), new GradientStop(UI.Hex("#FFFFFF"), 0.45), new GradientStop(UI.Hex("#FFE9C9"), 1) }, 0);
        var a = Say(update ? "Notifications," : "Your messages,", 50, FontWeights.Bold, Colors.White, W, TextAlignment.Center); a.Foreground = g; var b = Say(update ? "all new." : "right in the island.", 50, FontWeights.Bold, Colors.White, W, TextAlignment.Center); b.Foreground = g;
        var c = Say(update ? "What\u2019s new in Notifications for Fenn" : "Welcome to Notifications for Fenn", 17, FontWeights.Normal, Color.FromArgb(0xD0, 255, 255, 255), W, TextAlignment.Center);
        UI.Put(p.Root, a, 0, 218); UI.Put(p.Root, b, 0, 282); UI.Put(p.Root, c, 0, 366);
        var go = new Grid { Width = 52, Height = 52, Cursor = Cursors.Hand, Background = Brushes.Transparent }; go.Children.Add(new Ellipse { Fill = UI.Brush(Color.FromArgb(0x3A, 255, 255, 255)), Stroke = UI.Brush(Color.FromArgb(0x70, 255, 255, 255)), StrokeThickness = 1 });
        var arrow = UI.Text("\uE72A", 19, FontWeights.Normal, Colors.White); arrow.FontFamily = UI.Glyphs; arrow.HorizontalAlignment = HorizontalAlignment.Center; arrow.VerticalAlignment = VerticalAlignment.Center; go.Children.Add(arrow);
        go.MouseLeftButtonDown += (s, e) => e.Handled = true; go.MouseLeftButtonUp += (s, e) => { e.Handled = true; Go(1); };
        var word = Say(update ? "See what\u2019s new" : "Get started", 13, FontWeights.SemiBold, Colors.White, W, TextAlignment.Center); UI.Put(p.Root, go, W / 2 - 26, 520); UI.Put(p.Root, word, 0, 582);
        p.Move = t => { double x = Ease(t / 0.9), y = Ease((t - 0.25) / 0.9), z = Ease((t - 0.6) / 0.9); a.Opacity = x; b.Opacity = y; c.Opacity = z; go.Opacity = word.Opacity = Ease((t - 1.0) / 0.8); Canvas.SetTop(a, 230 - 12 * x); Canvas.SetTop(b, 294 - 12 * y); };
    }

    void Island() {
        var p = NewPage("Messages drop out of the island", "Every notification lands at the top of your screen, not in the corner. Click it to open the chat, or point at it and answer right there, without leaving what you do.");
        var s = Stage(p, 160, StageW, StageH);
        var b = Glass(150, 30, 15, "solid"); var c = new Canvas { ClipToBounds = false }; var hold = new Canvas(); hold.Children.Add(c); b.Child = hold; s.Children.Add(b);
        var face = Face("AK", 6, 46, "WhatsApp"); var n = UI.Text("Anna", 15, FontWeights.SemiBold, Colors.White); var m = UI.Text("Are we still on for tonight? \u2728", 14, FontWeights.Normal, Color.FromArgb(0xE0, 255, 255, 255)); var tm = UI.Text("now", 12, FontWeights.Normal, UI.Dim);
        UI.Put(c, face, 13, 13); UI.Put(c, n, 73, 14); UI.Put(c, m, 73, 36); UI.Put(c, tm, 362, 15);
        var box = new Border { Width = 344, Height = 32, CornerRadius = new CornerRadius(16), Background = UI.Brush(Color.FromArgb(0x26, 255, 255, 255)) }; var typed = UI.Text("", 13.5, FontWeights.Normal, Colors.White); typed.Margin = new Thickness(14, 6, 0, 0); box.Child = typed;
        var up = new Grid { Width = 32, Height = 32 }; up.Children.Add(new Ellipse { Fill = UI.Brush(blue) }); var ar = UI.Text("\uE74A", 14, FontWeights.Normal, Colors.White); ar.FontFamily = UI.Glyphs; ar.HorizontalAlignment = HorizontalAlignment.Center; ar.VerticalAlignment = VerticalAlignment.Center; up.Children.Add(ar);
        UI.Put(c, box, 13, 78); UI.Put(c, up, 365, 78);
        const string reply = "Of course! See you at 8";
        p.Move = t0 => {
            double t = t0 % 8.2; Drift(s, 20 + t0 * 3);
            double a = Pop(t, 0.5, 1.0) - Ease((t - 7.3) / 0.45), r = Ease((t - 2.1) / 0.45) * (1 - Ease((t - 6.6) / 0.4)); if (a < 0) a = 0;
            double w = 150 + 260 * a, h = 30 + 42 * a + 48 * r; b.Width = w; b.Height = h; b.CornerRadius = new CornerRadius(Math.Min(h / 2, 15 + 11 * a)); Canvas.SetLeft(b, (StageW - w) / 2); Canvas.SetTop(b, 12);
            hold.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, w), Math.Max(0, h)), 24, 24); Canvas.SetLeft(c, (w - 410) / 2);
            c.Opacity = Ease((a - 0.55) / 0.4); box.Opacity = up.Opacity = Ease((r - 0.4) / 0.6);
            int k = (int)Math.Max(0, Math.Min(reply.Length, (t - 2.9) * 13)); bool sent = t > 5.5; typed.Text = sent ? "Sent" : k == 0 ? "Reply" : reply.Substring(0, k); typed.Opacity = k == 0 || sent ? 0.6 : 1; up.Opacity *= k > 0 && !sent ? 1 : 0.5;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center }; row.Children.Add(Switch(banners, v => { banners = v; Quick.Say("w|banners|" + (v ? 1 : 0)); }));
        var q = UI.Text("Hide Windows\u2019 own pop-ups, so nothing shows twice", 14, FontWeights.Normal, ink); q.Margin = new Thickness(12, 1, 0, 0); row.Children.Add(q);
        var g = new Grid { Width = W }; g.Children.Add(row); UI.Put(p.Root, g, 0, 462);
        UI.Put(p.Root, Say("You can switch this off again under Options. They still go to Windows\u2019 notification center.", 12, FontWeights.Normal, soft, W, TextAlignment.Center), 0, 494);
    }
    Border Switch(bool on, Action<bool> set) { Action<bool> no; return Switch(on, set, out no); }
    Border Switch(bool on, Action<bool> set, out Action<bool> show) {
        var knob = new Ellipse { Width = 18, Height = 18, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(on ? 19 : 3, 0, 0, 0) };
        var b = new Border { Width = 40, Height = 24, CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand, Child = knob }; bool v = on;
        Action paint = () => { b.Background = UI.Brush(v ? UI.Hex("#34C267") : dark ? Color.FromArgb(0x40, 255, 255, 255) : Color.FromArgb(0x30, 0, 0, 0)); knob.Margin = new Thickness(v ? 19 : 3, 0, 0, 0); }; paint();
        b.MouseLeftButtonDown += (s, e) => e.Handled = true; b.MouseLeftButtonUp += (s, e) => { e.Handled = true; v = !v; paint(); set(v); };
        show = x => { v = x; paint(); };
        return b;
    }

    void Looks() {
        var p = NewPage("Choose your look", "The bubble and the search bar both follow it. You can change it any time.");
        string[] ids = { "tinted", "glass", "solid" }, names = { "Tinted", "Glass", "Solid" }, words = { "Soft, dark and frosted", "Clear, bends what\u2019s behind it", "True black, calm and simple" };
        var frames = new List<Border>(); var labels = new List<TextBlock>(); Action paint = () => { for (int i = 0; i < 3; i++) { bool on = ids[i] == style; frames[i].BorderBrush = UI.Brush(on ? blue : Colors.Transparent); labels[i].Foreground = UI.Brush(on ? blue : ink); } };
        for (int i = 0; i < 3; i++) {
            int k = i; double x = 70 + i * 252; var c = new Canvas(); Clouds(c, 224, 196, "#2B3C8F", 420); c.ClipToBounds = false; c.Clip = new RectangleGeometry(new Rect(0, 0, 224, 196), 18, 18); Drift(c, 11);
            // Something behind it, so the glass has something to show.
            for (int j = 0; j < 7; j++) UI.Put(c, new Rectangle { Width = 60 + (j * 37) % 90, Height = 7, RadiusX = 3.5, RadiusY = 3.5, Fill = UI.Brush(Color.FromArgb(0x70, 255, 255, 255)) }, 18 + (j % 2) * 8, 30 + j * 20);
            var b = Glass(196, 58, 20, ids[i]);
            if (ids[i] == "tinted") b.Background = UI.Brush(Color.FromArgb(0xEA, 0x2A, 0x2B, 0x44));
            var inside = new Canvas(); UI.Put(inside, Face("AK", 6, 34, "WhatsApp"), 11, 11); UI.Put(inside, UI.Text("Anna", 12.5, FontWeights.SemiBold, Colors.White), 56, 11); UI.Put(inside, UI.Text("See you tonight?", 12, FontWeights.Normal, Color.FromArgb(0xD8, 255, 255, 255)), 56, 29); b.Child = inside;
            UI.Put(c, b, 14, 66);
            var f = new Border { Width = 236, Height = 208, CornerRadius = new CornerRadius(24), BorderThickness = new Thickness(3), Padding = new Thickness(3), Child = c, Cursor = Cursors.Hand, Background = Brushes.Transparent };
            f.MouseLeftButtonDown += (s, e) => e.Handled = true; f.MouseLeftButtonUp += (s, e) => { e.Handled = true; style = ids[k]; paint(); Quick.Say("w|style|" + style); };
            frames.Add(f); UI.Put(p.Root, f, x, 178);
            var n = Say(names[i], 15, FontWeights.SemiBold, ink, 236, TextAlignment.Center); labels.Add(n); UI.Put(p.Root, n, x, 398); UI.Put(p.Root, Say(words[i], 12.5, FontWeights.Normal, soft, 236, TextAlignment.Center), x, 422);
        }
        paint();
        UI.Put(p.Root, Say("Glass needs Windows 11 and uses a little more of the graphics card. Solid saves the most power.", 12, FontWeights.Normal, soft, W, TextAlignment.Center), 0, 494);
    }

    void Search() {
        var p = NewPage("Find anyone, write to anyone", "One shortcut opens a search over your chats, from all your apps. Enter opens the chat, Tab writes a message.");
        var s = Stage(p, 160, StageW, StageH);
        var bar = Glass(430, 46, 23, "glass"); var bc = new Canvas(); bar.Child = bc; var mag = UI.Text("\uE721", 15, FontWeights.Normal, UI.Dim); mag.FontFamily = UI.Glyphs; UI.Put(bc, mag, 18, 15); var q = UI.Text("", 17, FontWeights.Normal, Colors.White); UI.Put(bc, q, 46, 11);
        var caret = new Rectangle { Width = 2, Height = 21, RadiusX = 1, RadiusY = 1, Fill = Brushes.White }; UI.Put(bc, caret, 46, 12);
        var list = Glass(430, 176, 22, "tinted"); var lc = new Canvas(); list.Child = lc; var plate = new Border { Width = 414, Height = 40, CornerRadius = new CornerRadius(13), Background = UI.Brush(Color.FromArgb(0x2C, 255, 255, 255)) }; UI.Put(lc, plate, 7, 7);
        string[][] all = { new[] { "Stephen Hill", "Discord", "SH", "5" }, new[] { "Holiday crew", "Telegram", "HC", "0" }, new[] { "Mum", "WhatsApp", "M", "6" }, new[] { "Stella Moore", "Instagram", "SM", "2" } };
        var rows = new List<Canvas>();
        foreach (var r in all) { var c = new Canvas { Width = 414, Height = 40 }; UI.Put(c, Face(r[2], int.Parse(r[3]), 28, r[1]), 9, 6); UI.Put(c, UI.Text(r[0], 13.5, FontWeights.SemiBold, Colors.White), 50, 4); UI.Put(c, UI.Text(r[1], 11.5, FontWeights.Normal, UI.Dim), 50, 21); rows.Add(c); UI.Put(lc, c, 7, 7); }
        UI.Put(s, list, (StageW - 430) / 2, 74); UI.Put(s, bar, (StageW - 430) / 2, 18);
        p.Move = t0 => {
            double t = t0 % 7.4; Drift(s, 60 + t0 * 3); const string word = "ste";
            double a = Pop(t, 0.35, 0.9), away = Ease((t - 6.7) / 0.4), li = Ease((t - 0.75) / 0.4); double w = 150 + 280 * a - 280 * away, h = 28 + 18 * Math.Min(1, a);
            bar.Width = Math.Max(20, w); bar.Height = h; bar.CornerRadius = new CornerRadius(h / 2); Canvas.SetLeft(bar, (StageW - bar.Width) / 2); Canvas.SetTop(bar, 4 + 14 * a - 14 * away); bar.Opacity = Ease(t / 0.3) * (1 - Ease((t - 6.95) / 0.35)); bc.Opacity = li * (1 - away);
            int k = (int)Math.Max(0, Math.Min(3, (t - 2.2) * 5)); q.Text = k == 0 ? "Search chats" : word.Substring(0, k); q.Opacity = k == 0 ? 0.5 : 1; Canvas.SetLeft(caret, 46 + (k == 0 ? 0 : UI.Width(q.Text, 17, FontWeights.Normal) + 1)); caret.Opacity = k > 0 && t < 3.2 || Math.Sin(t * 5.5) > 0 ? 1 : 0;
            double f = Ease((t - 2.45) / 0.35); double[] y0 = { 0, 1, 2, 3 }, y1 = { 0, 1, 2, 1 };
            for (int i = 0; i < 4; i++) { Canvas.SetTop(rows[i], 7 + 40.5 * (y0[i] + (y1[i] - y0[i]) * f)); rows[i].Opacity = i == 1 || i == 2 ? 1 - Ease(f * 1.6) : 1; }
            list.Height = 176 - 81 * f; list.Opacity = li * (1 - away); Canvas.SetTop(list, 62 + 12 * li);
            Canvas.SetTop(plate, 7 + 40.5 * Ease((t - 4.2) / 0.25));
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center }; var caps = new List<Border>();
        Action paint = () => { foreach (var c in caps) { bool on = (string)c.Tag == key; c.Background = UI.Brush(on ? blue : dark ? Color.FromArgb(0x1F, 255, 255, 255) : Color.FromArgb(0x10, 0, 0, 0)); ((TextBlock)c.Child).Foreground = UI.Brush(on ? Colors.White : ink); } };
        var l = UI.Text("Shortcut", 14, FontWeights.Normal, ink); l.Margin = new Thickness(0, 5, 12, 0); row.Children.Add(l);
        foreach (var k in keys) { var c = new Border { Tag = k, Height = 30, CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 5, 12, 0), Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand, Child = UI.Text(k, 13, FontWeights.SemiBold, ink) }; c.MouseLeftButtonDown += (o, e) => e.Handled = true; c.MouseLeftButtonUp += (o, e) => { e.Handled = true; key = (string)c.Tag; paint(); Quick.Say("w|key|" + key); }; caps.Add(c); row.Children.Add(c); }
        paint(); var g = new Grid { Width = W }; g.Children.Add(row); UI.Put(p.Root, g, 0, 458);
        keyNote = Say("", 12, FontWeights.Normal, soft, W, TextAlignment.Center); UI.Put(p.Root, keyNote, 0, 498);
    }
    TextBlock keyNote;
    public static void Taken(bool taken) { if (open != null) open.keyNote.Text = taken ? open.key + " is already used by another program. Pick another one." : ""; }

    // Sounds and calls: a message that rings, and the first choices about it.
    void Sounds() {
        var p = NewPage("Make it sound like you", "Your own sound for messages, another one for each app, and a ringtone for calls.");
        var s = Stage(p, 160, StageW, 190);
        var b = Glass(330, 66, 22, "tinted"); var c = new Canvas(); b.Child = c; UI.Put(c, Face("M", 6, 40, "WhatsApp"), 12, 12); UI.Put(c, UI.Text("Mum", 14.5, FontWeights.SemiBold, Colors.White), 66, 13); UI.Put(c, UI.Text("Did you eat?", 13.5, FontWeights.Normal, Color.FromArgb(0xE0, 255, 255, 255)), 66, 34);
        var ringF = Glass(330, 66, 22, "tinted"); var rc = new Canvas(); ringF.Child = rc; UI.Put(rc, Face("SH", 5, 40, null), 12, 12); UI.Put(rc, UI.Text("Stephen Hill", 14.5, FontWeights.SemiBold, Colors.White), 66, 13); UI.Put(rc, UI.Text("Incoming call", 13.5, FontWeights.Normal, Color.FromArgb(0xE0, 255, 255, 255)), 66, 34);
        double x0 = 226; foreach (var k in new[] { new[] { "\uE778", "#FF4245" }, new[] { "\uE717", "#30D158" } }) { var g = new Grid { Width = 34, Height = 34 }; g.Children.Add(new Ellipse { Fill = UI.Brush(UI.Hex(k[1])) }); var t = UI.Text(k[0], 15, FontWeights.Normal, Colors.White); t.FontFamily = UI.Glyphs; t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; g.Children.Add(t); UI.Put(rc, g, x0, 16); x0 += 48; }
        var waves = new List<Rectangle>(); for (int i = 0; i < 31; i++) { var w = new Rectangle { Width = 5, RadiusX = 2.5, RadiusY = 2.5, Fill = UI.Brush(Color.FromArgb(0xD8, 255, 255, 255)) }; waves.Add(w); s.Children.Add(w); }
        s.Children.Add(b); s.Children.Add(ringF);
        p.Move = t0 => {
            double t = t0 % 8; Drift(s, 90 + t0 * 3); bool call = t >= 4; double u = call ? t - 4 : t;
            foreach (var q in new[] { b, ringF }) { bool on = (q == ringF) == call; double a = on ? Pop(u, 0.2, 0.9) * (1 - Ease((u - 3.5) / 0.4)) : 0; q.Opacity = Ease(a * 1.4); Canvas.SetLeft(q, (StageW - 330) / 2); Canvas.SetTop(q, -14 + 36 * a); }
            double loud = call ? Ease((u - 0.4) / 0.2) * (1 - Ease((u - 3.3) / 0.4)) : Math.Exp(-Math.Max(0, u - 0.45) * 1.7) * Ease((u - 0.35) / 0.12);
            for (int i = 0; i < waves.Count; i++) { double d = Math.Abs(i - 15) / 15.0, h = 5 + 46 * loud * (1 - d * 0.75) * (0.45 + 0.55 * Math.Abs(Math.Sin(t0 * (call ? 9 : 14) + i * 0.9))); waves[i].Height = h; Canvas.SetLeft(waves[i], StageW / 2 + (i - 15) * 11 - 2.5); Canvas.SetTop(waves[i], 140 - h / 2); }
        };
        var chips = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center }; var all = new List<Border>(); Border first = null; Action<bool> flip = null;
        Action paint = () => { for (int i = 0; i < all.Count; i++) { bool on = sounds && i == tone; all[i].Background = UI.Brush(on ? blue : dark ? Color.FromArgb(0x1F, 255, 255, 255) : Color.FromArgb(0x10, 0, 0, 0)); ((TextBlock)all[i].Child).Foreground = UI.Brush(on ? Colors.White : ink); } };
        for (int i = 0; i < tones.Length; i++) { int k = i; string name = tones[i].Length > 16 ? tones[i].Substring(0, 15) + "\u2026" : tones[i]; var c1 = new Border { Height = 30, CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 5, 12, 0), Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand, Child = UI.Text(name, 13, FontWeights.SemiBold, ink) }; c1.MouseLeftButtonDown += (o, e) => e.Handled = true; c1.MouseLeftButtonUp += (o, e) => { e.Handled = true; tone = k; sounds = true; flip(true); paint(); Quick.Say("w|tone|" + k); }; all.Add(c1); chips.Children.Add(c1); }
        var g0 = new Grid { Width = W }; g0.Children.Add(chips); UI.Put(p.Root, g0, 0, 366); paint();
        first = Line(p, 410, "Play a sound with each message", sounds, v => { sounds = v; paint(); Quick.Say("w|sound|" + (v ? 1 : 0)); }, out flip); Action<bool> no;
        Line(p, 442, "Mute Windows\u2019 own notification sounds", winMuted, v => { winMuted = v; Quick.Say("w|winsound|" + (v ? 1 : 0)); }, out no);
        Line(p, 474, "Ring for incoming calls", calls, v => { calls = v; Quick.Say("w|calls|" + (v ? 1 : 0)); }, out no);
        UI.Put(p.Root, Say("Your own MP3 or WAV: drop the file on the plugin\u2019s page in Fenn, in the Sounds or Calls tab.", 12, FontWeights.Normal, soft, W, TextAlignment.Center), 0, 520);
    }
    Border Line(Page p, double y, string words, bool on, Action<bool> set, out Action<bool> show) {
        var row = new Canvas { Width = 360, Height = 26 }; var sw = Switch(on, set, out show); UI.Put(row, sw, 0, 0); UI.Put(row, UI.Text(words, 14, FontWeights.Normal, ink), 54, 2); UI.Put(p.Root, row, (W - 340) / 2, y); return sw;
    }

    // Three ways to send: what is good about each, and what isn't.
    readonly List<Border> ways = new List<Border>(); TextBlock beeState; Border beeButton; static readonly string[] wayIds = { "native", "login", "beeper" };
    public static void LoggedIn(string net, bool on) { if (open != null) open.Tele(net, on); }
    static readonly string[] nets = { "Telegram", "WhatsApp", "Discord", "Instagram", "Messenger", "Slack" }; readonly Dictionary<string, UIElement> ticks = new Dictionary<string, UIElement>();
    void Tele(string net, bool on) { UIElement t; if (ticks.TryGetValue(net, out t)) t.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }
    /// The networks as small signs: click one to log in. A green tick: logged in.
    UIElement Signs() {
        var row = new Canvas { Width = 211, Height = 40 };
        for (int i = 0; i < nets.Length; i++) {
            string net = nets[i]; var g = new Canvas { Width = 31, Height = 31, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Log in to " + net }; g.Children.Add(Icons.Badge(net, 31));
            var tick = new Canvas { Width = 15, Height = 15 }; tick.Children.Add(new Ellipse { Width = 15, Height = 15, Fill = UI.Brush(UI.Hex("#2FB45C")), Stroke = UI.Brush(card), StrokeThickness = 1.5 }); var v = UI.Text("\uE73E", 8, FontWeights.Bold, Colors.White); v.FontFamily = UI.Glyphs; UI.Put(tick, v, 3.6, 3.6);
            UI.Put(g, tick, 20, 20); ticks[net] = tick; Tele(net, i < logged.Length && logged[i] == '1');
            g.MouseEnter += (s, e) => g.Opacity = 0.82; g.MouseLeave += (s, e) => g.Opacity = 1; g.MouseLeftButtonDown += (s, e) => e.Handled = true; g.MouseLeftButtonUp += (s, e) => { e.Handled = true; Quick.Say("w|login|" + net); };
            UI.Put(row, g, i * 36, 0);
        }
        return row;
    }
    void Sending() {
        var p = NewPage("How should messages be sent?", "For the search bar and for replies in the bubble. You can change it later, in the Search tab.");
        Choice(p, 0, "Only my apps", "No login at all", "\uE77B", "#5B9BFF", "#2E6BF0", new[] { "+Nothing to sign in to, no keys", "+Your apps send it in the background", "\u2212They must be installed and signed in", "\u2212A bit slower, and no new messages to WhatsApp groups", "\u2212An app\u2019s update can break it for a while" });
        Choice(p, 1, "My logins", "Straight from this plugin", "\uE72E", "#A07BFF", "#6A3FE0", new[] { "+Every chat and group, with pictures", "+Fast, your apps can stay closed", "\u2212Unofficial: apart from Telegram, they can restrict or ban your account for it", "\u2212The key to your account is on this PC, encrypted" });
        Choice(p, 2, "Beeper", "One app for all of them", "\uE8BD", "#6B7BFF", "#3D4BE0", new[] { "+Nearly every network, groups too", "+Fast, and kept working by a whole team", "+What isn\u2019t in Beeper still goes through your apps", "\u2212One more app to install and sign in to, and it has to run", "\u2212Unofficial too, so a small risk stays" });
        beeButton = Button("", true, () => { if (beeper == "no") Quick.Say("w|getbeeper"); else { Quick.Say("w|connect"); Beeper("wait", ""); } });
        beeState = Say("", 12, FontWeights.SemiBold, soft, 211, TextAlignment.Center);
        foreach (var x in new[] { beeButton }) { x.Height = 32; x.MinWidth = 0; x.Padding = new Thickness(0); x.Width = 211; x.CornerRadius = new CornerRadius(16); ((TextBlock)x.Child).FontSize = 12.5; }
        var c1 = (Canvas)ways[1].Child; UI.Put(c1, Signs(), 16, 291); UI.Put(c1, Say("Click one to log in", 12, FontWeights.Normal, soft, 211, TextAlignment.Center), 16, 266); var c2 = (Canvas)ways[2].Child; UI.Put(c2, beeButton, 16, 290); UI.Put(c2, beeState, 16, 298); 
        UI.Put((Canvas)ways[0].Child, Say("Always there as the fallback", 12, FontWeights.Normal, soft, 211, TextAlignment.Center), 16, 298);
        Pick(way); Beeper(beeper == "on" ? "on" : "off", "");
        if (discord != "no") {
            Action<bool> no; var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center }; row.Children.Add(Switch(discord == "on", v => Quick.Say("w|discord|" + (v ? 1 : 0)), out no));
            var q = UI.Text("Let Discord send in the background too. Its rules forbid this and it can close accounts: at your own risk.", 12.5, FontWeights.Normal, soft); q.Margin = new Thickness(12, 3, 0, 0); row.Children.Add(q);
            var g = new Grid { Width = W }; g.Children.Add(row); UI.Put(p.Root, g, 0, 530);
        }
    }
    void Choice(Page p, int n, string title, string words, string sign, string from, string to, string[] points) {
        string id = wayIds[n]; bool best = id == "beeper"; double x = 46 + n * 270;
        var c = new Canvas(); var b = new Border { Width = 248, Height = 344, CornerRadius = new CornerRadius(22), Background = UI.Brush(card), BorderThickness = new Thickness(2.5), Child = c, Cursor = Cursors.Hand };
        var i = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(12.5), Background = new LinearGradientBrush(UI.Hex(from), UI.Hex(to), 90) }; var g = UI.Text(sign, 20, FontWeights.Normal, Colors.White); g.FontFamily = UI.Glyphs; g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center; i.Child = g;
        UI.Put(c, i, 16, 18); UI.Put(c, UI.Text(title, 16.5, FontWeights.SemiBold, ink), 70, 18); UI.Put(c, UI.Text(words, 12.5, FontWeights.Normal, soft), 70, 40);
        double y = 78;
        foreach (var q in points) {
            bool good = q[0] == '+'; var m = UI.Text(good ? "\uE73E" : "\uE738", 11, FontWeights.Bold, good ? UI.Hex("#2FB45C") : UI.Hex("#E08A2C")); m.FontFamily = UI.Glyphs; UI.Put(c, m, 17, y + 3.5);
            var t = Say(q.Substring(1), 12.5, FontWeights.Normal, ink, 192, TextAlignment.Left); UI.Put(c, t, 37, y); t.Measure(new Size(192, 100)); y += t.DesiredSize.Height + 6;
        }
        b.MouseLeftButtonDown += (s, e) => e.Handled = true; b.MouseLeftButtonUp += (s, e) => { e.Handled = true; Pick(id); Quick.Say("w|way|" + id); };
        ways.Add(b); UI.Put(p.Root, b, x, 166);
        if (best) { var tag = new Border { Background = UI.Brush(blue), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 4), IsHitTestVisible = false, Child = UI.Text("Recommended", 11.5, FontWeights.SemiBold, Colors.White) }; tag.Measure(new Size(300, 60)); UI.Put(p.Root, tag, x + (248 - tag.DesiredSize.Width) / 2, 156); }
    }
    void Pick(string id) { way = id; for (int i = 0; i < 3; i++) ways[i].BorderBrush = UI.Brush(wayIds[i] == id ? blue : line); }
    void Beeper(string s, string text) {
        if (s == "here") { if (beeper == "on") return; beeper = "here"; s = "off"; }
        beeButton.Visibility = s == "off" ? Visibility.Visible : Visibility.Collapsed; beeState.Visibility = s == "off" ? Visibility.Collapsed : Visibility.Visible;
        ((TextBlock)beeButton.Child).Text = beeper == "no" ? "Get Beeper" : "Allow in Beeper";
        beeState.Text = s == "on" ? "\u2713  Beeper is connected" : s == "wait" ? "Waiting for the browser\u2026" : text; beeState.Foreground = UI.Brush(s == "on" ? UI.Hex("#2FB45C") : soft);
        if (s == "on") beeper = "on";
    }

    // Everything else there is, in one look.
    void More() {
        var p = NewPage("And a lot more", "All of it is on the plugin\u2019s page in Fenn.");
        string[][] all = { new[] { "\uE8BD", "Stacks", "Older messages of a chat wait under the bubble. Click to lay them out." }, new[] { "\uE81C", "History", "Every message stays clickable and opens its exact chat." }, new[] { "\uE74F", "Mute an app", "For 15 minutes, an hour, or until you want it back." },
            new[] { "\uE717", "Calls", "Accept, decline or silence them right in the bubble." }, new[] { "\uEA8F", "Unread marker", "A dot or a count in the island until you\u2019ve read it." }, new[] { "\uE76E", "Colour emoji", "In colour, instead of Windows\u2019 flat ones." },
            new[] { "\uE7FC", "Quiet in games", "Nothing pops up over full-screen games and films." }, new[] { "\uE740", "Five sizes", "From as small as the island to extra large." }, new[] { "\uE8CA", "App by app", "Its own sound, volume and ringtone for every app." } };
        var tiles = new List<Border>();
        for (int i = 0; i < all.Length; i++) {
            var c = new Canvas(); var b = new Border { Width = 240, Height = 112, CornerRadius = new CornerRadius(20), Background = UI.Brush(card), BorderBrush = UI.Brush(line), BorderThickness = new Thickness(1), Child = c }; tiles.Add(b);
            var g = UI.Text(all[i][0], 19, FontWeights.Normal, blue); g.FontFamily = UI.Glyphs; UI.Put(c, g, 17, 16); UI.Put(c, UI.Text(all[i][1], 14.5, FontWeights.SemiBold, ink), 48, 15); UI.Put(c, Say(all[i][2], 12.5, FontWeights.Normal, soft, 206, TextAlignment.Left), 17, 48);
            UI.Put(p.Root, b, 62 + i % 3 * 258, 150 + i / 3 * 128);
        }
        p.Move = t => { for (int i = 0; i < tiles.Count; i++) { double a = Ease((t - 0.06 * i) / 0.45); tiles[i].Opacity = a; Canvas.SetTop(tiles[i], 150 + i / 3 * 128 + 14 * (1 - a)); } };
    }

    void Last() {
        var p = NewPage(null, null); p.Next = "Done";
        var ring = new Canvas { Width = 104, Height = 104 }; ring.Children.Add(new Ellipse { Width = 104, Height = 104, Fill = new LinearGradientBrush(UI.Hex("#5FD98A"), UI.Hex("#25A857"), 90) });
        var tick = new Polyline { Points = new PointCollection { new Point(31, 54), new Point(46, 69), new Point(74, 38) }, Stroke = Brushes.White, StrokeThickness = 7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, StrokeDashArray = new DoubleCollection { 20, 20 } }; ring.Children.Add(tick);
        var grow = new ScaleTransform(1, 1, 52, 52); ring.RenderTransform = grow; UI.Put(p.Root, ring, W / 2 - 52, 96);
        UI.Put(p.Root, Say("You\u2019re all set", 30, FontWeights.Bold, ink, W, TextAlignment.Center), 0, 226);
        var hint = Say("", 15, FontWeights.Normal, soft, W, TextAlignment.Center); UI.Put(p.Root, hint, 0, 274);
        string[][] facts = { new[] { "\uE72E", "Stays on your PC", "Messages are never saved by the plugin." }, new[] { "\uE713", "Change anything", "Everything is on the plugin\u2019s page in Fenn." }, new[] { "\uE8BD", "Works with your apps", "WhatsApp, Telegram, Discord and many more." } };
        for (int i = 0; i < 3; i++) { double x = 70 + i * 252; var b = new Border { Width = 236, Height = 118, CornerRadius = new CornerRadius(20), Background = UI.Brush(card), BorderBrush = UI.Brush(line), BorderThickness = new Thickness(1) }; var c = new Canvas(); b.Child = c; var g = UI.Text(facts[i][0], 20, FontWeights.Normal, blue); g.FontFamily = UI.Glyphs; UI.Put(c, g, 18, 16); UI.Put(c, UI.Text(facts[i][1], 14, FontWeights.SemiBold, ink), 18, 48); UI.Put(c, Say(facts[i][2], 12.5, FontWeights.Normal, soft, 202, TextAlignment.Left), 18, 69); UI.Put(p.Root, b, x, 330); }
        var tryIt = new Grid { Width = W }; var tb = Button("Try the search", false, () => Quick.Say("w|try")); tb.HorizontalAlignment = HorizontalAlignment.Center; tryIt.Children.Add(tb); UI.Put(p.Root, tryIt, 0, 480);
        p.Move = t => { hint.Text = "Press " + key + " anywhere to find a chat."; double a = Pop(t, 0.1, 0.9); grow.ScaleX = grow.ScaleY = Math.Max(0.01, a); tick.StrokeDashOffset = 20 * (1 - Ease((t - 0.45) / 0.45)); };
    }
}

// The login window: what it means first, then the code to scan with the phone. It only shows what the plugin
// tells it, and hands back what is typed; the password field never shows or keeps it.
// in:  login|dark 0/1|network     lstate|keys/busy/code/password/done/failed|b64 texts
// out: l|network|go  l|network|keys|b64 id|b64 hash  l|network|newkeys  l|network|password|b64  l|network|site  l|network|close
sealed class Login : Pane {
    const double W = 480, H = 640;
    static Login open; readonly string net; readonly Canvas root = new Canvas(); Canvas page, old; Canvas code; double size = 240; string at = "";
    readonly Spring fade = new Spring(1, 0.34, 1); readonly Stopwatch clock = Stopwatch.StartNew(); double last; Action<double> move; double since; Action enter;
    public static void Open(string[] f) {
        if (open != null) { open.Forward(); return; }
        open = new Login(f[1] == "1", f[2]); open.Closed += (s, e) => { open = null; };
        open.Show(); open.Forward();
    }
    public static void State(string s, string[] a) { if (open != null) open.Set(s, a); }
    Login(bool dark, string net) : base(dark, "Log in to " + net, W, H) {
        this.net = net; Content = root; root.Width = W; root.Height = H; root.Background = Background;
        PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } else if (e.Key == Key.Enter && enter != null) { enter(); e.Handled = true; } };
        Set("start", new string[0]);
        EventHandler frame = (s, e) => { double t = clock.Elapsed.TotalSeconds; Draw(Math.Min(0.05, t - last)); last = t; };
        CompositionTarget.Rendering += frame; Closed += (s, e) => { CompositionTarget.Rendering -= frame; Out("close"); };
    }
    void Out(string s) { Quick.Say("l|" + net + "|" + s); }
    void Draw(double dt) {
        fade.Step(dt); double x = Math.Max(0, Math.Min(1, fade.X));
        page.Opacity = x; Canvas.SetLeft(page, (1 - x) * 26);
        if (old != null) { old.Opacity = Math.Max(0, 1 - x * 2.2); Canvas.SetLeft(old, -x * 26); if (x > 0.99) { root.Children.Remove(old); old = null; } }
        if (move != null) move(clock.Elapsed.TotalSeconds - since);
    }
    Canvas Turn(string title, string words) {
        if (old != null) root.Children.Remove(old);
        old = page; if (old != null) old.IsHitTestVisible = false;
        page = new Canvas { Width = W, Height = H, Opacity = 0 }; root.Children.Add(page); fade.Jump(old == null ? 1 : 0); fade.To = 1; move = null; enter = null; code = null; since = clock.Elapsed.TotalSeconds;
        if (title != null) UI.Put(page, Say(title, 23, FontWeights.Bold, ink, W, TextAlignment.Center), 0, 104);
        if (words != null) UI.Put(page, Say(words, 13.5, FontWeights.Normal, soft, 390, TextAlignment.Center), 45, 142);
        return page;
    }
    void Sign() { UI.Put(page, Icons.Badge(net, 56), W / 2 - 28, 36); }
    void Buttons(string main, Action a, string other, Action b) {
        var m = Button(main, true, a); m.Width = other == null ? 200 : 184; Canvas.SetTop(m, H - 62); if (other == null) Canvas.SetLeft(m, W / 2 - 100); else Canvas.SetRight(m, 45); page.Children.Add(m); enter = a;
        if (other != null) { var o = Button(other, false, b); o.Width = 184; UI.Put(page, o, 45, H - 62); }
    }

    void Set(string s, string[] a) {
        if (s == "code" && at == "code") { Code(a); return; }           // only the code changes
        at = s;
        if (s == "start") Start();
        else if (s == "keys") Keys(a[0]);
        else if (s == "busy") Busy(a[0]);
        else if (s == "code") Scan(a);
        else if (s == "password") Second(a[0], a.Length > 1 && a[1] == "1");
        else if (s == "done") Done(a[0]);
        else if (s == "failed") Failed(a[0], a.Length > 1 && a[1] == "1");
    }

    void Start() {
        bool wa = net == "WhatsApp", web = net != "Telegram" && !wa;
        Turn("Log in to " + net, web ? "Optional, and at your own risk. You sign in on the real " + (net == "Messenger" ? "Facebook" : net) + " website, in a window of its own." : wa ? "Optional, and at your own risk. WhatsApp\u2019s rules don\u2019t allow unofficial apps like this plugin." : "Optional. This plugin is unofficial: it uses the " + net + " API and isn\u2019t made by " + net + "."); Sign();
        string rule = net == "Discord" ? "Discord\u2019s rules forbid programs that act for a normal account. It can close accounts for it" :
            net == "Slack" ? "Slack or your company may not allow this. If it\u2019s a work account, ask them first" : "Meta doesn\u2019t allow this and is strict: it can ask for checks, lock your account or ban it";
        string[] points = web ? new[] { "+Your chats in the search, with pictures", "+Messages go out unseen, without the app", "\u2212" + rule,
            "\u2212While it works it takes a few hundred MB of memory, and a change of the website can break it",
            "\u2212The login opens your whole account. It stays in a browser profile of its own on this PC, but other programs you run could misuse it" } : wa ? new[] { "+All your chats in the search, groups and pictures too", "+Messages go out directly, even while WhatsApp is closed",
            "\u2212WhatsApp can restrict or ban your number for this, maybe for good. Don\u2019t use a number you can\u2019t lose", "\u2212The risk is higher with a new number, and when you write to people who don\u2019t know you",
            "\u2212The login opens all your chats. The key stays on this PC, encrypted by Windows, but other programs you run could misuse it" } :
            new[] { "+All your chats in the search, groups and pictures too", "+Messages go out directly, even while " + net + " is closed", "+You can log out here or on your phone at any time",
            "\u2212The login gives this plugin access to your whole account. The key stays on this PC, encrypted by Windows, but other programs you run could misuse it",
            "\u2212" + net + " watches accounts in unofficial apps more closely, and bans for spam. You use it at your own risk" };
        var b = new Border { Width = 390, CornerRadius = new CornerRadius(20), Background = UI.Brush(card), BorderBrush = UI.Brush(line), BorderThickness = new Thickness(1) }; var c = new Canvas(); b.Child = c; double y = 18;
        foreach (var q in points) {
            bool good = q[0] == '+'; var m = UI.Text(good ? "\uE73E" : "\uE738", 12, FontWeights.Bold, good ? UI.Hex("#2FB45C") : UI.Hex("#E08A2C")); m.FontFamily = UI.Glyphs; UI.Put(c, m, 19, y + 4);
            var t = Say(q.Substring(1), 13, FontWeights.Normal, ink, 324, TextAlignment.Left); UI.Put(c, t, 44, y); t.Measure(new Size(324, 200)); y += t.DesiredSize.Height + 10;
        }
        b.Height = y + 8; UI.Put(page, b, 45, 200);
        UI.Put(page, Say(web ? "The first time it downloads Microsoft\u2019s parts for showing a website (10 MB) from nuget.org. Safer: use Beeper." : wa ? "The first time it downloads its program (5 MB, open source) from this plugin\u2019s GitHub page. Safer: use Beeper or your WhatsApp app." : "The first time it downloads Telethon, an open source library (1 MB), from pythonhosted.org.", 12, FontWeights.Normal, soft, 390, TextAlignment.Center), 45, 526);
        Buttons(wa || web ? "I accept the risk" : "I understand, continue", () => Out("go"), "Not now", Close);
    }

    Border Entry(System.Windows.Controls.Control box, string label, double y) {
        box.Background = Brushes.Transparent; box.BorderThickness = new Thickness(0); box.FontSize = 15; box.Foreground = UI.Brush(ink); box.FontFamily = UI.Font; box.VerticalContentAlignment = VerticalAlignment.Center; box.Padding = new Thickness(12, 0, 12, 0); box.FocusVisualStyle = null;
        var b = new Border { Width = 390, Height = 42, CornerRadius = new CornerRadius(12), Background = UI.Brush(card), BorderBrush = UI.Brush(line), BorderThickness = new Thickness(1.5), Child = box };
        box.GotKeyboardFocus += (s, e) => b.BorderBrush = UI.Brush(blue); box.LostKeyboardFocus += (s, e) => b.BorderBrush = UI.Brush(line);
        if (label != null) UI.Put(page, UI.Text(label, 12.5, FontWeights.SemiBold, soft), 47, y - 20);
        UI.Put(page, b, 45, y); return b;
    }
    void Focus(System.Windows.Controls.Control b) { Dispatcher.BeginInvoke(new Action(() => { b.Focus(); Keyboard.Focus(b); }), System.Windows.Threading.DispatcherPriority.Input); }

    void Keys(string wrong) {
        Turn("First, your own key", net + " wants every app to have one. It\u2019s free and you only do this once."); Sign();
        string[] steps = { "Open my.telegram.org and sign in with your phone number. The code arrives in your " + net + " app.", "Create an app. Any title and short name will do, as platform choose Desktop.", "Copy the two values it shows to here." };
        double y = 200; for (int i = 0; i < 3; i++) y = Step(i + 1, steps[i], 45, y, 356);
        var go = Button("Open my.telegram.org", false, () => Out("site")); go.Width = 390; UI.Put(page, go, 45, y + 4);
        var id = new TextBox { MaxLength = 12 }; var hash = new TextBox { MaxLength = 40 }; id.CaretBrush = hash.CaretBrush = UI.Brush(ink);
        Entry(id, "api_id", y + 76); Entry(hash, "api_hash", y + 146);
        UI.Put(page, Say(wrong != "" ? wrong : "Kept on this PC only, encrypted by Windows. Don\u2019t show it to anyone.", 12, FontWeights.Normal, wrong != "" ? UI.Hex("#E0603A") : soft, 390, TextAlignment.Center), 45, y + 197);
        Buttons("Continue", () => Out("keys|" + Quick.E64(id.Text.Trim()) + "|" + Quick.E64(hash.Text.Trim())), "Cancel", Close); Focus(id);
    }
    double Step(int n, string t, double x, double y, double w) {
        var r = new Grid { Width = 24, Height = 24 }; r.Children.Add(new Ellipse { Fill = UI.Brush(Color.FromArgb(0x26, 0x2E, 0x7B, 0xF6)) }); var k = UI.Text(n.ToString(), 12.5, FontWeights.SemiBold, blue); k.HorizontalAlignment = HorizontalAlignment.Center; k.VerticalAlignment = VerticalAlignment.Center; r.Children.Add(k);
        UI.Put(page, r, x, y); var s = Say(t, 13.5, FontWeights.Normal, ink, w, TextAlignment.Left); UI.Put(page, s, x + 34, y + 2); s.Measure(new Size(w, 200)); return y + Math.Max(24, s.DesiredSize.Height + 2) + 9;
    }

    void Busy(string words) {
        Turn(null, null);
        var a = new System.Windows.Shapes.Path { Stroke = UI.Brush(blue), StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Data = Geometry.Parse("M 22,2 A 20,20 0 0 1 42,22") }; var turn = new RotateTransform(0, 22, 22);
        var ring = new Canvas { Width = 44, Height = 44, RenderTransform = turn }; ring.Children.Add(new Ellipse { Width = 44, Height = 44, Stroke = UI.Brush(line), StrokeThickness = 4 }); ring.Children.Add(a); UI.Put(page, ring, W / 2 - 22, 254);
        UI.Put(page, Say(words, 15, FontWeights.Normal, soft, 380, TextAlignment.Center), (W - 380) / 2, 322); move = t => turn.Angle = t * 330 % 360;
        var o = Button("Cancel", false, Close); o.Width = 184; UI.Put(page, o, W / 2 - 92, H - 62);
    }

    void Scan(string[] a) {
        Turn("Scan with your phone", null);
        Canvas.SetTop(page.Children[0], 34);
        bool wa = net == "WhatsApp"; int cells = int.Parse(a[0]); size = cells > 45 ? cells * 5 : 240; double big = size + (cells > 45 ? 44 : 56);
        var plate = new Border { Width = big, Height = big, CornerRadius = new CornerRadius(28), Background = Brushes.White, BorderBrush = UI.Brush(line), BorderThickness = new Thickness(1) }; UI.Put(page, plate, (W - big) / 2, 78);
        code = new Canvas { Width = size, Height = size }; UI.Put(page, code, (W - size) / 2, 78 + (big - size) / 2); Code(a);
        double y = 78 + big + 16; y = Step(1, "Open " + net + " on your phone", 84, y, 320); y = Step(2, wa ? "Settings \u203A Linked devices \u203A Link a device" : "Settings \u203A Devices \u203A Link Desktop Device", 84, y, 320); y = Step(3, "Point it at this code", 84, y, 320);
        UI.Put(page, Say("The code renews itself. Your phone will list it as \u201CFenn Notifications\u201D.", 12, FontWeights.Normal, soft, 390, TextAlignment.Center), 45, wa ? 542 : 510);
        var o = Button("Cancel", false, Close); o.Width = 184; UI.Put(page, o, W / 2 - 92, H - 62);
    }
    /// The code itself: soft dots, plain squares in a long one; the corners stay nearly square, or some scanners don't see them.
    void Code(string[] a) {
        int n = int.Parse(a[0]); string b = a[1]; double u = size / n, soft = n > 45 ? 0 : u * 0.42; var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        Func<int, int, bool> on = (x, y) => x >= 0 && y >= 0 && x < n && y < n && b[y * n + x] == '1' && !(x < 7 && y < 7 || x >= n - 7 && y < 7 || x < 7 && y >= n - 7);
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) if (on(x, y)) {
            g.Children.Add(new RectangleGeometry(new Rect(x * u, y * u, u, u), soft, soft));
            if (on(x + 1, y)) g.Children.Add(new RectangleGeometry(new Rect((x + 0.5) * u, y * u, u, u)));         // neighbours grow together
            if (on(x, y + 1)) g.Children.Add(new RectangleGeometry(new Rect(x * u, (y + 0.5) * u, u, u)));
        }
        g.Freeze(); code.Children.Clear(); code.Children.Add(new System.Windows.Shapes.Path { Data = g, Fill = Brushes.Black });
        foreach (var p in new[] { new Point(0, 0), new Point(n - 7, 0), new Point(0, n - 7) }) {
            UI.Put(code, new Rectangle { Width = 7 * u, Height = 7 * u, RadiusX = 0.4 * u, RadiusY = 0.4 * u, Stroke = Brushes.Black, StrokeThickness = u }, p.X * u, p.Y * u);
            UI.Put(code, new Rectangle { Width = 3 * u, Height = 3 * u, RadiusX = 0.3 * u, RadiusY = 0.3 * u, Fill = Brushes.Black }, (p.X + 2) * u, (p.Y + 2) * u);
        }
    }

    void Second(string hint, bool wrong) {
        Turn("Your " + net + " password", "Your account is protected with a second password (two-step verification)."); Sign();
        var p = new PasswordBox(); p.CaretBrush = UI.Brush(ink); Entry(p, hint != "" ? "Hint: " + hint : "Password", 250);
        UI.Put(page, Say(wrong ? "That wasn\u2019t it. Try again." : "Used once to log in. It isn\u2019t saved anywhere.", 12, FontWeights.Normal, wrong ? UI.Hex("#E0603A") : soft, 390, TextAlignment.Center), 45, 306);
        Buttons("Log in", () => { if (p.Password != "") Out("password|" + Quick.E64(p.Password)); p.Clear(); }, "Cancel", Close); Focus(p);
    }

    void Done(string name) {
        Turn(null, null);
        var ring = new Canvas { Width = 96, Height = 96 }; ring.Children.Add(new Ellipse { Width = 96, Height = 96, Fill = new LinearGradientBrush(UI.Hex("#5FD98A"), UI.Hex("#25A857"), 90) });
        var tick = new Polyline { Points = new PointCollection { new Point(29, 50), new Point(43, 64), new Point(68, 35) }, Stroke = Brushes.White, StrokeThickness = 6.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, StrokeDashArray = new DoubleCollection { 20, 20 } }; ring.Children.Add(tick);
        var grow = new ScaleTransform(1, 1, 48, 48); ring.RenderTransform = grow; UI.Put(page, ring, W / 2 - 48, 178);
        UI.Put(page, Say("You\u2019re connected", 26, FontWeights.Bold, ink, W, TextAlignment.Center), 0, 300); UI.Put(page, Say("Logged in as " + name + ". Your " + net + " chats are in the search now.", 14, FontWeights.Normal, soft, 360, TextAlignment.Center), 60, 344);
        move = t => { double x = Pop(t, 0.1, 0.9); grow.ScaleX = grow.ScaleY = Math.Max(0.01, x); tick.StrokeDashOffset = 20 * (1 - Ease((t - 0.45) / 0.45)); };
        Buttons("Done", Close, null, null);
    }
    void Failed(string why, bool keys) {
        Turn("That didn\u2019t work", why + "."); Sign();
        Buttons(keys ? "Change the key" : "Try again", () => Out(keys ? "newkeys" : "go"), "Close", Close);
    }

    /// Still pictures of the pages, for the tests: nothing appears on the screen.
    public static void Pictures(bool dark, string net, string[] b, string dir) {
        var w = new Login(dark, net); int i = 0;
        foreach (var s in new[] { new[] { "start" }, new[] { "keys", "" }, new[] { "keys", "The api_id is a number, the api_hash has 32 letters and digits" }, new[] { "busy", "Connecting to " + net + "\u2026" }, new[] { "code", b[0], b[1] }, new[] { "password", "the usual", "1" }, new[] { "done", "Test Person" }, new[] { "failed", "No connection to Telegram", "" } }) {
            w.Set(s[0], s.Skip(1).ToArray()); w.fade.Jump(1); w.Draw(0); w.root.Measure(new Size(W, H)); w.root.Arrange(new Rect(0, 0, W, H)); w.root.UpdateLayout(); if (w.move != null) w.move(1.5); w.root.UpdateLayout();
            var r = new RenderTargetBitmap((int)W, (int)H, 96, 96, PixelFormats.Pbgra32); r.Render(w.root); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(r)); using (var f = File.Create(System.IO.Path.Combine(dir, "login" + net[0] + (dark ? "d" : "l") + i++ + ".png"))) e.Save(f);
        }
        Quick.Say("loginpictures");
    }
}

// Telegram's own chat list. Its window tells screen readers about every chat (name, last message,
// unread, kind), and lets them open one. Never on the thread of the bar: another app may be slow.
static class Telegram {
    static readonly object one = new object();
    static AutomationElement List(out IntPtr window) {
        window = IntPtr.Zero;
        foreach (var p in Process.GetProcessesByName("Telegram")) {
            var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, p.Id);
            var found = new List<IntPtr>();
            if (p.MainWindowHandle != IntPtr.Zero) found.Add(p.MainWindowHandle);
            foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, cond)) { var h = new IntPtr(w.Current.NativeWindowHandle); if (!found.Contains(h)) found.Add(h); }
            foreach (var h in found) try {
                var l = AutomationElement.FromHandle(h).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List));
                if (l != null) { window = h; return l; }
            } catch { }
        }
        return null;
    }
    // One line of its list. Until December 2026 its parts had labels (Name, Message, ...); now they come
    // in an order: the kind (only for groups, channels and bots), the name, and then the rest.
    static readonly string[] kinds = { "Group", "Channel", "Bot", "Forum", "Supergroup", "Community", "Service" };
    static Dictionary<string, string> Parts(AutomationElement row) {
        var d = new Dictionary<string, string>(); var plain = new List<string>();
        foreach (AutomationElement c in row.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition)) {
            object v; string n = c.Current.Name ?? "", x = c.TryGetCurrentPattern(ValuePattern.Pattern, out v) ? ((ValuePattern)v).Current.Value ?? "" : "";
            if (x != "") d[n] = x; else plain.Add(n);
        }
        if (d.ContainsKey("Name") || plain.Count == 0) return d;
        d.Clear();
        bool kind = plain.Count > 1 && kinds.Contains(plain[0]);
        d["Type"] = kind ? plain[0] : ""; d["Name"] = plain[kind ? 1 : 0];
        foreach (var x in plain) { var m = System.Text.RegularExpressions.Regex.Match(x, @"^(\d+) (unread|new) messages?$"); if (m.Success) d["Unread"] = m.Groups[1].Value; }
        return d;
    }
    static AutomationElement Find(IntPtr h) { return AutomationElement.FromHandle(h).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List)); }
    public static string Name(AutomationElement row) { return Of(Parts(row), "Name"); }
    public static IEnumerable<AutomationElement> Rows(AutomationElement window) {
        var l = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List));
        if (l != null) foreach (AutomationElement r in l.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition)) yield return r;
    }
    static string Of(Dictionary<string, string> d, string k) { string v; return d.TryGetValue(k, out v) ? v : ""; }
    static void Aside(Action a) { ThreadPool.QueueUserWorkItem(x => { lock (one) try { a(); } catch { Quick.Say("tg|none"); } }); }

    /// exe: where it is. In the tray its window is empty; with `exe` it opens for a moment, unseen.
    public static void Read(string exe) {
        Aside(() => {
            IntPtr w; var l = List(out w); Courier.Guest g = null;
            if (l == null && exe != "") { g = Courier.TelegramUnseen(exe, false, out w); if (g != null) Courier.Until(3000, () => (l = Find(w)) != null && l.FindFirst(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition) != null); }
            try {
            if (l == null) { Quick.Say("tg|none"); return; }
            var rows = new List<string>();
            foreach (AutomationElement r in l.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition)) {
                var d = Parts(r); string n = Of(d, "Name");
                if (n != "" && rows.Count < 400) rows.Add(string.Join("\x1f", new[] { n, Of(d, "Message"), Of(d, "Unread"), Of(d, "Type") }.Select(x => x.Replace('\x1f', ' ').Replace('\x1e', ' '))));
            }
            Quick.Say("tg|rows|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\x1e", rows))));
            } finally { if (g != null) g.Leave(false); }
        });
    }
    /// Opens a chat by its name; waits a while for Telegram to come up.
    public static void Open(string name) {
        Aside(() => {
            for (int i = 0; i < 40; i++) {
                IntPtr w; var l = List(out w);
                if (l != null) {
                    foreach (AutomationElement r in l.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition)) {
                        object v;
                        if (Of(Parts(r), "Name") != name || !r.TryGetCurrentPattern(InvokePattern.Pattern, out v)) continue;
                        ((InvokePattern)v).Invoke();
                        Quick.Say("tg|opened|" + w);
                        return;
                    }
                    Quick.Say("tg|missing|" + w);
                    return;
                }
                Thread.Sleep(250);
            }
            Quick.Say("tg|none");
        });
    }
}

sealed class Quick : Window {
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr p);

    const double WinW = 780, WinH = 640, BarW = 600, BarX = (WinW - BarW) / 2, Gap = 10, ChipsH = 46, MaxRows = 7;
    public static StreamWriter Out;
    public static void Say(string s) { try { lock (Out) { Out.WriteLine(s); Out.Flush(); } } catch { } }
    public static string E64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
    public static string D64(string s) { try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); } catch { return ""; } }

    readonly Canvas root = new Canvas(), bar = new Canvas(), list = new Canvas(), rows = new Canvas(), chips = new Canvas(), find = new Canvas(), compose = new Canvas();
    readonly RectangleGeometry barClip = new RectangleGeometry(), listClip = new RectangleGeometry(), rowsClip = new RectangleGeometry();
    readonly Border barFill = new Border(), listFill = new Border(), plate = new Border { Background = UI.Brush(Color.FromArgb(0x26, 255, 255, 255)), CornerRadius = new CornerRadius(15), Width = RowView.W, Height = RowView.H, IsHitTestVisible = false };
    readonly TextBlock none = UI.Text("", 13.5, FontWeights.Normal, UI.Dim), note = UI.Text("", 14, FontWeights.SemiBold, Colors.White);
    readonly Field search = new Field(21, FontWeights.Normal, Colors.White, "Search chats"), msg = new Field(20, FontWeights.Normal, UI.Hex("#6DB8FF"), "message"), who = new Field(20, FontWeights.Normal, Colors.White, "name");
    readonly Border msgCap = new Border { CornerRadius = new CornerRadius(10), Height = 34, Background = UI.Brush(Color.FromArgb(0x24, 0x6D, 0xB8, 0xFF)) }, whoCap = new Border { CornerRadius = new CornerRadius(10), Height = 34, Background = UI.Brush(Color.FromArgb(0x22, 255, 255, 255)) };
    readonly TextBlock tSend = UI.Text("Send", 20, FontWeights.Normal, Colors.White), tTo = UI.Text("to", 20, FontWeights.Normal, Colors.White);
    readonly Grid tIcon = new Grid { Width = 26, Height = 26 };

    // Shapes: left/right as the distance from the middle, so both sides move alike.
    readonly Spring bw = new Spring(60, 0.46, 0.68), bt = new Spring(0, 0.46, 0.72), bh = new Spring(30, 0.42, 0.74), lh = new Spring(0, 0.40, 1), lt = new Spring(0, 0.42, 0.8), lw = new Spring(200, 0.44, 0.74),
        ink = new Spring(0, 0.26, 1), inkList = new Spring(0, 0.26, 1), show = new Spring(0, 0.16, 1), showList = new Spring(0, 0.2, 1), mode = new Spring(0, 0.30, 1), plateY = new Spring(0, 0.20, 1), plateOn = new Spring(0, 0.2, 1),
        scroll = new Spring(0, 0.26, 1), msgW = new Spring(90, 0.2, 1), whoW = new Spring(70, 0.2, 1), noteOn = new Spring(0, 0.24, 1), shake = new Spring(0, 0.16, 0.35), center = new Spring(WinW / 2, 0.44, 0.9);
    readonly Spring[] all;

    readonly Dictionary<string, RowView> views = new Dictionary<string, RowView>();
    List<Entry> now = new List<Entry>();
    readonly List<Border> chipViews = new List<Border>();
    List<string> chipKeys = new List<string>();
    string filter = "";
    int chosen, asked, answered;
    bool isOpen, closing, composing, sending, canSend, mouseMoved;
    Entry person;
    string look = "glass";
    double scale = 1, last, closeAt = -1, birth;
    int barsFrame;
    HwndSource src;
    IntPtr hwnd;
    RECT place;
    uint hotMods, hotKey;
    bool hotOn;
    Point mouseAt;

    public Quick() {
        all = new[] { bw, bt, bh, lh, lt, lw, ink, inkList, show, showList, mode, plateY, plateOn, scroll, msgW, whoW, noteOn, shake, center };
        self = this; Title = "Fenn quick search"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; Topmost = true; ResizeMode = ResizeMode.NoResize;
        Width = WinW; Height = WinH; Left = -20000; Top = -20000; ShowActivated = false; UseLayoutRounding = false;
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale); TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Content = root;
        UI.Put(root, listFill, 0, 0); UI.Put(root, barFill, 0, 0); UI.Put(root, notchFill, 0, 0); UI.Put(root, list, 0, 0); UI.Put(root, bar, 0, 0);
        list.Width = bar.Width = WinW; list.Height = bar.Height = WinH; list.Clip = listClip; bar.Clip = barClip;
        list.Background = bar.Background = Brushes.Transparent;
        UI.Put(list, rows, BarX + 8, 0); rows.Width = RowView.W; rows.Clip = rowsClip; rows.Background = Brushes.Transparent; rows.Children.Add(plate);
        UI.Put(list, chips, BarX + 16, 0); UI.Put(list, none, BarX, 0); none.Width = BarW; none.TextAlignment = TextAlignment.Center;
        // The bar while searching.
        var glass = UI.Text("\uE721", 18, FontWeights.Normal, Color.FromArgb(0xC0, 255, 255, 255)); glass.FontFamily = UI.Glyphs;
        UI.Put(bar, find, 0, 0); UI.Put(bar, compose, 0, 0); UI.Put(bar, note, 0, 0);
        UI.Put(find, glass, BarX + 23, 20); UI.Put(find, search.Root, BarX + 56, 14.5); search.Width(BarW - 56 - 28); search.Box.Height = 28;
        // And while writing a message.
        UI.Put(compose, tIcon, BarX + 20, 16); UI.Put(compose, tSend, BarX + 56, 15); UI.Put(compose, msgCap, 0, 12); UI.Put(compose, tTo, 0, 15); UI.Put(compose, whoCap, 0, 12);
        UI.Put(compose, msg.Root, 0, 15); UI.Put(compose, who.Root, 0, 15); msg.Box.Height = who.Box.Height = 28;
        note.Width = BarW; note.TextAlignment = TextAlignment.Center;
        foreach (var t in new[] { tSend, tTo }) t.FontFamily = UI.Big;

        search.Box.TextChanged += (s, e) => { if (!composing) Ask(); };
        who.Box.TextChanged += (s, e) => { if (!composing) return; if (person != null && who.Box.Text != person.Name) person = null; Fit(); Ask(); };
        msg.Box.TextChanged += (s, e) => { Fit(); if (composing && person != null) ShowPerson(); };
        msg.Box.GotKeyboardFocus += (s, e) => { if (composing) Ask(); };
        who.Box.GotKeyboardFocus += (s, e) => { if (composing) Ask(); };
        PreviewKeyDown += OnKey;
        MouseWheel += (s, e) => { Scroll(scroll.To - e.Delta * 0.9); };
        rows.MouseMove += (s, e) => { var p = e.GetPosition(this); if (!mouseMoved) { mouseMoved = p != mouseAt; mouseAt = p; if (!mouseMoved) return; } if (p == mouseAt && e.LeftButton == MouseButtonState.Released) { } mouseAt = p; Hover(e.GetPosition(rows).Y); };
        rows.MouseLeftButtonUp += (s, e) => { int i = At(e.GetPosition(rows).Y); if (i >= 0) { Choose(i, false); Go(); } };
        MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == root) Hide(true); };
        Deactivated += (s, e) => {
            if (!isOpen || closing || Courier.Lent) return;
            Dispatcher.BeginInvoke(new Action(() => {
                if (!isOpen || closing || Courier.Lent) return;
                var f = GetForegroundWindow();
                if (f == hwnd) return;
                if (Courier.IsGuest(f)) { Front(); return; }   // an app that is sending for us: the keyboard stays here
                if (!sending) Hide(true);
            }), System.Windows.Threading.DispatcherPriority.Send);
        };
        SourceInitialized += (s, e) => {
            hwnd = new WindowInteropHelper(this).Handle; src = HwndSource.FromHwnd(hwnd);
            SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x80);
            src.AddHook(Hook);
        };
    }

    IntPtr Hook(IntPtr h, int m, IntPtr w, IntPtr l, ref bool handled) {
        if (m == 0x0312) { Toggle(); handled = true; }
        return IntPtr.Zero;
    }

    // ---- messages from the plugin -------------------------------------------
    public void Got(string line) {
        var f = line.Split('|');
        switch (f[0]) {
            case "look": look = f[1]; break;
            case "place": Island.Set(f); break;
            case "hotkey":
                if (hotOn) UnregisterHotKey(hwnd, 1);
                hotOn = false;
                hotMods = uint.Parse(f[1]); hotKey = uint.Parse(f[2]);
                if (hotKey != 0) { hotOn = RegisterHotKey(hwnd, 1, hotMods | 0x4000, hotKey); Say("hotkey|" + (hotOn ? "ok" : "taken")); Welcome.Taken(!hotOn); }
                break;
            case "can": canSend = f[1] == "1"; break;
            case "chips": Chips(D64(f[1]).Split('\x1e')); break;
            case "rows": if (int.Parse(f[1]) >= answered) { answered = int.Parse(f[1]); Rows(D64(f[2])); } break;
            case "img": { RowView v; if (views.TryGetValue(D64(f[1]), out v)) v.Picture(D64(f[2])); break; }
            case "sent": Sent(f[1] == "ok", f.Length > 2 ? D64(f[2]) : ""); break;
            case "toggle": Toggle(); break;
            case "welcome": if (f.Length > 15) Welcome.Open(f); break;
            case "wstate": Welcome.State(f[1], f.Length > 2 ? D64(f[2]) : ""); break;
            case "pictures": if (testing) Welcome.Pictures(f, D64(f[16])); break;
            case "wlogin": Welcome.LoggedIn(f[1], f[2] == "1"); break;
            case "login": Login.Open(f); break;
            case "lstate": Login.State(f[1], D64(f[2]).Split('\x1f')); break;
            case "hold": if (testing) { if (f[1] == "back") Back(); else Holder.Take(new IntPtr(long.Parse(f[1]))); } break;
            case "press": if (testing) Pane.Press(D64(f[1])); break;
            case "fill": if (testing) Pane.Fill(int.Parse(f[1]), D64(f[2])); break;
            case "loginpictures": if (testing) Login.Pictures(f[1] == "1", f[2], D64(f[3]).Split('\x1f'), D64(f[4])); break;
            case "tgread":
                bool ours = isOpen && !closing && GetForegroundWindow() == hwnd;
                if (ours) Courier.LockSetForegroundWindow(1);
                Telegram.Read(ours && f.Length > 1 ? D64(f[1]) : ""); break;
            case "dcread": if (isOpen && !closing && GetForegroundWindow() == hwnd) { Courier.LockSetForegroundWindow(1); Courier.DiscordList(); } break;
            case "deliver":   // deliver|app|b64 name|b64 phone|b64 link|b64 program|b64 text
                if (f.Length > 7 && f[7] != "") Holder.Take(new IntPtr(long.Parse(f[7])));   // typed into the bubble: this program needs the front for it
                Courier.LockSetForegroundWindow(1);   // the app may open, but not come to the front
                Courier.Send(f[1], D64(f[2]), D64(f[3]), D64(f[4]), D64(f[5]), D64(f[6])); break;
            case "tgopen": Telegram.Open(D64(f[1])); break;
            case "close": Hide(true); break;
            case "shot": Shot(f[1]); break;
            case "lines": Say("lines|" + string.Join(",", views.Values.Where(v => v.Op.X > 0.05).GroupBy(v => Math.Round(v.Y.X / RowView.H * 2)).Where(g => g.Count() > 1).Select(g => g.Key / 2 + "x" + g.Count())) + "|shown " + views.Count); break;
            case "beats": Say("beats|" + string.Join(",", beats.Select(b => (b - began).ToString("0"))) + "|" + string.Join(",", Glass.Beats(began))); beats.Clear(); break;
            case "keys": foreach (var k in f[1].Split(',')) Fake(k); break;
            case "quit": Environment.Exit(0); break;
        }
    }

    // ---- opening and closing --------------------------------------------------
    void Toggle() { if (isOpen && !closing) Hide(true); else Open(); }

    void Open() {
        began = Glass.Now;
        var s = on = Island.Screen(); var area = s.WorkingArea;
        scale = src.CompositionTarget.TransformToDevice.M11;
        int w = (int)Math.Round(WinW * scale), h = (int)Math.Round(Math.Min(WinH * scale, s.Bounds.Bottom - area.Top)); var rest = Island.Rest(s, scale);
        int x0 = Island.Side == "left" ? area.Left : Island.Side == "right" ? area.Right - w : (int)Math.Round((rest.L + rest.R - w) / 2), y0 = area.Top;
        place = new RECT { L = x0, T = y0, R = x0 + w, B = y0 + h };
        Take(rest); notch = Island.Notch; if (!closing) { tucked = Island.Hides; known = false; } BarY = pt; BarH = notch ? 62 : 58; Drop = notch ? 2 : 0; fadeAt = 0;
        bool live = Glass.Works && look != "solid" && !SystemParameters.HighContrast;
        byte[] px = null;
        if (live && !isOpen) try {
            using (var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb)) {
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x0, y0, 0, 0, bmp.Size);
                var d = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                if (pixels == null || pixels.Length != w * h * 4) pixels = new byte[w * h * 4];
                px = pixels;
                for (int y = 0; y < h; y++) Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), px, y * w * 4, w * 4);
                bmp.UnlockBits(d);
            }
        } catch { live = false; }
        // The plain look: black, with a thin line around it.
        var line = live ? null : UI.Brush(Color.FromArgb(0x30, 255, 255, 255));
        // With glass it is all but clear, not clear: the mouse falls through a window where there is nothing at all.
        var trace = UI.Brush(Color.FromArgb(2, 0, 0, 0));
        barFill.Background = live ? trace : UI.Brush(Colors.Black); listFill.Background = live ? trace : UI.Brush(look == "solid" ? Colors.Black : Color.FromRgb(0x16, 0x16, 0x19));
        barFill.BorderBrush = listFill.BorderBrush = line; barFill.BorderThickness = listFill.BorderThickness = new Thickness(live ? 0 : 0.8);
        plain = !live;

        if (!closing) {
            // From Fenn's pill at the edge of the screen.
            Born(); lw.Jump(BarW / 2 * 0.82); lh.Jump(BarH * 0.6); lt.Jump(BarY + 8);
            foreach (var q in new[] { ink, inkList, show, showList, plateOn, noteOn, shake }) q.Jump(0);
            show.Jump(1);
        }
        bw.Set(0.46, 0.66); bt.Set(0.46, 0.68); bh.Set(0.42, 0.72); lw.Set(0.46, 0.74); lt.Set(0.44, 0.78); show.Set(0.12, 1); ink.Set(0.30, 1);
        center.To = MidFor(BarW / 2); bw.To = BarW / 2; bt.To = BarY; bh.To = BarH; ink.To = 1; show.To = 1; noteOn.To = 0;
        closing = listOut = false; closeAt = -1; mouseMoved = false; sending = false; birth = Glass.Now; barsFrame = 0;
        mouseAt = Mouse.GetPosition(this);
        filter = ""; Compose(false, null, false); mode.Jump(0);
        search.Box.Text = ""; msg.Box.Text = who.Box.Text = "";
        isOpen = true; held = true; frames = 0; LookAtIsland();
        if (live) Glass.Open(hwnd, place, scale, look == "tinted", px); else Glass.Close();
        Tick();
        if (!IsVisible) Show();
        SetWindowPos(hwnd, new IntPtr(-1), place.L, place.T, place.R - place.L, place.B - place.T, 0x0040); Above.Watch(hwnd);
        Front();
        Keyboard.Focus(search.Box);
        CompositionTarget.Rendering -= OnFrame; last = Glass.Now; CompositionTarget.Rendering += OnFrame;
        Say("open");
        Paint();
        if (Environment.GetEnvironmentVariable("FENN_QUICK_TEST") != null) { Say("state|open took " + (Glass.Now - began).ToString("0")); Glass.First = () => Say("state|glass after " + (Glass.Now - began).ToString("0")); }
    }
    bool plain, held;
    int frames;
    byte[] pixels;
    double began;

    // What can wait until the bar moves.
    void Later() { Ask(); }

    // The shortcut was pressed for this program, so Windows lets it have the keyboard. In case it doesn't:
    void Front() {
        if (Environment.GetEnvironmentVariable("FENN_QUICK_TEST") != null) return;   // tests don't take the keyboard away
        Activate();
        if (GetForegroundWindow() == hwnd) return;
        Fore(hwnd);
        Activate();
    }
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    /// Puts a window in front. Windows only lets the program with the latest input do that, so the front window's
    /// input queue is borrowed for the moment; if that isn't enough, a tap on Alt counts as input of ours.
    public static bool Fore(IntPtr h) {
        for (int i = 0; i < 3; i++) {
            IntPtr front = GetForegroundWindow(); if (front == h) return true;
            if (i == 2) Courier.Alt();
            uint me = GetCurrentThreadId(), other = GetWindowThreadProcessId(front, IntPtr.Zero);
            bool tied = other != 0 && other != me && AttachThreadInput(me, other, true);
            BringWindowToTop(h); SetForegroundWindow(h);
            if (tied) AttachThreadInput(me, other, false);
            for (int k = 0; k < 6 && GetForegroundWindow() != h; k++) System.Threading.Thread.Sleep(10);
        }
        return GetForegroundWindow() == h;
    }

    void Hide(bool soft) {
        if (!isOpen || closing) return;
        closing = true; closeAt = Glass.Now;
        foreach (var q in new[] { bw, bt, bh }) q.Set(0.30, 1);
        lt.Set(0.26, 1); lw.Set(0.28, 1); lh.Set(0.26, 1); ink.Set(0.12, 1); inkList.Set(0.10, 1);
        fadeAt = 0; Home(); LookAtIsland(); ink.To = inkList.To = 0; noteOn.To = 0;
        lt.To = BarY; lh.To = BarH * 0.6; lw.To = BarW / 2 * 0.7; showList.Set(0.14, 1); showList.To = 0; plateOn.To = 0;
        Say("closed");
    }

    /// Once after the start, far outside of the screen: everything is loaded when the shortcut comes.
    public void Rehearse() {
        if (isOpen) return;
        var e = new List<Entry>();
        for (int i = 0; i < 12; i++) e.Add(new Entry { Key = "x" + i, Kind = "chat", Name = "Warm up", Sub = "text", Time = "12:00", Img = "", Net = "WhatsApp", CanSend = true });
        viewH = 12 * RowView.H; Fill(e, true); last = Glass.Now; Tick(); Show();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (s, a) => {
            if (isOpen) { t.Stop(); return; }
            if (now.Count == 0) { t.Stop(); Gone(); return; }       // empty again before it goes, or the window would come back with this picture
            Fill(new List<Entry>(), true); foreach (var q in new[] { showList, inkList, show, ink, plateOn }) q.Jump(0); Tick();
        };
        t.Start();
    }

    System.Windows.Threading.DispatcherTimer idle;
    void Gone() {
        Above.Stop(); CompositionTarget.Rendering -= OnFrame;
        isOpen = closing = listOut = false;
        Glass.Close();
        base.Hide();
        foreach (var v in views.Values.ToArray()) PutAway(v);
        now = new List<Entry>(); seenFrom = -1;
        // Memory goes back after a good while: right away would make the next opening slow.
        if (idle == null) {
            idle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
            idle.Tick += (s, e) => { idle.Stop(); if (!isOpen) { pixels = null; Glass.Trim(); GC.Collect(); GC.WaitForPendingFinalizers(); try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { } } };
        }
        idle.Stop(); idle.Start();
    }

    /// The outline of a notch, `x` to `r` without its ears.
    static Geometry NotchLine(double x, double r, double b, double rad) {
        var g = new StreamGeometry(); double e = Island.Ear;
        using (var c = g.Open()) {
            c.BeginFigure(new Point(x - e, 0), true, false); c.ArcTo(new Point(x, e), new Size(e, e), 0, false, SweepDirection.Clockwise, true, true); c.LineTo(new Point(x, b - rad), true, true);
            c.ArcTo(new Point(x + rad, b), new Size(rad, rad), 0, false, SweepDirection.Counterclockwise, true, true); c.LineTo(new Point(r - rad, b), true, true); c.ArcTo(new Point(r, b - rad), new Size(rad, rad), 0, false, SweepDirection.Counterclockwise, true, true);
            c.LineTo(new Point(r, e), true, true); c.ArcTo(new Point(r + e, 0), new Size(e, e), 0, false, SweepDirection.Clockwise, true, true);
        }
        g.Freeze(); return g;
    }
    readonly System.Windows.Shapes.Path notchFill = new System.Windows.Shapes.Path { Fill = Brushes.Black, Stroke = UI.Brush(Color.FromArgb(0x30, 255, 255, 255)), StrokeThickness = 0.8, Visibility = Visibility.Collapsed };

    // ---- out of the island and back into it
    static double BarY = 0, BarH = 58, Drop = 0;       // it rests right on the island, like the message bubbles; in a notch the words sit a little lower
    double pl, pt, pr, pb; bool notch, tucked, known; System.Windows.Forms.Screen on; double fadeAt;
    /// The middle of something `half` as wide as it is long, on the island's side of the screen.
    double MidFor(double half) { return Island.Side == "left" ? pl + half : Island.Side == "right" ? pr - half : (pl + pr) / 2; }
    void Take(Island.Shape s) { pl = (s.L - place.L) / scale; pr = (s.R - place.L) / scale; pt = (s.T - place.T) / scale; pb = (s.B - place.T) / scale; }
    void Born() { center.Jump((pl + pr) / 2); bw.Jump((pr - pl) / 2); bh.Jump(pb - pt); bt.Jump(tucked ? -(pb - pt) - 6 : pt); }
    /// The real outline comes a moment later (15 to 40 ms), before anything moves.
    void LookAtIsland() {
        double b = began; Island.Look(x => Dispatcher.BeginInvoke(new Action(() => {
            if (b != began || !isOpen) return; if (closing) { if (Island.Resting(x, on, scale) && !tucked) { Take(x); Home(); } return; }
            if (known || !held) { if (Island.Resting(x, on, scale)) Take(x); return; }
            known = true; if (Island.Tucked(x, scale)) tucked = true; else if (Island.Resting(x, on, scale)) { Take(x); tucked = false; }
            Born(); Settle();
        }), System.Windows.Threading.DispatcherPriority.Send));
    }
    /// To where the island is.
    void Home() { center.To = (pl + pr) / 2; bw.To = (pr - pl) / 2; bh.To = pb - pt; if (!tucked) bt.To = pt; }

    void Settle() { bt.To = BarY; bh.To = BarH; bw.To = BarW / 2; center.To = MidFor(BarW / 2); }

    // ---- moving -----------------------------------------------------------------
    readonly List<double> beats = new List<double>();
    void OnFrame(object s, EventArgs e) { if (testing) beats.Add(Glass.Now); Above.Again(); Tick(); }
    public static bool Testing { get { return testing; } }
    static readonly bool testing = Environment.GetEnvironmentVariable("FENN_QUICK_TEST") != null;

    void Tick() {
        double t = Glass.Now, dt = Math.Min(0.034, Math.Max(0, (t - last) / 1000)); last = t;
        // Getting ready (loading, the first picture, the window) takes a moment. The motion starts after it, not during it.
        if (held) {
            frames++;
            if (frames < 3 || (!plain && !Glass.Ready && t - began < 400) || (!known && Glass.Works && t - began < 130)) dt = 0;
            else { held = false; birth = t; dt = 0.008; Later(); }
        }
        bool fly = tucked && !closing && t - birth < 110;       // the island was tucked away: a pill comes down from the edge and grows on the way, like the bubbles
        foreach (var q in all) if (!(fly && (q == bw || q == bh || q == center)) && !(q == ink && !closing && t - birth < (tucked ? 220 : 110) && search.Box.Text == "")) q.Step(dt);     // the words come once there is room for them
        // Closing: all the way back into the shape of the island, and only there it melts away.
        if (closing && fadeAt == 0) {
            bool there = Math.Abs(bw.X - bw.To) < 1.5 && Math.Abs(bh.X - bh.To) < 0.8 && Math.Abs(center.X - center.To) < 1.5;
            if (there || t - closeAt > 360) { fadeAt = t; if (tucked) { bt.Set(0.30, 1); bt.To = -(pb - pt) - 8; } else { show.Set(0.12, 1); show.To = 0; } }
        }
        if (closing && fadeAt > 0 && (tucked ? bt.X < -(pb - pt) || t - fadeAt > 420 : show.X < 0.03 || t - fadeAt > 220)) { Gone(); return; }
        // The list follows the bar a moment later.
        if (!closing && !listOut && t - birth > 90) { listOut = true; showList.Set(0.16, 1); showList.To = 1; inkList.Set(0.3, 1); inkList.To = 1; lt.To = BarY + BarH + Gap; lw.To = BarW / 2; Heights(); }
        if (closing) listOut = false;

        double mid = center.X + shake.X;
        double bl = mid - bw.X, br = mid + bw.X, top = notch ? Math.Min(0, bt.X) : tucked ? bt.X : Math.Max(0, bt.X), bot = top + Math.Max(8, bh.X), rad = notch ? Math.Max(4, Math.Min((bot - top - Island.Ear) / 2 + 4, 26)) : Math.Min((bot - top) / 2, 29), off = MidFor(BarW / 2) - WinW / 2, pm = MidFor(lw.X);
        double ll = pm - lw.X, lr = pm + lw.X, ltop = lt.X, lbot = ltop + Math.Max(10, lh.X), lrad = Math.Min(26, (lbot - ltop) / 2);
        double lshow = Math.Max(0, Math.Min(1, showList.X)), bshow = Math.Max(0, Math.Min(1, show.X));
        barClip.Rect = new Rect(bl, top, br - bl, bot - top); barClip.RadiusX = barClip.RadiusY = rad;
        listClip.Rect = new Rect(ll, ltop, lr - ll, lbot - ltop); listClip.RadiusX = listClip.RadiusY = lrad;
        if (notch) { barClip.Rect = new Rect(bl, top - 40, Math.Max(1, br - bl), bot - top + 40); notchFill.Visibility = plain ? Visibility.Visible : Visibility.Collapsed; if (plain) { notchFill.Data = NotchLine(bl, br, bot, rad); notchFill.Opacity = bshow; } } else notchFill.Visibility = Visibility.Collapsed;
        Box(barFill, bl, top, br - bl, bot - top, rad, notch && plain ? 0.01 : plain ? bshow : 1); if (notch) barFill.CornerRadius = new CornerRadius(0, 0, rad, rad); Box(listFill, ll, ltop, lr - ll, lbot - ltop, lrad, plain ? lshow : listOut ? 1 : 0);
        if (!plain) Glass.Set(new Sheet { L = bl * scale, T = top * scale, R = br * scale, B = bot * scale, Rad = rad, Show = bshow, Ear = notch ? Island.Ear : 0 },
                         new Sheet { L = ll * scale, T = ltop * scale, R = lr * scale, B = lbot * scale, Rad = lrad, Show = lshow });
        // Words don't bounce: they stay where they belong and only fade.
        double m = Math.Max(0, Math.Min(1, mode.X)), n = Math.Max(0, Math.Min(1, noteOn.X)), i = Clamp(ink.X) * (1 - n), up = (1 - Clamp(ink.X)) * -5 + BarY + Drop;
        find.Opacity = i * Clamp(1 - m * 1.8); compose.Opacity = i * Clamp(m * 1.8 - 0.8);
        find.IsHitTestVisible = m < 0.5; compose.IsHitTestVisible = m >= 0.5;
        Move(find, off + shake.X - m * 14, up); Move(compose, off + shake.X + (1 - m) * 14, up); Move(note, BarX + off, BarY + 20 + Drop); note.Opacity = n;
        double x = BarX + 56 + UI.Width("Send", 20, FontWeights.Normal) + 10;
        Canvas.SetLeft(msgCap, x); msgCap.Width = msgW.X; Canvas.SetLeft(msg.Root, x + 11); x += msgW.X + 10;
        Canvas.SetLeft(tTo, x); x += UI.Width("to", 20, FontWeights.Normal) + 10;
        Canvas.SetLeft(whoCap, x); whoCap.Width = whoW.X; Canvas.SetLeft(who.Root, x + 11);
        search.Step(dt); msg.Step(dt); who.Step(dt);

        double li = Clamp(inkList.X), cy = BarY + BarH + Gap;
        chips.Opacity = rows.Opacity = li; none.Opacity = li * (now.Count == 0 ? 1 : 0);
        Move(chips, BarX + 16 + off, cy + 10); Canvas.SetLeft(rows, BarX + 8 + off); Canvas.SetLeft(none, BarX + off); chips.IsHitTestVisible = chips.Visibility == Visibility.Visible;
        double ry = cy + (composing ? 8 : ChipsH);
        Canvas.SetTop(rows, ry); rows.Height = Math.Max(0, viewH); Canvas.SetTop(none, ry + 16);
        rowsClip.Rect = new Rect(0, 0, RowView.W, Math.Max(0, viewH)); 
        Realize(false);
        foreach (var v in views.Values.ToArray()) {
            v.Y.Step(dt); v.Op.Step(dt);
            Canvas.SetTop(v.Root, v.Y.X - scroll.X); v.Root.Opacity = Clamp(v.Op.X);
            if (v.Gone && v.Op.X < 0.03) PutAway(v);
            else v.Chosen(!v.Gone && chosen < now.Count && now[chosen] == v.E ? Clamp(plateOn.X) : 0);
        }
        Canvas.SetTop(plate, plateY.X - scroll.X); plate.Opacity = Clamp(plateOn.X);
    }
    bool listOut;
    static double Clamp(double x) { return x < 0 ? 0 : x > 1 ? 1 : x; }
    static void Move(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); }
    static void Box(Border b, double x, double y, double w, double h, double r, double o) { Move(b, x, y); b.Width = Math.Max(0, w); b.Height = Math.Max(0, h); b.CornerRadius = new CornerRadius(r); b.Opacity = o; }

    // ---- the list -----------------------------------------------------------------
    double viewH;
    void Heights() {
        double most = Math.Min(MaxRows * RowView.H, WinH - BarY - BarH - Gap - ChipsH - 40);
        viewH = Math.Min(most, now.Count * RowView.H);
        double inner = now.Count == 0 ? 54 : viewH;
        lh.To = (composing ? 8 : ChipsH) + inner + 8;
        Scroll(scroll.To);
    }
    void Scroll(double y) { scroll.To = Math.Max(0, Math.Min(y, now.Count * RowView.H - viewH)); }
    int At(double y) { int i = (int)Math.Floor((y + scroll.X) / RowView.H); return i >= 0 && i < now.Count ? i : -1; }
    void Hover(double y) { int i = At(y); if (i >= 0 && i != chosen) Choose(i, false); }

    void Choose(int i, bool follow) {
        if (now.Count == 0) { plateOn.To = 0; chosen = 0; return; }
        chosen = Math.Max(0, Math.Min(now.Count - 1, i));
        double y = chosen * RowView.H;
        if (plateOn.X < 0.05) plateY.Jump(y); else plateY.To = y;
        plateOn.To = 1;
        if (follow) { if (y < scroll.To) Scroll(y); else if (y + RowView.H > scroll.To + viewH) Scroll(y + RowView.H - viewH); }
    }

    void Ask() {
        if (!isOpen || closing) return;
        bool people = composing;
        if (composing && msg.Box.IsKeyboardFocused && person != null) { ShowPerson(); return; }
        asked++;
        Say("q|" + asked + "|" + (people ? "1" : "0") + "|" + E64(people ? "" : filter) + "|" + E64(people ? (person == null ? who.Box.Text : "") : search.Box.Text));
    }

    void ShowPerson() {
        answered = ++asked;
        Fill(new List<Entry> { new Entry { Key = person.Key + "#send", Kind = "send", Name = person.Name, Sub = msg.Box.Text.Trim().Length == 0 ? "Write a message first" : person.Draft ? "Opens " + person.Net + " with your text, ready to send" : "Send with " + person.Net, Time = "", Img = person.Img, Net = person.Net, Draft = person.Draft } }, false);
    }

    void Rows(string s) {
        var e = new List<Entry>();
        foreach (var line in s.Split(new[] { '\x1e' }, StringSplitOptions.RemoveEmptyEntries)) {
            var f = line.Split('\x1f');
            if (f.Length < 9) continue;
            e.Add(new Entry { Key = f[0], Kind = f[1], Name = f[2], Sub = f[3], Time = f[4], Img = f[5], Net = f[6], Unread = f[7] == "1", CanSend = f[8] != "0", Draft = f[8] == "2", Ask = f[8] == "3" });
        }
        none.Text = composing ? "Nobody by that name" : filter == "unread" ? "Nothing unread" : "No chats found";
        Fill(e, true);
    }

    void Fill(List<Entry> e, bool top) {
        string keep = !top && chosen < now.Count ? now[chosen].Key : null;
        var keys = new HashSet<string>(e.Select(x => x.Key));
        foreach (var v in views.Values) if (!v.Gone && !keys.Contains(v.E.Key)) { v.Gone = true; v.Op.To = 0; v.Op.Set(0.12, 1); }
        now = e;
        if (top) scroll.To = 0;
        Heights();
        Realize(true);
        Choose(keep == null ? 0 : Math.Max(0, e.FindIndex(x => x.Key == keep)), true);
    }

    int seenFrom = -1, seenTo = -1;
    /// Makes the lines in sight (and one more on each side); the others come when you scroll to them.
    void Realize(bool changed) {
        double y0 = Math.Min(scroll.X, scroll.To), y1 = Math.Max(scroll.X, scroll.To) + Math.Max(viewH, RowView.H);
        int from = Math.Max(0, (int)(y0 / RowView.H) - 1), to = Math.Min(now.Count - 1, (int)(y1 / RowView.H) + 1);
        if (!changed && from == seenFrom && to == seenTo) return;
        seenFrom = from; seenTo = to;
        for (int i = from; i <= to; i++) {
            var e = now[i];
            RowView v;
            bool fresh = !views.TryGetValue(e.Key, out v);
            if (!fresh && v.E == e && !v.Gone) continue;
            if (fresh) { v = spare.Count > 0 ? spare.Pop() : new RowView(); views[e.Key] = v; if (v.Root.Parent == null) rows.Children.Add(v.Root); v.Root.Visibility = Visibility.Visible; }
            bool back = v.Gone; v.Gone = false;
            v.Update(e);
            double y = i * RowView.H;
            // Far away or new: it fades in where it belongs. Otherwise it glides there.
            if (fresh || back && v.Op.X < 0.2 || Math.Abs(v.Y.X - y) > viewH + 120) { v.Y.Jump(y + (fresh && changed ? 7 : 0)); v.Op.Jump(changed ? 0 : 1); }
            v.Y.To = y; v.Op.Set(0.22, 1); v.Op.To = 1;
        }
        // Every other line that is still there: to where it belongs now, or back on the pile. One that
        // kept its old place would lie on top of the new one there.
        Dictionary<string, int> place = null;
        foreach (var v in views.Values.ToArray()) {
            if (v.Gone) continue;
            if (place == null) { place = new Dictionary<string, int>(); for (int i = 0; i < now.Count; i++) place[now[i].Key] = i; }
            int at;
            if (!place.TryGetValue(v.E.Key, out at)) { v.Gone = true; v.Op.To = 0; v.Op.Set(0.12, 1); continue; }
            if (at >= from && at <= to) continue;
            if (changed || at < from - 6 || at > to + 6) PutAway(v); else v.Y.To = at * RowView.H;
        }
    }
    readonly Stack<RowView> spare = new Stack<RowView>();
    void PutAway(RowView v) { views.Remove(v.E.Key); v.Root.Visibility = Visibility.Collapsed; v.Gone = false; if (spare.Count < 24) spare.Push(v); else rows.Children.Remove(v.Root); }

    void Chips(string[] s) {
        chips.Children.Clear(); chipViews.Clear(); chipKeys.Clear();
        double x = 0;
        foreach (var c in s) {
            var f = c.Split('\x1f');
            if (f.Length < 2) continue;
            string key = f[0];
            var b = new Border { CornerRadius = new CornerRadius(14), Height = 28, Padding = new Thickness(13, 0, 13, 0), Cursor = Cursors.Hand, Child = UI.Text(f[1], 12.5, FontWeights.SemiBold, Colors.White) };
            ((TextBlock)b.Child).VerticalAlignment = VerticalAlignment.Center;
            b.Measure(new Size(300, 40));
            if (x + b.DesiredSize.Width > BarW - 32) break;
            b.MouseLeftButtonUp += (o, e) => { Pick(key); e.Handled = true; };
            UI.Put(chips, b, x, 0); x += b.DesiredSize.Width + 7;
            chipViews.Add(b); chipKeys.Add(key);
        }
        Paint();
    }
    void Paint() { for (int i = 0; i < chipViews.Count; i++) { bool on = chipKeys[i] == filter; chipViews[i].Background = UI.Brush(Color.FromArgb((byte)(on ? 0xE6 : 0x24), 255, 255, 255)); ((TextBlock)chipViews[i].Child).Foreground = UI.Brush(on ? Color.FromRgb(20, 20, 24) : Colors.White); } }
    void Pick(string key) { filter = filter == key ? "" : key; Paint(); Ask(); Keyboard.Focus(search.Box); }

    // ---- writing ------------------------------------------------------------------
    void Compose(bool on, Entry to, bool toMessage) {
        composing = on; person = on ? to : null;
        mode.To = on ? 1 : 0;
        chips.Visibility = on ? Visibility.Hidden : Visibility.Visible;
        if (!on) { if (isOpen && !closing) { Keyboard.Focus(search.Box); search.Box.CaretIndex = search.Box.Text.Length; } return; }
        tIcon.Children.Clear();
        tIcon.Children.Add(Icons.Badge(to == null ? "Beeper" : to.Net, 26));
        who.Box.Text = to == null ? "" : to.Name;
        person = to;
        msg.Box.Text = "";
        Fit(); msgW.Jump(msgW.To); whoW.Jump(whoW.To);
        Keyboard.Focus(msg.Box);
        Ask();
    }
    void Fit() {
        double a = Math.Max(UI.Width("message", 20, FontWeights.Normal), UI.Width(msg.Box.Text, 20, FontWeights.Normal)) + 26, b = Math.Max(UI.Width("name", 20, FontWeights.Normal), UI.Width(who.Box.Text, 20, FontWeights.Normal)) + 26;
        b = Math.Min(b, 180);
        double room = BarW - 56 - UI.Width("Send", 20, FontWeights.Normal) - UI.Width("to", 20, FontWeights.Normal) - 30 - 22 - b;
        a = Math.Min(a, room);
        msgW.To = a; whoW.To = b; msg.Width(a - 22); who.Width(b - 22);
    }
    void Take(Entry e) {   // the one the message goes to
        person = e; who.Box.Text = e.Name; who.Box.CaretIndex = e.Name.Length;
        tIcon.Children.Clear(); tIcon.Children.Add(Icons.Badge(e.Net, 26));
        Fit();
        if (msg.Box.Text.Trim().Length == 0) Keyboard.Focus(msg.Box);
        else { Keyboard.Focus(msg.Box); msg.Box.CaretIndex = msg.Box.Text.Length; }
        ShowPerson();
    }
    void Send() {
        if (sending) return;
        if (person == null || msg.Box.Text.Trim().Length == 0) { Nudge(); return; }
        sending = true;
        Say("send|" + E64(person.Key) + "|" + E64(msg.Box.Text.Trim()));
        note.Text = "Sending\u2026"; noteOn.To = 1; sentAt = Glass.Now;
    }
    void Sent(bool ok, string why) {
        if (!isOpen) return;
        note.Text = ok ? why != "" ? why : "Sent to " + (person == null ? "" : person.Name) : why;
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ok ? 850 : 2200) };
        double b = birth;
        t.Tick += (s, e) => { t.Stop(); if (birth != b || !isOpen) return; sending = false; if (ok) Hide(true); else { noteOn.To = 0; Keyboard.Focus(msg.Box); } };   // what you wrote stays
        t.Start();
    }
    double sentAt;
    static Quick self;
    /// The keyboard comes back to the bar, if it is still open.
    public static void Back() { if (self != null) self.Dispatcher.Invoke(new Action(() => { if (self.isOpen && !self.closing) self.Front(); else Holder.Give(); })); }
    void Nudge() { shake.V = 420; }

    void Go(bool other = false) {
        if (now.Count == 0 || chosen >= now.Count) { Nudge(); return; }
        var e = now[chosen];
        if (e.Kind == "send") { Send(); return; }
        if (e.Kind == "person") { Take(e); return; }
        if (e.Key == "a:send") { Compose(true, null, true); return; }
        Say("go|" + E64(e.Key) + "|" + (other ? "1" : "0"));
        Hide(true);
    }

    void OnKey(object s, KeyEventArgs e) {
        var k = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        if (e.Key == Key.ImeProcessed) return;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (sending && k == Key.Escape) { Hide(true); e.Handled = true; return; }   // it goes on without the bar
        if (closing || sending) { e.Handled = true; return; }
        e.Handled = Press(k, ctrl, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
    }
    bool Press(Key k, bool ctrl, bool shift) {
        switch (k) {
            case Key.Escape:
                if (composing) Compose(false, null, false); else if (search.Box.Text.Length > 0) search.Box.Text = ""; else Hide(true);
                if (!composing && isOpen && !closing) Ask();
                return true;
            case Key.Down: Choose(chosen + 1, true); return true;
            case Key.Up: Choose(chosen - 1, true); return true;
            case Key.PageDown: Choose(chosen + (int)MaxRows - 1, true); return true;
            case Key.PageUp: Choose(chosen - (int)MaxRows + 1, true); return true;
            case Key.Enter:
                if (composing && msg.Box.IsKeyboardFocused && person == null) { if (msg.Box.Text.Trim().Length == 0) Nudge(); else Keyboard.Focus(who.Box); }
                else Go(shift);   // with Shift: in the other app
                return true;
            case Key.Tab:
                if (composing) { if (msg.Box.IsKeyboardFocused) { Keyboard.Focus(who.Box); who.Box.SelectAll(); } else if (person == null && now.Count > 0 && now[chosen].Kind == "person") Take(now[chosen]); else Keyboard.Focus(msg.Box); }
                else if (now.Count > 0 && now[chosen].CanSend && now[chosen].Kind == "chat") {
                    if (!now[chosen].Ask) Compose(true, now[chosen], true); else { Say("go|" + E64("a:connect")); Hide(true); }   // Beeper asks first, once
                }
                else Nudge();
                return true;
            case Key.Back:
                if (composing && msg.Box.IsKeyboardFocused && msg.Box.Text.Length == 0) { Compose(false, null, false); Ask(); return true; }
                if (composing && who.Box.IsKeyboardFocused && who.Box.Text.Length == 0) { Keyboard.Focus(msg.Box); return true; }
                return false;
        }
        if (ctrl && !composing && k >= Key.D1 && k <= Key.D9) { int i = k - Key.D1; if (i < chipKeys.Count) { filter = chipKeys[i]; Paint(); Ask(); } return true; }
        return false;
    }

    // Used by the tests only: keys and pictures without touching the real keyboard.
    void Fake(string k) {
        if (k.StartsWith("text:")) { var b = composing ? (who.Box.IsKeyboardFocused ? who.Box : msg.Box) : search.Box; b.Text = D64(k.Substring(5)); b.CaretIndex = b.Text.Length; }
        else Press((Key)Enum.Parse(typeof(Key), k), false, false);
    }
    void Shot(string path) {
        Say("state|rows " + now.Count + "|chosen " + chosen + "|composing " + composing + "|focus " + (search.Box.IsKeyboardFocused ? "search" : msg.Box.IsKeyboardFocused ? "message" : who.Box.IsKeyboardFocused ? "name" : "none") + "|front " + (GetForegroundWindow() == hwnd) + "|person " + (person != null) + "|mem " + Process.GetCurrentProcess().PrivateMemorySize64 / 1048576);
    }
}

static class Program {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]
    static void Main(string[] args) {
        SetProcessDPIAware();
        Quick.Out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
        Glass.Failed = m => Quick.Say("error|" + m);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Quick.Say("error|" + e.ExceptionObject.ToString().Replace('\n', ' ').Replace('\r', ' '));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (s, e) => { Quick.Say("error|" + e.Exception.ToString().Replace('\n', ' ').Replace('\r', ' ')); e.Handled = true; };
        Glass.Init(args.Length > 0 ? args[0] : AppDomain.CurrentDomain.BaseDirectory);
        var w = new Quick();
        new WindowInteropHelper(w).EnsureHandle();
        app.Dispatcher.BeginInvoke(new Action(w.Rehearse), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var t = new Thread(() => {
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            string line;
            while ((line = input.ReadLine()) != null) { string l = line.Trim(); if (l != "") app.Dispatcher.BeginInvoke(new Action(() => w.Got(l))); }
            Environment.Exit(0);
        }) { IsBackground = true };
        t.Start();
        Quick.Say("ready");
        app.Run();
    }
}
}
