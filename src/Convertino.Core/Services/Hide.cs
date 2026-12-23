using ImageMagick;

namespace Convertino.Services;

/// <summary>A place to make unrecognisable. Faces become a handful of flat tiles, plates (whose few letters could be guessed back) one flat colour.</summary>
public sealed record HideBox(RectD Box, bool Solid);

/// <summary>Blur faces and number plates: found by <see cref="Finder"/>, overwritten for good, saved as bare pixels without any metadata.</summary>
public static class Hide
{
    /// <summary>Tiles across a face's shorter side. Few enough that nothing of the person is left, whatever the photo's size.</summary>
    const int Tiles = 5;

    public static bool Offered => Models.Offered("faces") && Models.Offered("plates");
    public static Task Require(Job job) => Models.Require(job, L.En("Blur faces and plates"), "faces", "plates");

    /// <summary>Everything found, each box widened so hair, ears and the plate's frame go too.</summary>
    public static async Task<List<HideBox>> Find(MagickImage img, CancellationToken ct, Action<double>? report = null)
    {
        var faces = await Finder.Faces(img, ct, f => report?.Invoke(f * 0.6), thorough: true);
        // a photo saved lying on its side, with nothing in it to say so
        for (int turn = 1; turn < 4 && faces.Count == 0; turn++)
        {
            using var t = (MagickImage)img.Clone();
            t.Rotate(90 * turn);
            t.ResetPage();
            faces = [.. (await Finder.Faces(t, ct)).Select(f => f with { Box = Back(f.Box, turn, img.Width, img.Height), Points = [] })];
        }
        var plates = await Finder.Plates(img, ct, f => report?.Invoke(0.6 + f * 0.4));
        // printed on a shirt or a badge over a face: the face is what counts
        return [.. faces.Select(f => new HideBox(Grow(f.Box, 0.18, 0.18), false)), .. plates.Select(f => new HideBox(Grow(f.Box, 0.12, 0.25), true))];
    }

    /// <summary>A box in the picture turned clockwise by quarter turns → in the picture itself, w × h.</summary>
    static RectD Back(RectD b, int turns, double w, double h) => turns switch
    {
        1 => new(b.Y, h - b.X - b.Width, b.Height, b.Width),
        2 => new(w - b.X - b.Width, h - b.Y - b.Height, b.Width, b.Height),
        3 => new(w - b.Y - b.Height, b.X, b.Height, b.Width),
        _ => b,
    };

    static RectD Grow(RectD r, double kx, double ky) => new(r.X - r.Width * kx, r.Y - r.Height * ky, r.Width * (1 + 2 * kx), r.Height * (1 + 2 * ky));

    public static void Paint(Pixels p, IEnumerable<HideBox> boxes)
    {
        foreach (var (b, solid) in boxes)
        {
            int l = Math.Clamp((int)Math.Floor(b.X), 0, p.W), t = Math.Clamp((int)Math.Floor(b.Y), 0, p.H);
            int r = Math.Clamp((int)Math.Ceiling(b.X + b.Width), 0, p.W), e = Math.Clamp((int)Math.Ceiling(b.Y + b.Height), 0, p.H);
            int w = r - l, h = e - t;
            if (w <= 0 || h <= 0) continue;
            double cell = solid ? Math.Max(w, h) : Math.Max(4, Math.Min(w, h) / (double)Tiles);
            int nx = Math.Max(1, (int)Math.Round(w / cell)), ny = Math.Max(1, (int)Math.Round(h / cell));
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                    Flat(p, l + w * i / nx, t + h * j / ny, l + w * (i + 1) / nx, t + h * (j + 1) / ny);
        }
    }

    static void Flat(Pixels p, int l, int t, int r, int b)
    {
        long s0 = 0, s1 = 0, s2 = 0, n = Math.Max(1, (long)(r - l) * (b - t));
        for (int y = t; y < b; y++)
            for (int i = (y * p.W + l) * 4, e = i + (r - l) * 4; i < e; i += 4) { s0 += p.Rgba[i]; s1 += p.Rgba[i + 1]; s2 += p.Rgba[i + 2]; }
        for (int y = t; y < b; y++)
            for (int i = (y * p.W + l) * 4, e = i + (r - l) * 4; i < e; i += 4)
            {
                // to 32 levels: the exact average would still say a little about what was there
                p.Rgba[i] = Level(s0 / n); p.Rgba[i + 1] = Level(s1 / n); p.Rgba[i + 2] = Level(s2 / n);
            }
    }

    static byte Level(long v) => (byte)Math.Min(255, v / 8 * 8 + 4);

    /// <summary>Written from bare pixels, so no EXIF thumbnail, layer or second frame keeps the original.</summary>
    public static string Save(string src, MagickImage img, IReadOnlyList<HideBox> boxes)
    {
        var p = Pixels.Of(img);
        Paint(p, boxes);
        // nobody can see what's under full transparency, so nobody can check it: it goes
        if (p.HasAlpha) for (int i = 0; i < p.Rgba.Length; i += 4) if (p.Rgba[i + 3] < 8) p.Rgba[i] = p.Rgba[i + 1] = p.Rgba[i + 2] = 0;
        return p.Save(src, "(blurred)");
    }

    public static async Task Run(Job job)
    {
        await Require(job);
        int n = job.Inputs.Count, faces = 0, plates = 0, none = 0;
        bool several = false;
        for (int i = 0; i < n; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            int at = i;
            using var img = await Task.Run(() => Images.Load(job.Inputs[at]), job.Token);
            var boxes = await Find(img, job.Token, f => job.Report(at, n, f * 0.8));
            if (boxes.Count == 0) { none++; continue; }
            faces += boxes.Count(b => !b.Solid);
            plates += boxes.Count(b => b.Solid);
            job.Outputs.Add(await Task.Run(() => Save(job.Inputs[at], img, boxes), job.Token));
            several |= Images.Several(job.Inputs[at]);
        }
        if (job.Outputs.Count == 0)
        {
            job.Title = L.T("No faces or plates found");
            job.Summary = L.T("Nothing was blurred and no file was made");
            return;
        }
        job.Summary = Count(faces, plates) + (none > 0 ? " · " + L.N(none, "nothing found in {0} picture", "nothing found in {0} pictures") : "")
            + (several ? " · " + L.T("only one page or frame is kept") : "") + " · " + L.T("check before you share");
    }

    public static string Count(int faces, int plates) =>
        L.N(faces, "{0} face", "{0} faces") + ", " + L.N(plates, "{0} plate", "{0} plates");
}
