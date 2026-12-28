using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>A small forgiving HTML tree: enough to turn a page, a book or a document into text, Markdown, XHTML, EPUB or DOCX.</summary>
public sealed class Html
{
    public string Tag = "";          // "" = text
    public string Text = "";
    public Dictionary<string, string> Attr = new(StringComparer.OrdinalIgnoreCase);
    public List<Html> Kids = [];

    const int MaxDepth = 200;
    static readonly HashSet<string> Void = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"];
    static readonly HashSet<string> Raw = ["script", "style", "textarea", "title", "noscript"];
    static readonly HashSet<string> Block = ["address", "article", "aside", "blockquote", "body", "dd", "div", "dl", "dt", "figcaption", "figure", "footer", "form",
        "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "html", "li", "main", "nav", "ol", "p", "pre", "section", "table", "tbody", "td", "tfoot", "th", "thead", "tr", "ul"];
    static readonly HashSet<string> Hidden = ["script", "style", "head", "title", "noscript", "template", "iframe", "object", "svg"];
    static readonly Regex AttrRx = new("""([^\s=/>"']+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+)))?""", RegexOptions.Compiled, TimeSpan.FromSeconds(5));

    public string this[string a] => Attr.GetValueOrDefault(a, "");

    public static string Esc(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static Html Parse(string s)
    {
        var root = new Html { Tag = "root" };
        var open = new List<Html> { root };
        int i = 0;
        void AddText(string t) { if (t.Length > 0) open[^1].Kids.Add(new Html { Text = WebUtility.HtmlDecode(t) }); }
        while (i < s.Length)
        {
            int lt = s.IndexOf('<', i);
            if (lt < 0) { AddText(s[i..]); break; }
            if (lt > i) AddText(s[i..lt]);
            if (string.CompareOrdinal(s, lt, "<!--", 0, 4) == 0) { int e = s.IndexOf("-->", lt + 4, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 3; continue; }
            if (lt + 1 < s.Length && s[lt + 1] is '!' or '?') { int e = s.IndexOf('>', lt); i = e < 0 ? s.Length : e + 1; continue; }
            bool close = lt + 1 < s.Length && s[lt + 1] == '/';
            int p = lt + (close ? 2 : 1), q = p;
            while (q < s.Length && (char.IsLetterOrDigit(s[q]) || s[q] is ':' or '-' or '_')) q++;
            if (q == p) { AddText("<"); i = lt + 1; continue; }
            var tag = s[p..q].ToLowerInvariant();
            int colon = tag.LastIndexOf(':');
            if (colon >= 0) tag = tag[(colon + 1)..];
            // the end of the tag: a ">" inside quotes doesn't count
            char quote = '\0';
            int end = q;
            for (; end < s.Length; end++)
            {
                char c = s[end];
                if (quote != '\0') { if (c == quote) quote = '\0'; }
                else if (c is '"' or '\'') quote = c;
                else if (c == '>') break;
            }
            var inside = s[q..Math.Min(end, s.Length)];
            i = Math.Min(end + 1, s.Length);
            if (close)
            {
                int at = open.FindLastIndex(n => n.Tag == tag);
                if (at > 0) open.RemoveRange(at, open.Count - at);
                continue;
            }
            // what HTML lets people leave open
            string[] implied = tag switch
            {
                "li" => ["li"],
                "dt" or "dd" => ["dt", "dd"],
                "tr" => ["tr"],
                "td" or "th" => ["td", "th"],
                _ => Block.Contains(tag) ? ["p"] : [],
            };
            if (implied.Length > 0)
            {
                // never past the list, table or cell we're in
                string[] walls = tag is "tr" or "td" or "th" ? ["table"] : ["table", "ul", "ol", "dl", "td", "th"];
                int at = open.FindLastIndex(n => implied.Contains(n.Tag)), wall = open.FindLastIndex(n => walls.Contains(n.Tag));
                if (at > 0 && at > wall) open.RemoveRange(at, open.Count - at);
            }
            var node = new Html { Tag = tag };
            if (inside.Length > 0)
                foreach (Match m in AttrRx.Matches(inside))
                    node.Attr.TryAdd(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value));
            open[^1].Kids.Add(node);
            if (Void.Contains(tag) || inside.EndsWith('/')) continue;
            if (Raw.Contains(tag))
            {
                int e = s.IndexOf("</" + tag, i, StringComparison.OrdinalIgnoreCase);
                if (e < 0) e = s.Length;
                node.Kids.Add(new Html { Text = s[i..e] });
                int g = s.IndexOf('>', e);
                i = g < 0 ? s.Length : g + 1;
                continue;
            }
            if (open.Count < MaxDepth) open.Add(node);
        }
        return root;
    }

    public Html? Find(string tag)
    {
        if (Tag == tag) return this;
        foreach (var k in Kids) if (k.Find(tag) is { } f) return f;
        return null;
    }

    public Html Body => Find("body") ?? this;
    public string Title => WebUtility.HtmlDecode(Find("title")?.Kids.FirstOrDefault()?.Text.Trim() ?? "");

    // ---------- text and Markdown ----------

    public string ToText() => Write(false);
    public string ToMarkdown() => Write(true);

    string Write(bool md)
    {
        var sb = new StringBuilder();
        Walk(Body, sb, md, "", false);
        var s = Regex.Replace(sb.ToString().Replace("\r", ""), md ? @"(?<! )[ \t]\n|[ \t]{3,}\n" : @"[ \t]+\n", "\n");
        return Regex.Replace(s, @"\n{3,}", "\n\n").Trim() + "\n";
    }

    static void Line(StringBuilder sb, int blank)
    {
        if (sb.Length == 0) return;
        int have = 0;
        for (int i = sb.Length - 1; i >= 0 && sb[i] is '\n' or ' '; i--) if (sb[i] == '\n') have++;
        for (; have < blank; have++) sb.Append('\n');
    }

    static void Walk(Html n, StringBuilder sb, bool md, string indent, bool pre)
    {
        if (n.Tag == "")
        {
            var t = pre ? n.Text : Regex.Replace(n.Text, @"\s+", " ");
            if (!pre && (sb.Length == 0 || char.IsWhiteSpace(sb[^1]))) t = t.TrimStart();
            sb.Append(t);
            return;
        }
        if (Hidden.Contains(n.Tag)) return;
        void Kids(string ind, bool p = false) { foreach (var k in n.Kids) Walk(k, sb, md, ind, pre || p); }
        void Wrap(string mark)
        {
            var one = new StringBuilder();
            foreach (var k in n.Kids) Walk(k, one, md, indent, pre);
            var t = one.ToString();
            if (!md || t.Trim().Length == 0) { sb.Append(t); return; }
            sb.Append(t.StartsWith(' ') ? " " : "").Append(mark).Append(t.Trim()).Append(mark).Append(t.EndsWith(' ') ? " " : "");
        }
        var css = n["style"];
        switch (n.Tag)
        {
            // Word's lists arrive as paragraphs with their number or bullet in front
            case "span" when n["class"] == "num":
            {
                var mark = string.Concat(n.Kids.Select(k => k.Text)).Trim();
                sb.Append(char.IsAsciiLetterOrDigit(mark.FirstOrDefault()) || mark.StartsWith('(') ? mark + " " : "- ");
                return;
            }
            case "span" when md && css.Contains("font-weight:bold") && css.Contains("font-style:italic"): Wrap("***"); return;
            case "span" when md && css.Contains("font-weight:bold"): Wrap("**"); return;
            case "span" when md && css.Contains("font-style:italic"): Wrap("*"); return;
            case "sup" when n["class"] == "fn": sb.Append(" ["); Kids(indent); sb.Append(']'); return;
            case "br": sb.Append(md ? "  \n" : "\n").Append(indent); return;
            case "hr": Line(sb, 2); sb.Append("---\n\n"); return;
            case "b" or "strong": Wrap("**"); return;
            case "i" or "em": Wrap("*"); return;
            case "code" when !pre: Wrap("`"); return;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                Line(sb, 2);
                if (md) sb.Append('#', n.Tag[1] - '0').Append(' ');
                Kids(indent);
                Line(sb, 2);
                return;
            case "a":
            {
                int at = sb.Length;
                Kids(indent);
                var href = n["href"];
                if (md && href.Length > 0 && !href.StartsWith('#') && !href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) && sb.Length > at)
                {
                    sb.Insert(at, '[');
                    sb.Append("](").Append(href.Replace(" ", "%20").Replace(")", "%29")).Append(')');
                }
                return;
            }
            case "img":
                if (md && n["src"] is { Length: > 0 } src && !src.StartsWith("data:", StringComparison.Ordinal)) sb.Append("![").Append(n["alt"]).Append("](").Append(src.Replace(" ", "%20")).Append(')');
                else if (n["alt"].Length > 0) sb.Append('[').Append(n["alt"]).Append(']');
                return;
            case "ul" or "ol":
            {
                Line(sb, indent.Length > 0 ? 1 : 2);
                int no = int.TryParse(n["start"], out var st) ? st : 1;
                foreach (var li in n.Kids.Where(k => k.Tag == "li"))
                {
                    var mark = n.Tag == "ol" ? $"{no++}. " : "- ";
                    Line(sb, 1);
                    sb.Append(indent).Append(mark);
                    foreach (var k in li.Kids) Walk(k, sb, md, indent + new string(' ', mark.Length), pre);
                }
                Line(sb, indent.Length > 0 ? 1 : 2);
                return;
            }
            case "pre":
                Line(sb, 2);
                if (md) sb.Append("```\n");
                Kids(indent, true);
                Line(sb, 1);
                if (md) sb.Append("```\n");
                Line(sb, 2);
                return;
            case "blockquote":
            {
                var one = new StringBuilder();
                foreach (var k in n.Kids) Walk(k, one, md, "", pre);
                Line(sb, 2);
                sb.Append(string.Join("\n", one.ToString().Trim().Split('\n').Select(l => "> " + l)));
                Line(sb, 2);
                return;
            }
            case "table":
            {
                var rows = n.Rows().Select(r => r.Kids.Where(c => c.Tag is "td" or "th").Select(c =>
                {
                    var one = new StringBuilder();
                    foreach (var k in c.Kids) Walk(k, one, md, "", false);
                    return Regex.Replace(one.ToString(), @"\s+", " ").Trim().Replace("|", md ? "\\|" : "|");
                }).ToList()).Where(r => r.Count > 0).ToList();
                if (rows.Count == 0) return;
                Line(sb, 2);
                int cols = rows.Max(r => r.Count);
                for (int r = 0; r < rows.Count; r++)
                {
                    while (rows[r].Count < cols) rows[r].Add("");
                    sb.Append(md ? "| " + string.Join(" | ", rows[r]) + " |" : string.Join("\t", rows[r])).Append('\n');
                    if (md && r == 0) sb.Append('|').Append(string.Concat(Enumerable.Repeat("---|", cols))).Append('\n');
                }
                Line(sb, 2);
                return;
            }
        }
        bool block = Block.Contains(n.Tag) && n.Tag is not ("body" or "html" or "td" or "th");
        int gap = n.Tag is "p" or "article" or "section" or "figure" && indent.Length == 0 ? 2 : 1;
        bool afterMark = indent.Length > 0 && sb.Length > 1 && sb[^1] == ' ';
        if (block && !afterMark)
        {
            Line(sb, gap);
            if (sb.Length > 0 && sb[^1] == '\n') sb.Append(indent);
        }
        Kids(indent);
        if (block) Line(sb, gap);
    }

    public IEnumerable<Html> Rows()
    {
        foreach (var k in Kids)
            if (k.Tag == "tr") yield return k;
            else if (k.Tag is "thead" or "tbody" or "tfoot") foreach (var r in k.Rows()) yield return r;
    }

    // ---------- XHTML ----------

    /// <summary>Well-formed markup without scripts, frames or handlers. <paramref name="image"/> maps a picture's address (null drops it).</summary>
    public string ToXhtml(Func<string, string?>? image = null)
    {
        var sb = new StringBuilder();
        foreach (var k in Body.Kids) X(k);
        return sb.ToString();

        // the one picture an <svg> consists of
        static Html? Only(Html svg)
        {
            var at = svg;
            while (at.Kids.Where(k => k.Tag != "" || k.Text.Trim().Length > 0).ToList() is [var only]) { if (only.Tag == "image") return only; at = only; }
            return null;
        }

        void X(Html n)
        {
            if (n.Tag == "") { sb.Append(Esc(Clean(n.Text))); return; }
            if (n.Tag is "script" or "iframe" or "object" or "embed" or "base" or "meta" or "link" or "noscript" or "template" or "title" or "head" or "style") return;
            if (n.Tag is "form" or "root" || !Regex.IsMatch(n.Tag, "^[a-z][a-z0-9]*$")) { foreach (var k in n.Kids) X(k); return; }
            // a picture that may not come along leaves nothing behind
            string? shown = null;
            // books wrap their cover as <svg><image xlink:href>
            if (n.Tag == "svg" && image != null && Only(n) is { } pic)
            {
                if (image(pic["xlink:href"] is { Length: > 0 } x ? x : pic["href"]) is { } u) sb.Append("<img src=\"").Append(Esc(Clean(u))).Append("\"/>");
                else sb.Append(Docs.Lost(pic["xlink:href"] is { Length: > 0 } y ? y : pic["href"]));
                return;
            }
            if (n.Tag == "img" && image != null && (shown = image(n["src"])) == null) { if (!Docs.KeepLost) return; shown = "lost:" + n["src"]; }
            sb.Append('<').Append(n.Tag);
            foreach (var (a, v0) in n.Attr)
            {
                var v = v0;
                // what a book calls a part of itself (a note, a list of contents); a colon can't stay
                if (a.Equals("epub:type", StringComparison.OrdinalIgnoreCase)) { if (!n.Attr.ContainsKey("data-type")) sb.Append(" data-type=\"").Append(Esc(Clean(v))).Append('"'); continue; }
                if (a.StartsWith("on", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(a, "^[A-Za-z][A-Za-z0-9-]*$") || a.Equals("srcset", StringComparison.OrdinalIgnoreCase)) continue;
                if (n.Tag == "img" && a.Equals("src", StringComparison.OrdinalIgnoreCase))
                {
                    if (shown != null) v = shown;
                }
                else if (v.TrimStart().StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) continue;
                sb.Append(' ').Append(a.ToLowerInvariant()).Append("=\"").Append(Esc(Clean(v))).Append('"');
            }
            if (Void.Contains(n.Tag)) { sb.Append("/>"); return; }
            sb.Append('>');
            foreach (var k in n.Kids) X(k);
            sb.Append("</").Append(n.Tag).Append('>');
        }
    }

    /// <summary>XML 1.0 can't carry most control characters.</summary>
    public static string Clean(string s) => s.All(c => c >= ' ' || c is '\n' or '\t' or '\r') ? s : string.Concat(s.Where(c => c >= ' ' || c is '\n' or '\t' or '\r'));

    // ---------- packages ----------

    static byte[]? DataUri(string src, out string ext)
    {
        ext = "png";
        var m = Regex.Match(src, "^data:image/([a-z0-9.+-]+);base64,", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        ext = m.Groups[1].Value.ToLowerInvariant() switch { "jpeg" or "jpg" => "jpg", "gif" => "gif", "png" => "png", "svg+xml" => "svg", "webp" => "webp", _ => "" };
        if (ext == "") return null;
        try { return System.Convert.FromBase64String(src[m.Length..]); } catch { return null; }
    }

    static void Put(ZipArchive z, string name, string text, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var w = new StreamWriter(z.CreateEntry(name, level).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    static void Put(ZipArchive z, string name, byte[] data)
    {
        using var s = z.CreateEntry(name, CompressionLevel.Optimal).Open();
        s.Write(data);
    }

    /// <summary>An EPUB 3 book, one chapter per top heading.</summary>
    public void ToEpub(string dst, string title)
    {
        using var z = ZipFile.Open(dst, ZipArchiveMode.Create);
        Put(z, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Put(z, "META-INF/container.xml", """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
        var pics = new List<(string Name, string Mime, byte[] Data)>();
        string? Pic(string src)
        {
            if (DataUri(src, out var ext) is not { } data) return null;
            var name = $"img{pics.Count + 1}.{ext}";
            pics.Add((name, "image/" + ext switch { "jpg" => "jpeg", "svg" => "svg+xml", _ => ext }, data));
            return name;
        }
        // unwrap lone wrappers, then cut at h1 (h2 when there's at most one h1)
        var body = Body;
        while (body.Kids.Where(k => k.Tag != "" || k.Text.Trim().Length > 0).ToList() is [{ Tag: "div" or "section" or "main" or "article" or "root" or "html" } only]) body = only;
        string cut = body.Kids.Count(k => k.Tag == "h1") > 1 ? "h1" : "h2";
        var chapters = new List<(string Title, Html Node)>();
        foreach (var k in body.Kids)
        {
            if (chapters.Count == 0 || k.Tag == cut) chapters.Add((k.Tag is "h1" or "h2" ? k.ToText().Trim() : title, new Html { Tag = "body" }));
            chapters[^1].Node.Kids.Add(k);
        }
        if (chapters.Count == 0) chapters.Add((title, new Html { Tag = "body" }));
        const string css = "body{font-family:serif;line-height:1.5}img{max-width:100%}table{border-collapse:collapse}td,th{border:1px solid #999;padding:.3em}";
        static string Page(string t, string inner) => $"<?xml version=\"1.0\" encoding=\"utf-8\"?><!DOCTYPE html><html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\"><head><title>{Esc(Clean(t))}</title><style>{css}</style></head><body>{inner}</body></html>";
        var pages = chapters.Select(c => Page(c.Title, c.Node.ToXhtml(Pic))).ToList();
        for (int i = 0; i < pages.Count; i++) Put(z, $"OEBPS/c{i + 1}.xhtml", pages[i]);
        foreach (var p in pics) Put(z, "OEBPS/" + p.Name, p.Data);
        Put(z, "OEBPS/nav.xhtml", Page(title, "<nav epub:type=\"toc\"><ol>" + string.Concat(chapters.Select((c, i) => $"<li><a href=\"c{i + 1}.xhtml\">{Esc(Clean(c.Title.Length > 0 ? c.Title : title))}</a></li>")) + "</ol></nav>"));
        var items = string.Concat(chapters.Select((_, i) => $"<item id=\"c{i + 1}\" href=\"c{i + 1}.xhtml\" media-type=\"application/xhtml+xml\"/>")) + string.Concat(pics.Select((p, i) => $"<item id=\"p{i + 1}\" href=\"{p.Name}\" media-type=\"{p.Mime}\"/>"));
        var spine = string.Concat(chapters.Select((_, i) => $"<itemref idref=\"c{i + 1}\"/>"));
        Put(z, "OEBPS/book.opf", "<?xml version=\"1.0\" encoding=\"utf-8\"?><package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"id\"><metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">"
            + $"<dc:identifier id=\"id\">urn:uuid:{Guid.NewGuid()}</dc:identifier><dc:title>{Esc(Clean(title))}</dc:title><dc:language>und</dc:language><meta property=\"dcterms:modified\">{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture)}</meta></metadata>"
            + $"<manifest><item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>{items}</manifest><spine>{spine}</spine></package>");
    }

    /// <summary>A plain Word document: headings, paragraphs, bold / italic / underline, lists, tables, links and pictures.</summary>
    public void ToDocx(string dst)
    {
        const string mono = "<w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:cs=\"Consolas\"/>";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        var body = new StringBuilder();
        var rels = new StringBuilder();
        var media = new List<(string Name, byte[] Data)>();
        var links = new Dictionary<string, int>();
        int rid = 10;
        var run = new StringBuilder();
        string? link = null;

        void Flush(string ppr)
        {
            if (run.Length == 0) return;
            body.Append("<w:p>").Append(ppr.Length > 0 ? $"<w:pPr>{ppr}</w:pPr>" : "").Append(run).Append("</w:p>");
            run.Clear();
        }
        void Run(string inner, string rpr)
        {
            var r = $"<w:r>{(rpr.Length > 0 ? $"<w:rPr>{rpr}</w:rPr>" : "")}{inner}</w:r>";
            run.Append(link != null ? $"<w:hyperlink r:id=\"{link}\">{r}</w:hyperlink>" : r);
        }
        void Say(string s, string rpr) { if (s.Length > 0) Run($"<w:t xml:space=\"preserve\">{Esc(Clean(s))}</w:t>", rpr); }
        void Picture(string src)
        {
            if (DataUri(src, out var ext) is not { } data) return;
            try
            {
                using var img = new ImageMagick.MagickImage(data);
                if (ext is not ("png" or "jpg" or "gif")) { data = img.ToByteArray(ImageMagick.MagickFormat.Png); ext = "png"; }
                double w = img.Width * 9525.0, h = img.Height * 9525.0;
                if (w > 5760000) { h *= 5760000 / w; w = 5760000; }
                if (h > 8000000) { w *= 8000000 / h; h = 8000000; }
                int id = media.Count + 1;
                long cx = (long)w, cy = (long)h;
                media.Add(($"image{id}.{ext}", data));
                rels.Append($"<Relationship Id=\"rId{++rid}\" Type=\"{rel}image\" Target=\"media/image{id}.{ext}\"/>");
                Run($"<w:drawing><wp:inline><wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"{id}\" name=\"Picture {id}\"/><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"image{id}\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"rId{rid}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing>", "");
            }
            catch (Exception ex) { Log.Info($"docx picture skipped: {ex.Message}"); }
        }
        // the few inline styles worth keeping: weight, slant, colour, size, alignment, indent
        static (string R, string P) Look(string css, string r, string p)
        {
            string V(string k) => Regex.Match(css, $@"(?:^|;)\s*{k}\s*:\s*([^;]+)").Groups[1].Value.Trim();
            string Swap(string name, string xml) => Regex.Replace(r, $"<w:{name}[ /][^>]*>", "") + xml;
            if (V("font-weight") is "bold" or "700") r = Swap("b", "<w:b/>"); else if (V("font-weight") is "normal") r = Swap("b", "");
            if (V("font-style") == "italic") r = Swap("i", "<w:i/>"); else if (V("font-style") == "normal") r = Swap("i", "");
            if (V("text-decoration").Contains("underline")) r = Swap("u", "<w:u w:val=\"single\"/>");
            var c = Regex.Match(V("color"), "^#([0-9a-fA-F]{6})$");
            if (c.Success) r = Swap("color", $"<w:color w:val=\"{c.Groups[1].Value}\"/>");
            var s = Regex.Match(V("font-size"), @"^([\d.]+)pt$");
            if (s.Success && double.TryParse(s.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var pt) && pt is >= 1 and <= 400) r = Swap("sz", $"<w:sz w:val=\"{(int)Math.Round(pt * 2)}\"/>");
            var ind = Regex.Match(V("margin-left"), @"^([\d.]+)pt$");
            if (ind.Success && double.TryParse(ind.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var l) && l is > 0 and < 500)
            {
                var h = Regex.Match(V("text-indent"), @"^-([\d.]+)pt$");
                p += $"<w:ind w:left=\"{(int)(l * 20)}\"{(h.Success && double.TryParse(h.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var hg) ? $" w:hanging=\"{(int)(hg * 20)}\"" : "")}/>";
            }
            if (V("text-align") is ("center" or "right" or "justify") and var j) p += $"<w:jc w:val=\"{(j == "justify" ? "both" : j)}\"/>";
            return (r, p);
        }
        void Walk(Html n, string ppr, string rpr, int level, bool pre)
        {
            if (n.Tag == "")
            {
                var t = pre ? n.Text : Regex.Replace(n.Text, @"\s+", " ");
                if (!pre && run.Length == 0) t = t.TrimStart();
                var lines = pre ? t.Replace("\r", "").Split('\n') : [t];
                for (int i = 0; i < lines.Length; i++) { if (i > 0) Run("<w:br/>", ""); Say(lines[i], rpr); }
                return;
            }
            if (Hidden.Contains(n.Tag)) return;
            void Kids(string p, string r, bool pr = false) { foreach (var k in n.Kids) Walk(k, p, r, level, pre || pr); }
            var css = n["style"];
            if (css.Length > 0 && n.Tag is "span" or "p" or "div" or "li" or "font") (rpr, ppr) = Look(css, rpr, n.Tag is "span" ? ppr : "");
            switch (n.Tag)
            {
                case "span" when n["class"] == "num": foreach (var k in n.Kids) Walk(k, ppr, "", level, pre); Run("<w:tab/>", ""); return;
                case "br": Run("<w:br/>", ""); return;
                case "hr": Flush(ppr); body.Append("<w:p><w:pPr><w:pBdr><w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"1\" w:color=\"999999\"/></w:pBdr></w:pPr></w:p>"); return;
                case "b" or "strong": Kids(ppr, rpr.Contains("<w:b/>") ? rpr : rpr + "<w:b/>"); return;
                case "i" or "em" or "cite": Kids(ppr, rpr.Contains("<w:i/>") ? rpr : rpr + "<w:i/>"); return;
                case "u" or "ins": Kids(ppr, rpr.Contains("<w:u ") ? rpr : rpr + "<w:u w:val=\"single\"/>"); return;
                case "s" or "del" or "strike": Kids(ppr, rpr.Contains("<w:strike/>") ? rpr : rpr + "<w:strike/>"); return;
                case "code" or "kbd" or "samp": Kids(ppr, rpr.Contains("Consolas") ? rpr : mono + rpr); return;
                case "sup" or "sub": Kids(ppr, rpr.Contains("vertAlign") ? rpr : rpr + $"<w:vertAlign w:val=\"{(n.Tag == "sup" ? "superscript" : "subscript")}\"/>"); return;
                case "img": Picture(n["src"]); return;
                case "a" when link == null && Uri.TryCreate(n["href"], UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto":
                    if (!links.TryGetValue(n["href"], out var no))
                    {
                        links[n["href"]] = no = ++rid;
                        rels.Append($"<Relationship Id=\"rId{no}\" Type=\"{rel}hyperlink\" Target=\"{Esc(Clean(n["href"]))}\" TargetMode=\"External\"/>");
                    }
                    link = $"rId{no}";
                    Kids(ppr, rpr + "<w:color w:val=\"0563C1\"/>");
                    link = null;
                    return;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    Flush(ppr);
                    Kids(ppr, rpr);
                    Flush($"<w:pStyle w:val=\"Heading{n.Tag[1]}\"/>");
                    return;
                case "ul" or "ol":
                {
                    Flush(ppr);
                    int num = 1;
                    var p = $"<w:ind w:left=\"{360 * (level + 1)}\" w:hanging=\"360\"/>";
                    foreach (var li in n.Kids.Where(k => k.Tag == "li"))
                    {
                        Say(n.Tag == "ol" ? $"{num++}." : "•", "");
                        Run("<w:tab/>", "");
                        foreach (var k in li.Kids) Walk(k, p, rpr, level + 1, pre);
                        Flush(p);
                    }
                    return;
                }
                case "pre":
                    Flush(ppr);
                    Kids(ppr, mono + "<w:sz w:val=\"19\"/>", true);
                    Flush("<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F3F4F6\"/>");
                    return;
                case "blockquote":
                    Flush(ppr);
                    Kids("<w:ind w:left=\"567\"/>", rpr);
                    Flush("<w:ind w:left=\"567\"/>");
                    return;
                case "table":
                {
                    Flush(ppr);
                    var rows = n.Rows().ToList();
                    int cols = rows.Count == 0 ? 0 : rows.Max(r => r.Kids.Count(c => c.Tag is "td" or "th"));
                    if (cols == 0) return;
                    body.Append("<w:tbl><w:tblPr><w:tblW w:w=\"5000\" w:type=\"pct\"/><w:tblBorders>")
                        .Append(string.Concat(new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(b => $"<w:{b} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"BFBFBF\"/>")))
                        .Append("</w:tblBorders></w:tblPr><w:tblGrid>")
                        .Append(string.Concat(Enumerable.Repeat($"<w:gridCol w:w=\"{9000 / cols}\"/>", cols))).Append("</w:tblGrid>");
                    foreach (var r in rows)
                    {
                        body.Append("<w:tr>");
                        int c = 0;
                        foreach (var cell in r.Kids.Where(x => x.Tag is "td" or "th"))
                        {
                            c++;
                            body.Append("<w:tc>");
                            int at = body.Length;
                            foreach (var k in cell.Kids) Walk(k, "", cell.Tag == "th" ? "<w:b/>" : "", 0, false);
                            Flush("");
                            // a cell has to end with a paragraph
                            if (body.Length == at || body.ToString(body.Length - 6, 6) != "</w:p>" && body.ToString(body.Length - 6, 6) != "<w:p/>") body.Append("<w:p/>");
                            body.Append("</w:tc>");
                        }
                        for (; c < cols; c++) body.Append("<w:tc><w:p/></w:tc>");
                        body.Append("</w:tr>");
                    }
                    body.Append("</w:tbl><w:p/>");
                    return;
                }
            }
            bool block = Block.Contains(n.Tag);
            // the first paragraph inside a list item continues after its bullet
            if (block && !(level > 0 && run.Length > 0 && run.ToString().EndsWith("<w:tab/></w:r>", StringComparison.Ordinal))) Flush(ppr);
            Kids(ppr, rpr);
            if (block) Flush(ppr);
        }
        Walk(Body, "", "", 0, false);
        Flush("");

        const string ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"";
        const string head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";
        using var z = ZipFile.Open(dst, ZipArchiveMode.Create);
        Put(z, "[Content_Types].xml", $"{head}<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"jpg\" ContentType=\"image/jpeg\"/><Default Extension=\"gif\" ContentType=\"image/gif\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/><Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/></Types>");
        Put(z, "_rels/.rels", $"{head}<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"{rel}officeDocument\" Target=\"word/document.xml\"/></Relationships>");
        Put(z, "word/document.xml", $"{head}<w:document {ns}><w:body>{body}<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\" w:header=\"708\" w:footer=\"708\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>");
        int[] sizes = [36, 30, 26, 24, 22, 22];
        var headings = string.Concat(sizes.Select((s, i) => $"<w:style w:type=\"paragraph\" w:styleId=\"Heading{i + 1}\"><w:name w:val=\"heading {i + 1}\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:pPr><w:keepNext/><w:spacing w:before=\"280\" w:after=\"120\"/><w:outlineLvl w:val=\"{i}\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"{s}\"/></w:rPr></w:style>"));
        Put(z, "word/styles.xml", $"{head}<w:styles {ns}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:cs=\"Calibri\"/><w:sz w:val=\"22\"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after=\"140\" w:line=\"264\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults><w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>{headings}</w:styles>");
        Put(z, "word/_rels/document.xml.rels", $"{head}<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"{rel}styles\" Target=\"styles.xml\"/>{rels}</Relationships>");
        foreach (var (name, data) in media) Put(z, "word/media/" + name, data);
    }
}
