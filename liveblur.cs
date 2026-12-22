// The live blur behind the Tinted bubble (Windows 11). Windows' own compositor
// blurs whatever is behind a small helper window that sits right under the
// bubble and is cut to its shape; the bubble draws its tint and text on top.
// Nothing is captured or recorded: the picture never leaves the graphics card.
//
// bubble.ps1 compiles this in the background (C# 5 only) and calls it by name.
// Anything that fails here just leaves the bubble with its photographed blur.
// Every method has to run on the bubble's UI thread.

using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Comp = Windows.UI.Composition;

namespace FennNotify {

[ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICompositorDesktopInterop {
    [PreserveSig] int CreateDesktopWindowTarget(IntPtr hwnd, bool topmost, out IntPtr target);
}

public static class LiveBlurWindow {
    [StructLayout(LayoutKind.Sequential)] struct QueueOptions { public int Size, Thread, Apartment; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(QueueOptions o, out IntPtr controller);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);

    static IntPtr queue;
    static IntPtr window;
    static Comp.Compositor comp;
    static Comp.CompositionTarget target;
    static Comp.ContainerVisual root;
    static Comp.CompositionBackdropBrush behind;

    // One blurred shape: the bubble (the first), the edges under it, the older messages.
    sealed class Bit {
        public Comp.ContainerVisual Visual;
        public Comp.SpriteVisual Blur;
        public Comp.CompositionRoundedRectangleGeometry Shape;
    }
    static readonly System.Collections.Generic.List<Bit> pieces = new System.Collections.Generic.List<Bit>();

    static Bit Get(int i) {
        while (pieces.Count <= i) {
            var p = new Bit { Visual = comp.CreateContainerVisual(), Blur = comp.CreateSpriteVisual(), Shape = comp.CreateRoundedRectangleGeometry() };
            p.Blur.Brush = behind;
            p.Blur.Size = p.Visual.Size = root.Size;
            p.Visual.Children.InsertAtTop(p.Blur);
            p.Visual.Clip = comp.CreateGeometricClip(p.Shape);
            p.Visual.Opacity = 0;
            root.Children.InsertAtTop(p.Visual);
            pieces.Add(p);
        }
        return pieces[i];
    }

    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    static void Create() {
        QueueOptions o;
        o.Size = 12; o.Thread = 2; o.Apartment = 0;  // this thread, its apartment as it is
        if (queue == IntPtr.Zero) Check(CreateDispatcherQueueController(o, out queue));
        comp = new Comp.Compositor();
        // A popup that is never activated, isn't in the taskbar and lets every click through.
        // WS_EX_LAYERED | TRANSPARENT | NOACTIVATE | TOOLWINDOW | TOPMOST | NOREDIRECTIONBITMAP
        // Not a WPF window: WPF takes WS_EX_LAYERED away, and clicks only go through with it.
        window = CreateWindowEx(0x00080000 | 0x20 | 0x08000000 | 0x80 | 0x8 | 0x00200000, "Static", "Fenn notification blur",
            unchecked((int)0x80000000), 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (window == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        SetLayeredWindowAttributes(window, 0, 255, 2);
        int on = 1;
        Check(DwmSetWindowAttribute(window, 17, ref on, 4));  // DWMWA_USE_HOSTBACKDROPBRUSH
        IntPtr t;
        Check(((ICompositorDesktopInterop)(object)comp).CreateDesktopWindowTarget(window, false, out t));
        target = (Comp.CompositionTarget)Marshal.GetObjectForIUnknown(t);
        Marshal.Release(t);
        root = comp.CreateContainerVisual();
        behind = comp.CreateHostBackdropBrush();
        target.Root = root;
    }

    /// Shows the (still empty) blur window right under `above`, in screen pixels.
    public static void Show(IntPtr above, int x, int y, int w, int h) {
        if (window == IntPtr.Zero) Create();
        root.Opacity = 0;
        root.Size = new Vector2(w, h);
        foreach (var p in pieces) { p.Visual.Size = p.Blur.Size = root.Size; p.Visual.Opacity = 0; }
        SetWindowPos(window, above, x, y, w, h, 0x0010 | 0x0040);  // no activation, show
    }

    /// The blurred shape inside the window: every frame while the bubble is out.
    public static void Shape(IntPtr above, double x, double y, double w, double h, double r, double opacity) {
        if (window == IntPtr.Zero) return;
        // Whatever slipped in between (Fenn raising itself) goes back under both.
        if (GetWindow(above, 2) != window)
            SetWindowPos(window, above, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        root.Opacity = 1;
        Piece(0, x, y, w, h, r, opacity);
    }

    /// Another blurred shape next to the bubble, from 1 on; opacity 0 takes it away.
    public static void Extra(int i, double x, double y, double w, double h, double r, double opacity) {
        if (window != IntPtr.Zero) Piece(i, x, y, w, h, r, opacity);
    }

    static void Piece(int i, double x, double y, double w, double h, double r, double opacity) {
        var p = Get(i);
        p.Visual.Opacity = (float)Math.Max(0, Math.Min(1, opacity));
        if (opacity <= 0) return;
        p.Shape.Offset = new Vector2((float)x, (float)y);
        p.Shape.Size = new Vector2((float)Math.Max(0, w), (float)Math.Max(0, h));
        p.Shape.CornerRadius = new Vector2((float)Math.Max(0, r));
    }

    public static void Hide() {
        if (window == IntPtr.Zero) return;
        root.Opacity = 0;
        ShowWindow(window, 0);
    }
}
}
