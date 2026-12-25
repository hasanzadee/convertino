using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Convertino.Services;

/// <summary>A worksheet for printing, its rows one at a time: as one tree, 400,000 cells take about a gigabyte.</summary>
static class SheetStream
{
    const long MaxPart = 256L << 20; // as in Docs.Entry

    static XmlReader? Open(ZipArchive z, string part)
    {
        if (Docs.Find(z, part) is not { } e) return null;
        if (e.Length > MaxPart) throw new IOException(L.En("The document unpacks to more than it should"));
        return XmlReader.Create(e.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxPart, CloseInput = true });
    }

    /// <summary>Everything about the sheet but its rows (columns, merged cells, drawings …). Null when there is no such part.</summary>
    public static XElement? Frame(ZipArchive z, string part)
    {
        using var r = Open(z, part);
        if (r == null) return null;
        r.MoveToContent();
        if (r.NodeType != XmlNodeType.Element) return null;
        var root = new XElement(XName.Get(r.LocalName, r.NamespaceURI));
        while (r.MoveToNextAttribute()) root.Add(new XAttribute(r.Prefix == "xmlns" ? XNamespace.Xmlns + r.LocalName : r.Name == "xmlns" ? "xmlns" : XName.Get(r.LocalName, r.NamespaceURI), r.Value));
        r.MoveToElement();
        if (r.IsEmptyElement) return root;
        r.Read();
        while (!r.EOF && r.Depth > 0)
        {
            if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }
            if (r.LocalName == "sheetData") { Skip(r); continue; }
            root.Add(XNode.ReadFrom(r));
        }
        return root;
    }

    /// <summary>To the element after this one, looking how deep it goes: the rows are read as trees next.</summary>
    static void Skip(XmlReader r)
    {
        int depth = r.Depth;
        bool empty = r.IsEmptyElement;
        while (r.Read() && !empty && r.Depth > depth) if (r.Depth > 220) throw new IOException(L.En("The document is nested too deeply"));
        if (!empty && !r.EOF) r.Read(); // past the end tag
    }

    public static IEnumerable<XElement> Rows(ZipArchive z, string part)
    {
        using var r = Open(z, part);
        if (r == null) yield break;
        while (r.Read() && !(r.NodeType == XmlNodeType.Element && r.LocalName == "sheetData")) { }
        if (r.EOF || r.IsEmptyElement) yield break;
        int depth = r.Depth;
        r.Read();
        while (!r.EOF && r.Depth > depth)
            if (r.NodeType == XmlNodeType.Element && r.LocalName == "row") yield return (XElement)XNode.ReadFrom(r);
            else r.Read();
    }
}
