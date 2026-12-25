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

    static XmlReader Reader(Stream s) => XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CloseInput = true });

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
            var e = (XElement)XNode.ReadFrom(r);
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
                var e = (XElement)XNode.ReadFrom(r);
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
