using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Convertino.Services;

/// <summary>
/// HTML as it was written, with only the words changed: the markup is cut into tags and text, and every tag that isn't touched
/// comes out letter for letter. Code, scripts, styles and anything marked translate="no" stay as they are.
/// </summary>
sealed class Markup
{
    sealed class Token(string raw, string name, char kind)
    {
        public string Raw = raw;
        public readonly string Name = name;
        /// <summary>t text, o opening tag, c closing tag, v tag without a closing one, x anything else.</summary>
        public char Kind = kind;
        public int Match = -1;
        public bool Inline;
        public int Id;
        /// <summary>Several that stay together: an anchor or an icon with nothing inside.</summary>
        public List<Token>? All;
        public string Text => All == null ? Raw : string.Concat(All.Select(t => t.Raw));
    }
    /// <summary>Written at the very end: a picture in it may have a description that is translated on its own.</summary>
    sealed class Slot { public IReadOnlyList<Piece> Text = []; }

    static readonly HashSet<string> InlineTags = new("a abbr acronym b bdi bdo big cite data del dfn em font i ins label mark q rp rt ruby s small span strike strong sub sup time tt u".Split(' '));
    static readonly HashSet<string> Voids = new("area base br col embed hr img input link meta param source track wbr".Split(' '));
    static readonly HashSet<string> Skipped = new("script style pre textarea template code kbd samp var svg math object iframe audio video canvas noembed xmp".Split(' '));
    static readonly HashSet<string> SkippedInline = new("code kbd samp var svg math object canvas".Split(' '));
    static readonly HashSet<string> RawText = new("script style textarea iframe noembed xmp".Split(' '));

    public List<Segment> Segments { get; } = [];
    readonly List<object> _out = [];
    readonly List<Token> _tokens;
    readonly bool _xml;

    public Markup(string s, bool xml)
    {
        _xml = xml;
        _tokens = Cut(s);
        Pair();
        Collect();
    }

    static List<Token> Cut(string s)
    {
        var r = new List<Token>();
        int at = 0;
        void Add(int from, int to, string name, char kind) { if (to > from) r.Add(new(s[from..to], name, kind) { Id = r.Count }); }
        while (at < s.Length)
        {
            int lt = s.IndexOf('<', at);
            if (lt < 0) { Add(at, s.Length, "", 't'); break; }
            if (lt + 1 >= s.Length || !(char.IsAsciiLetter(s[lt + 1]) || s[lt + 1] is '/' or '!' or '?')) { Add(at, lt + 1, "", 't'); at = lt + 1; continue; }
            Add(at, lt, "", 't');
            int end;
            if (s[lt + 1] is '!' or '?')
            {
                var stop = string.CompareOrdinal(s, lt, "<!--", 0, 4) == 0 ? "-->" : string.CompareOrdinal(s, lt, "<![CDATA[", 0, 9) == 0 ? "]]>" : s[lt + 1] == '?' ? "?>" : ">";
                end = s.IndexOf(stop, lt + 2, StringComparison.Ordinal);
                end = end < 0 ? s.Length : end + stop.Length;
                Add(lt, end, "", 'x');
                at = end;
                continue;
            }
            char q = '\0';
            for (end = lt + 1; end < s.Length; end++)
            {
                if (q != 0) { if (s[end] == q) q = '\0'; }
                else if (s[end] is '"' or '\'' && s[end - 1] == '=' | s[end - 1] == ' ') q = s[end];
                else if (s[end] == '>') break;
            }
            end = Math.Min(s.Length, end + 1);
            bool close = s[lt + 1] == '/';
            int n = lt + (close ? 2 : 1), e = n;
            while (e < end && (char.IsLetterOrDigit(s[e]) || s[e] is '-' or ':' or '_')) e++;
            var name = s[n..e].ToLowerInvariant();
            if (name.Contains(':')) name = name[(name.IndexOf(':') + 1)..];
            Add(lt, end, name, close ? 'c' : Voids.Contains(name) || s[Math.Max(lt, end - 2)] == '/' ? 'v' : 'o');
            at = end;
            if (!close && r[^1].Kind == 'o' && RawText.Contains(name))
            {
                int stop = s.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
                if (stop < 0) stop = s.Length;
                Add(at, stop, "", 'x');
                at = stop;
            }
        }
        return r;
    }

    static string Attr(string tag, string name) => Regex.Match(tag, $@"\s{name}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value : "";

    void Pair()
    {
        // which closing tag belongs to which opening one, by name
        var open = new Dictionary<string, Stack<int>>();
        for (int i = 0; i < _tokens.Count; i++)
        {
            var t = _tokens[i];
            if (t.Kind == 'o') { if (!open.TryGetValue(t.Name, out var s)) open[t.Name] = s = new(); s.Push(i); }
            else if (t.Kind == 'c' && open.TryGetValue(t.Name, out var s) && s.Count > 0) { int o = s.Pop(); _tokens[o].Match = i; t.Match = o; }
        }
        // an inline element counts as one only if nothing bigger begins or ends inside it
        var line = new List<int>();
        for (int i = 0; i < _tokens.Count; i++)
        {
            var t = _tokens[i];
            if (Skips(t)) { if (Whole(t)) { if (!InsideLine(t)) line.Clear(); i = t.Match; } else if (!InsideLine(t)) line.Clear(); continue; }
            if (t.Kind is 't' or 'x' || t.Kind == 'v' && t.Name is "br" or "img" or "wbr" or "input") continue;
            if (!InlineTags.Contains(t.Name) || t.Match < 0) { line.Clear(); continue; }
            if (t.Kind == 'o') { if (line.Count < 60) line.Add(i); else line.Clear(); continue; } // nobody nests that deep to be read
            int k = line.LastIndexOf(t.Match);
            if (k < 0) continue;
            if (k == line.Count - 1) { t.Inline = _tokens[t.Match].Inline = true; line.RemoveAt(k); } else line.RemoveRange(k, line.Count - k);
        }
    }

    static bool Skips(Token t) => t.Kind is 'o' or 'v' && (Skipped.Contains(t.Name) || t.Kind == 'o' && (Attr(t.Raw, "translate").Equals("no", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(Attr(t.Raw, "class"), @"\bnotranslate\b")));
    static bool Whole(Token t) => t.Kind == 'o' && t.Match >= 0;
    static bool InsideLine(Token t) => SkippedInline.Contains(t.Name) || InlineTags.Contains(t.Name);

    void Collect()
    {
        var pieces = new List<Piece>();
        var path = new List<Wrap>();
        var look = Look.None;
        void Close()
        {
            if (pieces.Count == 0) return;
            var slot = new Slot();
            _out.Add(slot);
            Segments.Add(new(pieces, r => slot.Text = r));
            pieces = [];
        }
        for (int i = 0; i < _tokens.Count; i++)
        {
            var t = _tokens[i];
            if (Skips(t))
            {
                int end = Whole(t) ? t.Match : i;
                var all = end == i ? t : new Token(string.Concat(_tokens[i..(end + 1)].Select(x => x.Raw)), t.Name, 'x');
                if (InsideLine(t)) pieces.Add(new("", look, all, t.Name is "svg" or "math" or "object" or "canvas" ? null : Entities.Decode(Regex.Replace(all.Raw, "<[^>]*>", "")).Trim())); else { Close(); _out.Add(all); }
                i = end;
                continue;
            }
            if (t.Kind == 'o' && t.Inline && Empty(i))
            {
                var all = _tokens[i..(t.Match + 1)];
                foreach (var x in all) if (x.Kind == 'o') Attributes(x);
                pieces.Add(new("", look, new Token("", t.Name, 'x') { All = all }));
                i = t.Match;
                continue;
            }
            if (t.Kind is 'o' or 'v') Attributes(t);
            if (t.Kind == 't')
            {
                var s = Regex.Replace(Entities.Decode(t.Raw), @"[ \t\r\n\f]+", " ");
                pieces.Add(new(s, look));
            }
            else if (t.Kind == 'v' && t.Name is "br" or "img" or "wbr" or "input") pieces.Add(new("", look, t));
            else if (t.Kind == 'x' && t.Raw.StartsWith("<!--", StringComparison.Ordinal) && pieces.Count > 0) pieces.Add(new("", look, t));
            else if (t.Inline)
            {
                if (t.Kind == 'o') path.Add(new(t, t.Name == "a")); else path.RemoveAt(path.Count - 1);
                look = new("", [.. path]);
            }
            else { Close(); _out.Add(t); }
        }
        Close();
    }

    /// <summary>An element with no words, which is there for its name or its looks: a link's target, an icon drawn by the style sheet.</summary>
    bool Empty(int i)
    {
        var t = _tokens[i];
        bool space = false;
        for (int k = i + 1; k < t.Match; k++)
        {
            var x = _tokens[k];
            if (x.Kind == 't' && string.IsNullOrWhiteSpace(Entities.Decode(x.Raw))) space = true;
            else if (x.Kind is not ('o' or 'c') ? !x.Raw.StartsWith("<!--", StringComparison.Ordinal) : !x.Inline || Skips(x)) return false;
        }
        // a space some editor put into a span is a space
        return !space || t.Name != "span" && Regex.IsMatch(t.Raw, @"\s(id|name|class)\s*=", RegexOptions.IgnoreCase);
    }

    static readonly Regex Shown = new(@"(\s(?:title|alt|placeholder|aria-label|label)\s*=\s*)(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);

    /// <summary>Attributes people read: tooltips, descriptions of pictures, hints in fields.</summary>
    void Attributes(Token t)
    {
        void One(string attribute, string value)
        {
            if (value.Trim().Length == 0) return;
            Segments.Add(Segment.Plain(Entities.Decode(value, true), now => t.Raw = Regex.Replace(t.Raw, $@"(\s{attribute}\s*=\s*)(?:""[^""]*""|'[^']*')", m => m.Groups[1].Value + "\"" + Esc(now).Replace("\"", "&quot;") + "\"", RegexOptions.IgnoreCase)));
        }
        foreach (Match m in Shown.Matches(t.Raw)) One(m.Groups[1].Value.Trim().TrimEnd('=').Trim(), m.Groups[2].Value + m.Groups[3].Value);
        if (t.Name == "meta" && Regex.IsMatch(Attr(t.Raw, "name") + Attr(t.Raw, "property"), @"^(description|(og|twitter):(title|description))$", RegexOptions.IgnoreCase)) One("content", Attr(t.Raw, "content"));
        if (t.Name == "input" && Attr(t.Raw, "type").ToLowerInvariant() is "submit" or "button" or "reset") One("value", Attr(t.Raw, "value"));
    }

    string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\u00A0", _xml ? "&#160;" : "&nbsp;");

    string Render(IReadOnlyList<Piece> pieces)
    {
        var sb = new StringBuilder();
        var open = new List<Token>();
        var used = new HashSet<Token>();
        void Cut(int to) { while (open.Count > to) { sb.Append("</").Append(Regex.Match(open[^1].Raw, @"^<([^\s/>]+)").Groups[1].Value).Append('>'); open.RemoveAt(open.Count - 1); } }
        foreach (var p in pieces)
        {
            int same = 0;
            while (same < open.Count && same < p.Look.Path.Count && ReferenceEquals(open[same], p.Look.Path[same].Source)) same++;
            Cut(same);
            foreach (var w in p.Look.Path.Skip(same))
            {
                var t = (Token)w.Source;
                sb.Append(used.Add(t) ? t.Raw : Regex.Replace(t.Raw, @"\s(id|name)\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", "", RegexOptions.IgnoreCase)); // an id only once
                open.Add(t);
            }
            if (p.Atom is Token a) sb.Append(a.Text); else sb.Append(Esc(p.Text));
        }
        Cut(0);
        return sb.ToString();
    }

    /// <param name="page">A whole page, which says what language and encoding it is in.</param>
    public string Finish(string to, bool page)
    {
        if (page)
        {
            bool charset = false;
            foreach (var t in _tokens)
            {
                if (t.Kind is not ('o' or 'v' or 'x')) continue;
                if (t.Name == "html")
                {
                    t.Raw = Set(t.Raw, "lang", to, always: true);
                    t.Raw = Set(t.Raw, "xml:lang", to, always: false);
                    t.Raw = Languages.Rtl(to) ? Set(t.Raw, "dir", "rtl", always: true) : Regex.Replace(t.Raw, @"\sdir\s*=\s*[""']?rtl[""']?", "", RegexOptions.IgnoreCase);
                }
                else if (t.Name == "body" && !Languages.Rtl(to)) t.Raw = Regex.Replace(t.Raw, @"\sdir\s*=\s*[""']?rtl[""']?", "", RegexOptions.IgnoreCase);
                else if (t.Name == "meta" && Regex.IsMatch(t.Raw, "charset", RegexOptions.IgnoreCase)) { charset = true; t.Raw = Regex.Replace(t.Raw, @"(charset\s*=\s*[""']?)[^\s""'/>;]+", "$1utf-8", RegexOptions.IgnoreCase); }
                else if (t.Kind == 'x' && t.Raw.StartsWith("<?xml", StringComparison.Ordinal)) t.Raw = Regex.Replace(t.Raw, @"(encoding\s*=\s*[""'])[^""']+", "$1utf-8");
            }
            if (!charset && !_xml && _tokens.FirstOrDefault(t => t is { Name: "head", Kind: 'o' }) is { } head) head.Raw += "<meta charset=\"utf-8\">";
        }
        return string.Concat(_out.Select(o => o is Token t ? t.Raw : Render(((Slot)o).Text)));
    }

    static string Set(string tag, string name, string value, bool always)
    {
        var rx = new Regex($@"(\s{name}\s*=\s*)(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase);
        return rx.IsMatch(tag) ? rx.Replace(tag, m => m.Groups[1].Value + "\"" + value + "\"", 1) : always ? Regex.Replace(tag, @"^<[^\s/>]+", m => m.Value + $" {name}=\"{value}\"") : tag;
    }

    /// <summary>By its byte order mark, by what the page says, or else guessed.</summary>
    public static string Decode(byte[] b)
    {
        if (b.Length > 256 << 20) throw new IOException(L.En("The document unpacks to more than it should"));
        var head = Encoding.Latin1.GetString(b, 0, Math.Min(b.Length, 4096));
        if (b is not ([0xEF, 0xBB, 0xBF, ..] or [0xFE, 0xFF, ..] or [0xFF, 0xFE, ..]) && Regex.Match(head, @"(?:charset|encoding)\s*=\s*[""']?([\w-]+)", RegexOptions.IgnoreCase) is { Success: true } m && !m.Groups[1].Value.StartsWith("utf-16", StringComparison.OrdinalIgnoreCase))
            try
            {
                var s = Entities.Named(m.Groups[1].Value).GetString(b);
                if (!s.Contains('\uFFFD')) return s;
            }
            catch (ArgumentException) { }
        return TextFiles.Decode(b);
    }
}

/// <summary>Character references and names of encodings the way browsers read them, which is more than <see cref="WebUtility"/> knows.</summary>
static class Entities
{
    static readonly Encoding Western;
    static Entities() { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); Western = Page(1252); }
    static Encoding Page(int code) => Encoding.GetEncoding(code);

    // these also count without their semicolon
    static readonly HashSet<string> Old = new("AElig AMP Aacute Acirc Agrave Aring Atilde Auml COPY Ccedil ETH Eacute Ecirc Egrave Euml GT Iacute Icirc Igrave Iuml LT Ntilde Oacute Ocirc Ograve Oslash Otilde Ouml QUOT REG THORN Uacute Ucirc Ugrave Uuml Yacute aacute acirc acute aelig agrave amp aring atilde auml brvbar ccedil cedil cent copy curren deg divide eacute ecirc egrave eth euml frac12 frac14 frac34 gt iacute icirc iexcl igrave iquest iuml laquo lt macr micro middot nbsp not ntilde oacute ocirc ograve ordf ordm oslash otilde ouml para plusmn pound quot raquo reg sect shy sup1 sup2 sup3 szlig thorn times uacute ucirc ugrave uml uuml yacute yen yuml".Split(' '), StringComparer.Ordinal);
    static readonly Regex Reference = new(@"&(?:#(?:[xX](?<h>[0-9a-fA-F]+)|(?<d>[0-9]+));?|(?<n>[a-zA-Z][a-zA-Z0-9]{0,40})(?<s>;?))", RegexOptions.CultureInvariant);

    /// <summary>What is no reference stays as it was typed.</summary>
    public static string Decode(string s, bool attribute = false) => !s.Contains('&') ? s : Reference.Replace(s, m =>
    {
        if (m.Groups["n"].Success)
        {
            var name = m.Groups["n"].Value;
            if (m.Groups["s"].Length > 0 && Markdig.Helpers.EntityHelper.DecodeEntity(name) is { } known) return known;
            for (int n = Math.Min(name.Length, 6); n > 1; n--)
                if (Old.Contains(name[..n]))
                {
                    // href-like "?a=1&copy=2"
                    if (attribute && (n < name.Length || m.Groups["s"].Length == 0 && m.Index + m.Length < s.Length && s[m.Index + m.Length] == '=')) return m.Value;
                    return Markdig.Helpers.EntityHelper.DecodeEntity(name.AsSpan(0, n)) + m.Value[(n + 1)..];
                }
            return m.Value;
        }
        bool hex = m.Groups["h"].Success;
        if (!int.TryParse(hex ? m.Groups["h"].Value : m.Groups["d"].Value, hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.None, null, out int c) || c is <= 0 or > 0x10FFFF or >= 0xD800 and < 0xE000) return "\uFFFD";
        return c is >= 128 and < 160 ? Western.GetString([(byte)c]) : char.ConvertFromUtf32(c);
    });

    /// <summary>"iso-8859-1" on a page has always meant windows-1252, and a few others their bigger relatives.</summary>
    public static Encoding Named(string name) => name.ToLowerInvariant() switch
    {
        "iso-8859-1" or "iso8859-1" or "iso_8859-1" or "iso88591" or "latin1" or "latin-1" or "l1" or "us-ascii" or "ascii" or "cp819" or "ansi_x3" or "x-cp1252" or "cp1252" => Western,
        "iso-8859-9" or "iso8859-9" or "iso_8859-9" or "latin5" or "l5" => Page(1254),
        "iso-8859-11" or "tis-620" => Page(874),
        "gb2312" or "gbk" or "x-gbk" => Page(54936),
        "ks_c_5601-1987" or "euc-kr" => Page(949),
        _ => Encoding.GetEncoding(name),
    };
}

sealed class PageText : Translatable
{
    readonly Markup _page;

    public PageText(string path)
    {
        var s = Markup.Decode(File.ReadAllBytes(path));
        _page = new(s, Kinds.Ext(path) == "xhtml" || s.TrimStart().StartsWith("<?xml", StringComparison.Ordinal));
        Segments.AddRange(_page.Segments);
    }

    public override void Save(string dst, string to, CancellationToken ct) => File.WriteAllText(dst, _page.Finish(to, true), new UTF8Encoding(false));
}

/// <summary>EPUB: chapters, the table of contents and the title.</summary>
sealed class BookText : ZipText
{
    readonly List<(string Name, Markup Page)> _pages = [];

    public BookText(string path) : base(path) { }

    protected override void Load(CancellationToken ct)
    {
        if (Zip.GetEntry("META-INF/rights.xml") != null) throw new IOException(L.En("This book is copy-protected"));
        var opfPath = Xml("META-INF/container.xml")?.Descendants().FirstOrDefault(x => x.Name.LocalName == "rootfile").A("full-path") ?? "";
        if (Zip.GetEntry(opfPath) == null || Part(opfPath) is not { } opf) throw new IOException(L.En("This book is damaged"));
        // fonts may be scrambled, chapters may not
        var locked = Xml("META-INF/encryption.xml")?.Descendants().Where(e => e.Name.LocalName == "CipherReference").Select(e => Uri.UnescapeDataString(e.A("URI"))).ToHashSet() ?? [];
        foreach (var t in opf.One("metadata").K("title").Concat(opf.One("metadata").K("description")).ToList()) Segments.Add(Segment.Plain(t.Value, v => t.Value = v));
        foreach (var i in opf.One("manifest").K("item"))
        {
            var name = Docs.Resolve(opfPath, i.A("href"));
            var type = i.A("media-type");
            if (type is not ("application/xhtml+xml" or "text/html" or "application/x-dtbncx+xml") || Zip.GetEntry(name) == null || _pages.Any(p => p.Name == name)) continue;
            if (locked.Contains(name)) throw new IOException(L.En("This book is copy-protected"));
            if (type.Contains("ncx"))
            {
                foreach (var t in Part(name)?.Descendants().Where(e => e.Name.LocalName == "text").ToList() ?? []) Segments.Add(Segment.Plain(t.Value.Trim(), v => t.Value = v));
                continue;
            }
            var page = new Markup(Markup.Decode(Page(name)!), true);
            _pages.Add((name, page));
            Segments.AddRange(page.Segments);
        }
        if (_pages.Count == 0) throw new IOException(L.En("This book is damaged"));
        _opf = opf;
    }

    XElement _opf = null!;

    public override void Save(string dst, string to, CancellationToken ct)
    {
        foreach (var l in _opf.One("metadata").K("language")) l.Value = to;
        if (_opf.One("spine") is { } spine) if (Languages.Rtl(to)) spine.SetAttributeValue("page-progression-direction", "rtl"); else spine.Attribute("page-progression-direction")?.Remove();
        foreach (var (name, page) in _pages) Raw[name] = new UTF8Encoding(false).GetBytes(page.Finish(to, true));
        Write(dst, ct);
    }
}

/// <summary>Markdown: the paragraphs change, everything around them stays as it was typed. Not code, addresses or front matter.</summary>
sealed class MarkdownText : Translatable
{
    readonly string _s;
    readonly Encoding _enc;
    readonly List<(int From, int To, Func<string, string> Text)> _changes = [];

    /// <summary>What opens and closes a bold, a link …, as typed.</summary>
    sealed record Pair(string Open, string Close);

    public MarkdownText(string path)
    {
        var b = File.ReadAllBytes(path);
        var enc = TextFiles.Detect(b, out int bom);
        _s = enc.GetString(b, bom, b.Length - bom);
        _enc = new UTF8Encoding(bom > 0);
        var doc = Markdig.Markdown.Parse(_s, new MarkdownPipelineBuilder().UseYamlFrontMatter().UsePipeTables().UseGridTables().UseEmphasisExtras().UseFootnotes().UseTaskLists().UseAutoLinks().UseMathematics().UseDefinitionLists().UsePreciseSourceLocation().Build());
        // a table drawn with + and | is a picture made of letters: other words don't fit into it
        var drawn = doc.Descendants<Markdig.Extensions.Tables.Table>().Where(t => t.Span.Start >= 0 && t.Span.Start < _s.Length && Regex.IsMatch(_s.AsSpan(t.Span.Start, Math.Min(200, _s.Length - t.Span.Start)), @"^\W*?\+[-=:]+\+")).ToHashSet<Block>();
        if (drawn.Count > 0) Notes.Add(L.N(drawn.Count, "{0} table drawn with + and - left as it was", "{0} tables drawn with + and - left as they were"));
        foreach (var block in doc.Descendants<LeafBlock>())
        {
            if (drawn.Count > 0 && Within(block)) continue;
            if (block is HtmlBlock html && html.Span is { Start: >= 0, Length: > 0 } at && at.End < _s.Length)
            {
                var m = new Markup(_s[at.Start..(at.End + 1)], false);
                Segments.AddRange(m.Segments);
                _changes.Add((at.Start, at.End + 1, to => m.Finish(to, false)));
            }
            else if (block.Inline?.FirstChild is { } first)
            {
                // the arrow back from a footnote is Markdig's own and nowhere in the text
                var last = block.Inline.LastChild!;
                while (Back(last) && last.PreviousSibling is { } l) last = l;
                Paragraph(block, first, last);
            }
        }

        static bool Back(Inline i) => i is Markdig.Extensions.Footnotes.FootnoteLink { IsBackLink: true };

        bool Within(Block b)
        {
            for (Block? p = b; p != null; p = p.Parent) if (drawn.Contains(p)) return true;
            return false;
        }
    }

    void Paragraph(LeafBlock block, Inline first, Inline last)
    {
        int from = first.Span.Start, end = last.Span.End + 1;
        if (from < 0 || end <= from || end > _s.Length) return;
        var pieces = new List<Piece>();
        // "## Heading {#its-name}": what other places refer to
        if (block is HeadingBlock && Regex.Match(_s[from..end], @"\s*(?<!\\)\{:?\s*[#.][^{}\n]*\}\s*$") is { Success: true, Index: > 0 } name) end = from + name.Index;
        int stop = end;
        if (!Walk(block.Inline!, [], from, last.Span.End + 1) || pieces.Count == 0) return;
        // the spaces around a table cell are in its span but not in its text
        while (from < end && _s[from] == ' ') from++;
        while (end > from && _s[end - 1] == ' ') end--;
        bool table = block.Parent is Markdig.Extensions.Tables.TableCell;
        string now = _s[from..end];
        // what the author had to escape has a meaning somewhere: \$5, \~\~
        var marks = string.Concat(Regex.Matches(now, @"\\([$~^=+])").Select(m => m.Groups[1].Value).Distinct());
        Segments.Add(new(pieces, r => now = Render(r, table, block is ParagraphBlock, marks).Trim(' ')));
        _changes.Add((from, end, _ => now));

        bool Walk(ContainerInline box, List<Wrap> path, int a, int z)
        {
            var look = new Look("", [.. path]);
            foreach (var i in box)
            {
                int s = i.Span.Start, e = i.Span.End + 1;
                if (i is Markdig.Extensions.Footnotes.FootnoteLink { IsBackLink: true }) continue;
                if (s < a || e < s || e > z) return false; // Markdig lost its place: leave the paragraph alone
                if (s >= stop) break;
                switch (i)
                {
                    case LiteralInline l:
                        var words = l.Content.ToString();
                        if (e > stop) words = words[..Math.Max(0, words.Length - (e - stop))];
                        int at = 0;
                        foreach (Match m in Regex.Matches(words, @"\{:?\s*[#.][\w-][^{}\n]*\}")) { pieces.Add(new(words[at..m.Index], look)); pieces.Add(new("", look, m.Value)); at = m.Index + m.Length; }
                        pieces.Add(new(words[at..], look));
                        break;
                    case HtmlEntityInline h: pieces.Add(new(h.Transcoded.ToString(), look)); break;
                    case LineBreakInline { IsHard: false }: pieces.Add(new(" ", look)); break;
                    case LineBreakInline: pieces.Add(new("", look, _s[s..e].Contains('\\') ? "\\\n" : "  \n")); break;
                    case LinkInline { IsImage: false, IsAutoLink: false } or EmphasisInline when ((ContainerInline)i).FirstChild is { } c && ((ContainerInline)i).LastChild is { } d && c.Span.Start > s && d.Span.End + 1 < e:
                        var close = _s[(d.Span.End + 1)..e];
                        // [words] and [words][] find their address by the words: those stay behind as its name
                        if (i is LinkInline && close is "]" or "][]") close = "][" + Regex.Replace(_s[c.Span.Start..(d.Span.End + 1)], @"\s*\n[\s>]*", " ") + "]";
                        path.Add(new(new Pair(_s[s..c.Span.Start], close), i is LinkInline));
                        if (!Walk((ContainerInline)i, path, s, e)) return false;
                        path.RemoveAt(path.Count - 1);
                        break;
                    default: pieces.Add(new("", look, _s[s..e], (i as CodeInline)?.Content)); break;
                }
            }
            return true;
        }
    }

    static string Render(IReadOnlyList<Piece> pieces, bool table, bool paragraph, string marks)
    {
        var sb = new StringBuilder();
        var open = new List<Pair>();
        // "** bold**" isn't bold: a space goes outside the marks
        void Cut(int to)
        {
            int spaces = 0;
            while (open.Count > to) { while (sb.Length > 0 && sb[^1] == ' ') { sb.Length--; spaces++; } sb.Append(open[^1].Close); open.RemoveAt(open.Count - 1); }
            if (spaces > 0) sb.Append(' ');
        }
        foreach (var p in pieces)
        {
            int same = 0;
            while (same < open.Count && same < p.Look.Path.Count && ReferenceEquals(open[same], p.Look.Path[same].Source)) same++;
            Cut(same);
            var text = p.Atom as string ?? Esc(p.Text, table, marks);
            if (p.Look.Path.Count > same && text.StartsWith(' ')) { sb.Append(' '); text = text.TrimStart(); }
            foreach (var w in p.Look.Path.Skip(same)) { open.Add((Pair)w.Source); sb.Append(open[^1].Open); }
            sb.Append(text);
        }
        Cut(0);
        var s = sb.ToString();
        return paragraph && Regex.Match(s, @"^(#{1,6}(?=\s)|[-+](?=\s)|>|\d{1,9}(?=[.)]\s))") is { Success: true } m ? char.IsDigit(s[0]) ? s.Insert(m.Length, "\\") : "\\" + s : s;
    }

    /// <summary>Only what would turn into markup.</summary>
    static string Esc(string s, bool table, string marks)
    {
        s = Regex.Replace(s, @"\\(?=[!-/:-@\[-`{-~])|[*`\[\]]|<(?=[a-zA-Z/!?])|(?<![\p{L}\p{N}])_(?=\S)|(?<=\S)_(?![\p{L}\p{N}])|&(?=#?\w+;)", m => "\\" + m.Value);
        foreach (char c in marks) s = s.Replace(c.ToString(), "\\" + c);
        return table ? s.Replace("|", "\\|") : s;
    }

    public override void Save(string dst, string to, CancellationToken ct)
    {
        var sb = new StringBuilder();
        int at = 0;
        foreach (var (from, end, text) in _changes.OrderBy(c => c.From))
        {
            if (from < at) continue; // a block inside one already written
            sb.Append(_s, at, from - at).Append(text(to));
            at = end;
        }
        File.WriteAllText(dst, sb.Append(_s, at, _s.Length - at).ToString(), _enc);
    }
}

/// <summary>Plain text: paragraph by paragraph. Lines broken by hand at a fixed width are joined first and broken again after.</summary>
sealed class PlainText : Translatable
{
    readonly List<Func<string>> _out = [];
    readonly string _eol;
    readonly bool _bom;
    string _to = "";

    public PlainText(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length > 64 << 20) throw new IOException(L.En("This text is too big to translate in one go"));
        if (TextFiles.IsBinary(b)) throw new InvalidDataException(L.En("This isn't a text file"));
        var enc = TextFiles.Detect(b, out int bom);
        _bom = bom > 0;
        var s = enc.GetString(b, bom, b.Length - bom);
        _eol = s.Contains("\r\n") ? "\r\n" : "\n";
        var lines = s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length;)
        {
            int e = i;
            while (e < lines.Length && lines[e].Trim().Length > 0) e++;
            if (e == i) { var blank = lines[i++]; _out.Add(() => blank); continue; }
            var part = lines[i..e];
            i = e;
            int width = part.Max(l => l.Length);
            // all but the last line reach nearly to the edge, and the next word wouldn't have fitted
            bool wrapped = part.Length > 1 && width is >= 45 and <= 120 && part.Skip(1).All(l => !Lead.Match(l).Groups[1].Success)
                && Enumerable.Range(0, part.Length - 1).All(k => part[k].TrimEnd().Length + 1 + part[k + 1].TrimStart().Split(' ')[0].Length > width - 3);
            if (wrapped) Line(string.Join(" ", part.Select((l, k) => k == 0 ? l.TrimEnd() : l.Trim())), width, part[1][..(part[1].Length - part[1].TrimStart().Length)]);
            else foreach (var l in part) Line(l, 0, "");
        }
    }

    // "  - ", "12) ", "> ": stays in front
    static readonly Regex Lead = new(@"^\s*(?:([-*•–—>]+|\d{1,3}[.)]|[a-zа-я][.)])\s+)?", RegexOptions.CultureInvariant);

    void Line(string line, int width, string indent)
    {
        var lead = Lead.Match(line).Value;
        var text = line[lead.Length..];
        var tail = text[text.TrimEnd().Length..];
        text = text.TrimEnd();
        Segments.Add(Segment.Plain(text, t => text = t));
        _out.Add(() => width == 0 ? lead + text + tail : Wrap(lead + text, width, indent));
    }

    string Wrap(string s, int width, string indent)
    {
        if (Languages.Unspaced(_to)) return s;
        var sb = new StringBuilder();
        int col = 0;
        foreach (var w in s.Split(' '))
        {
            if (col > 0 && col + 1 + w.Length > width) { sb.Append('\n').Append(indent); col = indent.Length; }
            else if (sb.Length > 0) { sb.Append(' '); col++; }
            sb.Append(w);
            col += w.Length;
        }
        return sb.ToString();
    }

    public override void Save(string dst, string to, CancellationToken ct)
    {
        _to = to;
        File.WriteAllText(dst, string.Join("\n", _out.Select(o => o())).Replace("\n", _eol), new UTF8Encoding(_bom));
    }
}

/// <summary>Subtitles and lyrics: the words alone. Numbers, times, positions, styles and comments aren't even read.</summary>
sealed class SubtitleText : Translatable
{
    readonly List<string> _lines;
    readonly string _eol, _ext;
    readonly bool _bom;
    /// <summary>What goes in place of a line; null drops it.</summary>
    readonly Dictionary<int, Func<string, string?>> _new = [];

    static readonly Regex Tag = new(@"<(/?)([a-zA-Z]+)[^<>]*>|<[\d:.]+>|\{[^{}]*\}|\\h", RegexOptions.CultureInvariant);

    public SubtitleText(string path)
    {
        _ext = Kinds.Ext(path);
        var b = File.ReadAllBytes(path);
        if (b.Length > 64 << 20) throw new IOException(L.En("This text is too big to translate in one go"));
        var enc = TextFiles.Detect(b, out int bom);
        _bom = bom > 0;
        var s = enc.GetString(b, bom, b.Length - bom);
        _eol = s.Contains("\r\n") ? "\r\n" : "\n";
        _lines = [.. s.Replace("\r\n", "\n").Split('\n')];
        int found = 0;
        if (_ext is "ass" or "ssa")
        {
            int comma = 9, text = 9;
            bool events = false;
            for (int i = 0; i < _lines.Count; i++)
            {
                var l = _lines[i];
                if (l.StartsWith('[')) events = l.StartsWith("[Events]", StringComparison.OrdinalIgnoreCase);
                if (!events) continue;
                if (l.StartsWith("Format:", StringComparison.OrdinalIgnoreCase)) { var f = l[7..].Split(',').Select(x => x.Trim().ToLowerInvariant()).ToList(); text = f.IndexOf("text"); comma = text < 0 ? 9 : text; }
                if (!l.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
                int at = 0;
                for (int c = 0; c < comma && at >= 0; c++) at = l.IndexOf(',', at) + 1 is > 0 and var n ? n : -1;
                if (at < 0 || Regex.IsMatch(l[at..], @"\\p[1-9]")) continue; // a drawing
                int row = i;
                var head = l[..at];
                Cue([.. Regex.Split(l[at..], @"\\[Nn]")], "\\N", t => _new[row] = to => head + t(to));
                found++;
            }
        }
        else if (_ext == "lrc")
        {
            for (int i = 0; i < _lines.Count; i++)
                if (Regex.Match(_lines[i], @"^((?:\[\d+:\d+(?:[.:]\d+)?\]\s*)+)(.+)$") is { Success: true } m) { int row = i; Cue([m.Groups[2].Value], " ", t => _new[row] = to => m.Groups[1].Value + t(to)); found++; }
        }
        else
            for (int i = 0; i < _lines.Count; i++)
            {
                if (!Regex.IsMatch(_lines[i], @"^\s*(\d+:)?\d+:\d+[.,]\d+\s*-->")) continue;
                int from = i + 1, end = from;
                while (end < _lines.Count && _lines[end].Trim().Length > 0) end++;
                found++;
                if (end > from) Cue(_lines[from..end], "\n", t => { _new[from] = t; for (int k = from + 1; k < end; k++) _new[k] = _ => null; });
                i = end - 1;
            }
        if (found == 0) throw new InvalidDataException(L.En("No subtitles found in {0}", Path.GetFileName(path)));
    }

    void Cue(List<string> lines, string br, Action<Func<string, string>> keep)
    {
        // two people talking, a line each: two texts. Otherwise the lines are one sentence.
        bool talk = lines.Count > 1 && lines.Count(l => Regex.IsMatch(Tag.Replace(l, ""), @"^\s*[-–—]\s?\S")) > 1;
        var groups = talk ? lines.Select(l => new List<string> { l }).ToList() : [lines];
        var texts = new string[groups.Count];
        for (int g = 0; g < groups.Count; g++)
        {
            int k = g;
            var s = string.Join("\n", groups[g].Select(l => l.TrimEnd()));
            texts[g] = s.Replace("\n", br);
            var pieces = new List<Piece>();
            var path = new List<Wrap>();
            int at = 0;
            void Text(string t) { t = t.Replace('\n', ' '); if (t.Length > 0) pieces.Add(new(t, new("", [.. path]))); }
            if (talk && Regex.Match(s, @"^\s*[-–—]\s*") is { Success: true } dash) { pieces.Add(new("", Look.None, dash.Value)); at = dash.Length; }
            foreach (Match m in Tag.Matches(s, at))
            {
                Text(s[at..m.Index]);
                at = m.Index + m.Length;
                var name = m.Groups[2].Value;
                if (m.Groups[1].Length > 0 && path.Count > 0 && ((string[])path[^1].Source)[1] == $"</{name}>") path.RemoveAt(path.Count - 1);
                else if (m.Groups[1].Length == 0 && name.Length > 0 && s.IndexOf($"</{name}>", at, StringComparison.Ordinal) > 0) path.Add(new(new[] { m.Value, $"</{name}>" }));
                else pieces.Add(new("", new("", [.. path]), m.Value));
            }
            Text(s[at..]);
            int rows = groups[g].Count, widest = groups[g].Max(l => Tag.Replace(l, "").Length);
            Segments.Add(new(pieces, r =>
            {
                var sb = new StringBuilder();
                var open = new List<string[]>();
                void Cut(int to) { while (open.Count > to) { sb.Append(open[^1][1]); open.RemoveAt(open.Count - 1); } }
                foreach (var p in r)
                {
                    int same = 0;
                    while (same < open.Count && same < p.Look.Path.Count && ReferenceEquals(open[same], p.Look.Path[same].Source)) same++;
                    Cut(same);
                    foreach (var w in p.Look.Path.Skip(same)) { open.Add((string[])w.Source); sb.Append(open[^1][0]); }
                    sb.Append(p.Atom as string ?? p.Text);
                }
                Cut(0);
                texts[k] = Break(sb.ToString(), rows, Math.Max(42, widest), br);
            }));
        }
        keep(_ => string.Join(br, texts));
    }

    /// <summary>In as many lines as there were, or more when they would get too long, about equally wide.</summary>
    static string Break(string s, int rows, int max, string br)
    {
        if (br == " ") return s;
        int len = Tag.Replace(s, "").Length;
        int want = len <= Math.Min(max, 42) ? 1 : Math.Max(rows, (int)Math.Ceiling(len / (double)max));
        if (want <= 1) return s;
        var words = Regex.Matches(s, @"(?:<[^<>]*>|\{[^{}]*\}|[^\s<{]|[<{])+").Select(m => m.Value).ToList();
        if (words.Count < 2) return s;
        var sb = new StringBuilder();
        int row = 1, seen = 0;
        foreach (var w in words)
        {
            int n = Tag.Replace(w, "").Length;
            if (sb.Length > 0)
            {
                // the break nearest to an even share
                bool cut = row < want && seen + n / 2 >= len * row / (double)want;
                sb.Append(cut ? br : " ");
                if (cut) row++;
                seen++;
            }
            sb.Append(w);
            seen += n;
        }
        return sb.ToString();
    }

    public override void Save(string dst, string to, CancellationToken ct)
    {
        var r = new List<string>();
        for (int i = 0; i < _lines.Count; i++) if (!_new.TryGetValue(i, out var f)) r.Add(_lines[i]); else if (f(to) is { } s) r.Add(s);
        File.WriteAllText(dst, string.Join("\n", r).Replace("\n", _eol), new UTF8Encoding(_bom || _ext == "srt"));
    }
}
