using System.Security.Cryptography;
using ImageMagick;
using ImageMagick.Drawing;
using PdfSharp.Drawing;

namespace Convertino.Services;

/// <summary>What a watermark looks like and where it goes; the last one used is kept in the settings.</summary>
public sealed class WatermarkLook
{
    public string Text { get; set; } = "";
    /// <summary>A picture instead of the text.</summary>
    public string? Logo { get; set; }
    public bool UseLogo { get; set; }
    /// <summary>0.05 … 1</summary>
    public double Opacity { get; set; } = .25;
    /// <summary>Its width as a part of the page's: 0.05 … 1</summary>
    public double Size { get; set; } = .5;
    /// <summary>tiled, center, tl, tr, bl, br</summary>
    public string Place { get; set; } = "center";
    public string Color { get; set; } = "#808080";

    public static readonly string[] Places = ["center", "tiled", "tl", "tr", "bl", "br"];
    public static readonly string[] Colors = ["#808080", "#000000", "#FFFFFF", "#D32F2F", "#1565C0", "#2E7D32"];

    [System.Text.Json.Serialization.JsonIgnore] public bool Ready => UseLogo ? File.Exists(Logo) : !string.IsNullOrWhiteSpace(Text);
    public WatermarkLook Clone() => (WatermarkLook)MemberwiseClone();
}

public static class Watermark
{
    public static readonly string Suffix = "watermark";

    /// <summary>Where the marks go on a page or picture w × h: centres, the mark's width, and the turn (clockwise, degrees; y down).</summary>
    static IEnumerable<(double X, double Y, double W, double Turn)> Layout(WatermarkLook o, double w, double h, double aspect)
    {
        double size = Math.Clamp(o.Size, .05, 1), turn = o.Place == "tiled" || o.Place == "center" && !o.UseLogo ? -30 : 0;
        double mw = w * size, mh = mw / aspect;
        // as wide as asked, but turned it must still fit the page
        double cos = Math.Cos(turn * Math.PI / 180), sin = Math.Abs(Math.Sin(turn * Math.PI / 180));
        double room = o.Place == "tiled" ? 1 : .96, fit = Math.Min(1, Math.Min(w * room / (mw * cos + mh * sin), h * room / (mw * sin + mh * cos)));
        mw *= fit; mh *= fit;
        double pad = Math.Min(w, h) * .03;
        if (o.Place != "tiled")
        {
            yield return o.Place switch
            {
                "tl" => (pad + mw / 2, pad + mh / 2, mw, turn), "tr" => (w - pad - mw / 2, pad + mh / 2, mw, turn),
                "bl" => (pad + mw / 2, h - pad - mh / 2, mw, turn), "br" => (w - pad - mw / 2, h - pad - mh / 2, mw, turn),
                _ => (w / 2, h / 2, mw, turn),
            };
            yield break;
        }
        // rows along the slant, every other one shifted by half
        double dx = mw * 1.35, dy = Math.Max(mh * 2.2, mw * .35), a = turn * Math.PI / 180, r = Math.Sqrt(w * w + h * h) / 2 + mw;
        // a page like a ribbon would need millions of rows for a handful of marks
        double spots = (2 * r / dx + 1) * (2 * r / dy + 1);
        if (spots > 200_000) { double k = Math.Sqrt(spots / 200_000); dx *= k; dy *= k; }
        int row = 0, count = 0;
        for (double y = -Math.Ceiling(r / dy) * dy; y <= r; y += dy, row++)
            for (double x = -Math.Ceiling(r / dx) * dx + (row % 2 == 0 ? 0 : dx / 2); x <= r; x += dx)
            {
                double px = w / 2 + x * Math.Cos(a) - y * Math.Sin(a), py = h / 2 + x * Math.Sin(a) + y * Math.Cos(a);
                if (px < -mw / 2 || py < -mw / 2 || px > w + mw / 2 || py > h + mw / 2) continue;
                if (++count > 3000) yield break;
                yield return (px, py, mw, turn);
            }
    }

    static MagickImage Logo(WatermarkLook o)
    {
        var img = Images.Load(o.Logo!);
        if (img.Width > 2000 || img.Height > 2000) img.Resize(new MagickGeometry(2000, 2000));
        img.ColorSpace = ColorSpace.sRGB;
        return img;
    }

    static string Line(WatermarkLook o) => o.Text.ReplaceLineEndings(" ").Trim() is { Length: > 200 } t ? t[..200] : o.Text.ReplaceLineEndings(" ").Trim();

    /// <summary>The mark, <paramref name="width"/> pixels wide, before it is turned and faded.</summary>
    static MagickImage Mark(WatermarkLook o, MagickImage? logo, double width, double aspect)
    {
        uint w = (uint)Math.Max(1, Math.Round(width)), h = (uint)Math.Max(1, Math.Round(width / aspect));
        if (logo != null) { var m = (MagickImage)logo.Clone(); m.Alpha(AlphaAction.Set); m.Resize(new MagickGeometry(w, h) { IgnoreAspectRatio = true }); return m; }
        var img = new MagickImage(MagickColors.Transparent, w, h);
        double size = h / 1.2;
        if (PdfInk.FontFile(Line(o), out _) is { } font)
            new Drawables().Font(font).FontPointSize(size).FillColor(new MagickColor(o.Color)).TextEncoding(System.Text.Encoding.UTF8).TextAlignment(TextAlignment.Center).Text(w / 2.0, size * .92, Line(o)).Draw(img);
        return img;
    }

    static double Aspect(WatermarkLook o, MagickImage? logo)
    {
        if (logo != null) return (double)logo.Width / logo.Height;
        using var probe = new MagickImage(MagickColors.White, 1, 1);
        probe.Settings.Font = PdfInk.FontFile(Line(o), out _) ?? throw new IOException(L.En("No usable font found on this computer"));
        probe.Settings.FontPointsize = 100;
        return Math.Max(.1, (probe.FontTypeMetrics(Line(o))?.TextWidth ?? 100) * 1.02 / 120);
    }

    /// <summary>Draws marks on pictures; keeps the prepared mark between pictures of the same size (frames, previews).</summary>
    public sealed class Painter : IDisposable
    {
        readonly WatermarkLook _o;
        readonly MagickImage? _logo;
        readonly double _aspect;
        MagickImage? _mark;
        double _width;

        public Painter(WatermarkLook o)
        {
            if (!o.Ready) throw new ArgumentException(L.En("Type the text or pick a picture first"));
            _o = o.Clone();
            _logo = o.UseLogo ? Logo(o) : null;
            _aspect = Aspect(o, _logo);
        }

        public void Draw(MagickImage img)
        {
            if (img.ColorSpace is ColorSpace.Gray or ColorSpace.LinearGray) img.ColorSpace = ColorSpace.sRGB;
            foreach (var (x, y, w, turn) in Layout(_o, img.Width, img.Height, _aspect))
            {
                if (_mark == null || Math.Abs(_width - w) > .5)
                {
                    _mark?.Dispose();
                    _mark = Mark(_o, _logo, w, _aspect);
                    _width = w;
                    _mark.BackgroundColor = MagickColors.Transparent;
                    if (turn != 0) { _mark.Rotate(turn); _mark.ResetPage(); }
                    _mark.Evaluate(Channels.Alpha, EvaluateOperator.Multiply, Math.Clamp(_o.Opacity, .02, 1));
                }
                img.Composite(_mark, (int)Math.Round(x - _mark.Width / 2.0), (int)Math.Round(y - _mark.Height / 2.0), CompositeOperator.Over);
            }
        }

        public void Dispose() { _mark?.Dispose(); _logo?.Dispose(); }
    }

    public static string Pdf(string src, WatermarkLook o, CancellationToken ct = default)
    {
        if (!o.Ready) throw new ArgumentException(L.En("Type the text or pick a picture first"));
        using var doc = PdfInk.Open(src);
        using var logo = o.UseLogo ? Logo(o) : null;
        int pages = doc.PageCount;
        double aspect, unitW, unitH;
        PdfSharp.Pdf.PdfDictionary mark;
        if (logo != null)
        {
            aspect = Aspect(o, logo);
            mark = PdfInk.Image(doc, logo);
            (unitW, unitH) = (1, 1);
        }
        else
        {
            var font = PdfInk.Font(Line(o), 100, out _);
            using (var probe = XGraphics.CreateMeasureContext(new XSize(1000, 1000), XGraphicsUnit.Point, XPageDirection.Downwards)) unitW = Math.Max(12, probe.MeasureString(Line(o), font).Width * 1.02);
            unitH = 120;
            aspect = unitW / unitH;
            var c = new MagickColor(o.Color);
            mark = PdfInk.Form(doc, unitW, unitH, g => g.DrawString(Line(o), font, new XSolidBrush(XColor.FromArgb(c.R, c.G, c.B)), new XPoint(unitW * .01, 92)));
        }
        var fade = PdfInk.Opacity(doc, Math.Clamp(o.Opacity, .02, 1));
        for (int p = 0; p < pages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var page = doc.Pages[p];
            var f = PdfInk.FrameOf(page);
            string name = PdfInk.Use(page, "/XObject", mark), gs = PdfInk.Use(page, "/ExtGState", fade);
            var ops = new System.Text.StringBuilder();
            foreach (var (x, y, w, turn) in Layout(o, f.ViewW, f.ViewH, aspect))
            {
                double a = -turn * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a), h = w / aspect, sx = w / unitW, sy = h / unitH, cx = x, cy = f.ViewH - y;
                // the mark's box around its own centre, turned, then moved into place
                ops.Append($"q {gs} gs {PdfInk.M(cos * sx)} {PdfInk.M(sin * sx)} {PdfInk.M(-sin * sy)} {PdfInk.M(cos * sy)} {PdfInk.F(cx - w / 2 * cos + h / 2 * sin)} {PdfInk.F(cy - w / 2 * sin - h / 2 * cos)} cm {name} Do Q\n");
            }
            PdfInk.Append(page, ops.ToString());
        }
        var dst = Paths.Beside(src, "pdf", $"({Suffix})");
        doc.Keep(dst);
        return dst;
    }

    /// <summary>PDFs and pictures alike, each into its own copy.</summary>
    public static async Task Run(Job job, WatermarkLook o)
    {
        using var painter = new Painter(o); // says what's missing before anything is written
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Report(i, job.Inputs.Count);
            var src = job.Inputs[i];
            var dst = await Task.Run(() => Kinds.Of(src) == Kind.Pdf ? Pdf(src, o, job.Token) : Images.EditOne(src, Suffix, img => { job.Token.ThrowIfCancellationRequested(); painter.Draw(img); return true; }).path, job.Token);
            if (dst != null) job.Outputs.Add(dst);
        }
        job.Summary = L.N(job.Outputs.Count, "{0} file watermarked", "{0} files watermarked");
        job.Saved = 0;
    }
}

/// <summary>A picture of a signature or a stamp put on pages. A visual signature: it proves nothing cryptographically, and the app doesn't say it does.</summary>
public static class Signatures
{
    public enum On { This, All, Last }
    public static readonly string[] Inks = ["#14248A", "#111111"];

    static string Folder => Path.Combine(Paths.AppData, "signatures");
    const int Keep = 6;

    /// <summary>The ones kept on this computer, newest first. Only there when the user ticked "Remember".</summary>
    public static List<string> Recent()
    {
        try { return Directory.Exists(Folder) ? [.. Directory.GetFiles(Folder, "*.png").OrderByDescending(File.GetLastWriteTimeUtc).Take(Keep)] : []; }
        catch (Exception ex) { Log.Error("signatures", ex); return []; }
    }

    public static void Remember(byte[] png)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var file = Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(png))[..16] + ".png");
            if (File.Exists(file)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow); else File.WriteAllBytes(file, png);
            foreach (var old in Directory.GetFiles(Folder, "*.png").OrderByDescending(File.GetLastWriteTimeUtc).Skip(Keep)) File.Delete(old);
        }
        catch (Exception ex) { Log.Error("signature remember", ex); }
    }

    public static void Forget()
    {
        try { foreach (var f in Recent()) File.Delete(f); if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder); }
        catch (Exception ex) { Log.Error("signature forget", ex); }
    }

    /// <summary>Is it on an opaque background, so <see cref="Prepare"/> has something to take away?</summary>
    public static bool Opaque(string file)
    {
        using var img = Images.Load(file);
        if (!img.HasAlpha) return true;
        img.Resize(new MagickGeometry(200, 200));
        var (px, _, _) = Images.ToBgra(img);
        int clear = 0;
        for (int i = 3; i < px.Length; i += 4) if (px[i] < 32) clear++;
        return clear < px.Length / 4 / 20;
    }

    /// <summary>
    /// A picture ready to be put on a page. With <paramref name="paper"/> the white paper goes: brightness is measured against
    /// the paper around each spot, so a shadow or yellowish light on a photo doesn't stay behind as a grey stain.
    /// </summary>
    public static byte[] Prepare(string file, bool paper)
    {
        using var img = Images.Load(file);
        img.ColorSpace = ColorSpace.sRGB;
        if (img.Width > 1600 || img.Height > 1600) img.Resize(new MagickGeometry(1600, 1600));
        if (!paper)
        {
            Trim(img);
            return img.ToByteArray(MagickFormat.Png32);
        }
        img.BackgroundColor = MagickColors.White;
        img.Alpha(AlphaAction.Remove);
        var (px, w, h) = Images.ToBgra(img);
        // the paper: the brightest things nearby, smoothed, at a small size (a pen stroke is thinner than that)
        using var small = (MagickImage)img.Clone();
        small.Resize(new MagickGeometry((uint)Math.Max(1, w / 8), (uint)Math.Max(1, h / 8)) { IgnoreAspectRatio = true });
        small.Morphology(new MorphologySettings { Method = MorphologyMethod.Dilate, Kernel = Kernel.Square, KernelArguments = "6" });
        small.Blur(0, 5);
        small.Resize(new MagickGeometry((uint)w, (uint)h) { IgnoreAspectRatio = true });
        var (bg, _, _) = Images.ToBgra(small);
        var ink = new double[w * h];
        for (int i = 0; i < ink.Length; i++)
        {
            double worst = 1;
            for (int c = 0; c < 3; c++) worst = Math.Min(worst, px[i * 4 + c] / Math.Max(24.0, bg[i * 4 + c]));
            ink[i] = 1 - Math.Clamp(worst, 0, 1);
        }
        // full ink is what the darkest strokes reach; faint pencil still comes out solid
        var sorted = (double[])ink.Clone();
        Array.Sort(sorted);
        double top = Math.Clamp(sorted[(int)((sorted.Length - 1) * .998)], .25, .9), low = Math.Min(.13, top * .4);
        for (int i = 0; i < ink.Length; i++)
        {
            double a = Math.Clamp((ink[i] - low) / (top * .8 - low), 0, 1);
            for (int c = 0; c < 3 && a > 0; c++)
                px[i * 4 + c] = (byte)Math.Clamp((px[i * 4 + c] - (1 - a) * bg[i * 4 + c]) / a, 0, 255);
            px[i * 4 + 3] = (byte)Math.Round(a * 255);
        }
        using var done = Images.FromBgra(px, w, h);
        Trim(done);
        return done.ToByteArray(MagickFormat.Png32);
    }

    static void Trim(MagickImage img)
    {
        var (px, w, h) = Images.ToBgra(img);
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        // lone specks of noise don't count: a row or column needs a few inked pixels
        int need = 2;
        var cols = new int[w];
        for (int y = 0; y < h; y++)
        {
            int row = 0;
            for (int x = 0; x < w; x++) if (px[(y * w + x) * 4 + 3] > 40) { row++; cols[x]++; }
            if (row >= need) { y0 = Math.Min(y0, y); y1 = y; }
        }
        for (int x = 0; x < w; x++) if (cols[x] >= need) { x0 = Math.Min(x0, x); x1 = x; }
        if (x1 < x0 || y1 < y0) throw new IOException(L.En("Nothing is left of this picture without its white: is it a signature on white paper?"));
        x0 = Math.Max(0, x0 - 4); y0 = Math.Max(0, y0 - 4); x1 = Math.Min(w - 1, x1 + 4); y1 = Math.Min(h - 1, y1 + 4);
        img.Crop(new MagickGeometry(x0, y0, (uint)(x1 - x0 + 1), (uint)(y1 - y0 + 1)));
        img.ResetPage();
    }

    /// <summary>Strokes drawn with the mouse → a smooth, transparent picture. Null when nothing was drawn.</summary>
    public static byte[]? FromStrokes(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, double pen, string color)
    {
        var real = strokes.Where(s => s.Count > 0).ToList();
        if (real.Count == 0) return null;
        const double k = 4;
        double x0 = real.Min(s => s.Min(p => p.X)) - pen, y0 = real.Min(s => s.Min(p => p.Y)) - pen, x1 = real.Max(s => s.Max(p => p.X)) + pen, y1 = real.Max(s => s.Max(p => p.Y)) + pen;
        using var img = new MagickImage(MagickColors.Transparent, (uint)Math.Clamp((x1 - x0) * k, 1, 6000), (uint)Math.Clamp((y1 - y0) * k, 1, 6000));
        PointD P((double X, double Y) p) => new((p.X - x0) * k, (p.Y - y0) * k);
        foreach (var s in real)
        {
            var d = new Drawables().StrokeColor(new MagickColor(color)).StrokeWidth(pen * k).StrokeLineCap(LineCap.Round).StrokeLineJoin(LineJoin.Round).FillColor(MagickColors.Transparent);
            if (s.Count == 1) { var p = P(s[0]); d.FillColor(new MagickColor(color)).StrokeWidth(0).Circle(p.X, p.Y, p.X + pen * k * .6, p.Y).Draw(img); continue; }
            // through the midpoints, with the points themselves as handles: no corners
            var path = new List<IPath> { new PathMoveToAbs(P(s[0])) };
            for (int i = 1; i < s.Count - 1; i++)
                path.Add(new PathQuadraticCurveToAbs(P(s[i]), P(((s[i].X + s[i + 1].X) / 2, (s[i].Y + s[i + 1].Y) / 2))));
            path.Add(new PathLineToAbs(P(s[^1])));
            d.Path(path).Draw(img);
        }
        return img.ToByteArray(MagickFormat.Png32);
    }

    public static async Task Run(Job job, byte[] png, int page, RectD at, On on, int pages)
    {
        job.Outputs.Add(await Task.Run(() => Stamp(job.Inputs[0], png, page, at, on, job.Token), job.Token));
        job.Summary = on == On.All ? L.N(pages, "On {0} page", "On {0} pages") : L.T("On page {0}", on == On.Last ? pages : page);
        job.Saved = 0;
    }

    /// <param name="page">The page (from 1) the picture was placed on; <paramref name="at"/> is its place there, in fractions from the top left.</param>
    public static string Stamp(string src, byte[] png, int page, RectD at, On on, CancellationToken ct = default)
    {
        using var doc = PdfInk.Open(src);
        using var img = new MagickImage(png);
        int pages = doc.PageCount;
        if (page < 1 || page > pages) throw new ArgumentException(L.En("This PDF has {0} pages", pages));
        var pic = PdfInk.Image(doc, img);
        var home = PdfInk.FrameOf(doc.Pages[page - 1]);
        double w = at.Width * home.ViewW, h = at.Height * home.ViewH;
        foreach (int p in on switch { On.All => Enumerable.Range(0, pages), On.Last => [pages - 1], _ => [page - 1] })
        {
            ct.ThrowIfCancellationRequested();
            var f = PdfInk.FrameOf(doc.Pages[p]);
            // on a page of another size: as big on paper as on this one, at the same spot
            double k = Math.Min(1, Math.Min(f.ViewW / w, f.ViewH / h));
            double pw = w * k, ph = h * k, x = (at.X + at.Width / 2) * f.ViewW - pw / 2, y = (at.Y + at.Height / 2) * f.ViewH - ph / 2;
            if (p != page - 1) { x = Math.Clamp(x, 0, f.ViewW - pw); y = Math.Clamp(y, 0, f.ViewH - ph); }
            else if (k == 1) (x, y) = (at.X * f.ViewW, at.Y * f.ViewH);
            PdfInk.Append(doc.Pages[p], $"{PdfInk.F(pw)} 0 0 {PdfInk.F(ph)} {PdfInk.F(x)} {PdfInk.F(f.ViewH - y - ph)} cm {PdfInk.Use(doc.Pages[p], "/XObject", pic)} Do");
        }
        var dst = Paths.Beside(src, "pdf", "(signed)");
        doc.Keep(dst);
        return dst;
    }
}
