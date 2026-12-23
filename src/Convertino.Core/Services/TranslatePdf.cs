using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Pig = UglyToad.PdfPig;

namespace Convertino.Services;

/// <summary>
/// A PDF translated in place: letters → lines → paragraphs, the operators that showed a paragraph are taken out of the page, and
/// its translation is written into the same place, smaller if it has to be, in an embedded font of the same kind. Pictures, lines
/// and everything else on the page aren't touched. Where the text can't be taken out (a scan with a text layer), it is covered.
/// </summary>
sealed class PdfText : Translatable
{
    /// <summary>How letters look. Link: the number of the link annotation they are under, or −1. Rule: 1 underlined, 2 struck out.</summary>
    readonly record struct Ink(PdfInk.Face Face, int Color, int Link, double Scale, double Rise, int Rule = 0);
    /// <summary>A letter in the frame of its direction: u along the line, v up.</summary>
    sealed record Glyph(string S, double U, double End, double V, double Size, int Seq, Ink Ink, bool Hidden, bool Bad) { public bool Space; public List<int>? Also; }

    sealed class Line
    {
        public List<Glyph> All = [];
        public double U0 => All[0].U;
        public double U1 { get; set; }
        public double V, Size;
        public bool Item;
        public double Lead => All.TakeWhile(g => !g.Space).Last().End - U0;
        public string Text => string.Concat(All.Select(g => (g.Space ? " " : "") + g.S)).Trim();
        public bool Bold => All.Count(g => g.Ink.Face.Bold) * 2 > All.Count;
        public int Color => All.GroupBy(g => g.Ink.Color).MaxBy(g => g.Count())!.Key;
    }

    enum Align { Left, Center, Right }

    sealed class Para
    {
        public List<Line> Lines = [];
        public int Angle;
        public Align Align;
        public IReadOnlyList<Piece>? New;
        public Rect Limit;
        /// <summary>The lines under its words, which go when the words do.</summary>
        public List<Rect> Rules = [];
        public double Size => Lines[0].Size;
        public double Left => Lines.Min(l => l.U0);
        public double Right => Lines.Max(l => l.U1);
        public double Step => Lines.Count > 1 ? (Lines[0].V - Lines[^1].V) / (Lines.Count - 1) : Size * 1.2;
        public Rect Box => new(Left, Lines[^1].V - Size * .25, Right, Lines[0].V + Size * .75);
        public IEnumerable<Glyph> Glyphs => Lines.SelectMany(l => l.All);
        public IEnumerable<int> Seqs => Glyphs.SelectMany(g => g.Also == null ? [g.Seq] : g.Also.Append(g.Seq));
        public bool Hidden => Glyphs.All(g => g.Hidden);
    }

    readonly record struct Rect(double L, double B, double R, double T)
    {
        public double W => R - L;
        public double H => T - B;
        public bool Contains(Rect o, double slack) => o.L >= L - slack && o.R <= R + slack && o.B >= B - slack && o.T <= T + slack;
    }

    sealed class PageOf
    {
        public double W, H;
        public List<Para> Paras = [];
        public List<Rect> Links = [];
        /// <summary>A link over two lines is two annotations: the number of the first, for each.</summary>
        public List<int> SameLink = [];
        public Dictionary<int, int> Letters = [];
        public Dictionary<int, double> Advance = [];
    }

    readonly string _path;
    readonly List<PageOf> _pages = [];

    public PdfText(string path, CancellationToken ct)
    {
        _path = path;
        PdfSafe.Check(path);
        int scans = 0, garbled = 0;
        try
        {
            using var doc = Pig.PdfDocument.Open(path);
            foreach (var page in doc.GetPages())
            {
                ct.ThrowIfCancellationRequested();
                var p = Read(page, ref garbled);
                _pages.Add(p);
                if (page.Letters.Count == 0 && page.GetImages().Any()) scans++;
            }
        }
        catch (Pig.Exceptions.PdfDocumentEncryptedException) { throw new IOException(L.En("This PDF is password-protected: use Unlock first")); }
        catch (Exception ex) when (ex is not (OperationCanceledException or IOException)) { Log.Error("translate: pdf", ex); throw new InvalidDataException(L.En("This PDF is damaged")); }
        if (!Segments.Any(s => TextTranslator.Worth(s.Text)))
            throw new InvalidDataException(garbled > 0 ? L.En("The letters of this PDF have no meaning a program can read; use Searchable PDF on it first") : L.En("There is no text in this PDF, only pictures of it; use Searchable PDF on it first"));
        if (scans > 0) Notes.Add(L.N(scans, "{0} scanned page left as it was", "{0} scanned pages left as they were"));
        if (garbled > 0) Notes.Add(L.T("some text couldn't be read"));
    }

    public override void Check(string to)
    {
        if (Languages.Shaped(to)) throw new NotSupportedException(L.En("{0} can't be written into the pages of a PDF; choose DOCX for the result", Languages.Name(to)));
    }

    // ---------- letters → paragraphs ----------

    static readonly Regex Bullet = new(@"^\s*([•●○▪■□◦‣·∙➢➤✓✔–—*-]|\(?\d{1,3}[.)]|\(?[a-zA-Zа-яА-Я][.)])(?=\s)", RegexOptions.CultureInvariant);

    PageOf Read(Pig.Content.Page page, ref int garbled)
    {
        double unit = page.Dictionary.TryGet(Pig.Tokens.NameToken.Create("UserUnit"), out Pig.Tokens.NumericToken? n) && n.Double > 0 ? 1 / n.Double : 1;
        var r = new PageOf { W = page.Width * unit, H = page.Height * unit };
        static Rect Of(Pig.Core.PdfRectangle b, double k)
        {
            double[] x = [b.BottomLeft.X, b.BottomRight.X, b.TopLeft.X, b.TopRight.X], y = [b.BottomLeft.Y, b.BottomRight.Y, b.TopLeft.Y, b.TopRight.Y];
            return new(x.Min() * k, y.Min() * k, x.Max() * k, y.Max() * k);
        }
        string last = "";
        try { foreach (var a in page.GetAnnotations()) if (a.Type == Pig.Annotations.AnnotationType.Link)
            {
                var goes = a.Action switch { Pig.Actions.UriAction u => u.Uri, Pig.Actions.AbstractGoToAction g => $"{g.Destination?.PageNumber} {g.Destination?.Coordinates}", _ => "" };
                r.SameLink.Add(goes.Length > 0 && goes == last ? r.SameLink[^1] : r.Links.Count);
                r.Links.Add(Of(a.Rectangle, unit));
                last = goes;
            } }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Info("translate: links: " + ex.Message); }

        var by = new Dictionary<int, List<Glyph>>();
        var seen = new Dictionary<(int, int, int, string), Glyph>();
        foreach (var l in page.Letters.Take(300_000))
        {
            r.Letters[l.TextSequence] = r.Letters.GetValueOrDefault(l.TextSequence) + 1;
            var (a, b) = (l.StartBaseLine, l.EndBaseLine);
            if (!double.IsFinite(a.X + a.Y + b.X + b.Y)) continue;
            double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            int angle = len < .01 ? 0 : (int)Math.Round(Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI);
            if (angle == -180) angle = 180;
            double t = angle * Math.PI / 180, cos = Math.Cos(t), sin = Math.Sin(t);
            double u = (a.X * cos + a.Y * sin) * unit, v = (a.Y * cos - a.X * sin) * unit, size = Math.Abs(l.PointSize) * unit;
            if (size < .5) size = l.GlyphRectangle.Height * unit * 1.3;
            if (size < 1 || size > 2000) continue;
            if (l.FontSize != 0) r.Advance[l.TextSequence] = Math.Max(r.Advance.GetValueOrDefault(l.TextSequence), 0) + len / size * unit * 1000;
            var s = l.Value ?? "";
            if (s.Length == 1 && s[0] is >= '\uFB00' and <= '\uFB06') s = s.Normalize(NormalizationForm.FormKC);
            bool bad = s.Length == 0 || s.Any(c => c < ' ' || c is '\uFFFD' or >= '\uE000' and <= '\uF8FF');
            if (bad) s = s.Length > 0 && s[0] >= '\uE000' ? "•" : "\uFFFD";
            // the same letter twice in one place is how some programs make bold
            var spot = ((int)Math.Round(u), (int)Math.Round(v), angle, s);
            if (s.Trim().Length > 0 && seen.TryGetValue(spot, out var twin)) { (twin.Also ??= []).Add(l.TextSequence); continue; }
            var (cx, cy) = ((a.X + b.X) / 2 * unit, (a.Y + b.Y) / 2 * unit + size * .3);
            int link = r.Links.FindIndex(k => cx >= k.L - 1 && cx <= k.R + 1 && cy >= k.B - 1 && cy <= k.T + 1);
            if (link >= 0) link = r.SameLink[link];
            var g = new Glyph(s, u, u + len * unit, v, size, l.TextSequence, new(FaceOf(l), ColorOf(l), link, 1, 0), l.RenderingMode is Pig.Core.TextRenderingMode.Neither, bad);
            seen[spot] = g;
            if (!by.TryGetValue(angle, out var list)) by[angle] = list = [];
            list.Add(g);
        }

        foreach (var (angle, glyphs) in by)
        {
            // what stands in the way of text: lines, boxes, pictures (only of text that runs straight)
            var things = new List<Rect>();
            if (angle == 0)
            {
                foreach (var p in page.Paths.Take(20_000)) if (!p.IsClipping && p.GetBoundingRectangle() is { } b) things.Add(Of(b, unit));
                foreach (var i in page.GetImages().Take(2000)) things.Add(Of(i.BoundingBox, unit));
            }
            var lines = Lines(glyphs, things);
            var rules = angle == 0 ? Rules(lines, things) : [];
            var paras = Group(lines, things);
            foreach (var p in paras) foreach (var l in p.Lines) if (rules.TryGetValue(l, out var under)) p.Rules.AddRange(under);
            var frame = angle == 0 ? new Rect(0, 0, r.W, r.H) : new Rect(lines.Min(l => l.U0), lines.Min(l => l.V - l.Size), lines.Max(l => l.U1), lines.Max(l => l.V + l.Size));
            Surroundings(paras, things, frame);
            foreach (var p in paras)
            {
                p.Angle = angle;
                if (p.Glyphs.Count(g => g.Bad && g.S != "•") * 4 > p.Glyphs.Count()) { garbled++; r.Paras.Add(p); continue; }
                r.Paras.Add(p);
                Segments.Add(new(Pieces(p), now => { if (Said(now) != Text(p)) p.New = now; }));
            }
        }
        return r;
    }

    static PdfInk.Face FaceOf(Pig.Content.Letter l)
    {
        var name = l.FontName ?? "";
        int family = Regex.IsMatch(name, "courier|mono|consol|cascadia|[a-z] ?code|lucida ?con|menlo|typewriter|cmtt", RegexOptions.IgnoreCase) ? 2
            : Regex.IsMatch(name, @"times|(?<!sans[-_ ]?)serif|georgia|garamond|roman|cambria|minion|palatino|bookman|book ?antiqua|century|charter|baskerville|didot|caslon|cmr\d|cmbx|cmti|sfrm|nimbusrom|tinos", RegexOptions.IgnoreCase) ? 1 : 0;
        return new(family, l.FontDetails.IsBold || l.FontDetails.Weight is >= 600 and <= 1000 || l.RenderingMode == Pig.Core.TextRenderingMode.FillThenStroke || Regex.IsMatch(name, "bold|black|heavy|demi|cmbx", RegexOptions.IgnoreCase), l.FontDetails.IsItalic || Regex.IsMatch(name, "italic|oblique|cmti", RegexOptions.IgnoreCase));
    }

    static int ColorOf(Pig.Content.Letter l)
    {
        try { if (l.Color?.ToRGBValues() is var (r, g, b)) return (Byte(r) << 16) | (Byte(g) << 8) | Byte(b); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or NullReferenceException) { } // a pattern
        return 0;
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
    }

    static List<Line> Lines(List<Glyph> glyphs, List<Rect> things)
    {
        var r = new List<Line>();
        Line? now = null;
        bool space = false;
        foreach (var g in glyphs)
        {
            if (g.S.Trim().Length == 0) { space = true; continue; }
            if (now != null)
            {
                var last = now.All[^1];
                double gap = g.U - now.U1, dv = g.V - now.V, big = Math.Max(g.Size, now.Size);
                bool level = Math.Abs(dv) < .12 * big && g.Size / now.Size is > .7 and < 1.43;
                // a footnote mark, an exponent
                bool raised = !level && g.Size < .85 * now.Size && dv > -.3 * big && dv < .6 * big && gap < .35 * big;
                bool back = !level && !raised && last.V != now.V && Math.Abs(dv) < .12 * big;
                if ((level || raised || back) && gap > -.5 * big && gap < 1.3 * big && !Between(things, now.U1, g.U, g.V, g.Size))
                {
                    now.All.Add(g with { Space = space || gap > .17 * Math.Min(g.Size, last.Size), Ink = raised ? g.Ink with { Scale = Math.Round(g.Size / now.Size, 1), Rise = Math.Round(dv / now.Size, 1) } : g.Ink });
                    now.U1 = Math.Max(now.U1, g.End);
                    space = false;
                    continue;
                }
            }
            r.Add(now = new() { All = [g], V = g.V, Size = g.Size, U1 = g.End });
            space = false;
        }
        // parts of a line that were drawn at different times
        r = [.. r.OrderByDescending(l => l.V).ThenBy(l => l.U0)];
        for (int i = 0; i < r.Count; i++)
            for (int k = i + 1; k < r.Count && r[i].V - r[k].V < .12 * r[i].Size; k++)
            {
                var (a, b) = r[i].U0 <= r[k].U0 ? (r[i], r[k]) : (r[k], r[i]);
                double gap = b.U0 - a.U1;
                if (a.Size / b.Size is < .7 or > 1.43 || gap < -.2 * a.Size || gap > .9 * a.Size || Between(things, a.U1, b.U0, a.V, a.Size)) continue;
                b.All[0] = b.All[0] with { Space = gap > .17 * a.Size };
                a.All.AddRange(b.All);
                a.U1 = Math.Max(a.U1, b.U1);
                r[i] = a;
                r.RemoveAt(k);
                k = i;
            }
        // the mark of a list stays where it is, only its text is a paragraph
        foreach (var l in r.ToList())
        {
            if (Bullet.Match(string.Concat(l.All.Select(g => (g.Space ? " " : "") + g.S))) is not { Success: true } m) continue;
            int cut = l.All.FindIndex(1, g => g.Space);
            if (cut < 0) continue;
            var rest = new Line { All = l.All[cut..], V = l.V, Size = l.Size, U1 = l.U1, Item = true };
            l.All.RemoveRange(cut, l.All.Count - cut);
            l.U1 = l.All.Max(g => g.End);
            l.Item = true;
            r.Insert(r.IndexOf(l) + 1, rest);
        }
        return r;
    }

    /// <summary>Lines drawn under or through words belong to the words: they aren't in the way of anything.</summary>
    static Dictionary<Line, List<Rect>> Rules(List<Line> lines, List<Rect> things)
    {
        var r = new Dictionary<Line, List<Rect>>();
        foreach (var t in things.Where(t => t.H < 3 && t.W > 2).ToList())
            foreach (var l in lines)
            {
                double at = (t.T + t.B) / 2 - l.V;
                if (t.H > .14 * l.Size || at < -.3 * l.Size || at > .45 * l.Size || t.L < l.U0 - 1.5 || t.R > l.U1 + .3 * l.Size) continue;
                int rule = at > .15 * l.Size ? 2 : 1;
                bool any = false;
                for (int i = 0; i < l.All.Count; i++)
                    if ((l.All[i].U + l.All[i].End) / 2 is var mid && mid > t.L - .5 && mid < t.R + .5) { l.All[i] = l.All[i] with { Ink = l.All[i].Ink with { Rule = rule } }; any = true; }
                if (!any) continue;
                // the gaps a browser leaves for the tails of p and y
                for (int i = 1; i + 1 < l.All.Count; i++) if (l.All[i - 1].Ink.Rule == 1 && l.All[i + 1].Ink.Rule == 1) l.All[i] = l.All[i] with { Ink = l.All[i].Ink with { Rule = 1 } };
                if (!r.TryGetValue(l, out var list)) r[l] = list = [];
                list.Add(t);
                things.Remove(t);
                break;
            }
        return r;
    }

    /// <summary>Is there an upright line between two places on one line of text?</summary>
    static bool Between(List<Rect> things, double a, double b, double v, double size) => b > a && things.Any(t => t.W < 2 && t.L >= a - .5 && t.R <= b + .5 && t.B < v + size * .3 && t.T > v + size * .3);

    static List<Para> Group(List<Line> lines, List<Rect> things)
    {
        // a bullet that is drawn and not written
        var dots = things.Where(t => t.W is > 1 and < 9 && t.H is > 1 and < 9).ToList();
        if (dots.Count < 5000) foreach (var l in lines) if (dots.Any(t => t.R < l.U0 && t.R > l.U0 - 2.5 * l.Size && t.B > l.V - .1 * l.Size && t.T < l.V + .8 * l.Size && t.W < .7 * l.Size)) l.Item = true;
        var r = new List<Para>();
        foreach (var l in lines)
        {
            Para? to = null;
            for (int i = r.Count - 1; i >= Math.Max(0, r.Count - 80) && to == null && !l.Item; i--) if (Follows(r[i], l, things)) to = r[i];
            if (to == null) r.Add(to = new());
            to.Lines.Add(l);
        }
        foreach (var p in r)
        {
            if (p.Lines.Count < 2) continue;
            double left = Spread(p.Lines.Skip(p.Lines.Count > 2 ? 1 : 0).Select(l => l.U0)), right = Spread(p.Lines.Select(l => l.U1)), mid = Spread(p.Lines.Select(l => l.U0 + l.U1));
            p.Align = left < p.Size * .5 ? Align.Left : mid < p.Size ? Align.Center : right < p.Size * .5 ? Align.Right : Align.Left;
        }
        return r;
        static double Spread(IEnumerable<double> x) { var l = x.ToList(); return l.Max() - l.Min(); }
    }

    static bool Follows(Para p, Line l, List<Rect> things)
    {
        var last = p.Lines[^1];
        double s = last.Size, step = last.V - l.V;
        if (Bullet.IsMatch(last.Text + " ") && last.Text.Length < 5 || l.Size / s is < .9 or > 1.11 || step < .8 * s || step > 1.75 * s) return false;
        if (p.Lines.Count > 1 && Math.Abs(step - p.Step) > .14 * p.Step) return false;
        if (last.Bold != l.Bold || last.Color != l.Color || l.U1 < last.U0 || l.U0 > last.U1) return false;
        // "Fast. Most of them …": every item begins in bold
        if (l.All[0].Ink.Face.Bold && p.Lines[0].All[0].Ink.Face.Bold && !last.All[^1].Ink.Face.Bold && last.Text[^1] is '.' or '!' or '?' or ':' or ';') return false;
        if (things.Any(t => t.H < 2 && t.B > l.V + s * .1 && t.B < last.V + s * .1 && t.L < last.U1 && t.R > last.U0 && t.W > (last.U1 - last.U0) * .9 && t.B < last.V - s * .3)) return false;
        bool two = p.Lines.Count == 1, left = two && !last.Item ? l.U0 - last.U0 is var d && d > -4 * s && d < 1.5 * s : Math.Abs(l.U0 - last.U0) < .6 * s;
        bool center = Math.Abs(l.U0 + l.U1 - last.U0 - last.U1) < s, rights = Math.Abs(l.U1 - last.U1) < .6 * s;
        if (center && !left) return true;
        if (!left) return rights && l.U0 < last.U1;
        // the next word would have fitted: the line ended because the paragraph did
        double edge = Math.Max(p.Right, l.U1);
        return last.U1 + .25 * s + l.Lead > edge - .3 * s;
    }

    /// <summary>How far each paragraph may grow, to the right and down, before it meets something.</summary>
    static void Surroundings(List<Para> paras, List<Rect> things, Rect page)
    {
        var boxes = paras.Select(p => p.Box).ToList();
        if (boxes.Count == 0) return;
        double left = boxes.Min(b => b.L), far = Math.Max(boxes.Max(b => b.R), page.R - Math.Min(left - page.L, page.W * .15)), low = Math.Max(page.B, Math.Min(boxes.Min(b => b.B), page.B + page.H * .06));
        for (int i = 0; i < paras.Count; i++)
        {
            var p = paras[i];
            var b = boxes[i];
            double s = p.Size, right = far, down = low, start = page.L;
            void Stop(Rect o)
            {
                if (o.L >= b.R - 1 && o.B < b.T && o.T > b.B) right = Math.Min(right, o.L - Math.Min(.5 * s, 6));
                if (o.R <= b.L + 1 && o.B < b.T && o.T > b.B) start = Math.Max(start, o.R + Math.Min(.5 * s, 6));
                if (o.T <= b.B + .15 * s && o.L < b.R && o.R > b.L) down = Math.Max(down, o.T);
            }
            var home = page;
            foreach (var t in things)
                if (t.Contains(b, .1 * s)) { if (t.W * t.H < home.W * home.H) home = t; } else Stop(t with { T = t.T + .2 * s });
            for (int k = 0; k < boxes.Count; k++) if (k != i) Stop(boxes[k]);
            if (home != page) { right = Math.Min(right, home.R - Math.Min(.4 * s, 5)); down = Math.Max(down, home.B + .15 * s); start = Math.Max(start, home.L + 2); }
            // below may also be free only as far as it isn't beside something once it is wider
            p.Limit = new(Math.Min(b.L, start), Math.Min(b.B, down), Math.Max(b.R, right), b.T);
            if (p.Lines.Count == 1)
            {
                var (h0, h1) = home != page ? (home.L, home.R) : (page.L, page.R);
                double a = b.L - h0, z = h1 - b.R;
                p.Align = !p.Lines[0].Item && (home != page || start <= h0) && a > 1.5 * s && Math.Abs(a - z) < Math.Max(3, .02 * (h1 - h0)) ? Align.Center : home == page && b.R > boxes.Max(x => x.R) - 1 && b.L > page.L + page.W * .55 ? Align.Right : Align.Left;
            }
        }
    }

    static string Text(Para p) => Said(Pieces(p));
    static string Said(IEnumerable<Piece> pieces) => string.Concat(pieces.Select(x => x.Atom as string ?? x.Text)).Trim();

    static List<Piece> Pieces(Para p)
    {
        var r = new List<Piece>();
        Ink? ink = null;
        var sb = new StringBuilder();
        // typewriter letters in other text are code: file names, commands, keys
        bool code = p.Glyphs.Count(g => g.Ink.Face.Family == 2) * 2 < p.Glyphs.Count();
        void Close()
        {
            if (ink is { } k && sb.Length > 0)
                if (code && k.Face.Family == 2) { var s = sb.ToString(); r.Add(new("", Dress(k), s.Trim(), s.Trim())); if (s.EndsWith(' ')) r.Add(new(" ", Dress(k with { Face = default }))); }
                else r.Add(new(sb.ToString(), Dress(k)));
            sb.Clear();
        }
        for (int i = 0; i < p.Lines.Count; i++)
        {
            bool first = i > 0;
            if (first && sb.Length > 1 && p.Lines[i].All[0].S is { Length: > 0 } next && char.IsLower(next[0]) && (sb[^1] == '\u00AD' || sb[^1] == '-' && char.IsLetter(sb[^2]))) { sb.Length--; first = false; }
            foreach (var g in p.Lines[i].All)
            {
                bool space = first ? !(Wide(g.S) && sb.Length > 0 && Wide(sb[^1].ToString())) : g.Space;
                first = false;
                if (space) sb.Append(' ');
                if (g.Ink != ink) { Close(); ink = g.Ink; }
                sb.Append(g.S.Replace('\uFFFD', ' '));
            }
        }
        Close();
        return r;
        static bool Wide(string s) => s.Length > 0 && s[0] is >= '\u2E80' and < '\uAC00' or >= '\uFF00';
        static Look Dress(Ink k) => new(k.ToString(), [], k, k.Link >= 0);
    }

    // ---------- writing ----------

    public override void Save(string dst, string to, CancellationToken ct)
    {
        using var doc = PdfInk.Open(_path);
        if (doc.PageCount != _pages.Count) throw new InvalidDataException(L.En("This PDF is damaged"));
        int small = 0, covered = 0;
        for (int n = 0; n < _pages.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            var page = _pages[n];
            var sheet = doc.Pages[n];
            // one operator can show parts of several paragraphs: then all of them are written anew
            var kill = new HashSet<int>();
            for (bool more = true; more;)
            {
                more = false;
                foreach (var p in page.Paras.Where(p => p.New != null)) kill.UnionWith(p.Seqs);
                foreach (var p in page.Paras.Where(p => p.New == null && p.Seqs.Any(kill.Contains))) { p.New = Pieces(p); more = true; }
            }
            var all = page.Paras.Where(p => p.New != null).ToList();
            if (all.Count == 0) continue;
            bool out_ = false;
            try { out_ = new Eraser(doc, kill, page.Letters, page.Advance, [.. all.SelectMany(p => p.Rules)]).Clean(sheet); }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { Log.Error("translate: page content", ex); }
            var hide = out_ ? all.Where(p => p.Hidden).ToList() : all;
            Picture? pic = null;
            if (hide.Count > 0)
            {
                covered++;
                try { pic = new(Platform.Current.RenderPdfPage(_path, n + 1, 100, ct).GetAwaiter().GetResult()); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("translate: page picture", ex); }
            }
            var places = new List<(int Link, Rect Box)>();
            var form = PdfInk.Form(doc, page.W, page.H, g =>
            {
                foreach (var p in hide) Cover(g, page, p, pic);
                foreach (var p in all) if (!Draw(g, page, p, to, hide.Contains(p) ? pic : null, places)) small++;
            });
            pic?.Dispose();
            PdfInk.Append(sheet, $"{PdfInk.Use(sheet, "/XObject", form)} Do");
            Links(sheet, page, places);
        }
        doc.Internals.Catalog.Elements.SetString("/Lang", to);
        doc.Save(dst);
        if (small > 0) Notes.Add(L.N(small, "{0} text had no room and is very small", "{0} texts had no room and are very small"));
        if (covered > 0) Log.Info($"translate: {covered} pages covered instead of cleaned");
    }

    /// <summary>The page as it looks, to find the colour behind and of a text.</summary>
    sealed class Picture : IDisposable
    {
        readonly byte[] _px;
        readonly int _w, _h;
        public Picture(byte[] png) { using var img = new MagickImage(png); (_px, _w, _h) = Images.ToBgra(img); }
        public void Dispose() { }

        public (int Back, int Ink) Colors(Rect b, PageOf page)
        {
            int x0 = At(b.L - 1, page.W, _w), x1 = At(b.R + 1, page.W, _w), y0 = At(page.H - b.T - 1, page.H, _h), y1 = At(page.H - b.B + 1, page.H, _h);
            var edge = new List<int>();
            for (int x = x0; x <= x1; x++) { edge.Add(Px(x, y0)); edge.Add(Px(x, y1)); }
            for (int y = y0; y <= y1; y++) { edge.Add(Px(x0, y)); edge.Add(Px(x1, y)); }
            int Mid(int shift) { var v = edge.Select(c => c >> shift & 255).Order().ToList(); return v[v.Count / 2]; }
            int back = Mid(16) << 16 | Mid(8) << 8 | Mid(0);
            var inside = new List<int>();
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) inside.Add(Px(x, y));
            inside = [.. inside.OrderBy(c => Far(c, back))];
            int ink = inside[(int)((inside.Count - 1) * .97)];
            return (back, Far(ink, back) < 90 ? (back >> 8 & 255) > 128 ? 0 : 0xFFFFFF : ink);
        }
        static int At(double v, double size, int px) => Math.Clamp((int)(v / size * px), 0, px - 1);
        static int Far(int a, int b) => Math.Abs((a >> 16) - (b >> 16)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a & 255) - (b & 255));
        int Px(int x, int y) { int i = (y * _w + x) * 4; return _px[i + 2] << 16 | _px[i + 1] << 8 | _px[i]; }
    }

    static XBrush Brush(int c) => new XSolidBrush(XColor.FromArgb(c >> 16 & 255, c >> 8 & 255, c & 255));

    static void Turned(XGraphics g, PageOf page, int angle, double u, double v, Action draw)
    {
        double t = angle * Math.PI / 180;
        var state = g.Save();
        g.TranslateTransform(u * Math.Cos(t) - v * Math.Sin(t), page.H - (u * Math.Sin(t) + v * Math.Cos(t)));
        if (angle != 0) g.RotateTransform(-angle);
        draw();
        g.Restore(state);
    }

    static void Cover(XGraphics g, PageOf page, Para p, Picture? pic)
    {
        foreach (var l in p.Lines)
        {
            var b = new Rect(l.U0, l.V - l.Size * .25, l.U1, l.V + l.Size * .85);
            int back = pic != null && p.Angle == 0 ? pic.Colors(b, page).Back : 0xFFFFFF;
            Turned(g, page, p.Angle, b.L, b.B, () => g.DrawRectangle(Brush(back), -1, -b.H, b.W + 2, b.H));
        }
    }

    // ---------- laying out ----------

    sealed record Run(string Text, Ink Ink, string Family, double Width);
    /// <summary>What can't be broken: a word, in one look or several.</summary>
    sealed class Word { public List<Run> Runs = []; public double Width; public bool Space; public double Blank; }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, PdfInk.Face), string> Families = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, XFont> Ruler = new();

    static List<Word> Words(XGraphics g, IReadOnlyList<Piece> pieces)
    {
        double Measure(string s, string family) => g.MeasureString(s, Ruler.GetOrAdd(family, f => PdfInk.Styles(f, 100))).Width / 100;
        var r = new List<Word>();
        bool space = false;
        Word? word = null;
        foreach (var p in pieces)
        {
            var ink = p.Look.Data is Ink k ? k : default;
            foreach (Match m in Regex.Matches(p.Atom as string ?? p.Text, @"\s+|[\u2E80-\uABFF\uF900-\uFAFF\uFF00-\uFFEF][、。，．）」』！？：；ー]*|[^\s\u2E80-\uABFF\uF900-\uFAFF\uFF00-\uFFEF]+"))
            {
                if (char.IsWhiteSpace(m.Value[0])) { space = true; word = null; continue; }
                var family = Families.GetOrAdd((m.Value, ink.Face), x => PdfInk.Family(x.Item1, x.Item2));
                bool wide = m.Value[0] is >= '\u2E80' and <= '\uABFF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF';
                if (word == null || wide) r.Add(word = new() { Space = space && r.Count > 0, Blank = Measure(" ", family) });
                space = false;
                var run = new Run(m.Value, ink, family, Measure(m.Value, family) * ink.Scale);
                word.Runs.Add(run);
                word.Width += run.Width;
                if (wide) word = null;
            }
        }
        return r;
    }

    static List<List<Word>> Break(List<Word> words, double width, double size)
    {
        var r = new List<List<Word>> { new() };
        double at = 0;
        foreach (var w in words)
        {
            double need = (w.Width + (w.Space && r[^1].Count > 0 ? w.Blank : 0)) * size;
            if (r[^1].Count > 0 && at + need > width + .01) { r.Add([]); at = 0; need = w.Width * size; }
            r[^1].Add(w);
            at += need;
        }
        return r;
    }

    /// <summary>Write a paragraph where it was; false when it had to be made very small.</summary>
    static bool Draw(XGraphics g, PageOf page, Para p, string to, Picture? pic, List<(int, Rect)> places)
    {
        var words = Words(g, p.New!);
        if (words.Count == 0) return true;
        double size = p.Size, step = p.Step, width = Math.Max(p.Right - p.Left, size), top = p.Lines[0].V;
        double wide = p.Align switch { Align.Left => p.Limit.R - p.Left, Align.Right => p.Right - p.Limit.L, _ => 2 * Math.Min((p.Left + p.Right) / 2 - p.Limit.L, p.Limit.R - (p.Left + p.Right) / 2) };
        wide = Math.Max(width, wide);
        double most = words.Max(w => w.Width);
        List<List<Word>> lines = [];
        double k = 1;
        bool fits = false;
        // one line may use the free space beside it; more lines keep to their column and use the space below
        if (p.Lines.Count == 1) for (k = 1; k >= .8 && !fits; k -= fits ? 0 : .02) fits = (lines = Break(words, wide, size * k)).Count == 1;
        if (!fits)
        {
            double column = p.Lines.Count == 1 ? Math.Max(width, Math.Min(wide, Math.Max(width * 1.5, 160))) : width;
            for (k = 1; ; k -= .025)
            {
                double s = size * k;
                lines = Break(words, column, s);
                double bottom = top - (lines.Count - 1) * step * k - .25 * s;
                fits = (lines.Count <= p.Lines.Count && k > .99 || bottom >= Math.Min(p.Limit.B, p.Box.B) - .05 * s) && most * s <= column + .5;
                if (fits || k <= .6) break;
                if (lines.Count > 1 && column < wide && k < .85) column = Math.Min(wide, column * 1.05);
            }
            width = Math.Max(width, column);
        }
        else width = Math.Max(width, lines[0].Sum(w => w.Width + (w.Space ? w.Blank : 0)) * size * k);
        size *= k;
        step *= k;

        bool even = p.Align == Align.Left && p.Lines.Count > 2 && lines.Count > 1 && p.Lines.SkipLast(1).Max(l => l.U1) - p.Lines.SkipLast(1).Min(l => l.U1) < 1.5;
        double indent = p.Align == Align.Left && p.Lines.Count > 2 && !even ? 0 : p.Align == Align.Left && p.Lines.Count > 2 ? Math.Max(0, p.Lines[0].U0 - p.Lines[1].U0) : 0;
        double left = p.Lines.Count > 1 && p.Align == Align.Left ? p.Lines.Skip(1).Min(l => l.U0) : p.Left;
        if (indent > 0) lines = Indented(words, width, size, indent);
        int? ink = pic != null && p.Angle == 0 ? pic.Colors(p.Box, page).Ink : null;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            double full = line.Select((w, n) => (w.Width + (n > 0 && w.Space ? w.Blank : 0)) * size).Sum(), v = top - i * step;
            double u = p.Align switch { Align.Center => (p.Left + p.Right - full) / 2, Align.Right => p.Right - full, _ => i == 0 ? indent > 0 ? left + indent : p.Lines.Count == 1 ? p.Left : left : left };
            int gaps = line.Skip(1).Count(w => w.Space);
            double room = width - full - (i == 0 ? indent : 0), extra = even && i < lines.Count - 1 && gaps > 0 && room > 0 && room < width * .25 ? room / gaps : 0;
            // neighbours in one look are written together, so the line can be read and copied as text
            var parts = new List<(StringBuilder S, Run R, double U, double End)>();
            for (int n = 0; n < line.Count; n++)
            {
                var w = line[n];
                bool gap = n > 0 && w.Space;
                if (gap) { u += w.Blank * size + extra; if (parts.Count > 0) parts[^1].S.Append(' '); }
                foreach (var run in w.Runs)
                {
                    double end = u + run.Width * size;
                    if (parts.Count > 0 && extra == 0 && parts[^1].R.Family == run.Family && parts[^1].R.Ink == run.Ink) { parts[^1].S.Append(run.Text); parts[^1] = parts[^1] with { End = end }; }
                    else parts.Add((new(run.Text), run, u, end));
                    u = end;
                }
            }
            foreach (var (s, run, from, end) in parts)
            {
                double z = size * run.Ink.Scale, y = v + run.Ink.Rise * size;
                Turned(g, page, p.Angle, from, y, () => g.DrawString(s.ToString(), PdfInk.Styles(run.Family, z), Brush(ink ?? run.Ink.Color), 0, 0));
                if (run.Ink.Rule > 0) Turned(g, page, p.Angle, from, y + (run.Ink.Rule == 1 ? -.13 : .25) * z, () => g.DrawRectangle(Brush(ink ?? run.Ink.Color), 0, 0, end - from + (extra > 0 && s[^1] == ' ' ? extra : 0), Math.Max(.4, z * .05)));
                if (run.Ink.Link >= 0 && p.Angle == 0) places.Add((run.Ink.Link, new(from, y - z * .25, end, y + z * .85)));
            }
        }
        return fits;

        static List<List<Word>> Indented(List<Word> words, double width, double size, double indent)
        {
            var first = Break(words, width - indent, size)[0];
            var rest = words.Skip(first.Count).ToList();
            return rest.Count == 0 ? [first] : [first, .. Break(rest, width, size)];
        }
    }

    /// <summary>Links go where their words went; one that broke over two lines gets a second place.</summary>
    static void Links(PdfPage sheet, PageOf page, List<(int Link, Rect Box)> places)
    {
        if (places.Count == 0 || sheet.Elements.GetArray("/Annots") is not { } all) return;
        var frame = PdfInk.FrameOf(sheet);
        var (a, b, c, d, e, f) = frame.Matrix;
        var free = Enumerable.Range(0, all.Elements.Count).Select(all.Elements.GetDictionary).Where(x => x != null && x.Elements.GetName("/Subtype") == "/Link").ToList();
        foreach (var group in places.GroupBy(p => p.Link))
        {
            PdfDictionary? Of(Rect was) => free.FirstOrDefault(x =>
            {
                if (x!.Elements.GetArray("/Rect") is not { Elements.Count: 4 } q) return false;
                var v = frame.ToView(q.Elements.GetReal(0), q.Elements.GetReal(1), q.Elements.GetReal(2), q.Elements.GetReal(3));
                return Math.Abs(v.X * page.W - was.L) < 1.5 && Math.Abs(page.H - (v.Y + v.Height) * page.H - was.B) < 1.5 && Math.Abs(v.Width * page.W - was.W) < 1.5;
            });
            var annot = Of(page.Links[group.Key]);
            if (annot == null) continue;
            free.Remove(annot);
            for (int i = 0; i < page.Links.Count; i++)
                if (i != group.Key && page.SameLink[i] == group.Key && Of(page.Links[i]) is { } second)
                {
                    free.Remove(second);
                    for (int k = all.Elements.Count - 1; k >= 0; k--) if (ReferenceEquals(all.Elements.GetDictionary(k), second)) all.Elements.RemoveAt(k);
                }
            var rows = group.GroupBy(x => Math.Round(x.Box.B)).Select(r => new Rect(r.Min(x => x.Box.L), r.Min(x => x.Box.B), r.Max(x => x.Box.R), r.Max(x => x.Box.T))).ToList();
            for (int i = 0; i < rows.Count; i++)
            {
                var to = annot;
                if (i > 0)
                {
                    to = new PdfDictionary(sheet.Owner);
                    foreach (var key in annot.Elements.Keys) if (key is not ("/NM" or "/P" or "/StructParent" or "/Rect")) to.Elements[key] = annot.Elements[key] is PdfObject { Reference: not null } o ? o.Reference : annot.Elements[key]!.Clone();
                    sheet.Owner.Internals.AddObject(to);
                    all.Elements.Add(to.Reference!);
                }
                var q = rows[i];
                double x1 = a * q.L + c * q.B + e, y1 = b * q.L + d * q.B + f, x2 = a * q.R + c * q.T + e, y2 = b * q.R + d * q.T + f;
                to.Elements["/Rect"] = new PdfArray(sheet.Owner, new PdfReal(Math.Min(x1, x2)), new PdfReal(Math.Min(y1, y2)), new PdfReal(Math.Max(x1, x2)), new PdfReal(Math.Max(y1, y2)));
                to.Elements.Remove("/QuadPoints");
            }
        }
    }

    // ---------- taking text out ----------

    /// <summary>
    /// Goes through a page's operators the way the reader did, counting those that show text (also inside forms, which are copied
    /// when something in them goes), and takes out the ones asked for. What comes after on the same line stays in its place.
    /// </summary>
    sealed class Eraser(PdfDocument doc, HashSet<int> kill, Dictionary<int, int> letters, Dictionary<int, double> advance, List<Rect> rules)
    {
        List<Rect> _rules = [];
        int _seq, _like, _unlike;
        readonly HashSet<PdfDictionary> _open = [];

        public bool Clean(PdfPage page)
        {
            using var ms = new MemoryStream();
            foreach (var i in Enumerable.Range(0, page.Contents.Elements.Count))
            {
                ms.Write(page.Contents.Elements.GetDictionary(i)?.Stream?.UnfilteredValue ?? []);
                ms.WriteByte((byte)'\n');
                if (ms.Length > 256 << 20) return false;
            }
            // the rules in the page's own space
            var (a, b, c, d, e, f) = PdfInk.FrameOf(page).Matrix;
            _rules = [.. rules.Select(r => Box((a, b, c, d, e, f), [(r.L, r.B), (r.R, r.T)]))];
            var now = Go(ms.ToArray(), page.Resources, 0, (1, 0, 0, 1, 0, 0));
            // the reader and this didn't see the same operators: nothing is changed, the text is covered instead
            if (_unlike * 10 > _like || letters.Count > 0 && letters.Keys.Max() > _seq) { Log.Info($"translate: {_like} operators agree, {_unlike} don't"); return false; }
            page.Contents.Elements.Clear();
            PdfInk.Fill(page.Contents.AppendContent(), now);
            return true;
        }

        static PdfItem Same(PdfItem i) => i is PdfObject { Reference: { } r } ? r : i is PdfSharp.Pdf.Advanced.PdfReference ? i : i.Clone();

        static int _name;

        static Rect Box((double A, double B, double C, double D, double E, double F) m, IEnumerable<(double X, double Y)> points)
        {
            var p = points.Select(q => (X: m.A * q.X + m.C * q.Y + m.E, Y: m.B * q.X + m.D * q.Y + m.F)).ToList();
            return new(p.Min(q => q.X), p.Min(q => q.Y), p.Max(q => q.X), p.Max(q => q.Y));
        }
        bool IsRule(Rect r) => _rules.Any(k => Math.Abs(k.L - r.L) < .6 && Math.Abs(k.R - r.R) < .6 && Math.Abs(k.B - r.B) < .6 && Math.Abs(k.T - r.T) < .6);

        byte[] Go(byte[] b, PdfDictionary? res, int depth, (double A, double B, double C, double D, double E, double F) ctm)
        {
            var kept = new Stack<(double, double, double, double, double, double)>();
            var path = new List<List<(double X, double Y)>>();
            int start = -1;
            bool plain = true;
            static (double A, double B, double C, double D, double E, double F) Times((double A, double B, double C, double D, double E, double F) m, (double A, double B, double C, double D, double E, double F) n) =>
                (m.A * n.A + m.B * n.C, m.A * n.B + m.B * n.D, m.C * n.A + m.D * n.C, m.C * n.B + m.D * n.D, m.E * n.A + m.F * n.C + n.E, m.E * n.B + m.F * n.D + n.F);
            var o = new MemoryStream(b.Length);
            var args = new List<(int From, int To)>();
            int done = 0, at = 0;
            string Str(int from, int to) => Encoding.Latin1.GetString(b, from, to - from);
            void Put(string s) => o.Write(Encoding.Latin1.GetBytes(s));
            while (true)
            {
                while (at < b.Length && (b[at] <= 32 || b[at] == '%')) { if (b[at] == '%') while (at < b.Length && b[at] is not (10 or 13)) at++; else at++; }
                if (at >= b.Length) break;
                int from = at;
                char c = (char)b[at];
                if (c is '(' or '<' or '[' or '/' or '+' or '-' or '.' or >= '0' and <= '9') { Operand(b, ref at, 0); if (args.Count < 40) args.Add((from, at)); continue; }
                if (c is ')' or '>' or ']' or '{' or '}') { at++; args.Clear(); continue; }
                while (at < b.Length && b[at] > 32 && b[at] is not ((byte)'(' or (byte)'<' or (byte)'[' or (byte)'/' or (byte)'%' or (byte)')' or (byte)'>' or (byte)']')) at++;
                var op = Str(from, at);
                int first = args.Count > 0 ? args[0].From : from;
                double Num(int i) => args.Count >= i && double.TryParse(Str(args[^i].From, args[^i].To), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
                switch (op)
                {
                    case "q": if (kept.Count < 10_000) kept.Push(ctm); break;
                    case "Q": if (kept.Count > 0) ctm = kept.Pop(); break;
                    case "cm": ctm = Times((Num(6), Num(5), Num(4), Num(3), Num(2), Num(1)), ctm); break;
                    case "re": if (start < 0) start = first; path.Add([(Num(4), Num(3)), (Num(4) + Num(2), Num(3) + Num(1))]); break;
                    case "m": if (start < 0) start = first; path.Add([(Num(2), Num(1))]); break;
                    case "l": if (path.Count > 0) path[^1].Add((Num(2), Num(1))); break;
                    case "c" or "v" or "y" or "W" or "W*": plain = false; break;
                    case "n" or "f" or "F" or "f*" or "S" or "s" or "B" or "B*" or "b" or "b*":
                        if (op != "n" && plain && _rules.Count > 0 && path.Count is > 0 and < 500 && path.All(p => IsRule(Box(ctm, p)))) { o.Write(b, done, start - done); Put("n"); done = at; }
                        path.Clear();
                        start = -1;
                        plain = true;
                        break;
                    case "true" or "false" or "null": args.Add((from, at)); continue;
                    case "BI": Inline(b, ref at); break;
                    case "Tj" or "TJ" or "'" or "\"":
                        _seq++;
                        int bytes = args.Count == 0 ? 0 : Shown(b.AsSpan(args[^1].From, args[^1].To - args[^1].From));
                        if (letters.TryGetValue(_seq, out int n)) { if (bytes == n || bytes == 2 * n || bytes > 4 && Math.Abs(bytes - n) <= bytes / 5) _like++; else _unlike++; } else if (bytes > 0) _unlike++;
                        if (!kill.Contains(_seq)) break;
                        o.Write(b, done, first - done);
                        if (op == "\"" && args.Count >= 3) Put($"{Str(args[^3].From, args[^3].To)} Tw {Str(args[^2].From, args[^2].To)} Tc T* ");
                        else if (op == "'") Put("T* ");
                        if (advance.GetValueOrDefault(_seq) is > 0 and < 1e6 and var skip) Put($"[{PdfInk.F(-skip)}] TJ");
                        done = at;
                        break;
                    case "Do" when args.Count > 0 && depth < 12:
                        var name = Str(args[^1].From, args[^1].To);
                        if (res?.Elements.GetDictionary("/XObject") is not { } known || known.Elements.GetDictionary(name) is not { } x || x.Elements.GetName("/Subtype") != "/Form" || !_open.Add(x)) break;
                        int before = _seq;
                        var now = Go(x.Stream?.UnfilteredValue ?? [], x.Elements.GetDictionary("/Resources") ?? res, depth + 1, x.Elements.GetArray("/Matrix") is { Elements.Count: 6 } t
                            ? Times((t.Elements.GetReal(0), t.Elements.GetReal(1), t.Elements.GetReal(2), t.Elements.GetReal(3), t.Elements.GetReal(4), t.Elements.GetReal(5)), ctm) : ctm);
                        _open.Remove(x);
                        if (!Enumerable.Range(before + 1, _seq - before).Any(kill.Contains)) break;
                        var copy = new PdfDictionary(doc);
                        foreach (var k in x.Elements.Keys) if (k is not ("/Length" or "/Filter" or "/DecodeParms")) copy.Elements[k] = Same(x.Elements[k]!);
                        PdfInk.Fill(copy, now);
                        doc.Internals.AddObject(copy);
                        // under a name of its own: other pages may share these resources
                        var alias = "/CvtT" + Interlocked.Increment(ref _name);
                        known.Elements[alias] = copy.Reference!;
                        o.Write(b, done, first - done);
                        Put(alias + " Do");
                        done = at;
                        break;
                    case "BDC" when args.Count > 1 && Str(args[^1].From, args[^1].To) is var d && d.Contains("/ActualText"):
                        // what a reader should copy instead of the letters: the old words
                        o.Write(b, done, args[^1].From - done);
                        Put(d.Replace("/ActualText", "/WasText"));
                        done = args[^1].To;
                        break;
                }
                args.Clear();
            }
            o.Write(b, done, b.Length - done);
            return o.ToArray();
        }

        static void Operand(byte[] b, ref int at, int depth)
        {
            char c = (char)b[at];
            if (c == '(')
            {
                int level = 0;
                for (; at < b.Length; at++) { if (b[at] == '\\') at++; else if (b[at] == '(') level++; else if (b[at] == ')' && --level == 0) { at++; return; } }
                at = b.Length;
            }
            else if (c == '<' && at + 1 < b.Length && b[at + 1] != '<') { while (at < b.Length && b[at] != '>') at++; at = Math.Min(b.Length, at + 1); }
            else if (c is '[' or '<')
            {
                bool dict = c == '<';
                at += dict ? 2 : 1;
                while (at < b.Length)
                {
                    if (dict && b[at] == '>' && at + 1 < b.Length && b[at + 1] == '>') { at += 2; return; }
                    if (!dict && b[at] == ']') { at++; return; }
                    if (depth < 200 && b[at] is (byte)'(' or (byte)'[' or (byte)'<') Operand(b, ref at, depth + 1); else at++;
                }
            }
            else
            {
                at++;
                while (at < b.Length && b[at] > 32 && b[at] is not ((byte)'(' or (byte)'<' or (byte)'[' or (byte)'/' or (byte)'%' or (byte)')' or (byte)'>' or (byte)']')) { if (c != '/' && !(b[at] is >= (byte)'0' and <= (byte)'9' or (byte)'.' or (byte)'-')) break; at++; }
            }
        }

        /// <summary>The bytes of the strings in an operand.</summary>
        static int Shown(ReadOnlySpan<byte> s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++)
                if (s[i] == '(')
                {
                    int level = 1;
                    for (i++; i < s.Length; i++)
                    {
                        if (s[i] == '\\')
                        {
                            if (++i < s.Length && s[i] is >= (byte)'0' and <= (byte)'7') { int k = 1; while (k < 3 && i + 1 < s.Length && s[i + 1] is >= (byte)'0' and <= (byte)'7') { i++; k++; } }
                            else if (i < s.Length && s[i] is 10 or 13) { if (s[i] == 13 && i + 1 < s.Length && s[i + 1] == 10) i++; continue; }
                        }
                        else if (s[i] == '(') level++;
                        else if (s[i] == ')' && --level == 0) break;
                        n++;
                    }
                }
                else if (s[i] == '<') { int k = 0; for (i++; i < s.Length && s[i] != '>'; i++) if (s[i] > 32) k++; n += (k + 1) / 2; }
            return n;
        }

        static void Inline(byte[] b, ref int at)
        {
            int id = b.AsSpan(at).IndexOf("ID"u8);
            if (id < 0) { at = b.Length; return; }
            for (at += id + 3; at + 1 < b.Length; at++)
                if (b[at] == 'E' && b[at + 1] == 'I' && b[at - 1] <= 32 && (at + 2 >= b.Length || b[at + 2] <= 32) && b.AsSpan(at + 2, Math.Min(12, b.Length - at - 2)).IndexOfAnyExceptInRange((byte)9, (byte)126) < 0) { at += 2; return; }
            at = b.Length;
        }
    }
}
