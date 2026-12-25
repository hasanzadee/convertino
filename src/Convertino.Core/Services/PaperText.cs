using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using ImageMagick;

namespace Convertino.Services;

/// <summary>The words of a receipt or invoice with their places, by text line: from the PDF itself, or read off a picture or scan.</summary>
sealed class PaperText
{
    internal readonly record struct Word(string Text, double X1, double Y1, double X2, double Y2)
    {
        public double Height => Y2 - Y1;
        public double Cx => (X1 + X2) / 2;
        public double Cy => (Y1 + Y2) / 2;
        /// <summary>How sure the engine was, 0 to 100, where it says.</summary>
        public double Sure { get; init; } = 100;
    }

    /// <summary>A line cut into cells where the gap is wider than a space.</summary>
    internal sealed record Line(int Page, IReadOnlyList<IReadOnlyList<Word>> Cells)
    {
        public string Text { get; } = string.Join("  ", Cells.Select(Say));
        public double Sure { get; } = Cells.SelectMany(c => c).Select(w => w.Sure).DefaultIfEmpty(100).Min();
        public static string Say(IEnumerable<Word> c) => string.Join(' ', c.Select(w => w.Text));
        public double X1(int cell) => Cells[cell][0].X1;
        public double X2(int cell) => Cells[cell][^1].X2;
    }

    public required IReadOnlyList<Line> Lines { get; init; }
    public bool Read { get; init; }
    public string Text => string.Join('\n', Lines.Select(l => l.Text));
    /// <summary>Amounts whose zeros were read as letters and put right, as read: shown to the user.</summary>
    public List<string> Mended { get; } = [];
    /// <summary>The amounts put right, as they stand now: wherever one ends up, it is marked.</summary>
    public List<string> Repaired { get; } = [];
    /// <summary>The lines before anything was put right.</summary>
    public IReadOnlyList<Line> AsRead { get => _asRead ?? Lines; private init => _asRead = value; }
    readonly IReadOnlyList<Line>? _asRead;

    /// <summary>What a second look at the same paper gave (the picture evened out and straightened): what both agree on is likely what it says.</summary>
    public IReadOnlyList<(int Page, string Text)> Again { get; init; } = [];
    /// <summary>Pages in the file and pages read.</summary>
    public int Pages { get; init; } = 1;
    public int PagesRead { get; init; } = 1;

    const int MaxPages = 60;

    /// <summary>Some of the pages, as a paper of its own.</summary>
    public PaperText Of(int from, int to)
    {
        IReadOnlyList<Line> Cut(IReadOnlyList<Line> l) => [.. l.Where(x => x.Page >= from && x.Page <= to)];
        var part = new PaperText { Read = Read, Lines = Cut(Lines), AsRead = Cut(AsRead), Again = [.. Again.Where(a => a.Page >= from && a.Page <= to)], Pages = Pages, PagesRead = PagesRead };
        var text = part.Text;
        part.Repaired.AddRange(Repaired.Where(text.Contains));
        part.Mended.AddRange(Mended.Where(m => text.Contains(m[(m.IndexOf(" → ", StringComparison.Ordinal) + 3)..])));
        return part;
    }

    public static async Task<PaperText> Open(string path, Action<double> report, CancellationToken ct)
    {
        if (Kinds.Of(path) != Kind.Pdf)
        {
            var (png, straight) = await Task.Run(() => { using var img = Images.Load(path); return Picture(img, ct); }, ct);
            List<(int, string)> twice = [];
            var got = await Recognize(png, straight, 1, twice, ct);
            return Mend(new() { Read = true, Lines = got, Again = twice });
        }
        if (PdfFacts.Of(path).Encrypted) PdfInk.Open(path).Dispose(); // says it's locked
        var lines = new List<Line>();
        List<(int, string)> again = [];
        bool read = false;
        using var doc = await Task.Run(() => UglyToad.PdfPig.PdfDocument.Open(path), ct);
        int n = Math.Min(doc.NumberOfPages, MaxPages);
        for (int p = 1; p <= n; p++)
        {
            ct.ThrowIfCancellationRequested();
            report((p - 1.0) / n);
            int no = p;
            var own = await Task.Run(() =>
            {
                if (!Searchable.HasText(doc, no)) return null;
                var page = doc.GetPage(no);
                return page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text)).Take(20000)
                    .Select(w => (w, size: Math.Max(3, w.Letters.Average(l => l.PointSize))))
                    // the box of "." or "-" is a dot high; the letters' size makes all of a line alike
                    .Select(x => new Word(Clean(x.w.Text), x.w.BoundingBox.Left, page.Height - x.w.Letters[0].StartBaseLine.Y - x.size * .75, x.w.BoundingBox.Right, page.Height - x.w.Letters[0].StartBaseLine.Y)).ToList();
            }, ct);
            if (own != null) { lines.AddRange(Rows(own, no)); continue; }
            read = true;
            var size = doc.GetPage(no);
            var png = await Platform.Current.RenderPdfPage(path, no, Math.Clamp(5000 * 72 / Math.Max(size.Width, size.Height), 20, 300), ct);
            var (_, straight) = await Task.Run(() => { using var img = new MagickImage(png); return Picture(img, ct); }, ct);
            lines.AddRange(await Recognize(png, straight, no, again, ct));
        }
        var text = new PaperText { Read = read, Lines = lines, Again = again, Pages = doc.NumberOfPages, PagesRead = n };
        return read ? Mend(text) : text;
    }

    // "336,eo", "50 ооо,оо", "24а,еа": a zero with a stroke or a dot looks like a letter. Only in what is an amount apart from them.
    static readonly Regex Zeros = new(@"(?<![\p{L}\d.,])(?=[^\s]*\d|[oоeеaа]{3},[oоeеaа]{2})\*?[\doоeеaа@OО]{1,3}(?: ?[\doоeеaа@OО]{3})*[.,][\doоeеaа@OО]{2}(?![\p{L}\d.,])", RegexOptions.CultureInvariant);

    static PaperText Mend(PaperText t)
    {
        var lines = t.Lines.Select(l =>
        {
            var cells = l.Cells.Select(c =>
            {
                var said = Line.Say(c);
                var fixedUp = Zeros.Replace(said, m =>
                {
                    if (!m.Value.Any(char.IsAsciiDigit) || !Regex.IsMatch(m.Value, "[^\\d ,.*]")) return m.Value;
                    var good = Regex.Replace(m.Value, "[oоeеaа@OО]", "0");
                    t.Repaired.Add(good);
                    return good;
                });
                if (fixedUp == said) return c;
                t.Mended.Add($"{said} → {fixedUp}");
                return (IReadOnlyList<Word>)[new Word(fixedUp, c[0].X1, c.Min(w => w.Y1), c[^1].X2, c.Max(w => w.Y2)) { Sure = c.Min(w => w.Sure) }];
            });
            return new Line(l.Page, [.. cells]);
        }).ToList();
        var mended = new PaperText { Read = t.Read, Lines = lines, AsRead = t.Lines, Again = t.Again, Pages = t.Pages, PagesRead = t.PagesRead };
        mended.Mended.AddRange(t.Mended);
        mended.Repaired.AddRange(t.Repaired);
        return mended;
    }

    static string Clean(string s) => string.Concat(s.Normalize(NormalizationForm.FormC).Where(c => !char.IsControl(c)));

    /// <summary>The picture as OCR likes it, and a second try for a photo: straightened, evenly lit, more contrast.</summary>
    static (byte[] Plain, byte[] Straight) Picture(MagickImage img, CancellationToken ct)
    {
        img.BackgroundColor = MagickColors.White;
        img.Alpha(AlphaAction.Remove);
        uint max = Math.Max(img.Width, img.Height);
        if (max > 4200) img.Resize(new MagickGeometry(4200, 4200));
        else if (Math.Min(img.Width, img.Height) < 1000) img.Resize(new Percentage(Math.Min(250, 1300.0 / Math.Min(img.Width, img.Height) * 100)));
        var plain = img.ToByteArray(MagickFormat.Png);
        ct.ThrowIfCancellationRequested();
        img.ColorSpace = ColorSpace.Gray;
        // what the light does changes slowly, what is printed doesn't: divide by a blurred copy
        using (var light = img.Clone())
        {
            light.Resize(new Percentage(12.5));
            light.Morphology(new MorphologySettings { Method = MorphologyMethod.Close, Kernel = Kernel.Disk, KernelArguments = "4" });
            light.Blur(0, 6);
            light.Resize(new MagickGeometry(img.Width, img.Height) { IgnoreAspectRatio = true });
            light.Composite(img, CompositeOperator.DivideDst);
            img.Composite(light, CompositeOperator.Copy);
        }
        img.Deskew(new Percentage(40));
        img.ResetPage();
        img.ContrastStretch(new Percentage(1.5), new Percentage(40));
        ct.ThrowIfCancellationRequested();
        return (plain, img.ToByteArray(MagickFormat.Png));
    }

    /// <summary>Always read twice: the better reading counts, the other one goes to <paramref name="again"/> and tells what to be sure of.</summary>
    static async Task<List<Line>> Recognize(byte[] png, byte[] better, int page, List<(int, string)> again, CancellationToken ct)
    {
        static string Flat(List<Line> l) => string.Join('\n', l.Select(x => x.Text));
        var lines = await Once(png, page);
        ct.ThrowIfCancellationRequested();
        var second = await Once(better, page);
        ct.ThrowIfCancellationRequested();
        var used = png;
        if (!Receipts.Sure(lines) && Worth(second) > Worth(lines)) (lines, second, used) = (second, lines, better);
        again.Add((page, Flat(second)));
        // Azerbaijani is missing from Windows' own OCR and from the three languages Tesseract is given by default
        if (Azeri().IsMatch(Flat(lines)) && Tesseract.Speaks("aze"))
        {
            var az = (await Task.WhenAll(Tesseract.Recognize(used, "aze+eng"), Tesseract.Recognize(used, "aze+eng", true))).Select(r => Rows(Words(r), page)).ToList();
            var best = az.MaxBy(Worth)!;
            if (!Receipts.Sure(lines) && Worth(best) > Worth(lines) * .85 || Receipts.Sure(best)) { again.Add((page, Flat(lines))); lines = best; again.Add((page, Flat(Rows(Words(await Tesseract.Recognize(used == png ? better : png, "aze+eng")), page)))); }
        }
        return lines;

        static async Task<List<Line>> Once(byte[] png, int page)
        {
            var r = await Platform.Current.Ocr(png);
            if (r.Blocks)
            {
                var own = Rows(Words(r), page);
                if (Receipts.Sure(own)) return own;
                var one = Rows(Words(await Tesseract.Recognize(png, null, true)), page);
                return Worth(one) > Worth(own) ? one : own;
            }
            var all = r.Others.Prepend(r).Select(Words).ToList();
            // read by several engines: the best as a whole, with the numbers another one read better
            return all.Select((w, i) => Rows(Better(w, all.Where((_, k) => k != i).SelectMany(o => o)), page)).MaxBy(Worth)!;
        }
    }

    static readonly Regex Clean1 = new(@"^\W?\d[\d.,/:\-]*%?$"), Letters = new(@"^\W*\p{L}[\p{L}\-'’.""»]*\W*$");

    /// <summary>Where this reading has a garbled number or nothing, and another has clean digits in the same place, the digits.</summary>
    static List<Word> Better(List<Word> mine, IEnumerable<Word> others)
    {
        var list = new List<Word>(mine);
        foreach (var o in others.Where(o => Clean1.IsMatch(o.Text)))
        {
            static double Shared(Word a, Word b) => Math.Max(0, Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1)) * Math.Max(0, Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1));
            static double Area(Word w) => Math.Max(1, (w.X2 - w.X1) * w.Height);
            var over = list.Where(w => Shared(w, o) > .3 * Math.Min(Area(w), Area(o))).ToList();
            if (over.Count == 0) { if (o.Text.Count(char.IsAsciiDigit) > 1) list.Add(o); continue; }
            if (over.Any(w => Clean1.IsMatch(w.Text)) || over.Count > 1) continue;
            var had = over[0];
            // a word that only looks like digits to an engine without its letters stays a word
            if (had.Text.Any(char.IsLetter) && !had.Text.Any(char.IsAsciiDigit) && had.Text.Length > 2 && !Regex.IsMatch(had.Text, "^[oоeеaа.,@OО]+$")) continue;
            if (Shared(had, o) > .6 * Math.Max(Area(had), Area(o))) list[list.IndexOf(had)] = o;
        }
        return list;
    }

    static readonly Regex AzeriRx = new(@"V[ÖOÜ0]EN|\bAZN\b|\bMMC\b|\b[ƏE3O]DV\b|\bC[ƏEO]M[İIi]\b|\bmanat|\bYEKUN\b|\bqəpik|Bakı", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static Regex Azeri() => AzeriRx;

    /// <summary>How much sense a reading makes: amounts with two decimals, dates and whole words count, scattered signs count against it.</summary>
    static double Worth(List<Line> lines)
    {
        double n = 0;
        foreach (var w in lines.SelectMany(l => l.Cells).SelectMany(c => c))
        {
            if (Regex.IsMatch(w.Text, @"^\W?\d[\d., ]*[.,]\d\d\W?$")) n += 3;
            else if (Regex.IsMatch(w.Text, @"^\d+([./-]\d+)*[.,:]?$")) n += 2;
            else if (Regex.IsMatch(w.Text, @"^\W?\p{L}{3,}\W{0,2}$")) n += 1;
            else if (Regex.IsMatch(w.Text, @"^[^\p{L}\d]+$")) n -= .3;
        }
        // words that belong on such a paper tell the right alphabet from letters that only look alike
        return n + lines.Sum(l => Receipts.Labels(Receipts.Fold(l.Text))) * 6 + (Receipts.Sure(lines) ? 1000 : 0);
    }

    static List<Word> Words(OcrResult r)
    {
        var list = new List<Word>();
        for (int i = 0; i < Math.Min(r.Words.Count, r.Said.Count); i++)
        {
            // "100/0" is how 10% is often read
            var (b, text) = (r.Words[i], Regex.Replace(Regex.Replace(Clean(r.Said[i].Text), @"^(\d{1,2})[0oо]/[0oо]$", "$1%"), @"^[0oо]/[0oо](\d{1,2})$", "%$1"));
            if (text.Length > 0 && !b.IsEmpty && !Regex.IsMatch(text, @"^[-_=.~—–|]{4,}$")) list.Add(new(text, b.X, b.Y, b.X + b.Width, b.Y + b.Height) { Sure = i < r.Sure.Count ? r.Sure[i] : 100 });
        }
        return list;
    }

    /// <summary>
    /// Words by line, whatever lines the engine made of them: it takes the names and the prices of a receipt for two columns of
    /// text. A line is followed from word to word, so one that still climbs a little stays whole.
    /// </summary>
    static List<Line> Rows(List<Word> words, int page)
    {
        if (words.Count == 0) return [];
        double usual = words.Select(w => w.Height).Order().ElementAt(words.Count / 2);
        // a frame or a smudge taken for a letter
        words = [.. words.Where(w => w.Height < usual * 4 && w.Height > usual * .12)];
        var rows = new List<List<Word>>();
        foreach (var w in words.OrderBy(w => w.X1))
        {
            List<Word>? best = null;
            double near = usual * .75;
            foreach (var r in rows)
            {
                var last = r[^1];
                // where the row is heading, from its last few words
                double slope = r.Count > 3 ? Math.Clamp((last.Cy - r[^4].Cy) / Math.Max(usual, last.Cx - r[^4].Cx), -.1, .1) : 0;
                double off = Math.Abs(w.Cy - (last.Cy + slope * (w.Cx - last.Cx)));
                if (off < near && w.X1 > last.X2 - usual) (best, near) = (r, off);
            }
            if (best == null) rows.Add([w]); else best.Add(w);
        }
        return [.. rows.OrderBy(r => r.Average(w => w.Cy)).Select(r => new Line(page, Cells(r, usual))).Where(l => l.Cells.Count > 0)];
    }

    static List<IReadOnlyList<Word>> Cells(List<Word> row, double usual)
    {
        var cells = new List<List<Word>>();
        foreach (var w in row)
        {
            // table lines read as | or [ split cells and mean nothing
            if (Regex.IsMatch(w.Text, @"^[|\[\]{}¦]+$")) { if (cells.Count > 0 && cells[^1].Count > 0) cells.Add([]); continue; }
            if (cells.Count == 0 || cells[^1].Count > 0 && w.X1 - cells[^1][^1].X2 > usual * 1.15) cells.Add([]);
            cells[^1].Add(w with { Text = Regex.Replace(w.Text, @"^[|¦]+|[|¦]+$", "") is { Length: > 0 } t ? t : w.Text });
        }
        // "89," "90": engines split a number at its comma
        foreach (var c in cells)
            for (int i = 0; i + 1 < c.Count; i++)
            {
                var (a, b) = (c[i], c[i + 1]);
                bool right = Regex.IsMatch(a.Text, @"\d[.,]$") && Regex.IsMatch(b.Text, @"^[\doоeеaа]{2,3}%?$"), left = Regex.IsMatch(a.Text, @"^\W?\d+$") && Regex.IsMatch(b.Text, @"^[.,]\d{2,3}$");
                if (Regex.IsMatch(a.Text, "^[0oоeеaа][.,]$") && Regex.IsMatch(b.Text, @"^\d{3}$")) (a, left) = (a with { Text = "0" + a.Text[1..] }, true); // 0,350 kg
                if ((left || right) && b.X1 - a.X2 < usual * .9) { c[i] = new(a.Text + b.Text, a.X1, Math.Min(a.Y1, b.Y1), b.X2, Math.Max(a.Y2, b.Y2)) { Sure = Math.Min(a.Sure, b.Sure) }; c.RemoveAt(i + 1); i--; }
            }
        return [.. cells.Where(c => c.Count > 0)];
    }
}
