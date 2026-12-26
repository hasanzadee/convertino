using System.IO;
using System.IO.Compression;
using System.Xml;
using MiniExcelLibs;

namespace Convertino.Services;

// what a workbook hides: whoever asks a question about it sees the open part only, and has to be told of the rest
public static partial class Sheets
{
    /// <summary>What isn't shown in a workbook when it is opened in Excel. Filtered rows count: they are out of sight too.</summary>
    public sealed class Hidden
    {
        public List<string> Sheets { get; } = [];
        public Dictionary<string, HashSet<int>> Rows { get; } = [];
        public Dictionary<string, List<(int From, int To)>> Columns { get; } = [];

        /// <summary>"sheet “Costs”, 14 rows, 2 columns", or "" when nothing is hidden.</summary>
        public string Said
        {
            get
            {
                int rows = Rows.Values.Sum(r => r.Count), cols = Columns.Values.Sum(c => c.Sum(x => Math.Min(x.To, 16384) - x.From + 1));
                var all = new List<string>();
                if (Sheets.Count > 0) all.Add(L.N(Sheets.Count, "{0} sheet ({1})", "{0} sheets ({1})", string.Join(", ", Sheets.Take(5).Select(s => s.Length > 40 ? s[..40] + "…" : s)) + (Sheets.Count > 5 ? "…" : "")));
                if (rows > 0) all.Add(L.N(rows, "{0} row", "{0} rows"));
                if (cols > 0) all.Add(L.N(cols, "{0} column", "{0} columns"));
                return string.Join(", ", all);
            }
        }
    }

    public static Hidden HiddenIn(string path)
    {
        var h = new Hidden();
        if (Kinds.Ext(path) is not ("xlsx" or "xlsm")) return h;
        const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", Strict = "http://purl.oclc.org/ooxml/officeDocument/relationships";
        using var zip = ZipFile.OpenRead(path);
        XmlReader? Part(string name) => zip.GetEntry(name) is { } e ? XmlReader.Create(e.Open(), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true, MaxCharactersInDocument = 1L << 31 }) : null;
        var targets = new Dictionary<string, string>();
        using (var r = Part("xl/_rels/workbook.xml.rels"))
            while (r?.Read() == true)
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "Relationship" && r.GetAttribute("Id") is { } id && r.GetAttribute("Target") is { } to) targets[id] = to.StartsWith('/') ? to[1..] : "xl/" + to;
        var sheets = new List<(string Name, string Part)>();
        using (var r = Part("xl/workbook.xml"))
            while (r?.Read() == true)
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "sheet" && r.GetAttribute("name") is { } name)
                {
                    if (r.GetAttribute("state") is "hidden" or "veryHidden") { h.Sheets.Add(name); continue; }
                    if ((r.GetAttribute("id", Rel) ?? r.GetAttribute("id", Strict)) is { } id && targets.TryGetValue(id, out var part)) sheets.Add((name, part));
                }
        static bool On(string? v) => v is "1" or "true";
        static bool None(string? v) => v != null && double.TryParse(v, System.Globalization.NumberStyles.Float, Inv, out double d) && d == 0;
        foreach (var (name, part) in sheets)
        {
            using var r = Part(part);
            int row = 0;
            while (r?.Read() == true)
            {
                if (r.NodeType != XmlNodeType.Element) continue;
                if (r.LocalName == "col" && (On(r.GetAttribute("hidden")) || None(r.GetAttribute("width"))) && int.TryParse(r.GetAttribute("min"), out int from) && int.TryParse(r.GetAttribute("max"), out int to) && from >= 1 && to >= from)
                {
                    if (!h.Columns.TryGetValue(name, out var c)) h.Columns[name] = c = [];
                    c.Add((from, to));
                }
                else if (r.LocalName == "row")
                {
                    row = int.TryParse(r.GetAttribute("r"), out int n) ? n : row + 1;
                    if (!On(r.GetAttribute("hidden")) && !None(r.GetAttribute("ht"))) continue;
                    if (!h.Rows.TryGetValue(name, out var rows)) h.Rows[name] = rows = [];
                    rows.Add(row);
                }
            }
        }
        return h;
    }

    /// <summary>The rows of each sheet with the numbers Excel shows for them, without what is hidden.</summary>
    public static IEnumerable<(string Name, List<(int No, object?[] Cells)> Rows)> Numbered(string path, Hidden? without)
    {
        if (Kinds.Ext(path) == "csv") { var g = ReadCsv(path); yield return (g.Name, [.. g.Rows.Select((r, i) => (i + 1, r))]); yield break; }
        foreach (var name in MiniExcel.GetSheetNames(path))
        {
            if (without?.Sheets.Contains(name) == true) continue;
            var skip = without?.Rows.GetValueOrDefault(name);
            var cols = without?.Columns.GetValueOrDefault(name);
            var rows = new List<(int, object?[])>();
            int no = 0;
            foreach (IDictionary<string, object?> r in MiniExcel.Query(path, useHeaderRow: false, sheetName: name))
            {
                no++;
                if (skip?.Contains(no) == true) continue;
                var cells = cols == null ? r.Values.ToArray() : [.. r.Values.Where((_, i) => !cols.Any(c => i + 1 >= c.From && i + 1 <= c.To))];
                if (cells.Any(c => c != null && Text(c).Length > 0)) rows.Add((no, cells));
            }
            yield return (name, rows);
        }
    }
}
