using ImageMagick;

namespace Convertino.Services;

/// <summary>A face with the points ID photos are measured by, or a number plate (no points). Image pixels.</summary>
public sealed record Found(RectD Box, double Score, bool Plate, (double X, double Y)[] Points)
{
    // YuNet's order: right eye, left eye, nose, right and left mouth corner
    public (double X, double Y) Eyes => ((Points[0].X + Points[1].X) / 2, (Points[0].Y + Points[1].Y) / 2);
    public (double X, double Y) Mouth => ((Points[3].X + Points[4].X) / 2, (Points[3].Y + Points[4].Y) / 2);
}

/// <summary>
/// Faces (YuNet, MIT) and number plates (LPD-YuNet, Apache-2.0), both from the OpenCV Zoo. Each looks at the whole picture and
/// then at overlapping tiles of it, so small ones in a big photo are found too.
/// </summary>
public static class Finder
{
    static readonly OnnxModel FaceNet = new("faces", gpu: false), PlateNet = new("plates", gpu: false);
    const double FaceScore = 0.7, PlateScore = 0.7;
    const int FaceSide = 640, PlateW = 320, PlateH = 240;

    public static bool FacesReady => FaceNet.Installed;

    public static async Task<List<Found>> Faces(MagickImage img, CancellationToken ct, Action<double>? report = null, bool thorough = false)
    {
        using var lease = await FaceNet.Enter(ct);
        return await Task.Run(() => Scan(img, FaceSide, FaceSide, [0.5, 1], thorough ? Most(img) : 2560, 1, FaceTile, ct, report), ct);
    }

    /// <summary>Up to the picture's own size: scaled down to 2560, a face in the crowd of a panorama is too small to be seen, though people would know it.</summary>
    static int Most(MagickImage img) => Math.Clamp((int)Math.Max(img.Width, img.Height), 2560, 20000);

    public static async Task<List<Found>> Plates(MagickImage img, CancellationToken ct, Action<double>? report = null)
    {
        using var lease = await PlateNet.Enter(ct);
        double w = img.Width, h = img.Height;
        var all = await Task.Run(() => Scan(img, PlateW, PlateH, [1], Most(img), 2, PlateTile, ct, report), ct);
        // it was taught on photos of traffic: lettering across half the picture isn't a plate
        return [.. all.Where(f => f.Box.Width / f.Box.Height is > 1.0 and < 9 && f.Box.Width < w * 0.4 && f.Box.Height < h * 0.25)];
    }

    /// <summary>
    /// <paramref name="whole"/>: how much of the frame the whole picture fills (a face that fills the picture is only seen smaller).
    /// Then tiles at double size, and again, up to <paramref name="most"/> px on the long side or <paramref name="enlarge"/> times the picture's own size.
    /// </summary>
    static List<Found> Scan(MagickImage img, int tw, int th, double[] whole, int most, double enlarge, Func<byte[], CancellationToken, IEnumerable<Found>> tile, CancellationToken ct, Action<double>? report)
    {
        int w = (int)img.Width, h = (int)img.Height;
        double fit = Math.Min(tw / (double)w, th / (double)h), full = Math.Min(enlarge, most / (double)Math.Max(w, h));
        var scales = whole.Select(f => fit * f).ToList();
        for (double s = fit * 2; s < full * 1.5; s *= 2) scales.Add(Math.Min(s, full));
        var found = new List<Found>();
        for (int i = 0; i < scales.Count; i++)
        {
            double k = scales[i];
            using var c = (MagickImage)img.Clone();
            if (c.HasAlpha) { c.BackgroundColor = MagickColors.White; c.Alpha(AlphaAction.Remove); c.Alpha(AlphaAction.Off); }
            if (c.ColorSpace != ColorSpace.sRGB) c.ColorSpace = ColorSpace.sRGB;
            c.Depth = 8;
            int sw = Math.Max(1, (int)Math.Round(w * k)), sh = Math.Max(1, (int)Math.Round(h * k));
            c.FilterType = FilterType.Triangle;
            c.Resize(new MagickGeometry((uint)sw, (uint)sh) { IgnoreAspectRatio = true });
            var px = c.ToByteArray(MagickFormat.Bgr);
            var xs = Starts(sw, tw); var ys = Starts(sh, th);
            int done = 0;
            foreach (int y0 in ys)
                foreach (int x0 in xs)
                {
                    ct.ThrowIfCancellationRequested();
                    var t = new byte[tw * th * 3];
                    int cw = Math.Min(tw, sw - x0);
                    for (int y = 0; y < Math.Min(th, sh - y0); y++) Buffer.BlockCopy(px, ((y0 + y) * sw + x0) * 3, t, y * tw * 3, cw * 3);
                    foreach (var f in tile(t, ct))
                    {
                        // the big ones were seen whole at the size before; up close, plates half a tile wide are mostly asphalt and car doors
                        if (f.Plate && i > 0 && f.Box.Width > tw * 0.4) continue;
                        double X(double v) => (v + x0) * w / sw;
                        double Y(double v) => (v + y0) * h / sh;
                        double l = Math.Max(0, X(f.Box.X)), tp = Math.Max(0, Y(f.Box.Y)), r = Math.Min(w, X(f.Box.X + f.Box.Width)), b = Math.Min(h, Y(f.Box.Y + f.Box.Height));
                        if (r - l < 3 || b - tp < 3) continue;
                        found.Add(f with { Box = new(l, tp, r - l, b - tp), Points = [.. f.Points.Select(p => (X(p.X), Y(p.Y)))] });
                    }
                    report?.Invoke((i + ++done / (double)(xs.Count * ys.Count)) / scales.Count);
                }
        }
        return Best(found);
    }

    /// <summary>Tile positions over a length, a quarter shared between neighbours.</summary>
    static List<int> Starts(int len, int tile)
    {
        var l = new List<int>();
        for (int x = 0; x + tile < len; x += tile * 3 / 4) l.Add(x);
        l.Add(Math.Max(0, len - tile));
        return l;
    }

    /// <summary>Of boxes over the same thing keep the surest.</summary>
    static List<Found> Best(List<Found> all)
    {
        var keep = new List<Found>();
        foreach (var f in all.OrderByDescending(f => f.Score))
        {
            bool dup = keep.Any(k =>
            {
                double iw = Math.Min(k.Box.X + k.Box.Width, f.Box.X + f.Box.Width) - Math.Max(k.Box.X, f.Box.X), ih = Math.Min(k.Box.Y + k.Box.Height, f.Box.Y + f.Box.Height) - Math.Max(k.Box.Y, f.Box.Y);
                if (iw <= 0 || ih <= 0) return false;
                double i = iw * ih, a = k.Box.Width * k.Box.Height, b = f.Box.Width * f.Box.Height;
                return i / (a + b - i) > 0.3 || i / Math.Min(a, b) > 0.6;
            });
            if (!dup) keep.Add(f);
        }
        return keep;
    }

    static float[] Planar(byte[] bgr, int n)
    {
        var d = new float[3 * n];
        for (int i = 0; i < n; i++) { d[i] = bgr[i * 3]; d[n + i] = bgr[i * 3 + 1]; d[2 * n + i] = bgr[i * 3 + 2]; }
        return d;
    }

    static List<Found> FaceTile(byte[] bgr, CancellationToken ct)
    {
        var o = FaceNet.Run(ct, ("input", Planar(bgr, FaceSide * FaceSide), [1, 3, FaceSide, FaceSide]));
        var list = new List<Found>();
        foreach (int s in new[] { 8, 16, 32 })
        {
            float[] cls = o[$"cls_{s}"], obj = o[$"obj_{s}"], box = o[$"bbox_{s}"], kps = o[$"kps_{s}"];
            int cols = FaceSide / s;
            for (int i = 0; i < cls.Length; i++)
            {
                double score = Math.Sqrt(Math.Clamp(cls[i], 0f, 1f) * Math.Clamp(obj[i], 0f, 1f));
                if (score < FaceScore) continue;
                int c = i % cols, r = i / cols;
                double cx = (c + box[i * 4]) * s, cy = (r + box[i * 4 + 1]) * s, w = Math.Exp(box[i * 4 + 2]) * s, h = Math.Exp(box[i * 4 + 3]) * s;
                var pts = new (double, double)[5];
                for (int k = 0; k < 5; k++) pts[k] = ((kps[i * 10 + k * 2] + c) * s, (kps[i * 10 + k * 2 + 1] + r) * s);
                list.Add(new(new(cx - w / 2, cy - h / 2, w, h), score, false, pts));
            }
        }
        return list;
    }

    static readonly (double X, double Y, double W, double H)[] Priors = MakePriors();

    static (double, double, double, double)[] MakePriors()
    {
        var l = new List<(double, double, double, double)>();
        (int Step, int[] Sizes)[] levels = [(8, [10, 16, 24]), (16, [32, 48]), (32, [64, 96]), (64, [128, 192, 256])];
        int fw = PlateW / 4, fh = PlateH / 4;
        foreach (var (step, sizes) in levels)
        {
            fw /= 2; fh /= 2;
            for (int y = 0; y < fh; y++)
                for (int x = 0; x < fw; x++)
                    foreach (int s in sizes) l.Add(((x + 0.5) * step, (y + 0.5) * step, s, s));
        }
        return [.. l];
    }

    static List<Found> PlateTile(byte[] bgr, CancellationToken ct)
    {
        var o = PlateNet.Run(ct, ("input", Planar(bgr, PlateW * PlateH), [1, 3, PlateH, PlateW]));
        float[] loc = o["loc"], conf = o["conf"], iou = o["iou"];
        var list = new List<Found>();
        for (int i = 0; i < iou.Length; i++)
        {
            double score = Math.Sqrt(conf[i * 2 + 1] * Math.Clamp(iou[i], 0f, 1f));
            if (score < PlateScore) continue;
            var p = Priors[i];
            double l = double.MaxValue, t = l, r = double.MinValue, b = r;
            foreach (int k in new[] { 4, 6, 10, 12 }) // the four corners
            {
                double x = p.X + loc[i * 14 + k] * 0.1 * p.W, y = p.Y + loc[i * 14 + k + 1] * 0.1 * p.H;
                l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y);
            }
            list.Add(new(new(l, t, r - l, b - t), score, true, []));
        }
        return list;
    }
}
