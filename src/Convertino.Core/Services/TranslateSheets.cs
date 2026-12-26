using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Convertino.Services;

/// <summary>
/// Sheets that carry their texts in the cells (what many exports write). As a tree, 700,000 cells are 2 GB of memory; so they are
/// read as a stream, one cell at a time, and written the same way on save. Cells that say the same in the same look share one text.
/// </summary>
sealed partial class SheetsText
{
    // the cell's own XML → the text element that is translated for all like it
    readonly Dictionary<string, XElement> _inline = new(StringComparer.Ordinal);
    // a sheet, and where its array formulas put their answers
    readonly Dictionary<string, List<(int Left, int Top, int Right, int Bottom)>> _streamed = new(StringComparer.Ordinal);

    static XmlReader Reader(Stream s) => XmlReader.Create(new Tokens(s), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CloseInput = true });

    /// <summary>
    /// One cell as a tree. Excel lets it hold 32,767 characters, each at most a run of its own look; one that goes far beyond is
    /// there to fill the memory.
    /// </summary>
    static XElement OneCell(XmlReader r)
    {
        int parts = 0, chars = 0;
        void Count(int length) { if (++parts > 1_000_000 || (chars += length) > 16_000_000) throw TooMuch(); }
        XElement? top = null, at = null;
        var buf = new char[4096];
        do
        {
            switch (r.NodeType)
            {
                case XmlNodeType.Element:
                    Count(0);
                    var e = new XElement(XName.Get(r.LocalName, r.NamespaceURI));
                    bool empty = r.IsEmptyElement;
                    while (r.MoveToNextAttribute())
                    {
                        Count(r.Value.Length);
                        e.Add(new XAttribute(r.Prefix.Length == 0 && r.LocalName == "xmlns" ? "xmlns" : XName.Get(r.LocalName, r.NamespaceURI), r.Value));
                    }
                    at?.Add(e);
                    top ??= e;
                    if (r.Depth > 220 + 10) throw TooMuch();
                    if (!empty) at = e; else if (at == null) { r.Read(); return e; }
                    break;
                case XmlNodeType.EndElement:
                    if (at!.IsEmpty) at.Add(""); // <t></t> stays that
                    at = at.Parent;
                    if (at == null) { r.Read(); return top!; }
                    break;
                case XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    var text = new StringBuilder();
                    for (int n; (n = r.ReadValueChunk(buf, 0, buf.Length)) > 0;) { Count(n); text.Append(buf, 0, n); }
                    at!.Add(new XText(text.ToString()));
                    break;
                case XmlNodeType.CDATA: Count(r.Value.Length); at!.Add(new XCData(r.Value)); break;
                case XmlNodeType.Comment: Count(r.Value.Length); at!.Add(new XComment(r.Value)); break;
                case XmlNodeType.ProcessingInstruction: Count(r.Value.Length); at!.Add(new XProcessingInstruction(r.Name, r.Value)); break;
            }
        }
        while (r.Read());
        throw new XmlException();
    }

    /// <summary>
    /// The reader holds a tag, a text or a comment in memory whole, so none may go on for ever: 64 MB from one "&lt;" to the next, or to
    /// the end of a comment, CDATA or instruction, where that sign means nothing. Zeros are skipped, which makes UTF-16 look the same.
    /// </summary>
    sealed class Tokens(Stream inner) : Stream
    {
        const long Most = 64L << 20;
        long _run;
        int _state; // 0 anywhere, 1 after "<", 2 after "<!", 3 in one that ends with _end
        byte _end, _a, _b;

        public override int Read(byte[] b, int at, int n) => Read(b.AsSpan(at, n));
        public override int Read(Span<byte> b)
        {
            int n = inner.Read(b);
            for (int i = 0; i < n; i++)
            {
                if (_state == 0)
                {
                    int k = b[i..n].IndexOf((byte)'<');
                    if (k < 0) { _run += n - i; break; }
                    if (_run + k > Most) throw TooMuch();
                    (i, _run, _state) = (i + k, 0, 1);
                    continue;
                }
                byte c = b[i];
                _run++;
                if (c == 0) continue;
                if (_state == 1) (_state, _end) = c == '!' ? (2, (byte)0) : c == '?' ? (3, c) : (0, (byte)0);
                else if (_state == 2) (_state, _end) = c == '-' ? (3, c) : c == '[' ? (3, (byte)']') : (0, (byte)0);
                else if (c == '>' && _b == _end && (_end == '?' || _a == _end)) (_state, _run) = (0, 0);
                (_a, _b) = (_b, c);
            }
            return _run > Most ? throw TooMuch() : n;
        }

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

    /// <summary>The texts of one sheet, in the order of its cells.</summary>
    void Inline(string name, List<(int Left, int Top, int Right, int Bottom)> spills, CancellationToken ct)
    {
        _streamed[name] = spills;
        using var r = Reader(Open(name)!);
        r.Read();
        for (int n = 0; !r.EOF;)
        {
            if (!(r.NodeType == XmlNodeType.Element && r.LocalName is "c" or "is") || Plain(r)) { r.Read(); continue; }
            if ((++n & 4095) == 0) ct.ThrowIfCancellationRequested();
            var e = OneCell(r);
            Typed(e, spills);
            foreach (var s in e.DescendantsAndSelf().Where(x => x.Name.LocalName == "is"))
            {
                var key = Key(s);
                if (_inline.ContainsKey(key)) { foreach (var t in _shared.GetValueOrDefault(key) ?? []) t.Times++; continue; }
                var own = new XElement(s);
                _inline[key] = own;
                Spend(600 + 6L * key.Length);
                int before = Segments.Count;
                Cell(own);
                if (Segments.Count > before) _shared[key] = Segments.GetRange(before, Segments.Count - before);
            }
        }
    }

    readonly Dictionary<string, List<Segment>> _shared = new(StringComparer.Ordinal);

    static string Key(XElement s) => s.ToString(SaveOptions.DisableFormatting);

    /// <summary>A number, a formula's cell or a shared text: nothing in it to look at.</summary>
    static bool Plain(XmlReader r) => r.LocalName == "c" && (r.IsEmptyElement || r.GetAttribute("t") is not ("str" or "inlineStr") and var t && t is null or "n" or "s" or "b" or "e" or "d");

    /// <summary>
    /// t="str" without a formula is typed text too, the way some programs write it: made an inline string, which it is
    /// (not where an array formula puts its answers: only its first cell carries the formula).
    /// </summary>
    static void Typed(XElement c, List<(int Left, int Top, int Right, int Bottom)> spills)
    {
        if (c.Name.LocalName != "c" || c.A("t") != "str" || c.One("f") != null || c.One("v") is not { } v || spills.Count > 2000) return;
        var at = Area(c.A("r"));
        if (spills.Any(s => at.Left >= s.Left && at.Left <= s.Right && at.Top >= s.Top && at.Top <= s.Bottom)) return;
        var ns = c.Name.Namespace;
        c.SetAttributeValue("t", "inlineStr");
        v.ReplaceWith(new XElement(ns + "is", new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), v.Value)));
    }

    /// <summary>Everything as it was, only the texts are the translated ones.</summary>
    protected override Action<Stream>? Streamed(string name, CancellationToken ct) => !_streamed.TryGetValue(name, out var spills) ? null : o =>
    {
        using var r = Reader(Open(name)!);
        using var w = XmlWriter.Create(o, new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize });
        w.WriteStartDocument(true);
        int open = 0;
        r.Read();
        for (int n = 0; !r.EOF;)
        {
            if (r.NodeType == XmlNodeType.Element && r.LocalName is "c" or "is" && !Plain(r))
            {
                if ((++n & 4095) == 0) ct.ThrowIfCancellationRequested();
                var e = OneCell(r);
                Typed(e, spills);
                foreach (var s in e.DescendantsAndSelf().Where(x => x.Name.LocalName == "is").ToList())
                    if (_inline.TryGetValue(Key(s), out var now)) s.ReplaceNodes(now.Nodes());
                e.WriteTo(w);
                continue;
            }
            switch (r.NodeType)
            {
                case XmlNodeType.Element:
                    bool empty = r.IsEmptyElement;
                    w.WriteStartElement(r.Prefix, r.LocalName, r.NamespaceURI);
                    while (r.MoveToNextAttribute()) w.WriteAttributeString(r.Prefix, r.LocalName, r.NamespaceURI, r.Value);
                    if (empty) w.WriteEndElement(); else open++;
                    break;
                case XmlNodeType.EndElement: w.WriteFullEndElement(); open--; break;
                case XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when open > 0: w.WriteString(r.Value); break;
                case XmlNodeType.CDATA: w.WriteCData(r.Value); break;
                case XmlNodeType.Comment when open > 0: w.WriteComment(r.Value); break;
                case XmlNodeType.ProcessingInstruction when open > 0: w.WriteProcessingInstruction(r.Name, r.Value); break;
            }
            r.Read();
        }
    };
}
