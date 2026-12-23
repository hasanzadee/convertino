using System.Globalization;
using ImageMagick;
using ImageMagick.Drawing;

namespace Convertino.Services;

/// <param name="Name">English, translated where it's shown.</param>
/// <param name="HeadMin">Chin to crown, in mm, as the issuer asks; 0 when there is no official rule.</param>
/// <param name="Top">Crown to the photo's top edge, in mm: where the frame is first put, not a rule.</param>
public sealed record IdFormat(string Id, string Name, double W, double H, double HeadMin, double HeadMax, double Top)
{
    public bool Ruled => HeadMin > 0;
    /// <summary>The head height aimed at: the middle of the rule, else ICAO's 70% of the photo as far as the width allows.</summary>
    public double Head => Ruled ? (HeadMin + HeadMax) / 2 : Math.Min(H * 0.7, W * 0.9);
    public int PxW => (int)Math.Round(W / 25.4 * IdPhoto.Dpi);
    public int PxH => (int)Math.Round(H / 25.4 * IdPhoto.Dpi);
}

/// <summary>Chin, crown and middle of a head in image pixels, worked out from the face's eyes and mouth.</summary>
public sealed record HeadLine(double Crown, double Chin, double X)
{
    public double Height => Chin - Crown;
}

/// <summary>
/// "ID photo": crop to a document's size with the head as tall as its rule asks, optionally on a plain background, saved as one
/// 300 dpi JPEG and a 10×15 cm sheet to print and cut. The person is only cropped and scaled, never retouched.
/// </summary>
public static class IdPhoto
{
    public const int Dpi = 300;

    /// <summary>
    /// Sizes and head heights as the issuers publish them (looked up 2026-12): Azerbaijan's embassies ask for 3×4 cm (some take
    /// 3.5×4.5), consulates' ICAO sheets for Schengen 32–36 mm, gov.uk 29–34, travel.state.gov 25–35, canada.ca 31–36, Turkish
    /// consulates 5×6 cm with ICAO's 32–36, Chinese consulates 28–33. The plain sizes have no head rule.
    /// </summary>
    public static readonly IReadOnlyList<IdFormat> Formats =
    [
        new("3x4", L.En("3×4 cm · Azerbaijan"), 30, 40, 0, 0, 4),
        new("35x45", L.En("3.5×4.5 cm · passport, Schengen"), 35, 45, 32, 36, 4),
        new("us", L.En("2×2 in · USA"), 50.8, 50.8, 25, 35, 5),
        new("uk", L.En("3.5×4.5 cm · UK"), 35, 45, 29, 34, 5),
        new("tr", L.En("5×6 cm · Turkey"), 50, 60, 32, 36, 9),
        new("ca", L.En("5×7 cm · Canada"), 50, 70, 31, 36, 12),
        new("cn", L.En("3.3×4.8 cm · China"), 33, 48, 28, 33, 4),
        new("4x6", L.En("4×6 cm"), 40, 60, 0, 0, 7),
    ];

    /// <summary>
    /// Average proportions: the mouth is 70 mm below the eyes on a head 230 mm tall, with 47 mm from mouth to chin. Measured to
    /// the skull, as the rules want it, so tall hair doesn't count.
    /// </summary>
    public static HeadLine Measure(Found face)
    {
        var (eyes, mouth) = (face.Eyes, face.Mouth);
        double d = Math.Max(1, Math.Sqrt(Math.Pow(mouth.X - eyes.X, 2) + Math.Pow(mouth.Y - eyes.Y, 2)));
        double chin = mouth.Y + d * 47 / 70;
        return new(chin - d * 230 / 70, chin, (eyes.X + mouth.X) / 2);
    }

    /// <summary>The frame is placed by the face when the small face model is here or welcome; without it people place it themselves.</summary>
    public static async Task Prepare(Job job)
    {
        if (!Models.Offered("faces")) return;
        try { await Models.Require(job, "faces"); }
        catch (OperationCanceledException) when (!job.Token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { Log.Error("face model", ex); }
    }

    /// <summary>
    /// The cut-out model for a plain background, asked for while the window is open. Not through the window's own job: cancelling
    /// that one would throw away what the window saves. Progress goes to the window's status line, closing the window stops it.
    /// </summary>
    public static async Task RequireCutout(Job window, CancellationToken ct, Action<string> say)
    {
        var ui = Platform.Current.Ui;
        await Models.Require(new Job
        {
            Inputs = window.Inputs, Action = window.Action, Where = window.Where, Token = ct,
            Ask = (title, text, yes, no, tip) => ui.Ask(window.Where, title, text, window.Action.Icon, yes, no, tip),
            OnProgress = p => { if (p > 0) ui.Post(() => { if (!ct.IsCancellationRequested) say(L.T("Downloading the AI model…") + $" {p:P0}"); }); },
        }, "cutout");
    }

    /// <summary>The largest face, or null.</summary>
    public static async Task<HeadLine?> FindHead(MagickImage img, CancellationToken ct = default)
    {
        if (!Finder.FacesReady) return null;
        var f = (await Finder.Faces(img, ct)).MaxBy(f => f.Box.Width * f.Box.Height);
        return f == null ? null : Measure(f);
    }

    /// <summary>The crop for a format, inside the picture: the head at its height and place, or as big as fits when there's no face.</summary>
    public static RectD Propose(IdFormat f, HeadLine? head, double w, double h)
    {
        double ratio = f.W / f.H;
        if (head == null)
        {
            double ch = Math.Min(h, w / ratio) * 0.96;
            return new((w - ch * ratio) / 2, (h - ch) / 2, ch * ratio, ch);
        }
        double mm = head.Height / f.Head, cw = f.W * mm, cht = f.H * mm;
        double shrink = Math.Min(1, Math.Min(w / cw, h / cht));
        cw *= shrink; cht *= shrink;
        return new(Math.Clamp(head.X - cw / 2, 0, w - cw), Math.Clamp(head.Crown - f.Top * mm * shrink, 0, h - cht), cw, cht);
    }

    /// <summary>What to tell about a crop: the head's height on paper against the rule, or what's in the way. Ok = nothing to fix.</summary>
    public static (string Text, bool Ok) Check(IdFormat f, HeadLine? head, RectD crop)
    {
        double dpi = crop.Width / (f.W / 25.4);
        if (dpi < Dpi * 0.75) return (L.T("Too few pixels: {0:0} dpi, print needs {1}", dpi, Dpi), false);
        if (head == null) return (L.T("No face found: place the frame yourself"), false);
        double mm = head.Height / crop.Height * f.H;
        if (head.Crown < crop.Y || head.Chin > crop.Y + crop.Height || head.X < crop.X || head.X > crop.X + crop.Width) return (L.T("The head is outside the frame"), false);
        return f.Ruled
            ? (L.T("Head about {0:0} mm, should be {1:0}–{2:0}", mm, f.HeadMin, f.HeadMax), mm >= f.HeadMin - 0.5 && mm <= f.HeadMax + 0.5)
            : (L.T("Head about {0:0} mm", mm), true);
    }

    /// <summary>Crop, scale to the exact size, and put a cut-out on <paramref name="background"/>.</summary>
    public static MagickImage Make(MagickImage src, IdFormat f, RectD crop, MagickColor? background)
    {
        var img = (MagickImage)src.Clone();
        img.Crop(new MagickGeometry((int)Math.Round(crop.X), (int)Math.Round(crop.Y), (uint)Math.Max(1, Math.Round(crop.Width)), (uint)Math.Max(1, Math.Round(crop.Height))));
        img.ResetPage();
        img.Resize(new MagickGeometry((uint)f.PxW, (uint)f.PxH) { IgnoreAspectRatio = true });
        ImageTools.ToSrgbStripped(img);
        if (img.ColorSpace != ColorSpace.sRGB) img.ColorSpace = ColorSpace.sRGB;
        if (img.HasAlpha)
        {
            img.BackgroundColor = background ?? MagickColors.White;
            img.Alpha(AlphaAction.Remove);
            img.Alpha(AlphaAction.Off);
        }
        img.Density = new Density(Dpi, DensityUnit.PixelsPerInch);
        return img;
    }

    /// <summary>A 10×15 cm sheet, the way round that holds more copies; they touch, with cut marks in the margins.</summary>
    public static MagickImage Sheet(MagickImage photo, out int copies)
    {
        int a = Px(100), b = Px(150), margin = Px(2), w = (int)photo.Width, h = (int)photo.Height;
        (int Nx, int Ny) Fit(int sw, int sh) => ((sw - 2 * margin) / w, (sh - 2 * margin) / h);
        var (tall, wide) = (Fit(a, b), Fit(b, a));
        bool land = wide.Nx * wide.Ny > tall.Nx * tall.Ny;
        var (nx, ny) = land ? wide : tall;
        var (sw, sh) = land ? (b, a) : (a, b);
        copies = nx * ny;
        var sheet = new MagickImage(MagickColors.White, (uint)sw, (uint)sh) { Density = new Density(Dpi, DensityUnit.PixelsPerInch) };
        int x0 = (sw - nx * w) / 2, y0 = (sh - ny * h) / 2;
        for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++) sheet.Composite(photo, x0 + x * w, y0 + y * h, CompositeOperator.Over);
        int gap = Px(0.7), len = Px(4), l = x0 - gap, r = x0 + nx * w + gap, t = y0 - gap, e = y0 + ny * h + gap;
        var d = new Drawables().StrokeColor(MagickColors.Black).StrokeWidth(2).FillColor(MagickColors.None);
        for (int x = 0; x <= nx; x++) d.Line(x0 + x * w, Math.Max(0, t - len), x0 + x * w, t).Line(x0 + x * w, e, x0 + x * w, Math.Min(sh, e + len));
        for (int y = 0; y <= ny; y++) d.Line(Math.Max(0, l - len), y0 + y * h, l, y0 + y * h).Line(r, y0 + y * h, Math.Min(sw, r + len), y0 + y * h);
        d.Draw(sheet);
        return sheet;
    }

    static int Px(double mm) => (int)Math.Round(mm / 25.4 * Dpi);

    /// <summary>The photo and, if wanted, the sheet, beside the source.</summary>
    public static List<string> Save(string src, MagickImage from, IdFormat f, RectD crop, MagickColor? background, bool sheet)
    {
        using var photo = Make(from, f, crop, background);
        string Cm(double mm) => (mm / 10).ToString("0.#", CultureInfo.InvariantCulture);
        var size = f.Id == "us" ? "2x2in" : $"{Cm(f.W)}x{Cm(f.H)}cm";
        var list = new List<string>();
        void Write(MagickImage img, string suffix)
        {
            var dst = Paths.Beside(src, "jpg", suffix);
            img.Quality = 95;
            img.Settings.SetDefine(MagickFormat.Jpeg, "sampling-factor", "4:4:4");
            img.Write(dst, MagickFormat.Jpeg);
            list.Add(dst);
        }
        Write(photo, $"(ID {size})");
        if (sheet) { using var s = Sheet(photo, out int n); Write(s, $"(ID {size}, print {n})"); }
        return list;
    }
}
