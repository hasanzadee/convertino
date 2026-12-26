using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>A stretch of a text to read out: a chapter of a book, or the whole of anything without chapters.</summary>
public sealed record SpeakChapter(string? Title, IReadOnlyList<string> Paragraphs);

/// <summary>
/// The words of a document in the order a person would read them out: no page numbers, running headers, footnotes or menus,
/// and an account of what of these there was. The layout doesn't matter here, only where paragraphs and chapters begin.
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

    public static async Task<SpeakRead> Read(string path, Action<double>? progress, CancellationToken ct)
    {
        var ext = Kinds.Ext(path);
        var left = new SpeakLeft();
        List<Block> blocks;
        if (ext == "pdf") blocks = await Pdf(path, left, progress, ct);
        else if (Kinds.Of(path) == Kind.Subtitles) blocks = await Task.Run(() => Subtitle(path, ext, left), ct);
        else if (ext is "txt" or "log") blocks = await Task.Run(() => Plain(TextFiles.Decode(File.ReadAllBytes(path))), ct);
        else
        {
            await Task.Run(() => Unseen(path, ext, left), ct);
            // a presentation of hidden slides only: said to be empty otherwise
            var page = await Task.Run(() => { Docs.KeepLost = true; try { return Html.Parse(Docs.ToHtml(path)); } catch (IOException) when (left.Any) { return new Html { Tag = "root" }; } finally { Docs.KeepLost = false; } }, ct);
            // first through the text for the pictures that stand in it, not in a menu or a hidden part
            var pictures = new List<Html>();
            blocks = await Task.Run(() => FromHtml(page, Docs.IsPage(path), new(), i => { pictures.Add(i); return null; }), ct);
            var said = await Pictures(pictures, Path.GetDirectoryName(Path.GetFullPath(path))!, progress, ct);
            blocks = await Task.Run(() => FromHtml(page, Docs.IsPage(path), left, i => said.Remove(i["src"], out var t) ? t : null), ct);
        }
        var r = Chapters(blocks, left);
        if (r.Count == 0) throw Nothing(path, left);
        return new(r, left);
    }

    /// <summary>Nothing to read, and why: a page of buttons, a scan where no text was found.</summary>
    internal static InvalidDataException Nothing(string path, SpeakLeft left) => new(left.Any ? L.En("There is no text to read in {0}. {1}", Path.GetFileName(path), left.ToString()) : L.En("There is no text to read in {0}", Path.GetFileName(path)));

    /// <summary>What an office document holds besides its text and <see cref="Docs.ToHtml(string)"/> doesn't show.</summary>
    static void Unseen(string path, string ext, SpeakLeft left)
    {
        if (ext is not ("docx" or "docm" or "dotx" or "pptx" or "pptm" or "ppsx" or "odt" or "ott" or "odp")) return;
        try
        {
            using var z = System.IO.Compression.ZipFile.OpenRead(path);
            if (ext is "pptx" or "pptm" or "ppsx")
                left.Add(LeftOut.Slides, z.Entries.Count(e => Regex.IsMatch(e.FullName, @"^ppt/slides/slide\d+\.xml$") && Docs.Xml(Docs.Entry(z, e.FullName)) is { } s && s.A("show") is "0" or "false"));
            string Text(string name, Func<System.Xml.Linq.XElement, bool>? within = null) => Docs.Xml(Docs.Entry(z, name)) is not { } x ? "" :
                string.Join(' ', x.Descendants().Where(e => e.Name.LocalName == "p" && (within == null || e.Ancestors().Any(within))).Select(e => string.Concat(e.DescendantNodes().OfType<System.Xml.Linq.XText>().Where(t => t.Parent!.Name.LocalName is not ("instrText" or "delText" or "fld")).Select(t => t.Value))));
            foreach (var n in z.Entries.Select(e => e.FullName).ToList())
                if (Regex.IsMatch(n, @"^word/(header|footer)\d*\.xml$")) left.Add(LeftOut.Edges, Text(n));
                else if (Regex.IsMatch(n, @"^(word/comments|ppt/comments/.*)\.xml$")) left.Add(LeftOut.Comments, Text(n));
                else if (Regex.IsMatch(n, @"^ppt/notesSlides/notesSlide\d+\.xml$")) left.Add(LeftOut.SpeakerNotes, Text(n));
                else if (n == "styles.xml") left.Add(LeftOut.Edges, Text(n, e => e.Name.LocalName is "header" or "footer" or "header-first" or "footer-first" or "header-left" or "footer-left"));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException) { Log.Info("read aloud: " + e.Message); }
    }

    // ---------- chapters ----------

    static List<SpeakChapter> Chapters(List<Block> blocks, SpeakLeft left)
    {
        blocks = [.. blocks.Select(b => b with { Text = Clean(b.Text, left) }).Where(b => b.Level < 0 || Said(b.Text))];
        // the outermost heading there is more than one of; a book without headings goes by its files
        int level = Enumerable.Range(1, 3).FirstOrDefault(l => blocks.Count(b => b.Level == l) > 1);
        if (level == 0 && blocks.Count(b => b.Level < 0) > 2 && blocks.All(b => b.Level <= 0)) level = -1;
        var r = new List<SpeakChapter>();
        var now = new List<string>();
        string? title = null;
        // nothing but the titles of the book itself so far: they go with the first chapter, which has its own name
        bool heads = true;
        void Close()
        {
            if (now.Count > 0) r.Add(new(title, now));
            (now, title, heads) = ([], null, true);
        }
        foreach (var b in blocks)
        {
            // a part's title page goes with the first chapter of it, a heading right under another with that one
            if (level != 0 && (level < 0 ? b.Level < 0 : b.Level > 0 && b.Level <= level) && now.Any(p => p != title) && !(heads && level > 0)) Close();
            if (b.Level < 0) continue;
            if (b.Level > 0 && title == null && now.Count == 0) title = b.Text;
            else if (b.Level > 0 && b.Level == level && heads) title = b.Text;
            heads &= b.Level > 0 && b.Level != level;
            now.Add(b.Text);
        }
        Close();
        if (level < 0) r = [.. r.Select(c => c with { Title = c.Paragraphs[0] is { Length: < 80 } t ? t : null })];
        return r;
    }

    static bool Said(string s) => s.Any(char.IsLetterOrDigit) || s.Any(char.IsSurrogate) && s.EnumerateRunes().Any(System.Text.Rune.IsLetterOrDigit);

    /// <summary>Joined up and without what only the eye needs: note marks, control characters, the path of a web address.</summary>
    static string Clean(string s, SpeakLeft left)
    {
        // letters of formulas and of "fancy" headings are ordinary ones in another dress
        if (s.Contains('\uD835')) s = DressedRx().Replace(s, m => m.Value.Normalize(NormalizationForm.FormKC));
        var sb = new StringBuilder(s.Length);
        int lost = 0;
        foreach (var c in s)
            if (c == '\uFFFD' || c is >= '\uE000' and <= '\uF8FF')
            {
                // one is a bullet or a picture of a font; several in a row are a word whose letters the file doesn't tell
                if (++lost == 3) left.Unread("", 1);
            }
            else if (c is '\u00AD' or '\u200B' or '\u2060' or '\uFEFF' or '\uFFFC') continue;
            else
            {
                lost = 0;
                if (!char.IsWhiteSpace(c) && !char.IsControl(c)) sb.Append(c);
                else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            }
        s = Fractions(sb.ToString().Trim());
        if (s.Contains("://", StringComparison.Ordinal)) s = UrlRx().Replace(s, m => { if (m.Value.TrimEnd('/').Length > m.Groups[1].Index - m.Index + m.Groups[1].Length) left.Add(LeftOut.Addresses, 1); return m.Groups[1].Value; });
        if (s.Contains('[')) s = MarkRx().Replace(s, _ => { left.Add(LeftOut.Marks, 1); return ""; });
        if (s.Contains("..", StringComparison.Ordinal) || s.Contains(". .", StringComparison.Ordinal)) s = LeaderRx().Replace(s, " ");
        return s;
    }

    [GeneratedRegex(@"\bhttps?://(?:www\.)?([\p{L}\p{Nd}.-]+)(?::\d+)?(?:[/?#][^\s<>""»”]*[^\s<>""»”.,;:!?)\]])?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRx();
    [GeneratedRegex(@"(?<=\p{L}{3}|[\p{P}\d])\[(\d{1,3}|\*{1,3}|note \d+|прим\. ?\d*)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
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

    static List<Block> Subtitle(string path, string ext, SpeakLeft left)
    {
        var r = new List<Block>();
        string? last = null;
        var para = new StringBuilder();
        long end = 0;
        foreach (var c in Subtitles.Parse(TextFiles.Decode(File.ReadAllBytes(path)), ext).OrderBy(c => c.Start))
        {
            var t = SoundRx().Replace(TagRx().Replace(c.Text, ""), m => { left.Add(LeftOut.Sounds, m.Value); return " "; }).Replace('\n', ' ').Trim();
            t = t.StartsWith('-') || t.StartsWith('–') || t.StartsWith('—') ? t[1..].Trim() : t;
            // the same words twice at one moment are a shadow of the first; one after the other somebody says them twice
            if (!Said(t) || t == last && c.Start < end) continue;
            last = t;
            // a pause in the film is a pause here
            if (para.Length > 0 && (c.Start - end > 1500 || para.Length > 400) && Ends(para[^1])) { r.Add(new(0, para.ToString())); para.Clear(); }
            Join(para, t);
            end = c.End;
        }
        if (para.Length > 0) r.Add(new(0, para.ToString()));
        return r;
    }

    /// <summary>All that <see cref="Subtitles.Parse"/> leaves of the markup; any other "&lt;" was typed.</summary>
    [GeneratedRegex("</?[biu]>")]
    private static partial Regex TagRx();
    /// <summary>What subtitles write for the deaf: "[door slams]", "♪".</summary>
    [GeneratedRegex(@"\[[^\]]{1,80}\]|♪|♫")]
    private static partial Regex SoundRx();

    static bool Ends(char c) => c is '.' or '!' or '?' or '…' or ':' or ';' or '"' or '”' or '»' or ')' or '。' or '！' or '？' or '।' or '؟' or '۔';

    // ---------- pages, books, documents ----------

    /// <summary>Machinery: nobody sees any text of it.</summary>
    static readonly HashSet<string> Silent = ["script", "style", "head", "title", "noscript", "template", "iframe", "object", "audio", "video", "canvas", "annotation", "annotation-xml"];
    static readonly HashSet<string> Field = ["button", "select", "input", "textarea", "datalist"];
    static readonly HashSet<string> Inline = ["a", "abbr", "acronym", "b", "bdi", "bdo", "big", "cite", "code", "del", "dfn", "em", "font", "i", "ins", "kbd", "label", "mark", "math", "q", "rp", "rt", "ruby", "s", "samp", "small", "span", "strike", "strong", "sub", "sup", "time", "tt", "u", "var", "wbr", "img"];

    /// <param name="picture">What stands on a picture: no lines if nothing could be read, null if it doesn't count or was read before.</param>
    static List<Block> FromHtml(Html root, bool web, SpeakLeft left, Func<Html, List<string>?> picture)
    {
        var body = root.Body;
        var from = new List<Html> { body };
        bool article = false;
        if (web)
        {
            // the article itself, when the page says which part that is; there can be several
            int all = Length(body);
            foreach (var tag in new[] { "article", "main" })
                if (Outermost(body, tag) is { Count: > 0 } a && a.Sum(Length) * 3 > all)
                {
                    (from, article) = (a, true);
                    left.Add(LeftOut.Around, SpeakLeft.Words(All(body)) - a.Sum(x => SpeakLeft.Words(All(x))));
                    break;
                }
        }
        var r = new List<Block>();
        var sb = new StringBuilder();
        var row = new NoteRow();
        // where a lowered figure ended: the next one is another number
        int low = -1;
        // what stands on pictures follows the paragraph they are in
        var passed = new List<string>();
        void Close()
        {
            if (sb.Length > 0 && !string.IsNullOrWhiteSpace(sb.ToString())) r.Add(new(0, sb.ToString()));
            sb.Clear();
            r.AddRange(passed.Select(t => new Block(0, t)));
            passed.Clear();
        }
        // the text of a table's cell, by the same rules as everything else
        string Cell(Html c)
        {
            var (blocks, text) = (r, sb.ToString());
            (r, _) = ([], sb.Clear());
            foreach (var k in c.Kids) Walk(k, false);
            Close();
            var s = string.Join(' ', r.Where(b => b.Level >= 0).Select(b => b.Text.Trim()));
            r = blocks;
            sb.Clear().Append(text);
            return s;
        }
        void Walk(Html n, bool pre)
        {
            if (n.Tag == "") { if (sb.Length > 0 && sb.Length == low && n.Text is [>= '0' and <= '9', ..]) sb.Append(' '); sb.Append(pre ? n.Text : n.Text.Replace('\n', ' ')); return; }
            if (n.Tag is "iframe" or "object" or "embed" or "video" or "audio" or "canvas") { if (Unread(n, web) == null && Counts(n)) left.Add(LeftOut.Objects, 1); return; }
            if (Silent.Contains(n.Tag)) return;
            if (Field.Contains(n.Tag)) { left.Add(LeftOut.Fields, n.Tag == "input" ? n["type"].ToLowerInvariant() is "hidden" ? "" : n["value"] is { Length: > 0 } v ? v : n["placeholder"] : All(n)); return; }
            if (Raised(n, sb, row, left)) return;
            if (n.Tag is "a" or "span" && NoteMark(n, sb)) { left.Add(LeftOut.Marks, 1); return; }
            if (Unread(n, web) is { } why) { left.Add(why, All(n)); return; }
            if (web && !article && (n.Tag is "footer" or "aside" || n.Tag == "header" && n.Find("h1") == null)) { left.Add(LeftOut.Around, All(n)); return; }
            switch (n.Tag)
            {
                case "br": if (pre) sb.Append('\n'); else if (Ends(sb.Length > 0 ? sb[^1] : ' ')) Close(); else sb.Append(' '); return;
                case "hr": Close(); return;
                case "img":
                    left.Add(LeftOut.Pictures, n["alt"]);
                    if (picture(n) is { } seen) { if (seen.Count > 0) passed.AddRange(seen); else left.Add(LeftOut.Images, 1); }
                    return;
                case "svg":
                    left.Add(LeftOut.Pictures, All(n));
                    if (Counts(n)) left.Add(LeftOut.Images, 1);
                    return;
                case "math": sb.Append(' ').Append(All(n)).Append(' '); return;
                case "span" when n["class"] == "num" && !All(n).Any(char.IsLetterOrDigit): return;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                {
                    Close();
                    foreach (var k in n.Kids) Walk(k, false);
                    bool again = n.Tag == "h1" && n["class"] == "body";
                    if (sb.ToString() is var t && Said(t) && !(again && r.Any(b => b.Text.Trim() == t.Trim()))) r.Add(new(again ? 4 : n.Tag[1] - '0', t));
                    sb.Clear();
                    Close();
                    return;
                }
                case "section" when !web: Close(); r.Add(new(-1, "")); break;
                case "pre":
                {
                    Close();
                    foreach (var k in n.Kids) Walk(k, true);
                    r.AddRange(Plain(sb.ToString()));
                    sb.Clear();
                    return;
                }
                case "ul" or "ol" or "div" or "table" or "dl" or "section" when MostlyLinks(n, web): Close(); left.Add(LeftOut.Menus, All(n)); return;
                case "ol":
                {
                    Close();
                    int no = int.TryParse(n["start"], out var s) ? s : 1;
                    foreach (var k in n.Kids)
                    {
                        if (k.Tag != "li") { Walk(k, pre); continue; }
                        Close();
                        if (int.TryParse(k["value"], out var own)) no = own;
                        sb.Append(no++).Append(". ");
                        foreach (var x in k.Kids) Walk(x, pre);
                        Close();
                    }
                    Close();
                    return;
                }
                case "table":
                {
                    Close();
                    // the caption, and whatever else stands in it without being a row
                    void Loose(Html t) { foreach (var k in t.Kids) if (k.Tag is "thead" or "tbody" or "tfoot") Loose(k); else if (k.Tag != "tr") { Walk(k, pre); if (k.Tag != "") Close(); } }
                    Loose(n);
                    Close();
                    foreach (var row in n.Rows())
                    {
                        if (Unread(row, web) is { } no) { left.Add(no, All(row)); continue; }
                        foreach (var k in row.Kids.Where(c => c.Tag is not ("td" or "th"))) Walk(k, pre);
                        Close();
                        var cells = row.Kids.Where(c => c.Tag is "td" or "th").ToList();
                        // a table that only lays out the page: its cells are text like any other
                        if (cells.Any(c => c.Find("p") != null && Length(c) > 300 || c.Find("table") != null)) { foreach (var c in cells) { Walk(c, pre); Close(); } continue; }
                        var said = cells.Select(c => Unread(c, web) is { } hid ? Skip(hid, c) : Cell(c).Trim()).Where(Said).ToList();
                        if (said.Count > 0) r.Add(new(0, string.Join(", ", said.Select(x => x.TrimEnd('.', ',', ';', ' '))) + "."));
                    }
                    return;
                    string Skip(LeftOut what, Html c) { left.Add(what, All(c)); return ""; }
                }
            }
            bool block = !Inline.Contains(n.Tag);
            if (block) Close();
            foreach (var k in n.Kids) Walk(k, pre);
            if (Height(n) < 0) low = sb.Length;
            if (block) Close();
        }
        foreach (var f in from) { Walk(f, false); Close(); }
        return r;
    }

    static List<Html> Outermost(Html n, string tag) => n.Tag == tag ? [n] : [.. n.Kids.SelectMany(k => Outermost(k, tag))];

    /// <summary>The page itself says this part isn't to be read with the rest: null when it is.</summary>
    static LeftOut? Unread(Html n, bool web)
    {
        if (n.Tag == "nav") return LeftOut.Menus;
        // what a book says of its parts: role="doc-…", and epub:type, which arrives as data-type
        var kinds = (n["role"] + " " + n["data-type"] + " " + n["epub:type"]).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var classes = n["class"].ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (kinds.Any(k => k is "doc-footnote" or "doc-endnote" or "doc-endnotes" or "footnote" or "footnotes" or "endnote" or "endnotes" or "rearnote" or "rearnotes") || !web && n["class"] == "notes" || classes.Any(c => c is "footnote" or "footnotes" or "endnotes")) return LeftOut.Notes;
        if (kinds.Any(k => k is "navigation" or "doc-toc" or "toc" or "page-list" or "landmarks")) return LeftOut.Menus;
        if (kinds.Any(k => k is "doc-pagebreak" or "pagebreak") || classes.Any(c => c is "pagenum" or "pageno")) return LeftOut.Edges;
        var style = n["style"].Replace(" ", "");
        return n.Attr.ContainsKey("hidden") || n["aria-hidden"] == "true" || classes.Any(c => c is "sr-only" or "visually-hidden") || style.Contains("display:none", StringComparison.OrdinalIgnoreCase) || style.Contains("visibility:hidden", StringComparison.OrdinalIgnoreCase) ? LeftOut.Hidden : null;
    }

    /// <summary>A mark that points to a note, as opposed to an exponent or a link to a table: raised, in brackets, or called one.</summary>
    static bool NoteMark(Html n, StringBuilder before)
    {
        var t = All(n).Trim();
        if (t.Length is 0 or > 8 || !NoteRx().IsMatch(t)) return false;
        if (Called(n)) return true;
        if (n.Tag == "span" && Height(n) <= 0) return false;
        if (n.Tag == "a") return n["href"].Contains('#') && (n.Find("sup") != null || t[0] is '[' or '*' or '†' or '‡');
        if (n["class"] == "fn" || n.Find("a") != null || !char.IsLetterOrDigit(t[^1]) || t[0] == '[') return true;
        // a bare number can be a power: NoteRow looks at it
        if (WholeRx().IsMatch(t)) return false;
        int word = 0;
        for (int i = before.Length - 1; i >= 0 && char.IsLetter(before[i]); i--) word++;
        return word >= 3 || before.Length > 0 && Ends(before[^1]) || before.Length > 0 && before[^1] == ',';

        static bool Called(Html x) => x["role"] == "doc-noteref" || (x["data-type"] + " " + x["epub:type"] + " " + x["class"]).Split(' ').Any(c => c is "noteref" or "footnote-ref") || x.Kids.Any(Called);
    }

    [GeneratedRegex(@"^[\[(]?(\d{1,3}|[a-z]|[ivx]{1,5}|[*†‡§]{1,3})[\])]?$", RegexOptions.CultureInvariant)]
    private static partial Regex NoteRx();

    /// <summary>All the text there is in it, with a space where one block or figure ends and the next begins.</summary>
    static string All(Html n)
    {
        var sb = new StringBuilder();
        void Go(Html x)
        {
            if (x.Tag == "") { sb.Append(x.Text); return; }
            if (Silent.Contains(x.Tag)) return;
            // powers and fractions of formulas
            if (x.Tag is "msup" or "msub" or "mfrac" && x.Kids.Where(k => k.Tag != "").ToList() is [var a, var b])
            {
                sb.Append(All(a).Trim());
                var t = All(b).Trim();
                sb.Append(x.Tag == "mfrac" ? "/" : x.Tag == "msub" ? "" : WholeRx().IsMatch(t) ? Raise(t) : "^");
                if (x.Tag != "msup" || !WholeRx().IsMatch(t)) sb.Append(t);
                return;
            }
            bool apart = x.Tag is not "math" && !Inline.Contains(x.Tag);
            if (apart) sb.Append(' ');
            foreach (var k in x.Kids) Go(k);
            if (apart) sb.Append(' ');
        }
        foreach (var k in n.Kids) Go(k);
        return sb.ToString();
    }

    static int Length(Html n) => n.Tag == "" ? n.Text.Count(char.IsLetterOrDigit) : Silent.Contains(n.Tag) || Field.Contains(n.Tag) || n.Tag == "nav" ? 0 : n.Kids.Sum(Length);

    /// <summary>A menu, or a list of contents. In a document a list of links to elsewhere is something its author wrote.</summary>
    static bool MostlyLinks(Html n, bool web)
    {
        int links = 0, linked = 0;
        void Go(Html x) { if (x.Tag == "a") { if (web || x["href"].StartsWith('#')) { links++; linked += Length(x); } } else foreach (var k in x.Kids) Go(k); }
        Go(n);
        return links >= 5 && linked * 10 >= Length(n) * 8;
    }
}
