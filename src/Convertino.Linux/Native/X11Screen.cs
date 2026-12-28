using System.Runtime.InteropServices;
using Convertino.Services;

namespace Convertino.Native;

/// <summary>An area of an X11 screen for the recorder, over its own connection: through shared memory where the server is on this computer, with the pointer drawn in.</summary>
public sealed unsafe class X11Screen : IScreenSource
{
    const string Lib = "libX11.so.6", Ext = "libXext.so.6", Fixes = "libXfixes.so.3";
    [DllImport(Lib)] static extern IntPtr XDefaultVisual(IntPtr dpy, int screen);
    [DllImport(Lib)] static extern int XDefaultDepth(IntPtr dpy, int screen);
    [DllImport(Lib)] static extern int XDefaultScreen(IntPtr dpy);
    [DllImport(Lib)] static extern int XDisplayWidth(IntPtr dpy, int screen);
    [DllImport(Lib)] static extern int XDisplayHeight(IntPtr dpy, int screen);
    [DllImport(Lib)] static extern int XQueryTree(IntPtr dpy, IntPtr window, out IntPtr root, out IntPtr parent, out IntPtr children, out int count);
    [DllImport(Lib)] static extern int XGetWindowAttributes(IntPtr dpy, IntPtr window, out Attributes a);
    [DllImport(Ext)] static extern int XShmQueryExtension(IntPtr dpy);
    [DllImport(Ext)] static extern X11.XImage* XShmCreateImage(IntPtr dpy, IntPtr visual, uint depth, int format, IntPtr data, Segment* info, uint w, uint h);
    [DllImport(Ext)] static extern int XShmAttach(IntPtr dpy, Segment* info);
    [DllImport(Ext)] static extern int XShmDetach(IntPtr dpy, Segment* info);
    [DllImport(Ext)] static extern int XShmGetImage(IntPtr dpy, IntPtr drawable, X11.XImage* image, int x, int y, nuint planes);
    [DllImport(Fixes)] static extern int XFixesQueryExtension(IntPtr dpy, out int ev, out int err);
    [DllImport(Fixes)] static extern CursorImage* XFixesGetCursorImage(IntPtr dpy);
    [DllImport("libc")] static extern int shmget(int key, nuint size, int flags);
    [DllImport("libc")] static extern IntPtr shmat(int id, IntPtr at, int flags);
    [DllImport("libc")] static extern int shmdt(IntPtr at);
    [DllImport("libc")] static extern int shmctl(int id, int command, IntPtr buffer);

    [StructLayout(LayoutKind.Sequential)] struct Segment { public nuint Seg; public int Id; public IntPtr Address; public int ReadOnly; }
    [StructLayout(LayoutKind.Sequential)] struct CursorImage { public short X, Y; public ushort W, H, HotX, HotY; public nuint Serial; public nuint* Pixels; public nuint Atom; public byte* Name; }
    [StructLayout(LayoutKind.Sequential)]
    struct Attributes
    {
        public int X, Y, W, H, Border, Depth;
        public IntPtr Visual, Root;
        public int Class, BitGravity, WinGravity, BackingStore;
        public nuint Planes, Pixel;
        public int SaveUnder;
        public IntPtr Colormap;
        public int MapInstalled, MapState;
        public nint AllEvents, YourEvents, DoNotPropagate;
        public int OverrideRedirect;
        public IntPtr Screen;
    }

    readonly IntPtr _dpy, _root;
    readonly int _x, _y, _w, _h, _stride;
    readonly bool _pointer;
    readonly byte[] _last;
    Segment* _segment;
    X11.XImage* _image;
    (int X, int Y, nuint Serial) _cursor;

    public X11Screen(Spot area, bool pointer)
    {
        _dpy = X11.XOpenDisplay(IntPtr.Zero);
        if (_dpy == IntPtr.Zero) throw new InvalidOperationException("no X display");
        try
        {
            _root = X11.XDefaultRootWindow(_dpy);
            int screen = XDefaultScreen(_dpy);
            (_x, _y, _w, _h, _stride) = (area.X, area.Y, area.W, area.H, area.W * 4);
            if (_x < 0 || _y < 0 || area.Right > XDisplayWidth(_dpy, screen) || area.Bottom > XDisplayHeight(_dpy, screen)) throw new InvalidOperationException("outside the screen");
            _last = new byte[_stride * _h];
            int ev = 0, err = 0;
            try { _pointer = pointer && XFixesQueryExtension(_dpy, out ev, out err) != 0; } catch (DllNotFoundException) { }
            try { Share(screen); } catch (DllNotFoundException) { }
            if (Read() == null) throw new InvalidOperationException(L.En("This screen can't be recorded: it has fewer than 24 bits of colour"));
        }
        catch { Dispose(); throw; }
    }

    void Share(int screen)
    {
        // a server on another computer has no memory in common with us
        if (Environment.GetEnvironmentVariable("DISPLAY") is not { } d || !d.StartsWith(':') || XShmQueryExtension(_dpy) == 0) return;
        _segment = (Segment*)NativeMemory.AllocZeroed((nuint)sizeof(Segment));
        _image = XShmCreateImage(_dpy, XDefaultVisual(_dpy, screen), (uint)XDefaultDepth(_dpy, screen), X11.ZPixmap, IntPtr.Zero, _segment, (uint)_w, (uint)_h);
        if (_image == null) return;
        if (_image->bits_per_pixel != 32) { Unshare(); return; }
        _segment->Id = shmget(0, (nuint)(_image->bytes_per_line * _h), 0x200 | 0x180 /* new, only for this user */);
        if (_segment->Id < 0) { Unshare(); return; }
        _segment->Address = shmat(_segment->Id, IntPtr.Zero, 0);
        if (_segment->Address == -1) { _segment->Address = IntPtr.Zero; shmctl(_segment->Id, 0, IntPtr.Zero); Unshare(); return; }
        _image->data = _segment->Address;
        XShmAttach(_dpy, _segment);
        X11.XSync(_dpy, false);
        shmctl(_segment->Id, 0, IntPtr.Zero); // gone as soon as both sides let go of it, a crash included
        if (XShmGetImage(_dpy, _root, _image, _x, _y, nuint.MaxValue) == 0) Unshare();
    }

    void Unshare()
    {
        if (_segment == null) return;
        if (_segment->Address != IntPtr.Zero) { XShmDetach(_dpy, _segment); X11.XSync(_dpy, false); shmdt(_segment->Address); }
        if (_image != null) { _image->data = IntPtr.Zero; X11.XFree((IntPtr)_image); _image = null; }
        NativeMemory.Free(_segment);
        _segment = null;
    }

    byte[]? _copy;

    /// <summary>The area without gaps between rows; null when it can't be read.</summary>
    byte[]? Read()
    {
        if (_image != null)
        {
            if (XShmGetImage(_dpy, _root, _image, _x, _y, nuint.MaxValue) == 0) return null;
            _copy ??= new byte[_stride * _h];
            for (int y = 0; y < _h; y++) new ReadOnlySpan<byte>((void*)(_image->data + y * _image->bytes_per_line), _stride).CopyTo(_copy.AsSpan(y * _stride));
            return _copy;
        }
        var raw = X11.Capture(_dpy, _x, _y, _w, _h, out int stride);
        if (raw == null || stride == _stride) return raw;
        _copy ??= new byte[_stride * _h];
        for (int y = 0; y < _h; y++) raw.AsSpan(y * stride, _stride).CopyTo(_copy.AsSpan(y * _stride));
        return _copy;
    }

    public bool Grab(byte[] bgra)
    {
        if (Read() is not { } now) return false; // the screen is being set up anew: what was there stays
        var c = _pointer ? XFixesGetCursorImage(_dpy) : null;
        try
        {
            var cursor = c == null ? default : (c->X - c->HotX - _x, c->Y - c->HotY - _y, c->Serial);
            if (cursor == _cursor && now.AsSpan().SequenceEqual(_last)) return false;
            _cursor = cursor;
            now.CopyTo(_last, 0);
            now.CopyTo(bgra, 0);
            if (c != null) Draw(c, cursor.Item1, cursor.Item2, bgra);
            return true;
        }
        finally { if (c != null) X11.XFree((IntPtr)c); }
    }

    /// <summary>Its colours come multiplied by how solid they are, one long for each pixel.</summary>
    void Draw(CursorImage* c, int left, int top, byte[] bgra)
    {
        for (int y = Math.Max(0, -top); y < c->H && top + y < _h; y++)
            for (int x = Math.Max(0, -left); x < c->W && left + x < _w; x++)
            {
                uint p = (uint)c->Pixels[y * c->W + x];
                uint a = p >> 24;
                if (a == 0) continue;
                int o = (top + y) * _stride + (left + x) * 4;
                for (int i = 0; i < 3; i++) bgra[o + i] = (byte)Math.Min(255, (p >> i * 8 & 255) + bgra[o + i] * (255 - a) / 255);
            }
    }

    /// <summary>The window at this point with its frame, cut to the screen; menus and this app's own bars don't count.</summary>
    public static Spot? WindowAt(IntPtr dpy, int px, int py)
    {
        if (XQueryTree(dpy, X11.XDefaultRootWindow(dpy), out _, out _, out var children, out int n) == 0 || children == IntPtr.Zero) return null;
        try
        {
            int screen = XDefaultScreen(dpy);
            // bottom to top
            for (int i = n - 1; i >= 0; i--)
            {
                if (XGetWindowAttributes(dpy, ((IntPtr*)children)[i], out var a) == 0 || a.MapState != 2 || a.Class != 1 || a.OverrideRedirect != 0) continue;
                var s = new Spot(a.X, a.Y, a.W + a.Border * 2, a.H + a.Border * 2);
                if (!s.Has(px, py)) continue;
                int l = Math.Max(0, s.X), t = Math.Max(0, s.Y), r = Math.Min(XDisplayWidth(dpy, screen), s.Right), b = Math.Min(XDisplayHeight(dpy, screen), s.Bottom);
                return new Spot(l, t, r - l, b - t);
            }
            return null;
        }
        finally { X11.XFree(children); }
    }

    public void Dispose()
    {
        Unshare();
        if (_dpy != IntPtr.Zero) X11.XCloseDisplay(_dpy);
    }
}
