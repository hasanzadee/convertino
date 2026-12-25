using System.Text;
using System.Text.RegularExpressions;
using Pig = UglyToad.PdfPig;

namespace Convertino.Services;

/// <summary>A stretch of a text to read out: a chapter of a book, or the whole of anything without chapters.</summary>
public sealed record SpeakChapter(string? Title, IReadOnlyList<string> Paragraphs);

/// <summary>
/// The words of a document in the order a person would read them out, and nothing else: no page numbers, running headers,
/// footnote marks, menus or code of a page. The layout doesn't matter here, only where paragraphs and chapters begin.
/// </summary>
public static partial class SpeakText
{
    /// <param name="Level">1 to 6 for a heading, 0 for text, -1 where a file of a book begins.</param>
    readonly record struct Block(int Level, string Text);

    public static bool Fits(string f) => File.Exists(f) && Kinds.Of(f) switch
    {
        Kind.Pdf or Kind.Subtitles => true,
        Kind.Word or Kind.Slides or Kind.Text or Kind.Markdown or Kind.Book => Docs.Reads(f) && !Docs.Code.Contains(Kinds.Ext(f)),
        Kind.Web => Kinds.Ext(f) is "html" or "htm" or "xhtml",
        Kind.Mail => Kinds.Ext(f) is "eml" or "msg",
        _ => false,
    };

    public static async Task<IReadOnlyList<SpeakChapter>> Read(string path, Action<double>? progress, CancellationToken ct)
    {
        var ext = Kinds.Ext(path);
        List<Block> blocks;
        if (ext == "pdf") blocks = await Pdf(path, progress, ct);
        else if (Kinds.Of(path) == Kind.Subtitles) blocks = await Task.Run(() => Subtitle(path, ext), ct);
        else blocks = await Task.Run(() => ext is "txt" or "log" ? Plain(TextFiles.Decode(File.ReadAllBytes(path))) : FromHtml(Html.Parse(Docs.ToHtml(path)), web: Docs.IsPage(path)), ct);
        var r = Chapters(blocks);
        if (r.Count == 0) throw new InvalidDataException(L.En("There is no text to read in {0}", Path.GetFileName(path)));
        return r;
    }

    // ---------- chapters ----------

    static List<SpeakChapter> Chapters(List<Block> blocks)
    {
        blocks = [.. blocks.Select(b => b with { Text = Clean(b.Text) }).Where(b => b.Level < 0 || Said(b.Text))];
        // the outermost heading there is more than one of; a book without headings goes by its files
        int level = Enumerable.Range(1, 3).FirstOrDefault(l => blocks.Count(b => b.Level == l) > 1);
        if (level == 0 && blocks.Count(b => b.Level < 0) > 2 && blocks.All(b => b.Level <= 0)) level = -1;
        var r = new List<SpeakChapter>();
        var now = new List<string>();
        string? title = null;
        void Close()
        {
            if (now.Count > 0) r.Add(new(title, now));
            (now, title) = ([], null);
        }
        foreach (var b in blocks)
        {
            // a part's title page goes with the first chapter of it, a heading right under another with that one
            if (level != 0 && (level < 0 ? b.Level < 0 : b.Level > 0 && b.Level <= level) && now.Any(p => p != title)) Close();
            if (b.Level < 0) continue;
            if (b.Level > 0 && title == null && now.Count == 0) title = b.Text;
            // the title of the book right above the first chapter: the chapter has its own name
            else if (b.Level > 0 && b.Level == level && now is [var only] && only == title) title = b.Text;
            now.Add(b.Text);
        }
        Close();
        if (level < 0) r = [.. r.Select(c => c with { Title = c.Paragraphs[0] is { Length: < 80 } t ? t : null })];
        // the list of notes at the end of a book: their marks are left out, so on their own they mean nothing
        while (r.Count > 2 && r[^1].Title is { } last && (NotesRx().IsMatch(last) || last.All(c => char.IsDigit(c) || c is '[' or ']' or '.' or '*'))) r.RemoveAt(r.Count - 1);
        return r;
    }

    [GeneratedRegex(@"^\W*(foot|end)?notes?\W*$|^\W*(примечани[ея]|сноски|qeydlər|notlar|dipnotlar|anmerkungen|fußnoten|notas|note|примітки|przypisy)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotesRx();

    static bool Said(string s) => s.Any(char.IsLetterOrDigit);

    /// <summary>Joined up and without what only the eye needs: note marks, control characters, the path of a web address.</summary>
    static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (c is '\u00AD' or '\u200B' or '\u2060' or '\uFEFF' or '\uFFFD' or '\uFFFC' || c is >= '\uE000' and <= '\uF8FF') continue;
            else if (char.IsWhiteSpace(c) || char.IsControl(c)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); }
            else sb.Append(c);
        s = sb.ToString().Trim();
        if (s.Contains("://", StringComparison.Ordinal)) s = UrlRx().Replace(s, m => m.Groups[1].Value);
        if (s.Contains('[')) s = MarkRx().Replace(s, "");
        if (s.Contains("..", StringComparison.Ordinal) || s.Contains(". .", StringComparison.Ordinal)) s = LeaderRx().Replace(s, " ");
        return s;
    }

    [GeneratedRegex(@"\bhttps?://(?:www\.)?([\p{L}\p{Nd}.-]+)(?::\d+)?(?:[/?#][^\s<>""»”]*[^\s<>""»”.,;:!?)\]])?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRx();
    [GeneratedRegex(@"(?<=[\p{L}\p{P}\d])\s?\[(\d{1,3}|\*{1,3}|note \d+|прим\. ?\d*)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MarkRx();
    /// <summary>The dots between a title and its page in a list of contents.</summary>
    [GeneratedRegex(@"\s*(\. ?){5,}\s*")]
    private static partial Regex LeaderRx();

    // ---------- plain text, subtitles ----------

    [GeneratedRegex(@"^\s*(chapter|part|book|глава|часть|раздел|розділ|fəsil|hissə|bölüm|kısım|kapitel|teil|chapitre|partie|cap[ií]tulo|capitolo|rozdział)\s+([\dIVXLC]+|\p{Lu}?\p{Ll}+)\b.{0,80}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChapterRx();

    static List<Block> Plain(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\f', '\n').Split('\n');
        // wrapped at a fixed width (old mails, Project Gutenberg): the lines of a paragraph belong together
        var long_ = lines.Where((l, i) => l.Trim().Length > 0 && i + 1 < lines.Length && lines[i + 1].Trim().Length > 0).Select(l => l.TrimEnd().Length).ToList();
        bool wrapped = long_.Count > 3 && long_.Max() <= 100 && long_.Count(n => n >= 45) * 10 >= long_.Count * 6;
        var r = new List<Block>();
        var para = new StringBuilder();
        void Close() { if (para.Length > 0) r.Add(new(0, para.ToString())); para.Clear(); }
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i].Trim();
            if (l.Length == 0) { Close(); continue; }
            if (para.Length == 0 && l.Length < 90 && (i + 1 >= lines.Length || lines[i + 1].Trim().Length == 0) && ChapterRx().IsMatch(l) && l[^1] is not (',' or ';')) { r.Add(new(1, l)); continue; }
            if (!wrapped || lines[i].StartsWith("- ", StringComparison.Ordinal) || lines[i].StartsWith("* ", StringComparison.Ordinal)) Close();
            Join(para, l);
        }
        Close();
        return r;
    }

    /// <summary>The next line of a paragraph; a word divided at the end of the line becomes one again.</summary>
    static void Join(StringBuilder sb, string line)
    {
        if (sb.Length > 0)
        {
            if (sb[^1] is '-' or '\u00AD' or '\u2010' && sb.Length > 1 && char.IsLetter(sb[^2]) && line.Length > 0 && char.IsLower(line[0])) sb.Length--;
            else if (!(Languages.Wide(sb[^1]) && line.Length > 0 && Languages.Wide(line[0]))) sb.Append(' ');
        }
        sb.Append(line);
    }

    static List<Block> Subtitle(string path, string ext)
    {
        var r = new List<Block>();
        string? last = null;
        var para = new StringBuilder();
        long end = 0;
        foreach (var c in Subtitles.Parse(TextFiles.Decode(File.ReadAllBytes(path)), ext).OrderBy(c => c.Start))
        {
            var t = SoundRx().Replace(TagRx().Replace(c.Text, ""), " ").Replace('\n', ' ').Trim();
            t = t.StartsWith('-') || t.StartsWith('–') || t.StartsWith('—') ? t[1..].Trim() : t;
            if (!Said(t) || t == last) continue;
            last = t;
            // a pause in the film is a pause here
            if (para.Length > 0 && (c.Start - end > 1500 || para.Length > 400) && Ends(para[^1])) { r.Add(new(0, para.ToString())); para.Clear(); }
            Join(para, t);
            end = c.End;
        }
        if (para.Length > 0) r.Add(new(0, para.ToString()));
        return r;
    }

    [GeneratedRegex("<[^>]{0,200}>")]
    private static partial Regex TagRx();
    /// <summary>What subtitles write for the deaf: "[door slams]", "♪".</summary>
    [GeneratedRegex(@"\[[^\]]{1,80}\]|♪|♫")]
    private static partial Regex SoundRx();

    static bool Ends(char c) => c is '.' or '!' or '?' or '…' or ':' or ';' or '"' or '”' or '»' or ')' or '。' or '！' or '？' or '।' or '؟' or '۔';

    // ---------- pages, books, documents ----------

    static readonly HashSet<string> Never = ["script", "style", "head", "title", "noscript", "template", "iframe", "object", "svg", "nav", "form", "button", "select", "input", "textarea", "audio", "video", "canvas", "math"];
    static readonly HashSet<string> Inline = ["a", "abbr", "acronym", "b", "bdi", "bdo", "big", "cite", "code", "del", "dfn", "em", "font", "i", "ins", "kbd", "label", "mark", "q", "rp", "rt", "ruby", "s", "samp", "small", "span", "strike", "strong", "sub", "sup", "time", "tt", "u", "var", "wbr", "img"];

    static List<Block> FromHtml(Html root, bool web)
    {
        var body = root.Body;
        if (web)
        {
            // the article itself, when the page says which part that is
            int all = Length(body);
            foreach (var tag in new[] { "article", "main" })
                if (body.Find(tag) is { } a && Length(a) * 3 > all) { body = a; break; }
        }
        var r = new List<Block>();
        var sb = new StringBuilder();
        void Close() { if (sb.Length > 0 && !string.IsNullOrWhiteSpace(sb.ToString())) r.Add(new(0, sb.ToString())); sb.Clear(); }
        void Walk(Html n, bool pre)
        {
            if (n.Tag == "") { sb.Append(pre ? n.Text : n.Text.Replace('\n', ' ')); return; }
            if (Never.Contains(n.Tag) || Hidden(n) || web && n.Tag is "footer" or "aside" || web && n.Tag == "header" && n.Find("h1") == null) return;
            switch (n.Tag)
            {
                case "br": if (pre) sb.Append('\n'); else if (Ends(sb.Length > 0 ? sb[^1] : ' ')) Close(); else sb.Append(' '); return;
                case "hr": Close(); return;
                case "sup" or "a" when NoteMark(n, sb): return;
                case "span" when n["class"] == "num" && !Flat(n).Any(char.IsLetterOrDigit): return;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                {
                    Close();
                    foreach (var k in n.Kids) Walk(k, false);
                    if (sb.ToString() is var t && Said(t)) r.Add(new(n.Tag[1] - '0', t));
                    sb.Clear();
                    return;
                }
                case "section" when !web: Close(); r.Add(new(-1, "")); break;
                case "pre":
                {
                    Close();
                    r.AddRange(Plain(Flat(n)));
                    return;
                }
                case "ul" or "ol" or "div" or "table" or "p" or "dl" or "section" when MostlyLinks(n): Close(); return;
                case "ol":
                {
                    Close();
                    int no = int.TryParse(n["start"], out var s) ? s : 1;
                    foreach (var li in n.Kids.Where(k => k.Tag == "li")) { sb.Append(no++).Append(". "); foreach (var k in li.Kids) Walk(k, pre); Close(); }
                    return;
                }
                case "table":
                {
                    Close();
                    foreach (var row in n.Rows())
                    {
                        var cells = row.Kids.Where(c => c.Tag is "td" or "th").ToList();
                        // a table that only lays out the page: its cells are text like any other
                        if (cells.Any(c => c.Find("p") != null && Length(c) > 300 || c.Find("table") != null)) { foreach (var c in cells) { Walk(c, pre); Close(); } continue; }
                        var said = cells.Select(c => Flat(c).Trim()).Where(Said).ToList();
                        if (said.Count > 0) r.Add(new(0, string.Join(", ", said.Select(x => x.TrimEnd('.', ',', ';', ' '))) + "."));
                    }
                    return;
                }
            }
            bool block = !Inline.Contains(n.Tag);
            if (block) Close();
            foreach (var k in n.Kids) Walk(k, pre);
            if (block) Close();
        }
        Walk(body, false);
        Close();
        return r;
    }

    static bool Hidden(Html n) => n.Attr.ContainsKey("hidden") || n["aria-hidden"] == "true" || n["class"] is "notes" || n["role"] is "navigation" or "doc-footnote" or "doc-endnote" or "doc-endnotes" or "doc-toc" or "doc-pagebreak"
        || n["class"].Split(' ').Any(c => c is "footnote" or "footnotes" or "endnotes" or "pagenum" or "pageno" or "sr-only" or "visually-hidden")
        || n["style"] is { Length: > 0 } s && (s.Contains("display:none", StringComparison.OrdinalIgnoreCase) || s.Contains("display: none", StringComparison.OrdinalIgnoreCase));

    /// <summary>A mark that points to a note, as opposed to an exponent: it's a link, or it hangs on a word or the end of a sentence.</summary>
    static bool NoteMark(Html n, StringBuilder before)
    {
        var t = Flat(n).Trim();
        if (t.Length is 0 or > 8 || !NoteRx().IsMatch(t)) return false;
        if (n.Tag == "a") return n["href"].Contains('#') || n["role"] == "doc-noteref";
        if (n["class"] == "fn" || n.Find("a") != null || !char.IsLetterOrDigit(t[^1]) || t[0] == '[') return true;
        int word = 0;
        for (int i = before.Length - 1; i >= 0 && char.IsLetter(before[i]); i--) word++;
        return word >= 3 || before.Length > 0 && Ends(before[^1]) || before.Length > 0 && before[^1] == ',';
    }

    [GeneratedRegex(@"^[\[(]?(\d{1,3}|[a-z]|[ivx]{1,5}|[*†‡§]{1,3})[\])]?$", RegexOptions.CultureInvariant)]
    private static partial Regex NoteRx();

    static string Flat(Html n)
    {
        var sb = new StringBuilder();
        void Go(Html x)
        {
            if (x.Tag == "") sb.Append(x.Text);
            else if (x.Tag == "br") sb.Append('\n');
            else if (!Never.Contains(x.Tag) && !(x.Tag == "sup" && NoteMark(x, sb))) foreach (var k in x.Kids) Go(k);
        }
        foreach (var k in n.Kids) Go(k);
        return sb.ToString();
    }

    static int Length(Html n) => n.Tag == "" ? n.Text.Count(char.IsLetterOrDigit) : Never.Contains(n.Tag) ? 0 : n.Kids.Sum(Length);

    /// <summary>A menu or a list of contents.</summary>
    static bool MostlyLinks(Html n)
    {
        int links = 0, linked = 0;
        void Go(Html x) { if (x.Tag == "a") { links++; linked += Length(x); } else foreach (var k in x.Kids) Go(k); }
        Go(n);
        return links >= 5 && linked * 10 >= Length(n) * 8;
    }

    // ---------- PDF ----------

    sealed class Line
    {
        public StringBuilder Text = new();
        public double X, End, Y, Size;
        /// <summary>It begins with a small raised number: the note itself.</summary>
        public bool Note;
    }

    static async Task<List<Block>> Pdf(string path, Action<double>? progress, CancellationToken ct)
    {
        List<List<Line>> pages;
        List<(int Page, string Title)> marks;
        List<double> heights;
        (pages, heights, marks) = await Task.Run(() => PdfPages(path, ct), ct);
        if (pages.Sum(p => p.Sum(l => l.Text.Length)) < 25 * pages.Count)
        {
            // a scan: page by page, so a whole book never sits in memory
            var r = new List<Block>();
            for (int i = 0; i < pages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(i / (double)pages.Count);
                var seen = (await Platform.Current.Ocr(await Platform.Current.RenderPdfPage(path, i + 1, 220, ct))).Text;
                var lines = seen.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                while (lines.Count > 0 && PageNo(lines[^1])) lines.RemoveAt(lines.Count - 1);
                while (lines.Count > 0 && PageNo(lines[0])) lines.RemoveAt(0);
                var para = new StringBuilder();
                int full = lines.Count == 0 ? 0 : lines.Max(l => l.Length);
                foreach (var l in lines)
                {
                    Join(para, l);
                    if (Ends(l[^1]) && l.Length < full * .85) { r.Add(new(0, para.ToString())); para.Clear(); }
                }
                if (para.Length > 0) r.Add(new(0, para.ToString()));
            }
            return r;
        }
        Undress(pages, heights);
        return Paragraphs(pages, marks);
    }

    static (List<List<Line>>, List<double>, List<(int, string)>) PdfPages(string path, CancellationToken ct)
    {
        PdfSafe.Check(path);
        var pages = new List<List<Line>>();
        var heights = new List<double>();
        var marks = new List<(int, string)>();
        try
        {
            using var doc = Pig.PdfDocument.Open(path);
            foreach (var page in doc.GetPages())
            {
                ct.ThrowIfCancellationRequested();
                pages.Add(Lines(page));
                heights.Add(page.Height);
            }
            try
            {
                if (doc.TryGetBookmarks(out var b))
                    foreach (var n in b.Roots)
                        if (n is Pig.Outline.DocumentBookmarkNode d && d.PageNumber >= 1 && Said(n.Title)) marks.Add((d.PageNumber - 1, n.Title));
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { Log.Info("read aloud: bookmarks: " + ex.Message); }
        }
        catch (Pig.Exceptions.PdfDocumentEncryptedException) { throw new IOException(L.En("This PDF is password-protected: use Unlock first")); }
        catch (Exception ex) when (ex is not (OperationCanceledException or IOException or OutOfMemoryException)) { Log.Error("read aloud: pdf", ex); throw new InvalidDataException(L.En("This PDF is damaged")); }
        return (pages, heights, marks);
    }

    /// <summary>Letters in the order they were written into the file, which keeps columns apart, put together into lines without the marks of notes.</summary>
    static List<Line> Lines(Pig.Content.Page page)
    {
        var r = new List<Line>();
        Line? now = null;
        bool space = false, dropping = false;
        (double X, double Y, string S) twin = default;
        foreach (var l in page.Letters.Take(300_000))
        {
            var s = l.Value ?? "";
            double x = l.StartBaseLine.X, y = l.StartBaseLine.Y, end = l.EndBaseLine.X, size = Math.Abs(l.PointSize);
            if (size < .5) size = l.BoundingBox.Height * 1.3;
            // sideways text is a stamp in the margin; what isn't painted is a text layer only if the page has no other
            if (!double.IsFinite(x + y + end + size) || size < .5 || Math.Abs(l.EndBaseLine.Y - y) > .5 * size) continue;
            if (string.IsNullOrWhiteSpace(s)) { space = true; continue; }
            // bold made by writing twice
            if (Math.Abs(twin.X - x) < .1 * size && Math.Abs(twin.Y - y) < .1 * size && twin.S == s) continue;
            twin = (x, y, s);
            if (s.Length == 1 && s[0] is >= '\uFB00' and <= '\uFB06') s = s.Normalize(NormalizationForm.FormKC);
            if (now != null)
            {
                double dv = y - now.Y, gap = x - now.End;
                bool raised = size < .85 * now.Size && dv > .12 * now.Size && dv < .7 * now.Size;
                if (raised && gap > -.5 * now.Size && gap < now.Size && (char.IsAsciiDigit(s[0]) || s[0] is '*' or '†' or '‡'))
                {
                    int word = 0;
                    for (int i = now.Text.Length - 1; i >= 0 && char.IsLetter(now.Text[i]); i--) word++;
                    if (dropping || word >= 3 || now.Text.Length > 0 && (Ends(now.Text[^1]) || now.Text[^1] == ',')) { dropping = true; now.End = Math.Max(now.End, end); space = false; continue; }
                }
                else if (dropping)
                {
                    // a mark hangs on the end of a word, so a letter after it begins another
                    dropping = false;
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
            r.Add(now = new() { X = x, End = end, Y = y, Size = size });
            now.Text.Append(s);
            space = false;
        }
        r.RemoveAll(l => string.IsNullOrWhiteSpace(l.Text.ToString()));
        return r;
    }

    [GeneratedRegex(@"^\W*(page|p\.|стр\.?|страница|səh\.?|səhifə|sayfa|s\.|seite)?\s*(\d{1,4}|[ivxlc]{1,7})\s*((/|of|из|von|de|sur)\s*\d{1,4})?\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageRx();
    static bool PageNo(string s) => s.Length < 24 && PageRx().IsMatch(s);

    /// <summary>Takes off running headers and footers (the same words at the same place of several pages), page numbers and footnotes.</summary>
    static void Undress(List<List<Line>> pages, List<double> heights)
    {
        static string Key(Line l) => DigitsRx().Replace(l.Text.ToString().Trim().ToLowerInvariant(), "#");
        // only the outer lines, and only those that stand at the edge of the page
        IEnumerable<Line> Edge(int p, bool top) => (top ? pages[p].OrderByDescending(l => l.Y) : pages[p].OrderBy(l => l.Y)).Take(3).Where(l => top ? l.Y > heights[p] * .85 : l.Y < heights[p] * .15);
        var seen = new Dictionary<(bool, string), HashSet<int>>();
        for (int p = 0; p < pages.Count; p++)
            foreach (var top in new[] { true, false })
                foreach (var l in Edge(p, top)) (seen.TryGetValue((top, Key(l)), out var set) ? set : seen[(top, Key(l))] = []).Add(p);
        var sizes = pages.SelectMany(p => p).GroupBy(l => Math.Round(l.Size * 2) / 2).OrderByDescending(g => g.Sum(l => l.Text.Length)).Select(g => g.Key).FirstOrDefault(10);
        for (int p = 0; p < pages.Count; p++)
        {
            // three pages in a book, both in a letter of two (there only with a number in it or in small print)
            bool Runs(bool top, Line l)
            {
                var on = seen[(top, Key(l))];
                return on.Count >= 3 && (on.Any(o => o != p && Math.Abs(o - p) <= 4)) || on.Count == 2 && pages.Count <= 3 && (Key(l).Contains('#') || l.Size < sizes * .92);
            }
            var gone = new[] { true, false }.SelectMany(top => Edge(p, top).Where(l => PageNo(l.Text.ToString().Trim()) && l.Text.Length > 0 && (pages.Count > 1 || !top) || Runs(top, l))).ToHashSet();
            pages[p].RemoveAll(gone.Contains);
            // notes stand below the text in smaller print, the first one with its number
            var foot = pages[p].Where(l => l.Y < heights[p] * .5 && l.Size <= sizes * .92).OrderByDescending(l => l.Y).ToList();
            var first = foot.FirstOrDefault(l => (l.Note || FootRx().IsMatch(l.Text.ToString())) && pages[p].All(o => o.Y >= l.Y || o.Size <= sizes * .92));
            if (first != null) pages[p].RemoveAll(l => l.Y <= first.Y && l.Size <= sizes * .92);
        }
    }

    [GeneratedRegex(@"\d+")] private static partial Regex DigitsRx();
    [GeneratedRegex(@"^\s*(\d{1,3}|[*†‡]{1,3})[.)]?\s?\p{L}")] private static partial Regex FootRx();

    static List<Block> Paragraphs(List<List<Line>> pages, List<(int Page, string Title)> marks)
    {
        var all = pages.SelectMany(p => p).ToList();
        if (all.Count == 0) return [];
        double body = all.GroupBy(l => Math.Round(l.Size * 2) / 2).OrderByDescending(g => g.Sum(l => l.Text.Length)).First().Key;
        // the usual step from one line to the next
        var steps = pages.SelectMany(p => p.Zip(p.Skip(1), (a, b) => (a.Y - b.Y) / Math.Max(a.Size, 1))).Where(s => s is > .8 and < 3).OrderBy(s => s).ToList();
        double step = steps.Count > 0 ? steps[steps.Count / 2] : 1.3;
        var r = new List<Block>();
        var para = new StringBuilder();
        Line? last = null;
        bool head = false;
        void Close()
        {
            if (para.Length > 0) r.Add(new(head && para.Length < 200 ? 4 : 0, para.ToString()));
            para.Clear();
        }
        for (int p = 0; p < pages.Count; p++)
        {
            foreach (var m in marks.Where(m => m.Page == p)) { Close(); r.Add(new(1, "\u0001" + m.Title)); last = null; }
            double left = pages[p].Count > 0 ? pages[p].Select(l => l.X).Order().ElementAt(pages[p].Count / 4) : 0;
            double wide = pages[p].Count > 0 ? pages[p].Max(l => l.End) : 0;
            bool first = true;
            foreach (var l in pages[p])
            {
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
