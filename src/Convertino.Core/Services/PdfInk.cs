using System.Globalization;
using System.IO.Compression;
using System.Text;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Convertino.Services;

/// <summary>
/// Drawing on top of an existing PDF page without touching what is on it: text in an embedded font that has the letters,
/// pictures with transparency, in the coordinates of the page as it is displayed (cropped and rotated).
/// </summary>
static class PdfInk
{
    public static string F(double v) => (double.IsFinite(v) ? v : 0).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>A matrix entry: small ones need more digits than a position does.</summary>
    public static string M(double v) => (double.IsFinite(v) ? v : 0).ToString("0.########", CultureInfo.InvariantCulture);

    /// <summary>The visible part of a page. View space: points, origin at the bottom left of the page as shown, y up.</summary>
    public readonly record struct Frame(double X, double Y, double W, double H, int Rot)
    {
        public double ViewW => Rot is 90 or 270 ? H : W;
        public double ViewH => Rot is 90 or 270 ? W : H;
        /// <summary>View space → the page's own.</summary>
        public (double A, double B, double C, double D, double E, double F) Matrix => Rot switch
        {
            90 => (0, 1, -1, 0, X + W, Y),
            180 => (-1, 0, 0, -1, X + W, Y + H),
            270 => (0, -1, 1, 0, X, Y + H),
            _ => (1, 0, 0, 1, X, Y),
        };
        /// <summary>A rectangle of the page (user space) as fractions of the page as shown, from its top left.</summary>
        public RectD ToView(double x1, double y1, double x2, double y2)
        {
            var (px, py, qx, qy) = Rot switch
            {
                90 => (y1 - Y, X + W - x1, y2 - Y, X + W - x2),
                180 => (X + W - x1, Y + H - y1, X + W - x2, Y + H - y2),
                270 => (Y + H - y1, x1 - X, Y + H - y2, x2 - X),
                _ => (x1 - X, y1 - Y, x2 - X, y2 - Y),
            };
            return new(Math.Min(px, qx) / ViewW, 1 - Math.Max(py, qy) / ViewH, Math.Abs(px - qx) / ViewW, Math.Abs(py - qy) / ViewH);
        }
    }

    public static Frame FrameOf(PdfPage page)
    {
        static (double, double, double, double) Norm(PdfRectangle r) => (Math.Min(r.X1, r.X2), Math.Min(r.Y1, r.Y2), Math.Max(r.X1, r.X2), Math.Max(r.Y1, r.Y2));
        var (x1, y1, x2, y2) = Norm(page.MediaBox);
        if (page.Elements.ContainsKey("/CropBox"))
        {
            var c = Norm(page.CropBox);
            var (a, b, d, e) = (Math.Max(x1, c.Item1), Math.Max(y1, c.Item2), Math.Min(x2, c.Item3), Math.Min(y2, c.Item4));
            if (d - a > 1 && e - b > 1) (x1, y1, x2, y2) = (a, b, d, e);
        }
        if (x2 - x1 < 1 || y2 - y1 < 1) (x1, y1, x2, y2) = (0, 0, 612, 792);
        return new(x1, y1, x2 - x1, y2 - y1, (page.Rotate % 360 + 360) % 360);
    }

    /// <summary>Open for changing; a protected file gets a sentence people understand.</summary>
    public static PdfDocument Open(string path)
    {
        try { return PdfSafe.Open(path, PdfDocumentOpenMode.Modify); }
        catch (PdfReaderException) when (PdfFacts.Of(path).Encrypted) { throw new IOException(L.En("This PDF is password-protected: use Unlock first")); }
    }

    static int _name;

    /// <summary>Put an object into the page's resources; returns its name.</summary>
    public static string Use(PdfPage page, string kind, PdfDictionary what)
    {
        var res = page.Resources;
        var dict = res.Elements.GetDictionary(kind);
        if (dict == null) res.Elements[kind] = dict = new PdfDictionary(page.Owner);
        if (what.Reference == null) page.Owner.Internals.AddObject(what);
        foreach (var k in dict.Elements.Keys) if (dict.Elements[k] == what.Reference) return k;
        string name;
        do name = "/Cvt" + Interlocked.Increment(ref _name); while (dict.Elements.ContainsKey(name));
        dict.Elements[name] = what.Reference;
        return name;
    }

    /// <summary>Operators in view space, over the page. Its own content is wrapped in q/Q so a graphics state it leaves behind can't move them.</summary>
    /// <param name="raw">They're in the page's own space instead.</param>
    public static void Append(PdfPage page, string ops, bool raw = false)
    {
        var (a, b, c, d, e, f) = raw ? (1, 0, 0, 1, 0, 0) : FrameOf(page).Matrix;
        Fill(page.Contents.PrependContent(), "q\n"u8.ToArray());
        Fill(page.Contents.AppendContent(), Encoding.ASCII.GetBytes($"\nQ\nq {F(a)} {F(b)} {F(c)} {F(d)} {F(e)} {F(f)} cm\n{ops}\nQ\n"));
    }

    public static void Fill(PdfDictionary dict, byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(data);
        dict.CreateStream(ms.ToArray());
        dict.Elements.SetName("/Filter", "/FlateDecode");
    }

    /// <summary>A picture as an image object, its transparency as a soft mask.</summary>
    public static PdfDictionary Image(PdfDocument doc, MagickImage img)
    {
        var (px, w, h) = Images.ToBgra(img);
        var rgb = new byte[w * h * 3];
        var alpha = new byte[w * h];
        for (int i = 0; i < alpha.Length; i++) (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2], alpha[i]) = (px[i * 4 + 2], px[i * 4 + 1], px[i * 4], px[i * 4 + 3]);
        PdfDictionary Make(byte[] data, string space)
        {
            var d = new PdfDictionary(doc);
            d.Elements.SetName("/Type", "/XObject");
            d.Elements.SetName("/Subtype", "/Image");
            d.Elements.SetInteger("/Width", w);
            d.Elements.SetInteger("/Height", h);
            d.Elements.SetInteger("/BitsPerComponent", 8);
            d.Elements.SetName("/ColorSpace", space);
            Fill(d, data);
            doc.Internals.AddObject(d);
            return d;
        }
        var image = Make(rgb, "/DeviceRGB");
        if (alpha.Any(a => a != 255)) image.Elements["/SMask"] = Make(alpha, "/DeviceGray").Reference;
        return image;
    }

    public static PdfDictionary Opacity(PdfDocument doc, double a)
    {
        var gs = new PdfDictionary(doc);
        gs.Elements.SetName("/Type", "/ExtGState");
        gs.Elements.SetReal("/ca", Math.Clamp(a, 0, 1));
        gs.Elements.SetReal("/CA", Math.Clamp(a, 0, 1));
        doc.Internals.AddObject(gs);
        return gs;
    }

    public static PdfArray Box(PdfDocument doc, double w, double h) => new(doc, new PdfInteger(0), new PdfInteger(0), new PdfReal(w), new PdfReal(h));

    /// <summary>A form object w × h points: <paramref name="draw"/> paints it (y down), <paramref name="before"/> are operators under it (y up).</summary>
    public static PdfDictionary Form(PdfDocument doc, double w, double h, Action<XGraphics> draw, string before = "", string open = "", string close = "")
    {
        // PDFsharp embeds fonts only through a page, so it draws on one that is thrown away and leaves its content and resources
        var page = doc.AddPage();
        page.Width = XUnit.FromPoint(Math.Max(.1, w));
        page.Height = XUnit.FromPoint(Math.Max(.1, h));
        using (var g = XGraphics.FromPdfPage(page)) draw(g);
        using var body = new MemoryStream();
        void Text(string s) => body.Write(Encoding.ASCII.GetBytes(s));
        Text(before + open);
        for (int i = 0; i < page.Contents.Elements.Count; i++)
        {
            body.Write(page.Contents.Elements.GetDictionary(i)?.Stream?.UnfilteredValue ?? []);
            Text("\n");
        }
        Text(close);
        var form = new PdfDictionary(doc);
        form.Elements.SetName("/Type", "/XObject");
        form.Elements.SetName("/Subtype", "/Form");
        form.Elements["/BBox"] = Box(doc, w, h);
        form.Elements["/Resources"] = page.Resources.Reference ?? (PdfItem)page.Resources.Clone();
        Fill(form, body.ToArray());
        doc.Internals.AddObject(form);
        doc.Pages.Remove(page);
        return form;
    }

    // ---------- fonts ----------

    /// <summary>The system font files tried in turn until one has every letter (Latin and Cyrillic first, then the Asian ones).</summary>
    static readonly Lazy<string[]> Files = new(() =>
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string[] list = OperatingSystem.IsWindows()
            ? [.. new[] { "arial.ttf", "segoeui.ttf", "msyh.ttc", "malgun.ttf", "YuGothR.ttc", "msgothic.ttc", "simsun.ttc", "Nirmala.ttf", "LeelawUI.ttf", "seguisym.ttf" }.Select(f => Path.Combine(win, f))]
            : OperatingSystem.IsMacOS()
            ? ["/System/Library/Fonts/Supplemental/Arial.ttf", "/System/Library/Fonts/Supplemental/Arial Unicode.ttf", "/Library/Fonts/Arial Unicode.ttf", "/System/Library/Fonts/Geneva.ttf"]
            : ["/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf", "/usr/share/fonts/liberation-sans/LiberationSans-Regular.ttf",
               "/usr/share/fonts/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/TTF/DejaVuSans.ttf", "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
               "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf", "/usr/share/fonts/noto/NotoSans-Regular.ttf", "/usr/share/fonts/google-noto/NotoSans-Regular.ttf",
               "/usr/share/fonts/truetype/droid/DroidSansFallbackFull.ttf", "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc", "/usr/share/fonts/wenquanyi/wqy-zenhei/wqy-zenhei.ttc"];
        return [.. list.Append(ImageTools.Text.Font ?? "").Where(File.Exists).Distinct()];
    });

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]?> Loaded = new();
    static byte[]? Load(string file) => Loaded.GetOrAdd(file, f => { try { return Fonts.TrueType(File.ReadAllBytes(f)); } catch (Exception ex) { Log.Error("font " + f, ex); return null; } });

    /// <summary>A font file with every letter of the text; else the first there is, and <paramref name="complete"/> says no.</summary>
    public static string? FontFile(string text, out bool complete)
    {
        complete = true;
        string? first = null;
        foreach (var f in Files.Value)
        {
            if (Load(f) is not { } data) continue;
            first ??= f;
            try { if (Fonts.Covers(data, text)) return f; } catch (IOException) { }
        }
        complete = false;
        return first;
    }

    sealed class Resolver : IFontResolver
    {
        public FontResolverInfo? ResolveTypeface(string family, bool bold, bool italic) =>
            family.LastIndexOf('?') is > 0 and var q ? new(family[..q], family.IndexOf('b', q) > 0, family.IndexOf('i', q) > 0) : new(family);
        public byte[]? GetFont(string face) => Load(face);
    }

    static readonly Lazy<bool> Ready = new(() => { GlobalFontSettings.FontResolver = new Resolver(); return true; });

    /// <summary>A font for this text, by its file: the resolver above gets the path as the "family".</summary>
    public static XFont Font(string text, double size, out bool complete)
    {
        _ = Ready.Value;
        var file = FontFile(text, out complete) ?? throw new IOException(L.En("No usable font found on this computer"));
        return Font(file, size);
    }

    static XFont Font(string family, double size) => new(family, Math.Max(.5, size), XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));

    /// <summary>The look of a letter: 0 without serifs, 1 with, 2 all as wide.</summary>
    public readonly record struct Face(int Family, bool Bold, bool Italic);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<Face, string?> Styled = new();

    static string? StyledFile(Face f) => Styled.GetOrAdd(f, f =>
    {
        IEnumerable<string> Names()
        {
            if (OperatingSystem.IsWindows())
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), new[] { "arial", "times", "cour" }[f.Family] + (f.Bold ? f.Italic ? "bi" : "bd" : f.Italic ? "i" : "") + ".ttf");
            else if (OperatingSystem.IsMacOS())
                yield return "/System/Library/Fonts/Supplemental/" + new[] { "Arial", "Times New Roman", "Courier New" }[f.Family] + (f.Bold ? " Bold" : "") + (f.Italic ? " Italic" : "") + ".ttf";
            else
            {
                string style = f.Bold ? f.Italic ? "BoldItalic" : "Bold" : f.Italic ? "Italic" : "Regular", kind = new[] { "Sans", "Serif", "Mono" }[f.Family];
                foreach (var dir in new[] { "/usr/share/fonts/truetype/liberation", "/usr/share/fonts/truetype/liberation2", $"/usr/share/fonts/liberation-{kind.ToLowerInvariant()}", "/usr/share/fonts/liberation" }) yield return $"{dir}/Liberation{kind}-{style}.ttf";
                var slant = f.Family == 1 ? "Italic" : "Oblique";
                foreach (var dir in new[] { "/usr/share/fonts/truetype/dejavu", "/usr/share/fonts/TTF", "/usr/share/fonts/dejavu-sans-fonts", "/usr/share/fonts/dejavu" })
                    yield return $"{dir}/DejaVu{new[] { "Sans", "Serif", "SansMono" }[f.Family]}{(f.Bold ? f.Italic ? "-Bold" + slant : "-Bold" : f.Italic ? "-" + slant : "")}.ttf";
            }
        }
        return Names().FirstOrDefault(File.Exists);
    });

    /// <summary>A bold, slanted, serif … font with every letter of this text; bold or slant is imitated when only a plain font has them.</summary>
    public static string Family(string text, Face face)
    {
        try { if (StyledFile(face) is { } own && Load(own) is { } data && Fonts.Covers(data, text)) return own; } catch (IOException) { }
        var file = FontFile(text, out _) ?? throw new IOException(L.En("No usable font found on this computer"));
        return face.Bold || face.Italic ? file + "?" + (face.Bold ? "b" : "") + (face.Italic ? "i" : "") : file;
    }

    /// <param name="family">From <see cref="Family"/>.</param>
    public static XFont Styles(string family, double size) { _ = Ready.Value; return Font(family, size); }
}

/// <summary>What the flower has to know about a PDF before it opens: is it locked, does it have a form to fill in. Remembered per file.</summary>
public static class PdfFacts
{
    public sealed record Facts(bool Encrypted, bool Form, bool Signed = false);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, long, long), Task<Facts>> Known = new();

    public static Facts Of(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return new(false, false);
            if (Known.Count > 200) Known.Clear();
            var t = Known.GetOrAdd((fi.FullName, fi.Length, fi.LastWriteTimeUtc.Ticks), k => Task.Run(() => Look(k.Item1, k.Item2)));
            // the flower doesn't wait for a strange file; the next look has the answer
            return t.Wait(1500) ? t.Result : new(false, false);
        }
        catch { return new(false, false); }
    }

    /// <summary>What follows /Encrypt in a trailer: "12 0 R" or a dictionary. The word alone may just be text on a page.</summary>
    static bool Refers(ReadOnlySpan<byte> b)
    {
        int i = 0;
        void Space(ReadOnlySpan<byte> s) { while (i < s.Length && s[i] is 32 or 9 or 10 or 13 or 12 or 0) i++; }
        bool Number(ReadOnlySpan<byte> s) { int from = i; while (i < s.Length && s[i] is >= (byte)'0' and <= (byte)'9') i++; return i > from; }
        Space(b);
        if (b[i..].StartsWith("<<"u8)) return true;
        if (!Number(b)) return false;
        Space(b);
        if (!Number(b)) return false;
        Space(b);
        return i < b.Length && b[i] == 'R';
    }

    static Facts Look(string path, long size)
    {
        bool encrypted = false, form = false, packed = false, signed = false;
        using (var s = File.OpenRead(path))
        {
            var buf = new byte[1 << 20];
            int keep = 0;
            // the trailer sits at the end, or at the start of a file made for the web
            void Scan(long from, long to)
            {
                s.Position = from;
                keep = 0;
                while (s.Position < to && s.Read(buf, keep, buf.Length - keep) is > 0 and var n)
                {
                    var b = buf.AsSpan(0, keep + n);
                    for (int at = 0, i; (i = b[at..].IndexOf("/Encrypt"u8)) >= 0; at += i + 8)
                        encrypted |= Refers(b[(at + i + 8)..]);
                    form |= b.IndexOf("/AcroForm"u8) >= 0;
                    signed |= b.IndexOf("/ByteRange"u8) >= 0;
                    packed |= b.IndexOf("/ObjStm"u8) >= 0;
                    keep = Math.Min(48, b.Length);
                    b[^keep..].CopyTo(buf);
                }
            }
            if (size <= 64 << 20) Scan(0, size); else { Scan(0, 4 << 20); Scan(size - (8 << 20), size); packed = true; }
        }
        if (encrypted || !(form || packed) || size > 256L << 20) return new(encrypted, false, signed);
        try
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(path);
            return new(doc.IsEncrypted, !doc.IsEncrypted && doc.TryGetForm(out var f) && UglyToad.PdfPig.AcroForms.AcroFormExtensions.GetFields(f)
                .Any(x => x.FieldType is not (UglyToad.PdfPig.AcroForms.Fields.AcroFieldType.PushButton or UglyToad.PdfPig.AcroForms.Fields.AcroFieldType.Signature or UglyToad.PdfPig.AcroForms.Fields.AcroFieldType.Unknown)), signed);
        }
        catch { return new(false, false, signed); }
    }
}

/// <summary>The pages of a PDF for a window that shows them.</summary>
public static class PdfPages
{
    /// <summary>How many there are, and the size of each as displayed, in points.</summary>
    public static (int Count, List<(double W, double H)> Pages) Sizes(string path)
    {
        using var doc = PdfInk.Open(path);
        var list = Enumerable.Range(0, doc.PageCount).Select(i => PdfInk.FrameOf(doc.Pages[i])).Select(f => (f.ViewW, f.ViewH)).ToList();
        return (list.Count, list);
    }

    /// <summary>One page as a picture that is at most <paramref name="pixels"/> on its long side.</summary>
    public static Task<byte[]> Render(string path, int page, (double W, double H) size, int pixels, CancellationToken ct = default) =>
        Platform.Current.RenderPdfPage(path, page, Math.Clamp(pixels * 72 / Math.Max(1, Math.Max(size.W, size.H)), 2, 400), ct);

    /// <summary>A PDF open in a window: pages are rendered when they are looked at, the last few are kept.</summary>
    public sealed class Book
    {
        public string Path { get; }
        public List<(double W, double H)> Pages { get; }
        public int Count => Pages.Count;
        readonly List<(int Page, Task<byte[]> Png)> _kept = [];
        const int Pixels = 1500;

        public Book(string path)
        {
            Path = path;
            Pages = Sizes(path).Pages;
            if (Count == 0) throw new IOException(L.En("This PDF has no pages"));
        }

        readonly PageSource? _source;
        /// <summary>For files that may be locked with a password.</summary>
        public Book(PageSource source) { (_source, Path) = (source, source.Path); Pages = [.. source.Pages.Select(p => (p.W, p.H))]; }

        /// <param name="page">Counted from 0. UI thread only.</param>
        public Task<byte[]> Png(int page)
        {
            int at = _kept.FindIndex(k => k.Page == page);
            if (at >= 0 && !_kept[at].Png.IsFaulted) return _kept[at].Png;
            if (at >= 0) _kept.RemoveAt(at);
            if (_kept.Count >= 5) _kept.RemoveAt(0);
            var t = Task.Run(() => _source?.Render(page, Pixels, default) ?? Render(Path, page + 1, Pages[page], Pixels));
            _kept.Add((page, t));
            return t;
        }
    }
}
