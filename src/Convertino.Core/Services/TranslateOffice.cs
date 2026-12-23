using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Convertino.Services;

/// <summary>A file opened for translation: its paragraphs as segments that write themselves back, and the same file saved with them.</summary>
public abstract class Translatable : IDisposable
{
    public List<Segment> Segments { get; } = [];
    /// <summary>What the person should know about the result, translated.</summary>
    public List<string> Notes { get; } = [];
    /// <summary>Can it be written in this language? Asked before anything is translated.</summary>
    public virtual void Check(string to) { }
    public abstract void Save(string dst, string to, CancellationToken ct);
    public virtual void Dispose() { }
    /// <summary>Finds the texts. Apart from the constructor, so that a damaged file is closed again.</summary>
    protected virtual void Load(CancellationToken ct) { }
    /// <summary>Can the rest be copied, too? Asked before anything is translated, which may cost money.</summary>
    protected virtual void Verify(CancellationToken ct) { }

    static readonly string[] Known = ["docx", "docm", "dotx", "pptx", "pptm", "ppsx", "potx", "xlsx", "xlsm", "xltx", "odt", "ott", "ods", "ots", "odp", "otp", "html", "htm", "xhtml", "epub", "md", "markdown", "txt", "srt", "vtt", "ass", "ssa", "lrc", "pdf"];
    /// <summary>Can come back in the format it is in?</summary>
    public static bool Handles(string path) => Known.Contains(Kinds.Ext(path));

    public static Translatable Open(string path, CancellationToken ct)
    {
        var t = Make(path, ct);
        try { t.Load(ct); t.Verify(ct); return t; }
        catch { t.Dispose(); throw; }
    }

    static Translatable Make(string path, CancellationToken ct) => Kinds.Ext(path) switch
    {
        "docx" or "docm" or "dotx" => new WordText(path),
        "pptx" or "pptm" or "ppsx" or "potx" => new SlidesText(path),
        "xlsx" or "xlsm" or "xltx" => new SheetsText(path),
        "odt" or "ott" or "ods" or "ots" or "odp" or "otp" => new OdfText(path),
        "epub" => new BookText(path),
        "html" or "htm" or "xhtml" => new PageText(path),
        "md" or "markdown" => new MarkdownText(path),
        "srt" or "vtt" or "ass" or "ssa" or "lrc" => new SubtitleText(path),
        "pdf" => new PdfText(path, ct),
        _ => new PlainText(path),
    };
}

/// <summary>Documents that are a zip of XML: only the parts that were read are written anew, the rest is copied.</summary>
abstract class ZipText : Translatable
{
    protected readonly ZipArchive Zip;
    protected readonly Dictionary<string, XElement> Parts = new(StringComparer.Ordinal);
    protected readonly Dictionary<string, byte[]> Raw = new(StringComparer.Ordinal);
    readonly string _path;

    protected ZipText(string path)
    {
        _path = path;
        Zip = ZipFile.OpenRead(path);
    }

    static IOException TooMuch() => new(L.En("The document unpacks to more than it should"));

    // memory for the trees of all parts together: a share of what this computer has, since big tables are real, too
    long _room = Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes * 2 / 5, 1L << 30, 8L << 30);
    readonly HashSet<ZipArchiveEntry> _seen = [];
    bool _looked;

    /// <summary>By the zip's own list, before anything is unpacked. XML shrinks ten or thirty times; a hundred is nothing anyone wrote.</summary>
    void Look()
    {
        if (_looked) return;
        _looked = true;
        if (Zip.Entries.Count > 50_000) throw TooMuch();
        long all = 0, xml = 0, packed = 0;
        foreach (var e in Zip.Entries)
        {
            bool text = Kinds.Ext(e.FullName) is "xml" or "rels" or "xhtml" or "html" or "htm" or "ncx" or "opf" or "vml";
            all += e.Length;
            if (text) { xml += e.Length; packed += e.CompressedLength; }
            if (Bomb(e.Length, e.CompressedLength, text)) throw TooMuch();
        }
        if (all > 4L << 30 || Bomb(xml, packed, true)) throw TooMuch();
    }

    // a video may be big, but doesn't shrink a hundredfold either
    static bool Bomb(long size, long packed, bool text) => size > (text ? 32L : 256L) << 20 && size > 100 * Math.Max(1, packed);

    /// <summary>A part as a stream that stops where the zip's list says it ends: a list that lies is no document.</summary>
    protected Stream? Open(string name)
    {
        Look();
        if (Zip.GetEntry(name) is not { } e) return null;
        _seen.Add(e);
        return new Bounded(e.Open(), e.Length);
    }

    protected byte[]? Read(string name)
    {
        Look();
        var b = Docs.Entry(Zip, name);
        if (b != null) _room -= 2L * b.Length;
        if (_room < 0) throw TooMuch();
        return b;
    }

    protected XElement? Xml(string name) => Docs.Xml(Read(name), ref _room);
    /// <summary>The same for a page that isn't read as XML: its tags count.</summary>
    protected byte[]? Page(string name)
    {
        var b = Read(name);
        if ((_room -= 300L * (b?.AsSpan().Count((byte)'<') ?? 0)) < 0) throw TooMuch();
        return b;
    }

    protected override void Verify(CancellationToken ct)
    {
        Look();
        var buf = new byte[81920];
        foreach (var e in Zip.Entries)
        {
            // stored as it is, or read to its end already
            if (e.Length == e.CompressedLength || _seen.Contains(e) || Parts.ContainsKey(e.FullName)) continue;
            using var s = new Bounded(e.Open(), e.Length);
            while (s.Read(buf) > 0) ct.ThrowIfCancellationRequested();
        }
    }

    sealed class Bounded(Stream inner, long left) : Stream
    {
        public override int Read(byte[] b, int at, int n) => Read(b.AsSpan(at, n));
        public override int Read(Span<byte> b) { int n = inner.Read(b); return (left -= n) < 0 ? throw TooMuch() : n; }
        protected override void Dispose(bool all) { if (all) inner.Dispose(); base.Dispose(all); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long at, SeekOrigin from) => throw new NotSupportedException();
        public override void SetLength(long n) => throw new NotSupportedException();
        public override void Write(byte[] b, int at, int n) => throw new NotSupportedException();
    }

    public override void Dispose() => Zip.Dispose();

    protected IEnumerable<string> Names(string pattern) => Zip.Entries.Select(e => e.FullName).Where(n => Regex.IsMatch(n, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).Distinct();

    /// <summary>A part read for changing: it is written back on save.</summary>
    protected XElement? Part(string name)
    {
        if (Parts.TryGetValue(name, out var x)) return x;
        x = Xml(name);
        return x == null ? null : Parts[name] = x;
    }

    protected static byte[] Bytes(XElement root)
    {
        using var ms = new MemoryStream();
        using (var w = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize }))
        {
            w.WriteStartDocument(true);
            root.WriteTo(w);
        }
        return ms.ToArray();
    }

    protected void Write(string dst, CancellationToken ct)
    {
        using var file = new FileStream(dst, FileMode.Create, FileAccess.Write);
        using var z = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (var e in Zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var data = Raw.GetValueOrDefault(e.FullName) ?? (Parts.TryGetValue(e.FullName, out var x) ? Bytes(x) : null);
            // "mimetype" first and as it is: how readers recognise EPUB and OpenDocument
            bool plain = e.FullName == "mimetype" || data == null && e.CompressedLength >= e.Length;
            var n = z.CreateEntry(e.FullName, plain ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            n.LastWriteTime = e.LastWriteTime;
            using var o = n.Open();
            if (data != null) { o.Write(data); continue; }
            using var s = e.Open(); // measured in Verify
            s.CopyTo(o);
        }
        Log.Info($"translate: wrote {Path.GetFileName(_path)} again, {Parts.Count + Raw.Count} parts changed");
    }

    protected static bool Is(XElement e, params string[] names) => names.Contains(e.Name.LocalName);

    /// <summary>Pieces as nodes, neighbours in the same element inside one.</summary>
    protected static List<XNode> Nest(IReadOnlyList<Piece> pieces, Func<object, XElement> shell, Func<Piece, IEnumerable<XNode>> leaf)
    {
        var top = new List<XNode>();
        var open = new List<(object Source, XElement E)>();
        foreach (var p in pieces)
        {
            int same = 0;
            while (same < open.Count && same < p.Look.Path.Count && ReferenceEquals(open[same].Source, p.Look.Path[same].Source)) same++;
            open.RemoveRange(same, open.Count - same);
            foreach (var w in p.Look.Path.Skip(same))
            {
                var e = shell(w.Source);
                if (open.Count > 0) open[^1].E.Add(e); else top.Add(e);
                open.Add((w.Source, e));
            }
            foreach (var n in leaf(p)) if (open.Count > 0) open[^1].E.Add(n); else top.Add(n);
        }
        return top;
    }

    /// <summary>The element without its content.</summary>
    protected static XElement Shell(object source) { var e = (XElement)source; return new XElement(e.Name, e.Attributes()); }

    // ---------- DrawingML: slides, charts, SmartArt, text in shapes ----------

    static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    static readonly string[] RunNoise = ["lang", "altLang", "dirty", "err", "noProof", "smtClean", "kumimoji", "bmk"];

    /// <summary>Text body → its letters before translation.</summary>
    protected readonly Dictionary<XElement, int> Bodies = [];

    protected void Drawing(XElement root, Func<XElement, bool>? skip = null)
    {
        foreach (var p in root.Descendants(A + "p").Where(p => skip?.Invoke(p) != true).ToList())
        {
            var pieces = new List<Piece>();
            foreach (var c in p.Elements().ToList())
            {
                if (Is(c, "pPr", "endParaRPr")) continue;
                var pr = c.Element(A + "rPr");
                var key = pr == null ? "" : string.Concat(pr.Attributes().Where(a => !RunNoise.Contains(a.Name.LocalName)).OrderBy(a => a.Name.LocalName).Select(a => a.ToString())) + string.Concat(pr.Elements().Select(e => e.ToString(SaveOptions.DisableFormatting)));
                var look = new Look(key, [], pr, pr?.Elements().Any(e => e.Name.LocalName.StartsWith("hlink", StringComparison.Ordinal)) == true);
                if (c.Name != A + "r") { pieces.Add(new("", look, c)); continue; }
                var bits = (c.Element(A + "t")?.Value ?? "").Split('\t');
                for (int i = 0; i < bits.Length; i++)
                {
                    if (i > 0) pieces.Add(new("", look, Run(pr, "\t")));
                    if (bits[i].Length > 0) pieces.Add(new(bits[i], look));
                }
            }
            if (!TextTranslator.Worth(string.Concat(pieces.Select(x => x.Text)))) continue;
            if (p.Parent is { } body) Bodies[body] = Bodies.GetValueOrDefault(body) + pieces.Sum(x => x.Text.Length);
            foreach (var x in pieces) if (x.Atom is XElement { Parent: not null } e) e.Remove(); // a tab was cut out of its text and is nowhere yet
            Segments.Add(new(pieces, r =>
            {
                foreach (var old in p.Elements(A + "r").ToList()) old.Remove();
                var nodes = r.Select(x => x.Atom as XElement ?? Run((XElement?)x.Look.Data, x.Text));
                if (p.Element(A + "endParaRPr") is { } end) end.AddBeforeSelf(nodes); else p.Add(nodes);
            }));
        }
        static XElement Run(XElement? pr, string text)
        {
            if (pr != null) { pr = new XElement(pr); pr.Attribute("lang")?.Remove(); pr.Attribute("altLang")?.Remove(); pr.Attribute("err")?.Remove(); }
            return new XElement(A + "r", pr, new XElement(A + "t", text));
        }
    }

    protected static void Direction(XElement root, bool rtl)
    {
        foreach (var p in root.Descendants(A + "p"))
        {
            var pr = p.Element(A + "pPr");
            if (rtl && pr == null) p.AddFirst(pr = new XElement(A + "pPr"));
            if (pr == null) continue;
            if (!rtl) { pr.Attribute("rtl")?.Remove(); continue; }
            pr.SetAttributeValue("rtl", "1");
            if (pr.Attribute("algn") is null or { Value: "l" }) pr.SetAttributeValue("algn", "r");
        }
    }

    /// <summary>Titles and labels of charts. The names and categories shown are a copy of cells of the sheet inside.</summary>
    protected void Chart(XElement root)
    {
        Drawing(root);
        foreach (var v in root.Descendants().Where(e => e.Name.LocalName == "strCache").SelectMany(c => c.Descendants().Where(e => e.Name.LocalName == "v")).ToList())
            Segments.Add(Segment.Plain(v.Value, t => v.Value = t));
    }
}

/// <summary>Word: body, headers, footers, notes, comments, text boxes and charts.</summary>
sealed class WordText : ZipText
{
    static readonly XName Space = XNamespace.Xml + "space";
    readonly List<XElement> _text = [];

    public WordText(string path) : base(path) { }

    protected override void Load(CancellationToken ct)
    {
        foreach (var n in Names(@"^word/(document\d*|header\d*|footer\d*|footnotes|endnotes|comments)\.xml$").ToList())
        {
            if (Part(n) is not { } root) continue;
            _text.Add(root);
            Drawing(root); // first: once a paragraph is taken apart, what is drawn in it isn't in the tree
            foreach (var p in root.Descendants().Where(e => e.Name.LocalName == "p" && e.Name.NamespaceName.Contains("wordprocessingml")).ToList()) Host(p);
        }
        if (_text.Count == 0) throw new InvalidDataException(L.En("This Word document is damaged"));
        foreach (var n in Names(@"^word/charts/chart[^/]*\.xml$").ToList()) if (Part(n) is { } c) Chart(c);
        foreach (var n in Names(@"^word/diagrams/(data|drawing)[^/]*\.xml$").ToList()) if (Part(n) is { } d) Drawing(d);
    }

    enum Kind { Text, Atom, Wall, Host, Field }
    /// <param name="Node">What it was made from: a run, or the whole element.</param>
    sealed record Item(Kind Kind, XElement Node, Look Look, string Text = "", XElement? Child = null);
    /// <summary>A link made of field codes: the runs that open and close it.</summary>
    sealed record FieldLink(List<XElement> Begin, List<XElement> End);

    static bool Marks(XElement run) => run.Elements().Any(e => Is(e, "fldChar", "instrText", "delInstrText"));

    /// <summary>A paragraph, or an element inside one that has to be done by itself.</summary>
    void Host(XElement host)
    {
        List<XElement> front = [], back = [], gone = [];
        var items = new List<Item>();
        Flatten(host, []);
        items = Fields(items);
        foreach (var i in items.Where(i => i.Kind == Kind.Host).ToList()) Host(i.Node);
        if (!TextTranslator.Worth(string.Concat(items.Select(i => i.Text)))) return;

        var ns = host.Name.Namespace;
        // take it apart: what stays is put back in order, with a stand-in for every stretch of text
        foreach (var c in host.Elements().Where(c => !Is(c, "pPr", "sdtPr")).ToList()) c.Remove();
        host.Add(front);
        var pieces = new List<Piece>();
        void Close()
        {
            if (pieces.Count == 0) return;
            var place = new XElement(ns + "r");
            host.Add(place);
            Segments.Add(new(pieces, r => place.ReplaceWith(Build(r, ns))));
            pieces = [];
        }
        foreach (var i in items)
            switch (i.Kind)
            {
                case Kind.Text: pieces.Add(new(i.Text, i.Look)); break;
                case Kind.Atom: pieces.Add(new("", i.Look, i.Child == null ? Loose(i.Node) : Alone(i))); break;
                default: Close(); host.Add(Path(i.Look, i.Child == null ? Loose(i.Node) : Alone(i))); break;
            }
        Close();
        host.Add(back);

        // a wall inside a link stays in a copy of the link
        static XElement Path(Look l, XElement n) { for (int k = l.Path.Count - 1; k >= 0; k--) if (l.Path[k].Source is XElement e) n = new XElement(e.Name, e.Attributes(), n); return n; }

        void Flatten(XElement parent, List<Wrap> path)
        {
            foreach (var c in parent.Elements().ToList())
                switch (c.Name.LocalName)
                {
                    case "pPr" or "sdtPr" or "sdtEndPr" or "smartTagPr" or "customXmlPr" or "proofErr": break;
                    case "r" when Marks(c): items.Add(new(Kind.Field, c, new("", path))); break;
                    case "r": Run(c, path); break;
                    case "hyperlink" or "ins" or "moveTo":
                        if (c.Descendants().Any(e => Is(e, "tab", "ptab", "fldChar", "sdt"))) items.Add(new(Kind.Host, c, new("", path)));
                        else Flatten(c, [.. path, new(c, c.Name.LocalName == "hyperlink")]);
                        break;
                    case "smartTag" or "customXml" or "dir" or "bdo": Flatten(c, path); break;
                    case "sdt": items.Add(new(Kind.Wall, c, new("", path))); if (c.One("sdtContent") is { } inner && !inner.Elements().Any(e => Is(e, "p", "tbl"))) Host(inner); break;
                    case "bookmarkStart" or "commentRangeStart" or "permStart" or "moveToRangeStart" or "moveFromRangeStart": front.Add(c); break;
                    case "bookmarkEnd" or "commentRangeEnd" or "permEnd" or "moveToRangeEnd" or "moveFromRangeEnd": back.Add(c); break;
                    default: items.Add(new(Kind.Atom, c, new("", path))); break;
                }
        }

        void Run(XElement r, List<Wrap> path)
        {
            var pr = r.One("rPr");
            var look = new Look(KeyOf(pr), path, pr);
            foreach (var c in r.Elements())
                switch (c.Name.LocalName)
                {
                    case "rPr" or "lastRenderedPageBreak" or "softHyphen": break;
                    case "t": if (c.Value.Length > 0) items.Add(new(Kind.Text, r, look, c.Value)); break;
                    case "noBreakHyphen": items.Add(new(Kind.Text, r, look, "\u2011")); break;
                    case "tab" or "ptab": items.Add(new(Kind.Wall, r, look, "", c)); break;
                    case "br" when c.A("type") is "page" or "column": items.Add(new(Kind.Wall, r, look, "", c)); break;
                    default: items.Add(new(Kind.Atom, r, look, "", c)); break;
                }
        }
    }

    /// <summary>Taken out of its place, so that it is moved and not copied: a text box inside may hold paragraphs of its own.</summary>
    static XElement Loose(XElement e) { if (e.Parent != null) e.Remove(); return e; }
    static XElement Alone(Item i) => new(i.Node.Name, i.Look.Data is XElement pr ? new XElement(pr) : null, Loose(i.Child!));

    static readonly string[] Noise = ["lang", "noProof", "webHidden", "snapToGrid", "spacing", "w", "kern", "szCs", "bCs", "iCs", "rPrChange"];
    static string KeyOf(XElement? pr) => pr == null ? "" : string.Concat(pr.Elements().Where(e => !Noise.Contains(e.Name.LocalName)).OrderBy(e => e.Name.LocalName, StringComparer.Ordinal)
        .Select(e => e.Name.LocalName + "(" + string.Join(",", e.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName != "hint").Select(a => a.Name.LocalName + "=" + a.Value)) + ")"));

    /// <summary>A whole field is one thing (a page number, a date); a link made of field codes keeps its text; half a field, as in a table of contents, stays where it is.</summary>
    static List<Item> Fields(List<Item> all)
    {
        var r = new List<Item>();
        static string? Mark(Item i) => i.Kind == Kind.Field ? i.Node.Elements().Where(e => Is(e, "fldChar")).Select(e => e.A("fldCharType")).FirstOrDefault() ?? "code" : null;
        for (int i = 0; i < all.Count; i++)
        {
            if (Mark(all[i]) is not { } m) { r.Add(all[i]); continue; }
            int end = -1, split = -1, depth = 0;
            if (m == "begin")
                for (int k = i; k < all.Count && end < 0; k++)
                {
                    var x = Mark(all[k]);
                    // several marks in one run count together
                    if (all[k].Kind == Kind.Field) foreach (var f in all[k].Node.Elements().Where(e => Is(e, "fldChar")))
                        depth += f.A("fldCharType") switch { "begin" => 1, "end" => -1, _ => 0 };
                    if (x == "separate" && depth == 1 && split < 0) split = k;
                    if (depth == 0) end = k;
                }
            if (end < 0) { r.Add(all[i] with { Kind = Kind.Wall }); continue; }
            var part = all[i..(end + 1)];
            var code = string.Concat(part.Take(split < 0 ? part.Count : split - i).SelectMany(p => p.Node.Elements().Where(e => Is(e, "instrText"))).Select(e => e.Value)).Trim();
            if (code.StartsWith("HYPERLINK", StringComparison.OrdinalIgnoreCase) && split > 0 && all[(split + 1)..end].All(p => p.Kind is Kind.Text or Kind.Atom))
            {
                var link = new FieldLink([.. part.Take(split - i + 1).Select(p => p.Node).Distinct()], [all[end].Node]);
                foreach (var p in all[(split + 1)..end]) r.Add(p with { Look = p.Look with { Path = [.. p.Look.Path, new(link, true)] } });
            }
            else if (part.Any(p => p.Kind is Kind.Wall or Kind.Host)) r.AddRange(part.Select(p => p.Kind == Kind.Host ? p : p with { Kind = Kind.Wall, Child = null, Text = "" }).DistinctBy(p => p.Node));
            else
            {
                r.Add(new(Kind.Atom, new XElement("field").With(part.Select(p => p.Node).Distinct().ToList()), all[i].Look));
            }
            i = end;
        }
        return r;
    }

    static List<XNode> Build(IReadOnlyList<Piece> pieces, XNamespace ns)
    {
        var used = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var nodes = Nest(pieces, s => s is FieldLink f ? new XElement("link", new XAttribute("n", used.Add(f) ? "1" : "2")) { }.With(f) : Shell(s), p => p.Atom != null ? [(XElement)p.Atom] : [Run(p)]);
        return [.. nodes.SelectMany(Open)];

        XElement Run(Piece p)
        {
            var pr = p.Look.Data is XElement x ? new XElement(x) : null;
            pr?.One("lang")?.Remove();
            return new(ns + "r", pr, new XElement(ns + "t", new XAttribute(Space, "preserve"), p.Text));
        }

        // our own boxes give up what is in them
        static IEnumerable<XNode> Open(XNode n)
        {
            if (n is not XElement e) return [n];
            if (e.Name == "field") return e.Annotation<List<XElement>>()!.Select(Loose);
            if (e.Name == "link") { var f = e.Annotation<FieldLink>()!; return [.. f.Begin.Select(b => new XElement(b)), .. e.Nodes().ToList().SelectMany(Open), .. f.End.Select(b => new XElement(b))]; }
            foreach (var c in e.Elements().Where(c => c.Name == "field" || c.Name == "link").ToList()) c.ReplaceWith(Open(c));
            return [e];
        }
    }

    public override void Save(string dst, string to, CancellationToken ct)
    {
        bool rtl = Languages.Rtl(to);
        foreach (var root in _text) Turn(root, rtl);
        foreach (var x in Parts.Values) Direction(x, rtl);
        // what the spelling checker goes by
        if (Part("word/styles.xml") is { } styles)
        {
            foreach (var l in styles.Descendants().Where(e => e.Name.LocalName == "lang").ToList())
            {
                if (l.Parent?.Parent?.Name.LocalName != "rPrDefault") { l.Remove(); continue; }
                l.SetAttributeValue(l.Name.Namespace + (rtl ? "bidi" : to.StartsWith("zh") || to is "ja" or "ko" ? "eastAsia" : "val"), to);
            }
        }
        Write(dst, ct);
    }

    static readonly string[] AfterBidi = ["adjustRightInd", "snapToGrid", "spacing", "ind", "contextualSpacing", "mirrorIndents", "suppressOverlap", "jc", "textDirection", "textAlignment", "textboxTightWrap", "outlineLvl", "divId", "cnfStyle", "rPr", "sectPr", "pPrChange"];
    static readonly string[] AfterRtl = ["cs", "em", "lang", "eastAsianLayout", "specVanish", "oMath", "rPrChange"];

    /// <summary>Paragraphs, runs and tables that read from the right, or no longer do.</summary>
    static void Turn(XElement root, bool rtl)
    {
        if (!rtl) { root.Descendants().Where(e => e.Name.NamespaceName.Contains("wordprocessingml") && Is(e, "bidi", "rtl", "bidiVisual")).Remove(); return; }
        foreach (var e in root.Descendants().Where(e => e.Name.NamespaceName.Contains("wordprocessingml") && Is(e, "p", "r", "tblPr")).ToList())
        {
            var ns = e.Name.Namespace;
            if (e.Name.LocalName == "tblPr") { if (e.One("bidiVisual") == null) { var at = e.One("tblpPr") ?? e.One("tblStyle"); var v = new XElement(ns + "bidiVisual"); if (at != null) at.AddAfterSelf(v); else e.AddFirst(v); } continue; }
            var (prop, flag, after) = e.Name.LocalName == "p" ? ("pPr", "bidi", AfterBidi) : ("rPr", "rtl", AfterRtl);
            var pr = e.One(prop);
            if (pr == null) e.AddFirst(pr = new XElement(ns + prop));
            if (pr.One(flag) != null) continue;
            if (pr.Elements().FirstOrDefault(x => after.Contains(x.Name.LocalName)) is { } next) next.AddBeforeSelf(new XElement(ns + flag)); else pr.Add(new XElement(ns + flag));
        }
    }
}

static class XmlExtra
{
    public static XElement With(this XElement e, object note) { e.AddAnnotation(note); return e; }
}

/// <summary>PowerPoint: slides, notes, charts, SmartArt, and what masters say outside their placeholders.</summary>
sealed class SlidesText : ZipText
{
    public SlidesText(string path) : base(path) { }

    protected override void Load(CancellationToken ct)
    {
        var slides = Names(@"^ppt/slides/slide\d+\.xml$").OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).ToList();
        if (slides.Count == 0) throw new InvalidDataException(L.En("This presentation is damaged or has no slides"));
        foreach (var n in slides.Concat(Names(@"^ppt/(notesSlides/[^/]+|diagrams/(data|drawing)[^/]*)\.xml$"))) if (Part(n) is { } x) Drawing(x);
        // "Click to edit Master title style" is a prompt; a slogan beside it is on every slide
        foreach (var n in Names(@"^ppt/(slideMasters|slideLayouts)/[^/]+\.xml$").ToList())
            if (Part(n) is { } x) Drawing(x, p => p.Ancestors().FirstOrDefault(a => Is(a, "sp")) is not { } sp || sp.One("nvSpPr", "nvPr", "ph") != null);
        foreach (var n in Names(@"^ppt/charts/chart[^/]*\.xml$").ToList()) if (Part(n) is { } x) Chart(x);
    }

    public override void Save(string dst, string to, CancellationToken ct)
    {
        foreach (var x in Parts.Values) Direction(x, Languages.Rtl(to));
        foreach (var (body, before) in Bodies) Shrink(body, before);
        Write(dst, ct);
    }

    /// <summary>Longer than it was and no room left: smaller letters, the way PowerPoint itself does it (and undoes it, once there's room).</summary>
    static void Shrink(XElement body, int before)
    {
        if (body.One("bodyPr") is not { } pr || pr.One("spAutoFit") != null) return;
        var a = pr.Name.Namespace;
        var runs = body.Descendants().Where(e => e.Name.LocalName == "t").ToList();
        double after = runs.Sum(t => t.Value.Length), grown = after / Math.Max(1, before);
        if (grown < 1.12) return;
        var fit = pr.One("normAutofit");
        double had = fit != null && int.TryParse(fit.A("fontScale").TrimEnd('%'), out int s) ? s / 100_000.0 : 1;
        double scale = had < 1 ? had / Math.Sqrt(grown) : 1;
        var ext = body.Parent.One("spPr", "xfrm", "ext");
        if (ext != null && double.TryParse(ext.A("cx"), out var w) && double.TryParse(ext.A("cy"), out var h) && w > 0 && h > 0)
        {
            // letters about half as wide as high, lines 1.2 apart, 0.1 inch of margin
            double size = runs.Select(t => double.TryParse(t.Parent.One("rPr").A("sz"), out var z) ? z / 100 : 18).DefaultIfEmpty(18).Max(), wide = Math.Max(10, (w - 183_000) / 12700), high = Math.Max(10, (h - 91_000) / 12700);
            double Need(double k) => body.K("p").Sum(p => Math.Max(1, Math.Ceiling(string.Concat(p.Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value)).Length * size * k * .52 / wide))) * size * k * 1.2;
            scale = 1;
            while (scale > .5 && Need(scale) > high) scale -= .05;
        }
        else if (fit == null) return;
        if (scale > .97) return;
        pr.Elements().Where(e => Is(e, "normAutofit", "noAutofit")).Remove();
        var auto = new XElement(a + "normAutofit", new XAttribute("fontScale", (int)(Math.Clamp(scale, .5, 1) * 100) * 1000), new XAttribute("lnSpcReduction", 10000));
        if (pr.One("prstTxWarp") is { } warp) warp.AddAfterSelf(auto); else pr.AddFirst(auto);
    }
}

/// <summary>Excel: text cells, comments, text in shapes and charts. Never a formula, a number, or a text a formula looks for.</summary>
sealed class SheetsText : ZipText
{
    readonly HashSet<string> _fixed = new(StringComparer.CurrentCultureIgnoreCase);
    // several cells may say the same, each with a text of its own or in another look
    readonly Dictionary<string, List<(XElement Cell, XElement Was, string Now, bool Rich)>> _strings = new(StringComparer.Ordinal);

    public SheetsText(string path) : base(path) { }

    protected override void Load(CancellationToken ct)
    {
        var book = Xml("xl/workbook.xml") ?? throw new InvalidDataException(L.En("This Excel workbook is damaged"));
        foreach (var d in book.Descendants().Where(e => e.Name.LocalName == "definedName")) Formula(d.Value);
        var inline = new List<string>();
        foreach (var n in Names(@"^xl/worksheets/[^/]+\.xml$").ToList()) if (Scan(n)) inline.Add(n);
        foreach (var n in Names(@"^xl/(pivotCache/pivotCacheDefinition|tables/table)[^/]*\.xml$").ToList())
            if (Xml(n) is { } x)
                foreach (var e in x.Descendants())
                    if (Is(e, "cacheField")) _fixed.Add(e.A("name"));
                    else if (Is(e, "s") && e.A("v") is { Length: > 0 } v) _fixed.Add(v);
                    else if (Is(e, "calculatedColumnFormula", "totalsRowFormula")) Formula(e.Value);
                    else if (Is(e, "filter", "customFilter") && e.A("val") is { Length: > 0 } shown) _fixed.Add(shown.Trim('*'));

        if (Names("^xl/sharedStrings\\.xml$").FirstOrDefault() is { } shared && Part(shared) is { } all) foreach (var si in all.K("si").ToList()) Cell(si);
        foreach (var n in inline)
        {
            // t="str" without a formula is typed text too, the way some programs write it: made an inline string, which it is
            // (not where an array formula puts its answers: only its first cell carries the formula)
            var spills = Part(n)!.Descendants().Where(e => Is(e, "f") && e.A("ref").Length > 0 && e.A("t") is "array" or "dataTable").Select(e => Area(e.A("ref"))).Distinct().ToList();
            foreach (var c in Part(n)!.Descendants().Where(e => Is(e, "c") && e.A("t") == "str" && e.One("f") == null).ToList())
                if (spills.Count <= 2000 && c.One("v") is { } v && Area(c.A("r")) is var at && !spills.Any(s => at.Left >= s.Left && at.Left <= s.Right && at.Top >= s.Top && at.Top <= s.Bottom))
                {
                    var ns = c.Name.Namespace;
                    c.SetAttributeValue("t", "inlineStr");
                    v.ReplaceWith(new XElement(ns + "is", new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), v.Value)));
                }
            foreach (var s in Part(n)!.Descendants().Where(e => e.Name.LocalName == "is").ToList()) Cell(s);
        }
        foreach (var n in Names(@"^xl/comments[^/]*\.xml$|^xl/comments/[^/]+\.xml$").ToList()) if (Part(n) is { } x) foreach (var t in x.Descendants().Where(e => Is(e, "text")).ToList()) Cell(t);
        foreach (var n in Names(@"^xl/threadedComments/[^/]+\.xml$").ToList()) if (Part(n) is { } x) foreach (var t in x.Descendants().Where(e => Is(e, "text")).ToList()) Segments.Add(Segment.Plain(t.Value, v => t.Value = v));
        foreach (var n in Names(@"^xl/drawings/[^/]+\.xml$").ToList()) if (Part(n) is { } x) Drawing(x);
        foreach (var n in Names(@"^xl/charts/chart[^/]*\.xml$").ToList()) if (Part(n) is { } x) Chart(x);
    }

    /// <summary>"Paid" in =COUNTIF(B:B,"Paid"), and Price in =Sales[Price]: translated in the cells only, the formula would find nothing.</summary>
    void Formula(string f)
    {
        foreach (Match m in Regex.Matches(f, "\"((?:[^\"]|\"\")*)\"")) foreach (var s in m.Groups[1].Value.Replace("\"\"", "\"").Split(',').Append(m.Groups[1].Value)) _fixed.Add(s.Trim().TrimStart('=', '<', '>').Trim('*'));
        foreach (Match m in Regex.Matches(f, @"\[@?([^\[\]#]+)\]")) _fixed.Add(m.Groups[1].Value.TrimStart('@').Replace("'", ""));
    }

    /// <summary>"B2:C10" in numbers; a reference that can't be read covers everything, so nothing in it is touched.</summary>
    static (int Left, int Top, int Right, int Bottom) Area(string r)
    {
        var m = Regex.Match(r, @"^\$?([A-Z]{1,3})\$?(\d{1,7})(?::\$?([A-Z]{1,3})\$?(\d{1,7}))?$");
        if (!m.Success) return (0, 0, int.MaxValue, int.MaxValue);
        static int Column(string s) => s.Aggregate(0, (a, c) => a * 26 + c - 'A' + 1);
        int x = Column(m.Groups[1].Value), y = int.Parse(m.Groups[2].Value);
        return m.Groups[3].Success ? (x, y, Column(m.Groups[3].Value), int.Parse(m.Groups[4].Value)) : (x, y, x, y);
    }

    /// <summary>Formulas and filters of a sheet, read as a stream: sheets get big. True when it has texts of its own.</summary>
    bool Scan(string name)
    {
        using var r = XmlReader.Create(Open(name)!, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        bool own = false, inside = false, typed = false;
        while (r.Read())
        {
            if (r.Depth > 220) throw new IOException(L.En("The document is nested too deeply"));
            if (r.NodeType == XmlNodeType.Element)
            {
                inside = r.LocalName is "f" or "formula" or "formula1" or "formula2" && !r.IsEmptyElement;
                if (r.LocalName == "c") typed = r.GetAttribute("t") == "str";
                else if (r.LocalName == "f") typed = false;
                if (r.LocalName == "is" || typed && r.LocalName == "v") own = true;
                else if (r.LocalName is "filter" or "customFilter" && r.GetAttribute("val") is { } v) _fixed.Add(v.Trim('*'));
            }
            else if (r.NodeType == XmlNodeType.EndElement) inside = false;
            else if (inside && r.NodeType is XmlNodeType.Text or XmlNodeType.CDATA) Formula(r.Value);
        }
        return own;
    }

    void Cell(XElement si)
    {
        var ns = si.Name.Namespace;
        var pieces = new List<Piece>();
        foreach (var e in si.Elements())
            if (Is(e, "t")) pieces.Add(new(e.Value, Look.None));
            else if (Is(e, "r") && e.One("t") is { } t) { var pr = e.One("rPr"); pieces.Add(new(t.Value, new(pr?.ToString(SaveOptions.DisableFormatting) ?? "", [], pr))); }
        var text = string.Concat(pieces.Select(p => p.Text));
        if (!TextTranslator.Worth(text) || _fixed.Contains(text.Trim())) return;
        var was = new XElement(si);
        // each line of a cell is a paragraph
        var lines = new List<List<Piece>> { new() };
        foreach (var p in pieces)
        {
            var bits = p.Text.Split('\n');
            for (int i = 0; i < bits.Length; i++) { if (i > 0) lines.Add([]); if (bits[i].Length > 0) lines[^1].Add(p with { Text = bits[i] }); }
        }
        var done = new IReadOnlyList<Piece>[lines.Count];
        int left = lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            int k = i;
            Segments.Add(new(lines[i], r =>
            {
                done[k] = r;
                if (--left > 0) return;
                var all = done.SelectMany((d, j) => j == 0 ? d : d.Prepend(new Piece("\n", d.Count > 0 ? d[0].Look : Look.None))).ToList();
                si.Elements().Where(e => Is(e, "t", "r", "rPh", "phoneticPr")).Remove();
                bool rich = all.Any(p => p.Look.Data != null);
                XElement T(string s) => new(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), s);
                si.Add(rich ? all.Select(p => new XElement(ns + "r", p.Look.Data is XElement pr ? new XElement(pr) : null, T(p.Text))) : T(string.Concat(all.Select(p => p.Text))));
                if (!_strings.TryGetValue(Plain(text), out var same)) _strings[Plain(text)] = same = [];
                same.Add((si, was, string.Concat(all.Select(p => p.Text)), rich));
            }));
        }
    }

    /// <summary>A line break in a name is written _x000a_.</summary>
    static string Plain(string s) => Regex.Replace(s, "_x([0-9a-fA-F]{4})_", m => ((char)System.Convert.ToInt32(m.Groups[1].Value, 16)).ToString()).Replace("\r\n", "\n");

    public override void Save(string dst, string to, CancellationToken ct)
    {
        // a table's columns are named by their heading cells: both change, or neither when two would become the same.
        // Tables may share a heading, so what one of them can't have none gets, and the others are looked at again.
        var tables = Names(@"^xl/tables/table[^/]*\.xml$").Select(n => Part(n)!.Descendants().Where(e => Is(e, "tableColumn")).ToList()).ToList();
        var back = new HashSet<string>(StringComparer.Ordinal);
        string Now(string name) => !back.Contains(name) && _strings.TryGetValue(name, out var s) ? s.FirstOrDefault(x => x.Rich, s[0]).Now : name;
        for (int before = -1; before != back.Count;)
        {
            before = back.Count;
            foreach (var t in tables)
                foreach (var g in t.Select(c => Plain(c.A("name"))).GroupBy(Now, StringComparer.CurrentCultureIgnoreCase))
                    if (g.Count() > 1 || g.Key.Length > 255) back.UnionWith(g.Where(_strings.ContainsKey));
        }
        foreach (var c in tables.SelectMany(t => t))
        {
            var name = Plain(c.A("name"));
            if (_strings.TryGetValue(name, out var cells))
                foreach (var (cell, was, now, _) in cells)
                    if (back.Contains(name)) cell.ReplaceNodes(was.Nodes());
                    else if (now != Now(name)) cell.ReplaceNodes(new XElement(cell.Name.Namespace + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Now(name)));
            if (Now(name) != name) c.SetAttributeValue("name", Now(name).Replace("\n", "_x000a_"));
            if (c.Attribute("totalsRowLabel") is { } label && _strings.TryGetValue(Plain(label.Value), out var sum) && !back.Contains(Plain(label.Value))) label.Value = sum[0].Now;
        }
        // texts that formulas join together were worked out before
        if (Part("xl/workbook.xml") is { } book)
        {
            var calc = book.One("calcPr");
            // the order is part of the format
            if (calc == null) book.Elements().LastOrDefault(e => Is(e, "sheets", "functionGroups", "externalReferences", "definedNames"))?.AddAfterSelf(calc = new XElement(book.Name.Namespace + "calcPr"));
            calc?.SetAttributeValue("fullCalcOnLoad", "1");
        }
        Write(dst, ct);
    }
}

/// <summary>OpenDocument: text, sheets and slides share one way of writing paragraphs.</summary>
sealed class OdfText : ZipText
{
    readonly bool _sheet;
    readonly HashSet<string> _fixed = new(StringComparer.CurrentCultureIgnoreCase);

    public OdfText(string path) : base(path) => _sheet = Kinds.Ext(path) is "ods" or "ots";

    protected override void Load(CancellationToken ct)
    {
        if (Zip.GetEntry("META-INF/manifest.xml") != null && Xml("META-INF/manifest.xml")?.Descendants().Any(e => e.Name.LocalName == "encryption-data") == true) throw new IOException(L.En("This document has a password"));
        if (Part("content.xml") is not { } content) throw new InvalidDataException(L.En("This OpenDocument file is damaged"));
        if (_sheet)
            foreach (var a in content.Descendants().Attributes().Where(a => a.Name.LocalName is "formula" or "condition"))
                foreach (Match m in Regex.Matches(a.Value, "\"((?:[^\"]|\"\")*)\"")) _fixed.Add(m.Groups[1].Value.Replace("\"\"", "\""));
        foreach (var n in Names(@"^(content|styles|[^/]+/content)\.xml$").ToList())
            if (Part(n) is { } root)
                foreach (var p in root.Descendants().Where(e => Is(e, "p", "h") && e.Name.NamespaceName.EndsWith("text:1.0", StringComparison.Ordinal)).ToList()) Paragraph(p);
    }

    void Paragraph(XElement p)
    {
        if (p.Ancestors().Any(a => Is(a, "tracked-changes"))) return;
        var cell = _sheet ? p.Ancestors().FirstOrDefault(a => Is(a, "table-cell", "covered-table-cell")) : null;
        if (cell != null && p.Parent == cell && (cell.A("value-type") is not ("string" or "") || cell.A("formula").Length > 0 || _fixed.Contains(p.Value.Trim()))) return;
        var text = p.Name.Namespace;
        List<XElement> front = [], back = [];
        var groups = new List<object> { new List<Piece>() };
        bool any = false;
        Walk(p, []);
        if (!any) return;
        p.RemoveNodes();
        p.Add(front);
        foreach (var g in groups)
        {
            if (g is XElement wall) { p.Add(Free(wall)); continue; }
            var pieces = (List<Piece>)g;
            if (pieces.Count == 0) continue;
            foreach (var x in pieces) if (x.Atom is XElement e) Free(e);
            var place = new XElement("x");
            p.Add(place);
            Segments.Add(new(pieces, r => place.ReplaceWith(Nest(r, Shell, x => x.Atom != null ? [(XElement)x.Atom] : Spaced(x.Text)))));
        }
        p.Add(back);
        cell?.Attributes().Where(a => a.Name.LocalName == "string-value").Remove();

        static XElement Free(XElement e) { if (e.Parent != null) e.Remove(); return e; }

        void Walk(XElement parent, List<Wrap> path)
        {
            var look = new Look("", path);
            var now = (List<Piece>)groups[^1];
            foreach (var n in parent.Nodes().ToList())
            {
                now = (List<Piece>)groups[^1];
                if (n is XText t)
                {
                    var s = Regex.Replace(t.Value, @"[ \t\r\n]+", " ");
                    if (now.Count == 0 && path.Count == 0) s = s.TrimStart(' ');
                    if (s.Length > 0) { now.Add(new(s, look)); any |= s.Any(char.IsLetter); }
                }
                else if (n is XElement e)
                    switch (e.Name.LocalName)
                    {
                        case "span" or "a" or "meta" when !e.Descendants().Any(x => Is(x, "tab")): Walk(e, [.. path, new(e, e.Name.LocalName == "a")]); break;
                        case "s": now.Add(new(new string(' ', int.TryParse(e.A("c"), out int c) ? Math.Clamp(c, 1, 1000) : 1), look)); break;
                        case "tab": groups.Add(e); groups.Add(new List<Piece>()); break;
                        case "span" or "a":
                            // a tab inside: the element stays whole, its text is done on its own
                            groups.Add(e); groups.Add(new List<Piece>()); Paragraph(e); break;
                        case "soft-page-break": break;
                        case "bookmark" or "bookmark-start" or "reference-mark" or "reference-mark-start": front.Add(Free(e)); break;
                        case "bookmark-end" or "reference-mark-end": back.Add(Free(e)); break;
                        default: now.Add(new("", look, e)); break;
                    }
            }
        }

        // two spaces in a row, or one at the start, are written as an element
        IEnumerable<XNode> Spaced(string s)
        {
            int at = 0;
            foreach (Match m in Regex.Matches(s, "  +"))
            {
                if (m.Index + 1 > at) yield return new XText(s[at..(m.Index + 1)]);
                yield return new XElement(text + "s", new XAttribute(text + "c", m.Length - 1));
                at = m.Index + m.Length;
            }
            if (at < s.Length) yield return new XText(s[at..]);
        }
    }

    public override void Save(string dst, string to, CancellationToken ct)
    {
        bool rtl = Languages.Rtl(to);
        foreach (var x in Parts.Values)
            foreach (var p in x.Descendants().Where(e => Is(e, "text-properties", "paragraph-properties")).ToList())
            {
                bool basic = p.Parent?.Name.LocalName == "default-style";
                if (p.Name.LocalName == "text-properties")
                {
                    if (p.Attributes().FirstOrDefault(a => a.Name.LocalName == "language" && a.Name.NamespaceName.Contains("xsl-fo")) is not { } l) continue;
                    var c = p.Attribute(l.Name.Namespace + "country");
                    if (!basic) { l.Remove(); c?.Remove(); continue; }
                    l.Value = to.Split('-')[0];
                    if (c != null) c.Value = to is "zh-Hans" ? "CN" : to is "zh-Hant" ? "TW" : to.Split('-').ElementAtOrDefault(1) ?? "none";
                }
                else if (basic || rtl)
                {
                    XNamespace style = p.Name.Namespace;
                    if (rtl) p.SetAttributeValue(style + "writing-mode", "rl-tb");
                    else if (p.Attribute(style + "writing-mode")?.Value == "rl-tb") p.SetAttributeValue(style + "writing-mode", "lr-tb");
                }
            }
        Write(dst, ct);
    }
}
