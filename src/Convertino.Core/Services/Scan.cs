using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Convertino.Services;

public enum ScanLook { Photo, Clean, Bw }

/// <summary>
/// "Straighten": a photographed page made flat. Its four edges are found with plain image processing (no model): lines from a Hough
/// vote over the colour edges, the four that best outline something brighter than what's around it, then each edge refined at a
/// higher resolution. Corners go top left, top right, bottom right, bottom left, in image pixels.
/// </summary>
public static class Scan
{
    public readonly record struct Pt(double X, double Y);
    /// <param name="Sure">Good enough to straighten without anybody looking.</param>
    public sealed record Page(Pt[] Corners, bool Sure, double Score);

    const int Work = 560, Fine = 2000;

    // ---------- finding the page ----------

    public static Page? Find(MagickImage img, CancellationToken ct = default)
    {
        var (g, w, h) = Small(img, Work);
        double k = img.Width / (double)w;
        if (Math.Min(w, h) < 40) return null;
        var (edge, ang) = Edges(g, w, h);
        var lines = Lines(edge, ang, w, h);
        ct.ThrowIfCancellationRequested();

        Page? best = null;
        var lum = Gray(g, w * h);
        var pairs = new List<(int A, int B)>();
        for (int i = 0; i < lines.Count; i++)
            for (int j = i + 1; j < lines.Count; j++)
                if (Between(lines[i].T, lines[j].T) < 40) pairs.Add((i, j));
        double total = w * (double)h;
        var q = new Pt[4];
        for (int a = 0; a < pairs.Count; a++)
        {
            ct.ThrowIfCancellationRequested();
            for (int b = a + 1; b < pairs.Count; b++)
            {
                var (p, r) = (pairs[a], pairs[b]);
                if (Between(lines[p.A].T, lines[r.A].T) < 45 || Between(lines[p.B].T, lines[r.B].T) < 45 || Between(lines[p.A].T, lines[r.B].T) < 45 || Between(lines[p.B].T, lines[r.A].T) < 45) continue;
                if (!Cross(lines[p.A], lines[r.A], out q[0]) || !Cross(lines[p.A], lines[r.B], out q[1]) || !Cross(lines[p.B], lines[r.B], out q[2]) || !Cross(lines[p.B], lines[r.A], out q[3])) continue;
                bool inside = true;
                foreach (var c in q) if (c.X < -w * 0.02 || c.X > w * 1.02 || c.Y < -h * 0.02 || c.Y > h * 1.02) { inside = false; break; }
                if (!inside) continue;
                double area = Area(q) / total;
                if (area < 0.1 || !Convex(q)) continue;
                var s = Judge(q, edge, ang, lum, w, h);
                double score = (0.5 * s.Mean + 0.5 * s.Least) * (0.55 + 0.45 * Math.Sqrt(area)) + 0.04 * s.Brighter;
                if (best != null && score <= best.Score) continue;
                bool sure = s.Least >= 0.62 && s.Mean >= 0.78 && s.Brighter == 4 && area is > 0.15 and < 0.97;
                best = new(Order(q), sure, score);
            }
        }
        if (best == null || best.Score < 0.35) return null;
        var fine = Refine(img, [.. best.Corners.Select(c => new Pt((c.X + 0.5) * k, (c.Y + 0.5) * k))], k);
        return best with { Corners = fine };
    }

    /// <summary>Where the corners start when no page was found: a little in from the picture's edge.</summary>
    public static Pt[] Default(double w, double h) => [new(w * .06, h * .06), new(w * .94, h * .06), new(w * .94, h * .94), new(w * .06, h * .94)];

    static (float[] Rgb, int W, int H) Small(MagickImage img, int side)
    {
        using var c = (MagickImage)img.Clone();
        if (c.HasAlpha) { c.BackgroundColor = MagickColors.White; c.Alpha(AlphaAction.Remove); c.Alpha(AlphaAction.Off); }
        if (c.ColorSpace != ColorSpace.sRGB) c.ColorSpace = ColorSpace.sRGB;
        c.Depth = 8;
        c.FilterType = FilterType.Triangle;
        if (Math.Max(c.Width, c.Height) > side) c.Resize(new MagickGeometry((uint)side, (uint)side));
        c.GaussianBlur(0, 1.1);
        var b = c.ToByteArray(MagickFormat.Rgb);
        var f = new float[b.Length];
        for (int i = 0; i < b.Length; i++) f[i] = b[i];
        return (f, (int)c.Width, (int)c.Height);
    }

    static float[] Gray(float[] rgb, int n)
    {
        var g = new float[n];
        for (int i = 0; i < n; i++) g[i] = 0.299f * rgb[i * 3] + 0.587f * rgb[i * 3 + 1] + 0.114f * rgb[i * 3 + 2];
        return g;
    }

    /// <summary>Thinned edges: strength (0 = none) and the gradient's direction in degrees 0…180. The strongest colour channel decides.</summary>
    static (float[] Mag, float[] Ang) Edges(float[] rgb, int w, int h)
    {
        var mag = new float[w * h];
        var ang = new float[w * h];
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                float m = 0, gx = 0, gy = 0;
                for (int c = 0; c < 3; c++)
                {
                    float P(int dx, int dy) => rgb[((y + dy) * w + x + dx) * 3 + c];
                    float X = P(1, -1) + 2 * P(1, 0) + P(1, 1) - P(-1, -1) - 2 * P(-1, 0) - P(-1, 1);
                    float Y = P(-1, 1) + 2 * P(0, 1) + P(1, 1) - P(-1, -1) - 2 * P(0, -1) - P(1, -1);
                    float v = X * X + Y * Y;
                    if (v > m) { m = v; gx = X; gy = Y; }
                }
                mag[y * w + x] = MathF.Sqrt(m) / 4;
                float a = MathF.Atan2(gy, gx) * 180 / MathF.PI;
                ang[y * w + x] = a < 0 ? a + 180 : a >= 180 ? a - 180 : a;
            }
        var sorted = mag.Where(v => v > 0).ToArray();
        Array.Sort(sorted);
        // an edge is what stands out here: a white page on a pale table has faint ones
        float floor = sorted.Length == 0 ? 6 : Math.Clamp(sorted[(int)(sorted.Length * 0.85)], 4, 14);
        var thin = new float[w * h];
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                if (mag[i] < floor) continue;
                float a = ang[i] * MathF.PI / 180;
                int dx = (int)MathF.Round(MathF.Cos(a)), dy = (int)MathF.Round(MathF.Sin(a));
                if (mag[i] >= mag[i + dy * w + dx] && mag[i] >= mag[i - dy * w - dx]) thin[i] = mag[i];
            }
        return (thin, ang);
    }

    /// <summary>x·cos T + y·sin T = R, T in degrees.</summary>
    readonly record struct Line(double T, double R);

    static List<Line> Lines(float[] edge, float[] ang, int w, int h)
    {
        int diag = (int)Math.Ceiling(Math.Sqrt(w * w + h * h)), nr = 2 * diag + 1;
        var votes = new float[180 * nr];
        var cos = new double[180]; var sin = new double[180];
        for (int t = 0; t < 180; t++) (sin[t], cos[t]) = Math.SinCos(t * Math.PI / 180);
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                float m = edge[y * w + x];
                if (m <= 0) continue;
                int a = (int)MathF.Round(ang[y * w + x]);
                float v = 1 + Math.Min(m, 40) / 40;
                for (int d = -4; d <= 4; d++)
                {
                    int t = (a + d + 180) % 180;
                    votes[t * nr + diag + (int)Math.Round(x * cos[t] + y * sin[t])] += v;
                }
            }
        // neighbouring cells share a line's votes
        var sum = new float[votes.Length];
        for (int t = 0; t < 180; t++)
            for (int r = 1; r < nr - 1; r++) sum[t * nr + r] = votes[t * nr + r - 1] + votes[t * nr + r] + votes[t * nr + r + 1];
        var lines = new List<Line>();
        double least = Math.Min(w, h) * 0.2;
        for (int n = 0; n < 26; n++)
        {
            int at = 0;
            for (int i = 1; i < sum.Length; i++) if (sum[i] > sum[at]) at = i;
            if (sum[at] < least) break;
            int t = at / nr, r = at % nr;
            lines.Add(new(t, r - diag));
            // clear what the same line voted for nearby, measured at the picture's middle, where the angle hardly moves it
            double off = r - diag - (w / 2.0 * cos[t] + h / 2.0 * sin[t]);
            for (int d = -5; d <= 5; d++)
            {
                int tt = t + d, flip = 1;
                if (tt < 0) { tt += 180; flip = -1; } else if (tt >= 180) { tt -= 180; flip = -1; }
                double rr = w / 2.0 * cos[tt] + h / 2.0 * sin[tt] + flip * off;
                for (int e = -7; e <= 7; e++)
                {
                    int c = diag + (int)Math.Round(rr) + e;
                    if (c >= 0 && c < nr) sum[tt * nr + c] = 0;
                }
            }
            sum[at] = 0;
        }
        return lines;
    }

    static double Between(double a, double b) { double d = Math.Abs(a - b) % 180; return Math.Min(d, 180 - d); }

    static bool Cross(Line a, Line b, out Pt p)
    {
        var (s1, c1) = Math.SinCos(a.T * Math.PI / 180);
        var (s2, c2) = Math.SinCos(b.T * Math.PI / 180);
        double det = c1 * s2 - c2 * s1;
        p = Math.Abs(det) < 1e-6 ? default : new((a.R * s2 - b.R * s1) / det, (c1 * b.R - c2 * a.R) / det);
        return Math.Abs(det) >= 1e-6;
    }

    static double Area(Pt[] q)
    {
        double s = 0;
        for (int i = 0; i < 4; i++) s += q[i].X * q[(i + 1) % 4].Y - q[(i + 1) % 4].X * q[i].Y;
        return Math.Abs(s) / 2;
    }

    static bool Convex(Pt[] q)
    {
        int sign = 0;
        for (int i = 0; i < 4; i++)
        {
            var (a, b, c) = (q[i], q[(i + 1) % 4], q[(i + 2) % 4]);
            int s = Math.Sign((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X));
            if (s == 0 || sign != 0 && s != sign) return false;
            sign = s;
        }
        return true;
    }

    /// <summary>How much of each side lies on an edge running its way, and on how many sides the inside is the brighter one.</summary>
    static (double Mean, double Least, int Brighter) Judge(Pt[] q, float[] edge, float[] ang, float[] lum, int w, int h)
    {
        double mean = 0, least = 1;
        int brighter = 0;
        double mx = (q[0].X + q[1].X + q[2].X + q[3].X) / 4, my = (q[0].Y + q[1].Y + q[2].Y + q[3].Y) / 4;
        for (int i = 0; i < 4; i++)
        {
            var (a, b) = (q[i], q[(i + 1) % 4]);
            double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 20) return (0, 0, 0);
            double nx = -dy / len, ny = dx / len;
            if (nx * (mx - a.X) + ny * (my - a.Y) < 0) { nx = -nx; ny = -ny; }   // inwards
            double want = Math.Atan2(ny, nx) * 180 / Math.PI;
            if (want < 0) want += 180;
            int n = (int)(len / 3), hit = 0, seen = 0, up = 0;
            for (int s = 1; s < n; s++)
            {
                double x = a.X + dx * s / n, y = a.Y + dy * s / n;
                bool on = false;
                for (int o = -2; o <= 2 && !on; o++)
                {
                    int ex = (int)Math.Round(x + nx * o), ey = (int)Math.Round(y + ny * o);
                    if (ex < 1 || ey < 1 || ex >= w - 1 || ey >= h - 1) continue;
                    int e = ey * w + ex;
                    on = edge[e] > 0 && Between(ang[e], want) < 14;
                }
                if (on) hit++;
                int ix = (int)(x + nx * 5), iy = (int)(y + ny * 5), ox = (int)(x - nx * 5), oy = (int)(y - ny * 5);
                if (ix < 0 || iy < 0 || ix >= w || iy >= h || ox < 0 || oy < 0 || ox >= w || oy >= h) continue;
                seen++;
                if (lum[iy * w + ix] > lum[oy * w + ox] + 4) up++;
            }
            double part = hit / (double)Math.Max(1, n - 1);
            mean += part / 4;
            least = Math.Min(least, part);
            if (seen > n / 3 && up > seen * 0.7) brighter++;
        }
        return (mean, least, brighter);
    }

    static Pt[] Order(Pt[] q)
    {
        double cx = q.Average(p => p.X), cy = q.Average(p => p.Y);
        var r = q.OrderBy(p => Math.Atan2(p.Y - cy, p.X - cx)).ToArray();   // clockwise on screen
        int first = 0;
        for (int i = 1; i < 4; i++) if (r[i].X + r[i].Y < r[first].X + r[first].Y) first = i;
        return [r[first], r[(first + 1) % 4], r[(first + 2) % 4], r[(first + 3) % 4]];
    }

    /// <summary>Slide along each side at a higher resolution, take the sharpest step across it, fit a line through those and cross the four again.</summary>
    static Pt[] Refine(MagickImage img, Pt[] q, double reach)
    {
        var (rgb, w, h) = Small(img, Fine);
        var g = Gray(rgb, w * h);
        double k = w / (double)img.Width, span = Math.Max(3, reach * k * 2.5);
        var lines = new (double A, double B, double C)[4];
        for (int i = 0; i < 4; i++)
        {
            Pt a = new(q[i].X * k - .5, q[i].Y * k - .5), b = new(q[(i + 1) % 4].X * k - .5, q[(i + 1) % 4].Y * k - .5);
            double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy), nx = -dy / len, ny = dx / len;
            lines[i] = (nx, ny, nx * a.X + ny * a.Y);
            var pts = new List<(double T, double O)>();
            for (int s = 5; s < 96; s++)
            {
                double x = a.X + dx * s / 100, y = a.Y + dy * s / 100, bo = 0, bv = 3;
                for (double o = -span; o <= span; o++)
                {
                    double v = Math.Abs(At(g, w, h, x + nx * (o + 1), y + ny * (o + 1)) - At(g, w, h, x + nx * (o - 1), y + ny * (o - 1)));
                    if (v > bv) { bv = v; bo = o; }
                }
                if (bv > 3) pts.Add((s / 100.0, bo));
            }
            if (pts.Count < 25) continue;
            // the line most points agree with, then least squares over those
            var rnd = new Random(3);
            List<(double T, double O)> good = [];
            for (int t = 0; t < 120; t++)
            {
                var (p1, p2) = (pts[rnd.Next(pts.Count)], pts[rnd.Next(pts.Count)]);
                if (Math.Abs(p1.T - p2.T) < 0.2) continue;
                double m = (p2.O - p1.O) / (p2.T - p1.T), c = p1.O - m * p1.T;
                var fit = pts.Where(p => Math.Abs(p.O - m * p.T - c) < 1.5).ToList();
                if (fit.Count > good.Count) good = fit;
            }
            if (good.Count < 20) continue;
            double mt = good.Average(p => p.T), mo = good.Average(p => p.O);
            double sl = good.Sum(p => (p.T - mt) * (p.O - mo)) / Math.Max(1e-9, good.Sum(p => (p.T - mt) * (p.T - mt)));
            double o0 = mo - sl * mt, o1 = o0 + sl;
            Pt a2 = new(a.X + nx * o0, a.Y + ny * o0), b2 = new(b.X + nx * o1, b.Y + ny * o1);
            dx = b2.X - a2.X; dy = b2.Y - a2.Y; len = Math.Sqrt(dx * dx + dy * dy);
            lines[i] = (-dy / len, dx / len, (-dy * a2.X + dx * a2.Y) / len);
        }
        var r = new Pt[4];
        for (int i = 0; i < 4; i++)
        {
            var (l, m) = (lines[(i + 3) % 4], lines[i]);
            double det = l.A * m.B - m.A * l.B;
            if (Math.Abs(det) < 1e-6) return q;
            double x = (l.C * m.B - m.C * l.B) / det, y = (l.A * m.C - m.A * l.C) / det;
            r[i] = new(Math.Clamp((x + .5) / k, 0, img.Width), Math.Clamp((y + .5) / k, 0, img.Height));
            if (Math.Abs(r[i].X - q[i].X) + Math.Abs(r[i].Y - q[i].Y) > reach * 12) return q;
        }
        return r;
    }

    static double At(float[] g, int w, int h, double x, double y)
    {
        x = Math.Clamp(x, 0, w - 1.001); y = Math.Clamp(y, 0, h - 1.001);
        int x0 = (int)x, y0 = (int)y, i = y0 * w + x0;
        double fx = x - x0, fy = y - y0;
        return (g[i] * (1 - fx) + g[i + 1] * fx) * (1 - fy) + (g[i + w] * (1 - fx) + g[i + w + 1] * fx) * fy;
    }

    // ---------- making it flat ----------

    /// <summary>A usable outline: corners in order, no bow tie, not a sliver.</summary>
    public static bool Valid(Pt[] q) => Convex(q) && Area(q) > 400;

    static double Dist(Pt a, Pt b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>
    /// Width : height of the paper itself. Seen at an angle the sides' lengths mislead; the two vanishing points give the camera's
    /// focal length and with it the real proportions (Zhang &amp; He, whiteboard scanning). Common paper sizes snap.
    /// </summary>
    static double Ratio(Pt[] q, double iw, double ih)
    {
        double plain = (Dist(q[0], q[1]) + Dist(q[3], q[2])) / (Dist(q[0], q[3]) + Dist(q[1], q[2])), ratio = plain;
        double[] V(Pt p) => [p.X - iw / 2, p.Y - ih / 2, 1];
        double[] X(double[] a, double[] b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
        double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        double[] m1 = V(q[0]), m2 = V(q[1]), m3 = V(q[3]), m4 = V(q[2]);
        double k2 = Dot(X(m1, m4), m3) / Dot(X(m2, m4), m3), k3 = Dot(X(m1, m4), m2) / Dot(X(m3, m4), m2);
        double[] n2 = [k2 * m2[0] - m1[0], k2 * m2[1] - m1[1], k2 - 1], n3 = [k3 * m3[0] - m1[0], k3 * m3[1] - m1[1], k3 - 1];
        double size = Math.Max(iw, ih);
        if (Math.Abs(n2[2] * n3[2]) > 1e-4)
        {
            double f2 = -(n2[0] * n3[0] + n2[1] * n3[1]) / (n2[2] * n3[2]);
            if (f2 > size * size * 0.25 && f2 < size * size * 25)
            {
                double r = Math.Sqrt(((n2[0] * n2[0] + n2[1] * n2[1]) / f2 + n2[2] * n2[2]) / ((n3[0] * n3[0] + n3[1] * n3[1]) / f2 + n3[2] * n3[2]));
                if (r / plain is > 0.6 and < 1.7) ratio = r;
            }
        }
        foreach (double s in new[] { 1.4142, 11 / 8.5, 85.6 / 53.98 })
            foreach (double t in new[] { s, 1 / s })
                if (Math.Abs(ratio / t - 1) < 0.035) return t;
        return ratio;
    }

    /// <param name="max">Longest side of the result, for previews.</param>
    public static Pixels Straighten(Pixels p, Pt[] q, ScanLook look, CancellationToken ct = default, int max = int.MaxValue)
    {
        double ratio = Ratio(q, p.W, p.H);
        double width = Math.Max(Math.Max(Dist(q[0], q[1]), Dist(q[3], q[2])), Math.Max(Dist(q[0], q[3]), Dist(q[1], q[2])) * ratio), height = width / ratio;
        double cut = Math.Min(1, Math.Min(Math.Sqrt(50e6 / (width * height)), max / Math.Max(width, height)));
        int w = Math.Max(8, (int)Math.Round(width * cut)), h = Math.Max(8, (int)Math.Round(height * cut));

        // unit square → the four corners (Heckbert)
        double sx = q[0].X - q[1].X + q[2].X - q[3].X, sy = q[0].Y - q[1].Y + q[2].Y - q[3].Y;
        double dx1 = q[1].X - q[2].X, dx2 = q[3].X - q[2].X, dy1 = q[1].Y - q[2].Y, dy2 = q[3].Y - q[2].Y, det = dx1 * dy2 - dx2 * dy1;
        double g = (sx * dy2 - dx2 * sy) / det, i = (dx1 * sy - sx * dy1) / det;
        double a = q[1].X - q[0].X + g * q[1].X, b = q[3].X - q[0].X + i * q[3].X, d = q[1].Y - q[0].Y + g * q[1].Y, e = q[3].Y - q[0].Y + i * q[3].Y;
        var dst = new byte[w * h * 4];
        var src = p.Rgba;
        int over = cut < 0.7 ? (int)Math.Min(4, Math.Ceiling(1 / cut)) : 1; // much smaller than the source: average several samples
        int right = p.W > 1 ? 4 : 0, down = p.H > 1 ? p.W * 4 : 0;
        Parallel.For(0, h, new ParallelOptions { CancellationToken = ct }, y =>
        {
            Span<double> sum = stackalloc double[4];
            for (int x = 0; x < w; x++)
            {
                sum.Clear();
                for (int m = 0; m < over * over; m++)
                {
                    double u = (x + (m % over + .5) / over) / w, v = (y + (m / over + .5) / over) / h, z = g * u + i * v + 1;
                    double X = Math.Clamp((a * u + b * v + q[0].X) / z - .5, 0, p.W - 1.001), Y = Math.Clamp((d * u + e * v + q[0].Y) / z - .5, 0, p.H - 1.001);
                    int x0 = (int)X, y0 = (int)Y, o = (y0 * p.W + x0) * 4;
                    double fx = X - x0, fy = Y - y0;
                    for (int c = 0; c < 4; c++) sum[c] += (src[o + c] * (1 - fx) + src[o + right + c] * fx) * (1 - fy) + (src[o + down + c] * (1 - fx) + src[o + down + right + c] * fx) * fy;
                }
                int t = (y * w + x) * 4;
                for (int c = 0; c < 4; c++) dst[t + c] = (byte)(sum[c] / (over * over) + 0.5);
            }
        });
        var flat = p.With(dst, w, h);
        if (look != ScanLook.Photo) Clean(flat, look == ScanLook.Bw);
        return flat;
    }

    /// <summary>
    /// Even out the light: what the paper itself looks like at every place (text closed over, dark pictures bridged from their
    /// surroundings), then each pixel relative to that. Black and white keeps soft letter edges.
    /// </summary>
    static void Clean(Pixels p, bool bw)
    {
        const int side = 200;
        int w, h;
        byte[] s;
        using (var c = p.ToImage())
        {
            if (Math.Max(c.Width, c.Height) > side) c.Resize(new MagickGeometry(side, side));
            (w, h) = ((int)c.Width, (int)c.Height);
            s = c.ToByteArray(MagickFormat.Rgba);
        }
        var bg = Spread(Spread(s, w, h, 5, max: true), w, h, 5, max: false);
        int Top(int i) => Math.Max(bg[i * 4], Math.Max(bg[i * 4 + 1], bg[i * 4 + 2]));
        var hist = new int[256];
        for (int i = 0; i < w * h; i++) hist[Top(i)]++;
        int white = 255;
        for (int left = w * h / 10; white > 1 && (left -= hist[white]) > 0; white--) { }
        for (int i = 0; i < w * h; i++) bg[i * 4 + 3] = Top(i) < white * 0.42 ? (byte)0 : (byte)255;
        Pixels.Bleed(bg, w, h);
        for (int i = 3; i < bg.Length; i += 4) bg[i] = 255;
        using (var c = new MagickImage(bg, new MagickReadSettings { Width = (uint)w, Height = (uint)h, Format = MagickFormat.Rgba }))
        {
            c.GaussianBlur(0, 3);
            bg = c.ToByteArray(MagickFormat.Rgba);
        }
        var px = p.Rgba;
        Parallel.For(0, p.H, y =>
        {
            double v = Math.Clamp((y + .5) * h / p.H - .5, 0, h - 1);
            int y0 = (int)v, y1 = Math.Min(h - 1, y0 + 1);
            float fy = (float)(v - y0);
            Span<float> r = stackalloc float[3];
            for (int x = 0; x < p.W; x++)
            {
                double u = Math.Clamp((x + .5) * w / p.W - .5, 0, w - 1);
                int x0 = (int)u, x1 = Math.Min(w - 1, x0 + 1), o = (y * p.W + x) * 4;
                float fx = (float)(u - x0);
                for (int c = 0; c < 3; c++)
                {
                    float m = (bg[(y0 * w + x0) * 4 + c] * (1 - fx) + bg[(y0 * w + x1) * 4 + c] * fx) * (1 - fy) + (bg[(y1 * w + x0) * 4 + c] * (1 - fx) + bg[(y1 * w + x1) * 4 + c] * fx) * fy;
                    r[c] = px[o + c] / Math.Max(12, m);
                }
                if (bw)
                {
                    float l = 0.299f * r[0] + 0.587f * r[1] + 0.114f * r[2];
                    px[o] = px[o + 1] = px[o + 2] = (byte)(Math.Clamp((l - 0.55f) / 0.25f, 0, 1) * 255 + .5f);
                }
                else
                    for (int c = 0; c < 3; c++) px[o + c] = (byte)(Math.Clamp((r[c] - 0.1f) / 0.84f, 0, 1) * 255 + .5f);
            }
        });
    }

    /// <summary>Largest (or smallest) value within r, per channel.</summary>
    static byte[] Spread(byte[] s, int w, int h, int r, bool max)
    {
        byte[] Pass(byte[] a, int step, int n, int next, int lines)
        {
            var b = new byte[a.Length];
            for (int l = 0; l < lines; l++)
                for (int i = 0; i < n; i++)
                    for (int c = 0; c < 4; c++)
                    {
                        int v = max ? 0 : 255;
                        for (int j = Math.Max(0, i - r); j <= Math.Min(n - 1, i + r); j++) { int q = a[l * next + j * step + c]; v = max ? Math.Max(v, q) : Math.Min(v, q); }
                        b[l * next + i * step + c] = (byte)v;
                    }
            return b;
        }
        return Pass(Pass(s, 4, w, w * 4, h), w * 4, h, 4, w);
    }

    // ---------- saving ----------

    public static string Save(string src, MagickImage img, Pt[] corners, ScanLook look, bool pdf, CancellationToken ct = default)
    {
        if (!Valid(corners)) throw new InvalidOperationException(L.En("The corners don't make a page: drag them to the page's corners"));
        var flat = Straighten(Pixels.Of(img), corners, look, ct);
        if (!pdf) return flat.Save(src, "(straight)");

        using var page = flat.ToImage();
        bool gray = look == ScanLook.Bw;
        if (gray) page.Grayscale();
        ImageTools.ToSrgbStripped(page);
        Images.PrepareFor(page, gray ? "png" : "jpg", gray ? null : 88);
        var data = page.ToByteArray(gray ? MagickFormat.Png : MagickFormat.Jpeg);
        // A4 or Letter when it has their proportions, else as tall as A4
        double r = flat.W / (double)flat.H, up = Math.Min(r, 1 / r);
        var (lw, sw) = Math.Abs(up * 1.4142 - 1) < 0.01 ? (842.0, 595.0) : Math.Abs(up * 11 / 8.5 - 1) < 0.01 ? (792.0, 612.0) : (842.0, 842 * up);
        using var doc = new PdfDocument();
        var pg = doc.AddPage();
        pg.Width = XUnit.FromPoint(r > 1 ? lw : sw);
        pg.Height = XUnit.FromPoint(r > 1 ? sw : lw);
        using (var xi = XImage.FromStream(new MemoryStream(data)))
        using (var gfx = XGraphics.FromPdfPage(pg)) gfx.DrawImage(xi, 0, 0, pg.Width.Point, pg.Height.Point);
        var dst = Paths.Beside(src, "pdf", "(straight)");
        doc.Keep(dst);
        return dst;
    }

    /// <summary>Without a window: straighten only where the page's outline is beyond doubt, leave the rest alone and say so.</summary>
    public static async Task Auto(Job job)
    {
        int n = job.Inputs.Count, skipped = 0;
        for (int i = 0; i < n; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            job.Report(i, n);
            var src = job.Inputs[i];
            var dst = await Task.Run(() =>
            {
                using var img = Images.Load(src);
                return Find(img, job.Token) is { Sure: true } p ? Save(src, img, p.Corners, ScanLook.Clean, pdf: false, job.Token) : null;
            }, job.Token);
            if (dst == null) skipped++; else job.Outputs.Add(dst);
        }
        if (job.Outputs.Count == 0)
        {
            job.Title = L.T("No page found for sure");
            job.Summary = L.T("Nothing was changed: \"Scan\" lets you set the corners yourself");
            return;
        }
        job.Summary = L.N(job.Outputs.Count, "{0} page straightened", "{0} pages straightened") + (skipped > 0 ? " · " + L.N(skipped, "{0} left alone, no clear page", "{0} left alone, no clear page") : "");
    }
}
