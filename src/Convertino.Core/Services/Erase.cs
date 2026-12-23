using ImageMagick;

namespace Convertino.Services;

/// <summary>
/// "Erase": paint over something and LaMa (Apache-2.0) fills it in from what surrounds it. This is the whole editor but its
/// window: the picture, what's painted, undo. Pixels that weren't painted over never change.
/// </summary>
public sealed class EraseSession
{
    static readonly OnnxModel Net = new("erase", gpu: false, minutes: 10); // DirectML can't run its Fourier layers; a CPU needs 1–3 s
    const int Side = 512; // the model's only size
    const int MaxUndo = 30;

    readonly Pixels _p;
    readonly byte[] _before;
    byte[] _mask;
    readonly List<(byte[]? Mask, List<(int X, int Y, int W, int H, byte[] Px)>? Patches)> _undo = [];

    public int W => _p.W;
    public int H => _p.H;
    /// <summary>Something is painted and waits to be filled.</summary>
    public bool Painted { get; private set; }
    public bool Changed { get; private set; }
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Opening the model takes about ten seconds: begun while the person is still painting.</summary>
    public static Task WarmUp(CancellationToken ct) => Net.Load(ct);

    public EraseSession(MagickImage img)
    {
        _p = Pixels.Of(img);
        _before = (byte[])_p.Rgba.Clone();
        _mask = new byte[W * H];
    }

    /// <summary>Remember the paint as it is now; call before a new stroke.</summary>
    public void BeginStroke() => Push((Compress(_mask), null));

    void Push((byte[]?, List<(int, int, int, int, byte[])>?) step)
    {
        _undo.Add(step);
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
    }

    /// <summary>Paint a round brush along a line, in image pixels.</summary>
    public void Stroke(double x0, double y0, double x1, double y1, double radius)
    {
        radius = Math.Max(0.7, radius);
        int l = (int)Math.Max(0, Math.Min(x0, x1) - radius), r = (int)Math.Min(W - 1, Math.Max(x0, x1) + radius);
        int t = (int)Math.Max(0, Math.Min(y0, y1) - radius), b = (int)Math.Min(H - 1, Math.Max(y0, y1) + radius);
        double dx = x1 - x0, dy = y1 - y0, len = dx * dx + dy * dy, r2 = radius * radius;
        for (int y = t; y <= b; y++)
            for (int x = l; x <= r; x++)
            {
                double px = x + .5 - x0, py = y + .5 - y0, k = len > 0 ? Math.Clamp((px * dx + py * dy) / len, 0, 1) : 0;
                px -= k * dx; py -= k * dy;
                if (px * px + py * py <= r2) { _mask[y * W + x] = 1; Painted = true; }
            }
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var (mask, patches) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        if (patches != null)
            foreach (var (x, y, w, h, px) in Enumerable.Reverse(patches))
                for (int r = 0; r < h; r++) Buffer.BlockCopy(px, r * w * 4, _p.Rgba, ((y + r) * W + x) * 4, w * 4);
        if (mask != null) _mask = Decompress(mask, W * H);
        Painted = _mask.AsSpan().Contains((byte)1);
        Changed = !_p.Rgba.AsSpan().SequenceEqual(_before);
    }

    public void Reset()
    {
        Buffer.BlockCopy(_before, 0, _p.Rgba, 0, _before.Length);
        Array.Clear(_mask);
        _undo.Clear();
        Painted = Changed = false;
    }

    /// <summary>Fill everything painted. On cancel or failure the picture stays as it was.</summary>
    public async Task Fill(CancellationToken ct, Action<double>? report = null)
    {
        if (!Painted) return;
        using var lease = await Net.Enter(ct);
        await Task.Run(() =>
        {
            var work = (byte[])_p.Rgba.Clone();
            var left = (byte[])_mask.Clone();
            var patches = new List<(int, int, int, int, byte[])>();
            var spots = Spots();
            for (int i = 0; i < spots.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                report?.Invoke(i / (double)spots.Count);
                var (x, y, w, h) = spots[i];
                var old = new byte[w * h * 4];
                for (int r = 0; r < h; r++) Buffer.BlockCopy(_p.Rgba, ((y + r) * W + x) * 4, old, r * w * 4, w * 4);
                patches.Add((x, y, w, h, old));
                foreach (var (px, py, pw, ph) in Parts(x, y, w, h)) FillOne(work, left, px, py, pw, ph, ct);
            }
            ct.ThrowIfCancellationRequested();
            Push((Compress(_mask), patches));
            Buffer.BlockCopy(work, 0, _p.Rgba, 0, work.Length);
            Array.Clear(_mask);
            Painted = false;
            Changed = true;
        }, ct);
    }

    /// <summary>Boxes around separate painted places; ones that nearly touch count as one.</summary>
    List<(int X, int Y, int W, int H)> Spots()
    {
        // on a coarse grid: a cell is on when anything in it is painted
        const int cell = 8;
        int gw = (W + cell - 1) / cell, gh = (H + cell - 1) / cell;
        var g = new bool[gw * gh];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++) if (_mask[y * W + x] != 0) g[y / cell * gw + x / cell] = true;
        var boxes = new List<(int L, int T, int R, int B)>();
        var stack = new Stack<int>();
        for (int s = 0; s < g.Length; s++)
        {
            if (!g[s]) continue;
            int l = gw, t = gh, r = 0, b = 0;
            stack.Push(s); g[s] = false;
            while (stack.TryPop(out int c))
            {
                int cx = c % gw, cy = c / gw;
                l = Math.Min(l, cx); r = Math.Max(r, cx); t = Math.Min(t, cy); b = Math.Max(b, cy);
                for (int ny = Math.Max(0, cy - 1); ny <= Math.Min(gh - 1, cy + 1); ny++)
                    for (int nx = Math.Max(0, cx - 1); nx <= Math.Min(gw - 1, cx + 1); nx++)
                        if (g[ny * gw + nx]) { g[ny * gw + nx] = false; stack.Push(ny * gw + nx); }
            }
            boxes.Add((l * cell, t * cell, Math.Min(W, (r + 1) * cell), Math.Min(H, (b + 1) * cell)));
        }
        for (bool again = true; again;)
        {
            again = false;
            for (int i = 0; i < boxes.Count && !again; i++)
                for (int j = i + 1; j < boxes.Count && !again; j++)
                {
                    var (a, b) = (boxes[i], boxes[j]);
                    int gap = Math.Max(24, Math.Max(Math.Max(a.R - a.L, a.B - a.T), Math.Max(b.R - b.L, b.B - b.T)) / 4);
                    if (a.L - gap > b.R || b.L - gap > a.R || a.T - gap > b.B || b.T - gap > a.B) continue;
                    boxes[i] = (Math.Min(a.L, b.L), Math.Min(a.T, b.T), Math.Max(a.R, b.R), Math.Max(a.B, b.B));
                    boxes.RemoveAt(j);
                    again = true;
                }
        }
        return [.. boxes.Select(b => (b.L, b.T, b.R - b.L, b.B - b.T))];
    }

    /// <summary>A long thin place (a wire, a pole) goes piece by piece: whole, it would be shrunk to the model's size and come back blurred.</summary>
    static IEnumerable<(int X, int Y, int W, int H)> Parts(int x, int y, int w, int h)
    {
        int len = Math.Max(w, h), thick = Math.Min(w, h), piece = Math.Max(Math.Max(Side / 2, thick * 3 / 2), len / 12);
        int n = Math.Max(1, (int)Math.Round(len / (double)piece));
        for (int i = 0; i < n; i++)
        {
            int a = len * i / n, b = len * (i + 1) / n;
            yield return w >= h ? (x + a, y, b - a, h) : (x, y + a, w, b - a);
        }
    }

    /// <summary>One box: a square around it with as much surroundings again, at 512² through the model, its painted pixels put back.</summary>
    void FillOne(byte[] px, byte[] left, int x, int y, int w, int h, CancellationToken ct)
    {
        int side = Math.Max(Side, 2 * Math.Max(w, h));
        side = Math.Max(Math.Min(side, Math.Max(W, H)), Math.Max(w, h));
        // inside the picture where it fits
        int x0 = side >= W ? (W - side) / 2 : Math.Clamp(x + w / 2 - side / 2, 0, W - side);
        int y0 = side >= H ? (H - side) / 2 : Math.Clamp(y + h / 2 - side / 2, 0, H - side);

        var crop = new byte[side * side * 4];
        Parallel.For(0, side, r =>
        {
            int sy = Math.Clamp(y0 + r, 0, H - 1);
            for (int c = 0; c < side; c++)
            {
                int s = sy * W + Math.Clamp(x0 + c, 0, W - 1), d = (r * side + c) * 4;
                bool hole = left[s] != 0;
                crop[d] = px[s * 4]; crop[d + 1] = px[s * 4 + 1]; crop[d + 2] = px[s * 4 + 2];
                crop[d + 3] = hole ? (byte)0 : (byte)255;
            }
        });
        // what's painted over bleeds away first, so that shrinking doesn't smear it into the surroundings
        var known = (byte[])crop.Clone();
        Pixels.Bleed(known, side, side);
        const int n = Side * Side;
        byte[] small, hole;
        using (var img = Raw(known, side)) using (var m = Raw(crop, side))
        {
            img.Alpha(AlphaAction.Off);
            Scale(img, Side); Scale(m, Side);
            small = img.ToByteArray(MagickFormat.Rgb);
            hole = m.ToByteArray(MagickFormat.Rgba);
        }
        var data = new float[3 * n];
        var mask = new float[n];
        for (int i = 0; i < n; i++)
        {
            for (int c = 0; c < 3; c++) data[c * n + i] = small[i * 3 + c] / 255f;
            mask[i] = hole[i * 4 + 3] < 250 ? 1 : 0;
        }
        var r2 = Net.Run(ct, ("image", data, [1, 3, Side, Side]), ("mask", mask, [1, 1, Side, Side]))["output"];
        var res = new byte[n * 4];
        for (int i = 0; i < n; i++)
        {
            for (int c = 0; c < 3; c++) res[i * 4 + c] = (byte)Math.Clamp(r2[c * n + i] + 0.5f, 0, 255);
            res[i * 4 + 3] = 255;
        }
        using (var big = Raw(res, Side)) { Scale(big, side); res = big.ToByteArray(MagickFormat.Rgba); }

        for (int yy = y; yy < y + h; yy++)
            for (int xx = x; xx < x + w; xx++)
            {
                int i = yy * W + xx;
                if (left[i] == 0) continue;
                int s = ((yy - y0) * side + xx - x0) * 4;
                px[i * 4] = res[s]; px[i * 4 + 1] = res[s + 1]; px[i * 4 + 2] = res[s + 2];
                left[i] = 0;
            }
    }

    static MagickImage Raw(byte[] rgba, int side) => new(rgba, new MagickReadSettings { Width = (uint)side, Height = (uint)side, Format = MagickFormat.Rgba });

    static void Scale(MagickImage img, int side)
    {
        if (img.Width == side) return;
        img.FilterType = side < img.Width ? FilterType.Triangle : FilterType.Mitchell;
        img.Resize(new MagickGeometry((uint)side, (uint)side) { IgnoreAspectRatio = true });
    }

    /// <summary>The picture for the screen, at most <paramref name="max"/> px a side, as BGRA; painted places are tinted.</summary>
    public (byte[] Bgra, int W, int H) View(int max, bool before)
    {
        double k = Math.Min(1, max / (double)Math.Max(W, H));
        int w = Math.Max(1, (int)(W * k)), h = Math.Max(1, (int)(H * k));
        using var img = _p.With(before ? _before : _p.Rgba, W, H).ToImage();
        if (k < 1) img.Resize(new MagickGeometry((uint)w, (uint)h) { IgnoreAspectRatio = true });
        var (b, _, _) = Images.ToBgra(img);
        if (!before && Painted)
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (_mask[Math.Min(H - 1, (int)((y + .5) / k)) * W + Math.Min(W - 1, (int)((x + .5) / k))] != 0)
                    {
                        int i = (y * w + x) * 4;
                        b[i] = (byte)((b[i] + 0x6b) / 2); b[i + 1] = (byte)((b[i + 1] + 0x43) / 2); b[i + 2] = (byte)((b[i + 2] + 0xe8 * 2) / 3); b[i + 3] = Math.Max(b[i + 3], (byte)160);
                    }
        return (b, w, h);
    }

    public string Save(string src) => _p.Save(src, "(erased)");

    // a mask is mostly runs: a 24 MP one shrinks to a few KB
    static byte[] Compress(byte[] b)
    {
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest)) z.Write(b);
        return ms.ToArray();
    }

    static byte[] Decompress(byte[] b, int size)
    {
        var r = new byte[size];
        using var z = new System.IO.Compression.DeflateStream(new MemoryStream(b), System.IO.Compression.CompressionMode.Decompress);
        z.ReadExactly(r);
        return r;
    }
}
