using System.Text;
using System.Text.RegularExpressions;
using Pig = UglyToad.PdfPig;

namespace Convertino.Services;

public static partial class SpeakText
{
    // ---------- PDF ----------

    sealed class Line
    {
        public StringBuilder Text = new();
        public double X, End, Y, Size;
        /// <summary>It begins with a small raised number: the note itself.</summary>
        public bool Note;
    }

    sealed class Sheet
    {
        public List<Line> Lines = [];
        public double Height, Width;
        /// <summary>The pictures that have to be looked at.</summary>
        public List<Spot> Spots = [];
        /// <summary>Where its own readable letters stand, from the top left; only kept for a page with pictures.</summary>
        public List<(double X, double Y)> Own = [];
        /// <summary>The raised numbers taken out of its text: only a line with one of these can be a note.</summary>
        public HashSet<string> Marks = [];
        /// <summary>Its letters are none anybody can read: the whole page has to be looked at.</summary>
        public bool Look;
        /// <summary>What was seen there, instead of the lines.</summary>
        public List<string>? Seen;
    }

    static async Task<List<Block>> Pdf(string path, SpeakLeft left, Action<double>? progress, CancellationToken ct)
    {
        var (pages, marks) = await Task.Run(() => PdfPages(path, left, ct), ct);
        int look = pages.Count(p => p.Look || p.Spots.Count > 0), looked = 0;
        // page by page, so a whole scanned book never sits in memory
        for (int i = 0; i < pages.Count; i++)
        {
            if (!pages[i].Look && pages[i].Spots.Count == 0) continue;
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(looked++ / (double)look);
            if (!pages[i].Look) { await Look(path, i, pages.Count, pages[i], left, ct); pages[i].Own = []; continue; }
            int has = pages[i].Lines.Sum(l => l.Text.ToString().Count(char.IsLetterOrDigit));
            string seen = "";
            bool failed = false;
            try { seen = (await Platform.Current.Ocr(await Platform.Current.RenderPdfPage(path, i + 1, 220, ct))).Text; }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { failed = true; Log.Info($"read aloud: page {i + 1}: {e.Message}"); }
            if (seen.Count(char.IsLetterOrDigit) is var n && n > 0 && n > has * 1.3) pages[i].Seen = Seen(seen, i, pages.Count, left);
            else if (has == 0) left.Add(LeftOut.Pages, 1);
            else if (failed) left.Add(LeftOut.PartPages, 1);
        }
        Undress(pages, left);
        return Paragraphs(pages, marks);
    }

    /// <summary>The paragraphs of a page that was looked at.</summary>
    static List<string> Seen(string text, int page, int pages, SpeakLeft left)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        void Number(int at) { if (pages > 1 && lines.Count > 1 && PageNo(lines[at]) is { } no && (no.Sure || no.Value == page + 1)) { left.Add(LeftOut.Edges, lines[at]); lines.RemoveAt(at); } }
        if (lines.Count > 0) Number(lines.Count - 1);
        if (lines.Count > 0) Number(0);
        var r = new List<string>();
        var para = new StringBuilder();
        int full = lines.Count == 0 ? 0 : lines.Max(l => l.Length);
        foreach (var l in lines)
        {
            Join(para, l);
            if (Ends(l[^1]) && l.Length < full * .85) { r.Add(para.ToString()); para.Clear(); }
        }
        if (para.Length > 0) r.Add(para.ToString());
        return r;
    }

    static (List<Sheet>, List<(int, string)>) PdfPages(string path, SpeakLeft left, CancellationToken ct)
    {
        PdfSafe.Check(path);
        var pages = new List<Sheet>();
        var marks = new List<(int, string)>();
        var row = new NoteRow();
        var known = new HashSet<string>();
        try
        {
            using var doc = Pig.PdfDocument.Open(path);
            foreach (var page in doc.GetPages())
            {
                ct.ThrowIfCancellationRequested();
                pages.Add(Page(page, row, known, left));
            }
            // neither is part of the pages' own text
            Extra("form", () => { if (doc.TryGetForm(out var form)) foreach (var f in Pig.AcroForms.AcroFormExtensions.GetFields(form)) if (Pig.AcroForms.AcroFormExtensions.GetFieldValue(f).Value is { Length: > 0 } v && f.FieldType is Pig.AcroForms.Fields.AcroFieldType.Text or Pig.AcroForms.Fields.AcroFieldType.ComboBox or Pig.AcroForms.Fields.AcroFieldType.ListBox) left.Add(LeftOut.Fields, v); });
            Extra("bookmarks", () =>
            {
                if (doc.TryGetBookmarks(out var b))
                    foreach (var n in b.Roots)
                        if (n is Pig.Outline.DocumentBookmarkNode d && d.PageNumber >= 1 && Said(n.Title)) marks.Add((d.PageNumber - 1, n.Title));
            });
        }
        catch (Pig.Exceptions.PdfDocumentEncryptedException) { throw new IOException(L.En("This PDF is password-protected: use Unlock first")); }
        catch (Exception ex) when (ex is not (OperationCanceledException or IOException or OutOfMemoryException)) { Log.Error("read aloud: pdf", ex); throw new InvalidDataException(L.En("This PDF is damaged")); }
        return (pages, marks);
    }

    static void Extra(string what, Action a)
    {
        try { a(); } catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { Log.Info($"read aloud: {what}: {ex.Message}"); }
    }

    const char MarkOpen = '\uE010', MarkEnd = '\uE011';
    [GeneratedRegex("\uE010([^\uE011]*)\uE011")] private static partial Regex HeldRx();

    /// <summary>Raised figures are marks of notes or powers: the notes at the foot of the page, and their order, tell which.</summary>
    static void Settle(List<Line> lines, double height, HashSet<string> marks, NoteRow row, SpeakLeft left)
    {
        if (lines.All(l => !l.Text.ToString().Contains(MarkOpen))) return;
        double usual = lines.GroupBy(l => Math.Round(l.Size * 2) / 2).OrderByDescending(g => g.Sum(l => l.Text.Length)).First().Key;
        var listed = lines.Where(l => l.Note || l.Y < height * .6 && l.Size <= usual * .92).Select(l => FootRx().Match(l.Text.ToString())).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (var l in lines)
            while (HeldRx().Match(l.Text.ToString()) is { Success: true } m)
            {
                var (t, before) = (m.Groups[1].Value, l.Text.ToString(0, m.Index));
                int word = 0;
                while (word < before.Length && char.IsLetter(before[^(word + 1)])) word++;
                var what = WholeRx().IsMatch(t) && char.IsAsciiDigit(t[0]) ? row.Is(before, int.Parse(t), listed.Contains(t)) : Small.Power;
                bool note = t[0] is '*' or '†' or '‡' ? word >= 3 || before.Length > 0 && (Ends(before[^1]) || before[^1] == ',')
                    : WholeRx().IsMatch(t) ? what == Small.Mark : SeveralRx().IsMatch(t) && (word >= 3 || before.Length > 0 && (Ends(before[^1]) || before[^1] == ','));
                if (note) { foreach (var no in t.Split(',')) marks.Add(no.Trim()); left.Add(LeftOut.Marks, 1); }
                l.Text.Remove(m.Index, m.Length).Insert(m.Index, note ? "" : what == Small.Unsure ? $" {t} " : WholeRx().IsMatch(t) ? Raise(t) : t.Any(char.IsAsciiDigit) && before.Length > 0 && char.IsAsciiDigit(before[^1]) ? " " + t : t);
            }
    }

    static Sheet Page(Pig.Content.Page page, NoteRow row, HashSet<string> known, SpeakLeft left)
    {
        var sheet = new Sheet { Height = page.Height, Width = page.Width };
        sheet.Lines = Lines(page, sheet.Marks, row, left);
        int letters = 0, odd = 0;
        foreach (var l in page.Letters)
        {
            if (string.IsNullOrWhiteSpace(l.Value) && l.Value is { Length: > 0 }) continue;
            letters++;
            if (string.IsNullOrEmpty(l.Value) || l.Value.All(c => c == '\uFFFD' || c is >= '\uE000' and <= '\uF8FF' || char.IsControl(c))) odd++;
        }
        int drawn = 0;
        Extra("drawings", () => drawn = page.Paths.Count);
        sheet.Look = odd * 10 > letters * 3;
        // few letters and many lines: the text may be drawn as outlines
        if (!sheet.Look) Extra("pictures", () => sheet.Spots = Spots(page, known, letters < 25 && drawn > 40 || letters < 300 && drawn > 300));
        if (sheet.Spots.Count > 0) sheet.Own = [.. page.Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).Select(l => ((l.BoundingBox.Left + l.BoundingBox.Right) / 2, page.Height - (l.BoundingBox.Top + l.BoundingBox.Bottom) / 2))];
        Extra("comments", () => { foreach (var a in page.GetAnnotations()) if (a.Type is not (Pig.Annotations.AnnotationType.Link or Pig.Annotations.AnnotationType.Widget or Pig.Annotations.AnnotationType.Popup) && a.Content is { Length: > 0 } c) left.Add(LeftOut.Comments, c); });
        return sheet;
    }

    /// <summary>Letters in the order they were written into the file, which keeps columns apart, put together into lines without the marks of notes.</summary>
    static List<Line> Lines(Pig.Content.Page page, HashSet<string> marks, NoteRow row, SpeakLeft left)
    {
        const int Most = 300_000;
        int sideways = 0, wordsAside = 0;
        double asideX = 0, asideY = 0;
        var mark = new StringBuilder();
        var r = new List<Line>();
        Line? now = null;
        // whether it is one is only known with the whole page: until then it stands between two private signs
        void Marked() { if (mark.Length > 0) { now!.Text.Append(MarkOpen).Append(mark).Append(MarkEnd); mark.Clear(); } }
        bool space = false, dropping = false;
        (double X, double Y, string S) twin = default;
        foreach (var l in page.Letters.Take(Most))
        {
            var s = l.Value ?? "";
            double x = l.StartBaseLine.X, y = l.StartBaseLine.Y, end = l.EndBaseLine.X, size = Math.Abs(l.PointSize);
            if (size < .5) size = l.BoundingBox.Height * 1.3;
            if (!double.IsFinite(x + y + end + size) || size < .5) continue;
            // sideways text is a stamp in the margin; upside down its letters would come in the wrong order
            if (end - x < -.2 * size || Math.Abs(l.EndBaseLine.Y - y) > .5 * size || Math.Abs(l.EndBaseLine.Y - y) > .2 * size && Math.Abs(l.EndBaseLine.Y - y) > Math.Abs(end - x))
            {
                if (string.IsNullOrWhiteSpace(s)) { sideways = 0; continue; }
                if (sideways++ == 0 || Math.Abs(x - asideX) + Math.Abs(y - asideY) > .25 * size) wordsAside++;
                (asideX, asideY) = (l.EndBaseLine.X, l.EndBaseLine.Y);
                continue;
            }
            if (string.IsNullOrWhiteSpace(s)) { space = true; continue; }
            // bold made by writing twice
            if (Math.Abs(twin.X - x) < .1 * size && Math.Abs(twin.Y - y) < .1 * size && twin.S == s) continue;
            twin = (x, y, s);
            if (s.Length == 1 && s[0] is >= '\uFB00' and <= '\uFB06') s = s.Normalize(NormalizationForm.FormKC);
            if (now != null)
            {
                double dv = y - now.Y, gap = x - now.End;
                bool raised = size < .85 * now.Size && dv > .12 * now.Size && dv < .7 * now.Size;
                if (raised && gap > -.5 * now.Size && gap < now.Size && (char.IsAsciiDigit(s[0]) || s[0] is '*' or '†' or '‡' or '-' or '−' or ',' && dropping) && now.Text.Length > 0)
                {
                    dropping = true;
                    mark.Append(s);
                    now.End = Math.Max(now.End, end);
                    space = false;
                    continue;
                }
                else if (dropping)
                {
                    // a mark hangs on the end of a word, so a letter after it begins another
                    dropping = false;
                    Marked();
                    space |= char.IsLetterOrDigit(s[0]);
                }
                // a line that began with a small raised number, as notes do: the text after it says how big the line is and where it stands
                bool number = size > now.Size * 1.05 && now.Text.Length <= 4 && now.Text.ToString().Trim().All(c => char.IsDigit(c) || c is '*' or '†' or '‡');
                bool small = size < .85 * now.Size || number;
                if (Math.Abs(dv) < (small ? .7 : .35) * Math.Max(size, now.Size) && gap > -.6 * now.Size && gap < 6 * now.Size)
                {
                    if ((space || gap > .17 * Math.Min(size, now.Size)) && now.Text.Length > 0 && now.Text[^1] != ' ') now.Text.Append(' ');
                    if (number) (now.Note, now.Size, now.Y) = (true, size, y);
                    now.Text.Append(s);
                    now.End = Math.Max(now.End, end);
                    space = false;
                    continue;
                }
            }
            dropping = false;
            Marked();
            r.Add(now = new() { X = x, End = end, Y = y, Size = size });
            now.Text.Append(s);
            space = false;
        }
        Marked();
        Settle(r, page.Height, marks, row, left);
        r.RemoveAll(l => string.IsNullOrWhiteSpace(l.Text.ToString()));
        left.Add(LeftOut.Sideways, wordsAside);
        if (page.Letters.Count > Most) left.Add(LeftOut.PartPages, 1);
        return r;
    }

    [GeneratedRegex(@"^(?<word>[-–—\s]*(?:page|p\.|стр\.?|страница|səh\.?|səhifə|sayfa|s\.|seite)?)\s*(?<no>\d{1,4}|[ivxlc]{1,7})\s*(?<of>(?:/|of|из|von|de|sur)\s*\d{1,4})?(?<end>[\s-–—]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageRx();

    /// <summary>The number of a page; Sure: "page 5", "- 5 -" and "5/12" can't be anything else, a bare 5 has to fit the pages around it.</summary>
    static (int Value, bool Sure)? PageNo(string s)
    {
        s = s.Trim();
        if (s.Length >= 24 || PageRx().Match(s) is not { Success: true } m) return null;
        var no = m.Groups["no"].Value;
        if (!int.TryParse(no, out var v) && !((v = RomanNumber(no.ToUpperInvariant())) > 0)) return null;
        return (v, m.Groups["word"].Value.Trim().Any(char.IsLetter) || m.Groups["of"].Success || m.Groups["word"].Value.Trim().Length > 0 && m.Groups["end"].Value.Trim().Length > 0);
    }

    /// <summary>0 for what isn't written the way Romans did: "civil", "mix" stays a word only when it's no number.</summary>
    static int RomanNumber(string s)
    {
        if (!Regex.IsMatch(s, "^(XC|XL|L?X{0,3})(IX|IV|V?I{0,3})$") || s.Length == 0) return 0;
        int total = 0, prev = 0;
        foreach (var c in s.Reverse()) { int v = c switch { 'I' => 1, 'V' => 5, 'X' => 10, 'L' => 50, _ => 100 }; total += v < prev ? -v : v; prev = Math.Max(prev, v); }
        return total;
    }

    /// <summary>
    /// Takes off running headers and footers, page numbers and footnotes, each only on evidence: the same words on several pages,
    /// a number that grows with the pages, a note whose mark hangs on a word above it. Anything else down there is text.
    /// </summary>
    static void Undress(List<Sheet> pages, SpeakLeft left)
    {
        static string Text(Line l) => Regex.Replace(l.Text.ToString().Trim(), @"\s+", " ");
        static string Key(Line l) => DigitsRx().Replace(Text(l).ToLowerInvariant(), "#");
        double body = pages.SelectMany(p => p.Lines).GroupBy(l => Math.Round(l.Size * 2) / 2).OrderByDescending(g => g.Sum(l => l.Text.Length)).Select(g => g.Key).FirstOrDefault(10);
        // only the outer lines, only those that stand at the edge of the page, and no big print: that is a title
        IEnumerable<Line> Edge(int p, bool top) => (top ? pages[p].Lines.OrderByDescending(l => l.Y) : pages[p].Lines.OrderBy(l => l.Y)).Take(3).Where(l => (top ? l.Y / pages[p].Height : 1 - l.Y / pages[p].Height) is var at && (at > .92 || at > .85 && (l.Size < body * .92 || PageNo(Text(l)) != null)) && l.Size < body * 1.25
            // a whole sentence in ordinary print is text, though it stands on every page of a form
            && (l.Size < body * .92 || Text(l) is not [.., '.' or ',' or ';' or '?' or '!']));
        var same = new Dictionary<(bool, string), HashSet<int>>();
        // the same but for one number, and by how much that is ahead of the page's own
        var counted = new Dictionary<(bool, string, int), HashSet<int>>();
        static IEnumerable<int> Ahead(Line l, int p) => PageNo(Text(l)) is { } no ? [no.Value - p] : DigitsRx().Matches(Text(l)).Where(m => m.Length < 5).Select(m => int.Parse(m.Value) - p).Distinct();
        static string Shape(Line l) => PageNo(Text(l)) != null ? "#" : Key(l);
        for (int p = 0; p < pages.Count; p++)
            foreach (var top in new[] { true, false })
                foreach (var l in Edge(p, top))
                {
                    Put(same, (top, Text(l).ToLowerInvariant()), p);
                    foreach (var a in Ahead(l, p)) Put(counted, (top, Shape(l), a), p);
                }
        static void Put<T>(Dictionary<T, HashSet<int>> d, T key, int p) where T : notnull => (d.TryGetValue(key, out var set) ? set : d[key] = []).Add(p);

        for (int p = 0; p < pages.Count; p++)
        {
            bool Runs(bool top, Line l)
            {
                static bool Near(HashSet<int> on, int p) => on.Any(o => o != p && Math.Abs(o - p) <= 4);
                if (Ahead(l, p).Any(a => counted[(top, Shape(l), a)] is { Count: > 1 } on && Near(on, p))) return true;
                if (PageNo(Text(l)) is { } no) return pages.Count > 1 && (no.Sure || no.Value == p + 1);
                var with = same[(top, Text(l).ToLowerInvariant())];
                // three pages in a book; two are enough in a letter if it's in small print
                return Said(Text(l)) && (with.Count >= 3 && Near(with, p) || with.Count == 2 && pages.Count <= 3 && l.Size < body * .92);
            }
            var gone = new[] { true, false }.SelectMany(top => Edge(p, top).Where(l => Runs(top, l))).ToHashSet();
            foreach (var l in gone) if (pages[p].Seen == null) left.Add(LeftOut.Edges, Text(l));
            pages[p].Lines.RemoveAll(gone.Contains);
            Notes(pages[p], body, left);
        }
    }

    /// <summary>Notes stand below the text in smaller print, one after the other, each with a number that hangs on a word above.</summary>
    static void Notes(Sheet page, double body, SpeakLeft left)
    {
        if (page.Marks.Count == 0) return;
        bool Small(Line l) => l.Size <= body * .92;
        string? Number(Line l) => FootRx().Match(l.Text.ToString()) is { Success: true } m ? m.Groups[1].Value : null;
        var foot = page.Lines.Where(l => l.Y < page.Height * .6 && Small(l)).OrderByDescending(l => l.Y).ToList();
        int at = foot.FindIndex(l => Number(l) is { } no && page.Marks.Contains(no) && page.Lines.All(o => o.Y >= l.Y || Small(o)));
        if (at < 0) return;
        for (int i = at; i < foot.Count; i++)
        {
            // far below stands something else: a signature, an imprint
            if (i > at && foot[i - 1].Y - foot[i].Y > 2.4 * foot[i - 1].Size && !(Number(foot[i]) is { } no && page.Marks.Contains(no))) return;
            left.Add(LeftOut.Notes, foot[i].Text.ToString());
            page.Lines.Remove(foot[i]);
        }
    }

    [GeneratedRegex(@"\d+")] private static partial Regex DigitsRx();
    [GeneratedRegex(@"^\s*(\d{1,3}|[*†‡]{1,3})[.)]?\s?[\p{L}\p{P}]")] private static partial Regex FootRx();

    static List<Block> Paragraphs(List<Sheet> sheets, List<(int Page, string Title)> marks)
    {
        var pages = sheets.Select(s => s.Seen == null ? s.Lines : []).ToList();
        double body = pages.SelectMany(p => p).GroupBy(l => Math.Round(l.Size * 2) / 2).OrderByDescending(g => g.Sum(l => l.Text.Length)).Select(g => g.Key).FirstOrDefault(10);
        // the usual step from one line to the next
        var steps = pages.SelectMany(p => p.Zip(p.Skip(1), (a, b) => (a.Y - b.Y) / Math.Max(a.Size, 1))).Where(s => s is > .8 and < 3).OrderBy(s => s).ToList();
        double step = steps.Count > 0 ? steps[steps.Count / 2] : 1.3;
        var r = new List<Block>();
        var para = new StringBuilder();
        Line? last = null;
        bool head = false;
        // the text of pictures passed since the paragraph began: it follows it, no sentence is torn apart
        var passed = new List<string>();
        void Close()
        {
            if (para.Length > 0) r.Add(new(head && para.Length < 200 ? 4 : 0, para.ToString()));
            para.Clear();
            r.AddRange(passed.Select(t => new Block(0, t)));
            passed.Clear();
        }
        for (int p = 0; p < pages.Count; p++)
        {
            foreach (var m in marks.Where(m => m.Page == p)) { Close(); r.Add(new(1, "\u0001" + m.Title)); last = null; }
            if (sheets[p].Seen is { } seen)
            {
                // a sentence that goes on over the page can't be told here: a paragraph ends
                Close();
                r.AddRange(seen.Select(t => new Block(0, t)));
                last = null;
                continue;
            }
            double left = pages[p].Count > 0 ? pages[p].Select(l => l.X).Order().ElementAt(pages[p].Count / 4) : 0;
            double wide = pages[p].Count > 0 ? pages[p].Max(l => l.End) : 0;
            bool first = true;
            var pictures = new Queue<Spot>(sheets[p].Spots.OrderBy(s => s.Y));
            void Pass(double above)
            {
                while (pictures.TryPeek(out var s) && (s.Big ? s.Y : s.Y + s.H / 2) <= above) { passed.AddRange(pictures.Dequeue().Text); if (s.Big || para.Length == 0 || Ends(para[^1]) || pages[p].Count == 0) Close(); }
            }
            foreach (var l in pages[p])
            {
                Pass(sheets[p].Height - l.Y - (sheets[p].Spots.Any(s => s.Big) ? sheets[p].Height * .15 : 0));
                var t = l.Text.ToString().Trim();
                if (last != null)
                {
                    double d = (last.Y - l.Y) / Math.Max(last.Size, 1);
                    bool ended = para.Length > 0 && Ends(para[^1]);
                    bool other = Math.Abs(l.Size - last.Size) > .12 * last.Size;
                    bool gap = !first && (d > step * 1.35 || d < -.5 && ended);
                    bool indent = l.X - left > .8 * l.Size && Math.Abs(last.X - l.X) > .5 * l.Size && ended;
                    bool shortLine = ended && last.End < wide - 6 * last.Size && !first;
                    bool item = ItemRx().IsMatch(t);
                    // over a page or a column a sentence goes on, whatever the distance
                    if (other || gap || indent || shortLine || item || first && ended && (indent || char.IsUpper(t[0]) && last.End < wide - 3 * last.Size)) Close();
                }
                if (para.Length == 0) head = l.Size > body * 1.15;
                Join(para, BulletRx().Replace(t, ""));
                last = l;
                first = false;
            }
            Pass(double.MaxValue);
        }
        Close();
        // a bookmark names what stands on the page anyway: only one of the two is read
        var done = new List<Block>();
        for (int i = 0; i < r.Count; i++)
        {
            if (!r[i].Text.StartsWith('\u0001')) { done.Add(r[i]); continue; }
            var title = Regex.Replace(r[i].Text[1..], @"\s+", " ").Trim();
            static string Bare(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();
            int same = -1;
            for (int k = i + 1; k < r.Count && k < i + 6 && !r[k].Text.StartsWith('\u0001'); k++) if (r[k].Text.Length < 300 && Bare(r[k].Text) == Bare(title)) { same = k; break; }
            if (same < 0) { done.Add(new(1, title)); continue; }
            done.AddRange(r[(i + 1)..same]);
            done.Add(new(1, title));
            i = same;
        }
        // no bookmarks: big print makes the chapters, if there's a handful of it
        if (marks.Count < 2)
        {
            var heads = done.Where(b => b.Level == 4 && b.Text.Length < 120).ToList();
            if (heads.Count is > 1 and < 200 && heads.Count * 3 <= done.Count) done = [.. done.Select(b => heads.Contains(b) ? b with { Level = 2 } : b)];
        }
        return done;
    }

    [GeneratedRegex(@"^\s*([•●○▪■□◦‣∙➢➤✓✔]|\d{1,2}[.)]\s|[–—-]\s)")] private static partial Regex ItemRx();
    [GeneratedRegex(@"^\s*[•●○▪■□◦‣∙➢➤✓✔]\s*")] private static partial Regex BulletRx();
}
