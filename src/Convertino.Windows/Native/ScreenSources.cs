using System.Runtime.InteropServices;
using Convertino.Services;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace Convertino.Native;

/// <summary>An area of the desktop for the recorder: Windows.Graphics.Capture, one capture for each monitor it touches; where that doesn't work (some remote sessions), GDI.</summary>
static class ScreenSources
{
    public static IScreenSource Open(RECT area, bool pointer)
    {
        try { if (GraphicsCaptureSession.IsSupported()) return new MonitorsSource(area, pointer); }
        catch (Exception ex) { Log.Error("recording: graphics capture", ex); }
        Log.Info("recording: GDI");
        return new GdiSource(area, pointer);
    }
}

/// <summary>Several monitors, each putting its part into the same picture.</summary>
sealed class MonitorsSource : IScreenSource
{
    readonly List<GraphicsSource> _parts = [];

    public MonitorsSource(RECT area, bool pointer)
    {
        try
        {
            foreach (var (monitor, rect, name) in Displays.All())
            {
                int l = Math.Max(area.Left, rect.Left), t = Math.Max(area.Top, rect.Top), r = Math.Min(area.Right, rect.Right), b = Math.Min(area.Bottom, rect.Bottom);
                if (l >= r || t >= b) continue;
                _parts.Add(new GraphicsSource(GraphicsSource.ForMonitor(monitor), new RectInt32(l - rect.Left, t - rect.Top, r - l, b - t), l - area.Left, t - area.Top, area.Width, pointer, Displays.HdrWhite(name)));
            }
            if (_parts.Count == 0) throw new InvalidOperationException("no monitor there");
            foreach (var p in _parts) p.WaitForPicture();
        }
        catch { Dispose(); throw; }
    }

    public bool Grab(byte[] bgra)
    {
        bool any = false;
        foreach (var p in _parts) any |= p.Grab(bgra);
        return any;
    }

    public void Dispose() { foreach (var p in _parts) p.Dispose(); }
}

/// <summary>
/// One captured monitor. Windows hands over a picture whenever something changed; the newest is kept until the recorder
/// asks. An HDR monitor gives light, not colours: its pictures are brought back to what the screen shows for ordinary
/// windows, or they would come out pale.
/// </summary>
sealed unsafe class GraphicsSource : IScreenSource
{
    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, int levelCount, int sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr h);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr h);

    static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0"),
        DxgiAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1"), Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c"),
        ItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"), Item = new("79c3f95b-31f7-4ec2-a464-632ef5d30760"), Session3 = new("f2cdd966-22ae-5ea1-9596-3a289344c3be");

    [StructLayout(LayoutKind.Sequential)]
    struct TextureDesc { public int Width, Height, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)]
    struct Mapped { public byte* Data; public int Row, Depth; }
    [StructLayout(LayoutKind.Sequential)]
    struct Box { public int Left, Top, Front, Right, Bottom, Back; }

    readonly RectInt32 _crop;
    readonly int _x, _y, _stride;
    readonly byte[]? _light; // an HDR value (half float) to a byte
    readonly DirectXPixelFormat _format;
    readonly object _gate = new();
    readonly GraphicsCaptureItem _item;
    ComPtr _device, _context, _staging;
    IDirect3DDevice? _winrt;
    Direct3D11CaptureFramePool? _pool;
    GraphicsCaptureSession? _session;
    Direct3D11CaptureFrame? _latest;
    SizeInt32 _size;
    readonly ManualResetEventSlim _first = new(false);
    bool _closed;

    public static GraphicsCaptureItem ForMonitor(IntPtr monitor)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        ComPtr.Check(WindowsCreateString(name, name.Length, out var h));
        try
        {
            ComPtr.Check(RoGetActivationFactory(h, ItemInterop, out var f));
            using var factory = new ComPtr(f);
            IntPtr item;
            var iid = Item;
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, IntPtr, Guid*, IntPtr*, int>)factory[4])(factory.This, monitor, &iid, &item));
            try { return GraphicsCaptureItem.FromAbi(item); } finally { Marshal.Release(item); }
        }
        finally { WindowsDeleteString(h); }
    }

    /// <param name="crop">What to take of the monitor, and where its top left corner goes in the recorder's picture (<paramref name="width"/> pixels wide).</param>
    /// <param name="white">How bright white is on an HDR monitor, in units of 80 nits; null: an ordinary one.</param>
    public GraphicsSource(GraphicsCaptureItem item, RectInt32 crop, int x, int y, int width, bool pointer, double? white)
    {
        (_item, _crop, _x, _y, _stride) = (item, crop, x, y, width * 4);
        _light = white is { } w ? Light(w) : null;
        _format = white != null ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized;
        try
        {
            // the graphics card, or the software device where there is none (virtual machines)
            const uint bgraSupport = 0x20;
            if (D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, bgraSupport, IntPtr.Zero, 0, 7, out var d, out _, out var c) < 0)
                ComPtr.Check(D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, bgraSupport, IntPtr.Zero, 0, 7, out d, out _, out c));
            (_device, _context) = (new(d), new(c));
            using (var mt = _context.As(Multithread)) ((delegate* unmanaged[Stdcall]<void*, int, int>)mt[5])(mt.This, 1);
            using (var dxgi = _device.As(DxgiDevice))
            {
                ComPtr.Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi.P, out var w3));
                try { _winrt = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(w3); } finally { Marshal.Release(w3); }
            }
            var desc = new TextureDesc { Width = crop.Width, Height = crop.Height, Mips = 1, Array = 1, Format = white != null ? 10 : 87, Samples = 1, Usage = 3 /* staging */, Cpu = 0x20000 /* read */ };
            IntPtr t;
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, TextureDesc*, void*, IntPtr*, int>)_device[5])(_device.This, &desc, null, &t));
            _staging = new(t);
            _size = item.Size;
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrt, _format, 3, _size);
            _pool.FrameArrived += Arrived;
            _session = _pool.CreateCaptureSession(item);
            _session.IsCursorCaptureEnabled = pointer;
            // Windows 11 can leave out its yellow border: the recorder draws a frame of its own
            try { using var s = new ComPtr(WinRT.MarshalInspectable<object>.FromManaged(_session)); using var s3 = s.As(Session3); ((delegate* unmanaged[Stdcall]<void*, byte, int>)s3[7])(s3.This, 0); }
            catch (Exception ex) when (ex is InvalidCastException or COMException) { }
            _session.StartCapture();
        }
        catch { Dispose(); throw; }
    }

    void Arrived(Direct3D11CaptureFramePool pool, object _)
    {
        try
        {
            lock (_gate)
            {
                if (_closed || pool.TryGetNextFrame() is not { } f) return;
                _latest?.Dispose();
                _latest = f;
                // another resolution: the area stays where it is on the monitor
                if (f.ContentSize.Width != _size.Width || f.ContentSize.Height != _size.Height)
                {
                    _size = f.ContentSize;
                    f.Dispose();
                    _latest = null;
                    if (_size.Width > 0 && _size.Height > 0) pool.Recreate(_winrt, _format, 3, _size);
                    return;
                }
            }
            _first.Set();
        }
        catch (Exception ex) { Log.Error("recording: picture", ex); }
    }

    /// <summary>The first picture comes right after the start, changed or not.</summary>
    public void WaitForPicture() { if (!_first.Wait(3000)) throw new TimeoutException("no picture from the monitor"); }

    public bool Grab(byte[] bgra)
    {
        Direct3D11CaptureFrame? f;
        lock (_gate) (f, _latest) = (_latest, null);
        if (f == null) return false;
        using (f)
        {
            int w = Math.Min(_crop.Width, f.ContentSize.Width - _crop.X), h = Math.Min(_crop.Height, f.ContentSize.Height - _crop.Y);
            if (w <= 0 || h <= 0) return false;
            using var surface = new ComPtr(WinRT.MarshalInterface<IDirect3DSurface>.FromManaged(f.Surface));
            using var access = surface.As(DxgiAccess);
            IntPtr t;
            var iid = Texture2D;
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, Guid*, IntPtr*, int>)access[3])(access.This, &iid, &t));
            using var texture = new ComPtr(t);
            var box = new Box { Left = _crop.X, Top = _crop.Y, Right = _crop.X + w, Bottom = _crop.Y + h, Back = 1 };
            ((delegate* unmanaged[Stdcall]<void*, void*, int, int, int, int, void*, int, Box*, void>)_context[46])(_context.This, _staging.This, 0, 0, 0, 0, texture.This, 0, &box);
            Mapped m;
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, void*, int, int, int, Mapped*, int>)_context[14])(_context.This, _staging.This, 0, 1, 0, &m));
            try
            {
                for (int y = 0; y < h; y++)
                {
                    var to = bgra.AsSpan((_y + y) * _stride + _x * 4, w * 4);
                    if (_light == null) new ReadOnlySpan<byte>(m.Data + (long)y * m.Row, w * 4).CopyTo(to);
                    else
                    {
                        var from = new ReadOnlySpan<ushort>(m.Data + (long)y * m.Row, w * 4);
                        for (int i = 0; i + 3 < to.Length; i += 4) (to[i], to[i + 1], to[i + 2]) = (_light[from[i + 2]], _light[from[i + 1]], _light[from[i]]);
                    }
                }
            }
            finally { ((delegate* unmanaged[Stdcall]<void*, void*, int, void>)_context[15])(_context.This, _staging.This, 0); }
        }
        return true;
    }

    /// <summary>Linear light to the bytes an ordinary screen would show: every possible half float, looked up. Brighter than white is white.</summary>
    internal static byte[] Light(double white)
    {
        var table = new byte[65536];
        for (int i = 0; i < 65536; i++)
        {
            double v = (double)BitConverter.UInt16BitsToHalf((ushort)i) / white;
            if (double.IsNaN(v)) continue;
            v = Math.Clamp(v, 0, 1);
            table[i] = (byte)Math.Round(255 * (v <= .0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - .055));
        }
        return table;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _latest?.Dispose();
            _latest = null;
        }
        _session?.Dispose();
        _pool?.Dispose();
        _winrt?.Dispose();
        _staging.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}

/// <summary>The way screens were always read: slower, but it works where nothing else does.</summary>
sealed class GdiSource : IScreenSource
{
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
    [StructLayout(LayoutKind.Sequential)] struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public POINT At; }
    [StructLayout(LayoutKind.Sequential)] struct IconInfo { public int Icon, X, Y; public IntPtr Mask, Colour; }

    readonly RECT _area;
    readonly bool _pointer;
    readonly IntPtr _dc, _dib, _old, _bits;

    public GdiSource(RECT area, bool pointer)
    {
        (_area, _pointer) = (area, pointer);
        var screen = Win32.GetDC(IntPtr.Zero);
        _dc = Win32.CreateCompatibleDC(screen);
        var head = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = area.Width, biHeight = -area.Height, biPlanes = 1, biBitCount = 32 };
        _dib = Win32.CreateDIBSection(screen, ref head, 0, out _bits, IntPtr.Zero, 0);
        Win32.ReleaseDC(IntPtr.Zero, screen);
        if (_dib == IntPtr.Zero) { Win32.DeleteDC(_dc); throw new OutOfMemoryException(); }
        _old = Win32.SelectObject(_dc, _dib);
    }

    public bool Grab(byte[] bgra)
    {
        var screen = Win32.GetDC(IntPtr.Zero);
        try { if (!BitBlt(_dc, 0, 0, _area.Width, _area.Height, screen, _area.Left, _area.Top, Win32.SRCCOPY)) return false; } // the lock screen: what was there stays
        finally { Win32.ReleaseDC(IntPtr.Zero, screen); }
        var c = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (_pointer && GetCursorInfo(ref c) && c.Flags == 1 && GetIconInfo(c.Cursor, out var i))
        {
            DrawIconEx(_dc, c.At.X - _area.Left - i.X, c.At.Y - _area.Top - i.Y, c.Cursor, 0, 0, 0, IntPtr.Zero, 3);
            Win32.DeleteObject(i.Mask);
            if (i.Colour != IntPtr.Zero) Win32.DeleteObject(i.Colour);
        }
        Marshal.Copy(_bits, bgra, 0, _area.Width * _area.Height * 4);
        return true;
    }

    public void Dispose() { Win32.SelectObject(_dc, _old); Win32.DeleteObject(_dib); Win32.DeleteDC(_dc); }
}

/// <summary>The monitors, and how HDR ones are set.</summary>
static class Displays
{
    delegate bool MonitorEnum(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnum callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfoEx(IntPtr monitor, ref InfoEx info);
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out int paths, out int modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref int paths, byte[] path, ref int modes, byte[] mode, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] request);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct InfoEx { public int Size; public RECT Monitor, Work; public int Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }

    public static List<(IntPtr Handle, RECT Rect, string Name)> All()
    {
        var list = new List<(IntPtr, RECT, string)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var i = new InfoEx { Size = Marshal.SizeOf<InfoEx>(), Name = "" };
            if (GetMonitorInfoEx(m, ref i)) list.Add((m, i.Monitor, i.Name));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    delegate bool WindowEnum(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowEnum callback, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int process);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    /// <summary>The part on the screens of another program's window at this point, without its shadow.</summary>
    public static RECT? WindowAt(POINT p)
    {
        RECT? found = null;
        // from the top one down
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            GetWindowThreadProcessId(h, out int process);
            if (process == Environment.ProcessId) return true;
            const int cloaked = 14, bounds = 9;
            if (DwmGetWindowAttribute(h, cloaked, out int hidden, 4) == 0 && hidden != 0) return true;
            if (DwmGetWindowAttribute(h, bounds, out RECT r, 16) != 0 || !r.Contains(p)) return true;
            found = r;
            return false;
        }, IntPtr.Zero);
        if (found is not { } w) return null;
        var all = All().Select(d => d.Rect).ToList();
        return new RECT { Left = Math.Max(w.Left, all.Min(a => a.Left)), Top = Math.Max(w.Top, all.Min(a => a.Top)), Right = Math.Min(w.Right, all.Max(a => a.Right)), Bottom = Math.Min(w.Bottom, all.Max(a => a.Bottom)) };
    }

    /// <summary>White of ordinary windows on this monitor in units of 80 nits, when it is in HDR; null when it isn't or Windows won't say.</summary>
    public static double? HdrWhite(string name) => White(name) is (true, var white) ? white : null;

    internal static (bool Hdr, double White)? White(string name)
    {
        const uint active = 2;
        const int pathSize = 72, modeSize = 64;
        if (GetDisplayConfigBufferSizes(active, out int paths, out int modes) != 0) return null;
        byte[] path = new byte[paths * pathSize], mode = new byte[modes * modeSize];
        if (QueryDisplayConfig(active, ref paths, path, ref modes, mode, IntPtr.Zero) != 0) return null;
        // the three questions share a head: what, how long, which graphics card, which output
        static byte[]? Ask(int what, int size, ReadOnlySpan<byte> of)
        {
            var r = new byte[size];
            BitConverter.TryWriteBytes(r.AsSpan(0), what);
            BitConverter.TryWriteBytes(r.AsSpan(4), size);
            of[..12].CopyTo(r.AsSpan(8));
            return DisplayConfigGetDeviceInfo(r) == 0 ? r : null;
        }
        for (int i = 0; i < paths; i++)
        {
            var p = path.AsSpan(i * pathSize, pathSize);
            if (Ask(1, 84, p) is not { } source || System.Text.Encoding.Unicode.GetString(source, 20, 64).TrimEnd('\0') != name) continue;
            var target = p[20..];
            bool hdr = Ask(9, 32, target) is { } colour && (BitConverter.ToInt32(colour, 20) & 2) != 0;
            return (hdr, Ask(11, 24, target) is { } white && BitConverter.ToInt32(white, 20) is > 0 and var level ? level / 1000.0 : 2.5); // 200 nits
        }
        return null;
    }
}
