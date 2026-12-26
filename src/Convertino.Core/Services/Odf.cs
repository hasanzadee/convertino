using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Convertino.Services;

/// <summary>OpenDocument text, sheets and slides (ODT, ODS, ODP and their templates, zipped or flat) → HTML.</summary>
public static class Odf
{
    public static string ToHtml(string src)
    {
        XElement? content, styles = null;
        ZipArchive? z = null;
        try
        {
            if (Kinds.Ext(src).StartsWith('f')) content = Docs.Xml(File.ReadAllBytes(src));
            else
            {
                z = ZipFile.OpenRead(src);
                content = Docs.Xml(Docs.Entry(z, "content.xml"));
                styles = Docs.Xml(Docs.Entry(z, "styles.xml"));
            }
            if (content == null) throw new IOException(L.En("This document is damaged"));
            return new Reader(z, content, styles ?? content).Page(Path.GetFileNameWithoutExtension(src));
        }
        finally { z?.Dispose(); }
    }

    sealed class Reader(ZipArchive? z, XElement content, XElement styles)
    {
        readonly Dictionary<string, XElement> _st = new[] { styles, content }.SelectMany(r => r.Elements().Where(e => e.Name.LocalName is "styles" or "automatic-styles")).SelectMany(s => s.Elements())
            .Where(e => e.A("name").Length > 0).GroupBy(e => e.A("family") + "/" + e.A("name")).ToDictionary(g => g.Key, g => g.Last());

        public string Page(string name)
        {
            var layout = styles.Descendants().FirstOrDefault(e => e.Name.LocalName == "page-layout-properties");
            var body = content.One("body");
            if (body.One("presentation") is { } pr)
            {
                var master = styles.Descendants().FirstOrDefault(e => e.Name.LocalName == "master-page");
                layout = styles.Descendants().FirstOrDefault(e => e.Name.LocalName == "page-layout" && e.A("name") == master.A("page-layout-name")).One("page-layout-properties") ?? layout;
                string w = Len(layout.A("page-width"), "28cm"), h = Len(layout.A("page-height"), "21cm");
                var sb = new StringBuilder();
                foreach (var p in pr.K("page"))
                {
                    var bg = Style("drawing-page", p.A("style-name"), "drawing-page-properties");
                    sb.Append($"<div class=\"s\" style=\"{bg}\">{string.Concat(p.Elements().Select(e => Shape(e, 0)))}</div>");
                }
                return Docs.Shell(name, sb.ToString(), $".s{{position:relative;width:{w};height:{h};overflow:hidden;break-after:page}}.s:last-child{{break-after:auto}}p{{margin:0}}ul,ol{{margin:0;padding-left:1.2em}}li:has(>ul:only-child){{list-style:none}}li p{{margin:0!important;text-indent:0!important}}body{{font-size:18pt;line-height:1.2}}", $"size:{w} {h};margin:0");
            }
            string size = $"size:{Len(layout.A("page-width"), "21cm")} {Len(layout.A("page-height"), "29.7cm")};margin:{Len(layout.A("margin-top"), "2cm")} {Len(layout.A("margin-right"), "2cm")} {Len(layout.A("margin-bottom"), "2cm")} {Len(layout.A("margin-left"), "2cm")}";
            var kids = (body.One("text") ?? body.One("spreadsheet"))?.Elements() ?? [];
            bool sheets = body.One("spreadsheet") != null;
            var html = string.Concat(kids.Select(e => e.Name.LocalName == "table" && sheets ? $"<h4 class=\"sh\">{Html.Esc(e.A("name"))}</h4>{Block(e, 0)}" : Block(e, 0)));
            return Docs.Shell(name, html, "p{margin:0;min-height:1em}h1,h2,h3,h4{margin:.6em 0 .3em}table{border-collapse:collapse;width:100%}td{padding:2px 4px;vertical-align:top}li:has(>ul:only-child),li:has(>ol:only-child){list-style:none}ul,ol{padding-left:1.8em;margin:0}li p{margin:0!important;text-indent:0!important}" + (sheets ? "td{border:.5pt solid #ccc}.sh{break-before:page;color:#666;font-size:9pt;font-weight:normal}.sh:first-child{break-before:auto}body{font-size:10pt}" : ""),
                sheets ? "size:A4 landscape;margin:12mm" : size);
        }

        static string Len(string s, string or) => Regex.IsMatch(s, @"^-?[\d.]+(cm|mm|in|pt|px|%)$") ? s : or;

        string Style(string family, string name, string group)
        {
            var chain = new List<XElement>();
            for (int i = 0; i < 15 && _st.TryGetValue(family + "/" + name, out var s) && !chain.Contains(s); i++) { chain.Insert(0, s); name = s.A("parent-style-name"); }
            var sb = new StringBuilder();
            foreach (var s in chain)
            {
                foreach (var a in s.One(group)?.Attributes() ?? [])
                {
                    var v = a.Value;
                    if (v.Length > 60 || Regex.IsMatch(v, "[;{}<>\"\\\\]|url", RegexOptions.IgnoreCase)) continue;
                    sb.Append(a.Name.LocalName switch
                    {
                        "font-weight" or "font-style" or "color" or "background-color" or "margin-left" or "margin-right" or "margin-top" or "margin-bottom" or "text-indent" or "border" or "border-left" or "border-right" or "border-top" or "border-bottom" or "padding" or "line-height" or "vertical-align" or "letter-spacing" or "text-transform" => $"{a.Name.LocalName}:{v};",
                        "font-size" => $"font-size:{v};",
                        "font-name" or "font-family" => $"font-family:'{Regex.Replace(v, "[^\\w \\-]", "")}','Segoe UI',Arial,sans-serif;",
                        "text-align" => $"text-align:{(v == "end" ? "right" : v == "start" ? "left" : v)};",
                        "text-underline-style" when v != "none" => "text-decoration:underline;",
                        "text-line-through-style" when v != "none" => "text-decoration:line-through;",
                        "text-position" => v.StartsWith("super", StringComparison.Ordinal) ? "vertical-align:super;font-size:smaller;" : v.StartsWith("sub", StringComparison.Ordinal) ? "vertical-align:sub;font-size:smaller;" : "",
                        "break-before" when v == "page" => "break-before:page;",
                        "fill-color" when s.One(group).A("fill") is "solid" => $"background:{v};",
                        _ => "",
                    });
                }
            }
            return sb.ToString();
        }

        string Block(XElement e, int depth)
        {
            if (depth > 60) return "";
            string Many(XElement p) => string.Concat(p.Elements().Select(x => Block(x, depth + 1)));
            switch (e.Name.LocalName)
            {
                case "p": return $"<p style=\"{Para(e)}\">{Inline(e, depth)}</p>";
                case "h": { int l = Math.Clamp((int)Num(e.A("outline-level"), 1), 1, 6); return $"<h{l} style=\"{Para(e)}\">{Inline(e, depth)}</h{l}>"; }
                case "list":
                {
                    bool num = _st.TryGetValue("/" + e.A("style-name"), out var ls) && ls.Elements().FirstOrDefault()?.Name.LocalName == "list-level-style-number";
                    var t = num ? "ol" : "ul";
                    return $"<{t}>{string.Concat(e.Elements().Where(x => x.Name.LocalName is "list-item" or "list-header").Select(i => $"<li>{Many(i)}</li>"))}</{t}>";
                }
                case "table": return Table(e, depth);
                case "section" or "text-box" or "index-body" or "table-of-content" or "bibliography" or "alphabetical-index": return Many(e);
                case "frame" or "custom-shape" or "g": return Inline(new XElement("x", e), depth);
                default: return "";
            }
        }

        string Para(XElement e) => Style("paragraph", e.A("style-name"), "paragraph-properties") + Style("paragraph", e.A("style-name"), "text-properties");
        static double Num(string s, double or) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : or;

        string Inline(XElement p, int depth)
        {
            if (depth > 60) return "";
            var sb = new StringBuilder();
            foreach (var n in p.Nodes())
            {
                if (n is XText t) { sb.Append(Html.Esc(Regex.Replace(t.Value, @"\s+", " "))); continue; }
                if (n is not XElement e) continue;
                switch (e.Name.LocalName)
                {
                    case "span": sb.Append($"<span style=\"{Style("text", e.A("style-name"), "text-properties")}\">{Inline(e, depth + 1)}</span>"); break;
                    case "a": sb.Append(Regex.IsMatch(e.A("href"), "^(https?|mailto):", RegexOptions.IgnoreCase) ? $"<a href=\"{Html.Esc(e.A("href"))}\">{Inline(e, depth + 1)}</a>" : Inline(e, depth + 1)); break;
                    case "s": sb.Append(string.Concat(Enumerable.Repeat("&nbsp;", (int)Math.Clamp(Num(e.A("c"), 1), 1, 200)))); break;
                    case "tab": sb.Append("<span style=\"display:inline-block;min-width:24pt\"></span>"); break;
                    case "line-break": sb.Append("<br>"); break;
                    case "note": sb.Append($"<small> ({string.Concat(e.One("note-body")?.Descendants().Where(x => x.Name.LocalName == "p").Select(x => Inline(x, depth + 1)) ?? [])})</small>"); break;
                    case "frame" or "custom-shape" or "g" or "rect" or "ellipse":
                    {
                        var img = Picture(e, false);
                        sb.Append(img.Length > 0 ? img : string.Concat(e.Descendants().Where(x => x.Name.LocalName == "text-box").Take(1).SelectMany(x => x.Elements()).Select(x => Block(x, depth + 1))));
                        break;
                    }
                    case "annotation" or "tracked-changes" or "bookmark" or "soft-page-break": break;
                    default: sb.Append(Inline(e, depth + 1)); break;
                }
            }
            return sb.ToString();
        }

        string Picture(XElement frame, bool fill)
        {
            foreach (var i in frame.K("image"))
            {
                byte[]? data = null;
                var href = i.A("href");
                if (i.One("binary-data") is { } b) try { data = Convert.FromBase64String(b.Value); } catch { }
                else if (z != null && !href.Contains(':')) data = Docs.Entry(z, href.StartsWith("./", StringComparison.Ordinal) ? href[2..] : href);
                if (Docs.Inline(href.Length > 0 ? href : "x.png", data) is { } u) return $"<img src=\"{u}\" style=\"{(fill ? "width:100%;height:100%" : $"width:{Len(frame.A("width"), "auto")};height:auto")}\">";
            }
            return frame.K("image").FirstOrDefault() is { } lost ? Docs.Lost(lost.A("href"), $"width:{Len(frame.A("width"), "auto")};height:{Len(frame.A("height"), "auto")}") : "";
        }

        string Shape(XElement e, int depth)
        {
            if (depth > 20) return "";
            if (e.Name.LocalName == "g") return string.Concat(e.Elements().Select(x => Shape(x, depth + 1)));
            if (e.Name.LocalName is not ("frame" or "custom-shape" or "rect" or "ellipse" or "text-box")) return "";
            // turned shapes say where they are inside a transform
            var tr = Regex.Match(e.A("transform"), @"translate\s*\(\s*(\S+?)[\s,]+(\S+?)\s*\)");
            var css = $"position:absolute;left:{Len(tr.Success ? tr.Groups[1].Value : e.A("x"), "0cm")};top:{Len(tr.Success ? tr.Groups[2].Value : e.A("y"), "0cm")};width:{Len(e.A("width"), "auto")};height:{Len(e.A("height"), "auto")};";
            var st = Style("graphic", e.A("style-name"), "graphic-properties") + Style("presentation", e.A("style-name"), "graphic-properties");
            var tx = Style("graphic", e.A("style-name"), "text-properties") + Style("presentation", e.A("style-name"), "text-properties") + Style("presentation", e.A("style-name"), "paragraph-properties");
            var inner = Picture(e, true);
            if (inner.Length == 0) inner = string.Concat((e.One("text-box") ?? e).Elements().Select(x => Block(x, depth + 1)));
            return $"<div style=\"{css}{st}{tx}{(e.Name.LocalName == "ellipse" ? "border-radius:50%;" : "")}\">{inner}</div>";
        }

        string Table(XElement t, int depth)
        {
            var sb = new StringBuilder("<table>");
            int blankRows = 0, total = 0;
            void Rows(XElement p)
            {
                foreach (var r in p.Elements())
                {
                    if (r.Name.LocalName is "table-header-rows" or "table-rows" or "table-row-group") { Rows(r); continue; }
                    if (r.Name.LocalName != "table-row" || r.A("visibility") is "collapse" or "filter") continue;
                    var cells = new StringBuilder();
                    int blank = 0;
                    foreach (var c in r.Elements())
                    {
                        if (c.Name.LocalName is not ("table-cell" or "covered-table-cell")) continue;
                        int rep = (int)Math.Clamp(Num(c.A("number-columns-repeated"), 1), 1, 1024);
                        if (c.Name.LocalName == "covered-table-cell") continue;
                        var text = string.Concat(c.Elements().Select(x => Block(x, depth + 1)));
                        if (text.Length == 0) { blank += rep; continue; }
                        cells.Append(string.Concat(Enumerable.Repeat("<td></td>", Math.Min(blank, 100))));
                        blank = 0;
                        int cs = (int)Num(c.A("number-columns-spanned"), 1), rs = (int)Num(c.A("number-rows-spanned"), 1);
                        var css = Style("table-cell", c.A("style-name"), "table-cell-properties") + Style("table-cell", c.A("style-name"), "text-properties") + Style("table-cell", c.A("style-name"), "paragraph-properties") + (c.A("value-type") is "float" or "currency" or "percentage" or "date" ? "text-align:right;" : "");
                        Docs.Spend(text.Length * (long)Math.Min(rep, 100));
                        for (int i = 0; i < Math.Min(rep, 100); i++) cells.Append($"<td{(cs > 1 ? $" colspan=\"{cs}\"" : "")}{(rs > 1 ? $" rowspan=\"{rs}\"" : "")} style=\"{css}\">{text}</td>");
                    }
                    int rows = (int)Math.Clamp(Num(r.A("number-rows-repeated"), 1), 1, 1_100_000);
                    if (cells.Length == 0) { blankRows += rows; continue; }
                    if (sb.Length > 7) sb.Append(string.Concat(Enumerable.Repeat("<tr><td>&nbsp;</td></tr>", Math.Min(blankRows, 20))));
                    blankRows = 0;
                    Docs.Spend(cells.Length * (long)Math.Min(rows, 1000));
                    for (int i = 0; i < Math.Min(rows, 1000); i++) { sb.Append("<tr>").Append(cells).Append("</tr>"); if (++total > 100_000) throw new IOException(L.En("This sheet is too big to print (400,000 cells at most)")); }
                }
            }
            Rows(t);
            return sb.Append("</table>").ToString();
        }
    }
}
