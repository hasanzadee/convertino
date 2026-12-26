using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MimeKit;

namespace Convertino.Services;

/// <summary>
/// Documents → HTML, all in-process: Word, Excel, PowerPoint, OpenDocument, RTF, books, mail, notebooks, contacts, code, drawings.
/// The page is self-contained (pictures inlined) and carries a policy that forbids scripts and any request, so a hostile
/// mail or book can't do more than look odd. From there it prints to PDF (<see cref="HtmlPdf"/>) or becomes text, Markdown, EPUB, DOCX.
/// </summary>
public static class Docs
{
    /// <summary>The user's own web page: printed as it is rather than rebuilt.</summary>
    public static bool IsPage(string path) => Kinds.Ext(path) is "html" or "htm" or "xhtml" or "mht" or "mhtml";

    /// <summary>What needs a real browser because everything on the page has its exact place.</summary>
    public static bool NeedsBrowser(string path) => Kinds.Ext(path) is "pptx" or "pptm" or "ppsx" or "potx" or "odp" or "svg" or "svgz" or "dxf" or "dwg" or "gpx" or "kml" or "kmz" or "geojson" or "mht" or "mhtml" or "cbz" or "cbr" or "cb7";

    static readonly HashSet<string> Known = ["html", "htm", "xhtml", "docx", "docm", "dotx", "dotm", "xlsx", "xlsm", "xltx", "pptx", "pptm", "ppsx", "potx", "odt", "ott", "ods", "ots", "odp", "otp", "fodt", "fods", "rtf", "md", "markdown",
        "csv", "tsv", "txt", "log", "epub", "fb2", "mobi", "azw", "azw3", "prc", "eml", "mbox", "msg", "ipynb", "ics", "ical", "vcf", "vcard", "cbz", "cbr", "cb7", "cbt", "svg", "svgz", "dxf", "dwg", "gpx", "kml", "kmz", "geojson", "ttf", "otf", "woff", "woff2", "ttc"];

    /// <summary>Can this become HTML here, with nothing else installed?</summary>
    public static bool Reads(string path) => Known.Contains(Kinds.Ext(path)) || Code.Contains(Kinds.Ext(path));

    /// <summary>Can these be printed to PDF on this computer?</summary>
    public static bool Prints(IReadOnlyList<string> files) => HtmlPdf.Available && files.All(f => Reads(f) || IsPage(f)) && (HtmlPdf.Browser != null || !files.Any(NeedsBrowser));

    public static readonly string[] Code = ["py", "js", "jsx", "tsx", "cs", "java", "c", "h", "cpp", "hpp", "go", "rs", "rb", "php", "swift", "kt", "lua", "r", "sql", "sh", "bash", "ps1", "bat", "cmd", "pl", "scala", "dart", "vue", "ini", "cfg", "conf", "env", "properties", "diff", "patch", "tex", "asm", "vb", "gradle", "cmake"];

    const long MaxPart = 256L << 20;
    public const string Table = "table{border-collapse:collapse;font-size:10pt}td,th{border:1px solid #ccc;padding:3px 7px;text-align:left;vertical-align:top}th{background:#f2f3f5}";

    public static string Shell(string title, string body, string css = "", string page = "size:A4;margin:18mm") =>
        "<!doctype html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; font-src data:\">"
        + $"<title>{Html.Esc(title)}</title><style>@page{{{page}}}*{{box-sizing:border-box;-webkit-print-color-adjust:exact;print-color-adjust:exact}}"
        + "body{margin:0;font-family:'Segoe UI',Calibri,'Helvetica Neue',Arial,'Noto Sans',sans-serif;font-size:11pt;line-height:1.45;color:#1b1c1f}img{max-width:100%}pre{white-space:pre-wrap;word-wrap:break-word}"
        + css + "</style></head><body>" + body + "</body></html>";

    [ThreadStatic] static long _spent;

    /// <summary>What one document may grow to, all its pictures and repeated parts together: a small file can ask for the same big picture a thousand times.</summary>
    public static void Spend(long chars) { if ((_spent += chars) > 400L << 20) throw new IOException(L.En("The document unpacks to more than it should")); }

    /// <param name="draw">The page will be looked at, so charts are drawn; for text they stay tables.</param>
    public static string ToHtml(string src, bool draw = false)
    {
        _spent = 0;
        var name = Path.GetFileNameWithoutExtension(src);
        var ext = Kinds.Ext(src);
        switch (ext)
        {
            case "html" or "htm" or "xhtml": return File.ReadAllText(src, Encoding.UTF8) is var h && h.Contains('\uFFFD') ? TextFiles.Decode(File.ReadAllBytes(src)) : h;
            case "docx" or "docm" or "dotx" or "dotm": return Ooxml.Word(src, draw);
            case "xlsx" or "xlsm" or "xltx": return Ooxml.Excel(src, draw);
            case "pptx" or "pptm" or "ppsx" or "potx": return Ooxml.PowerPoint(src, draw);
            case "odt" or "ott" or "ods" or "ots" or "odp" or "otp" or "fodt" or "fods": return Odf.ToHtml(src);
            case "rtf": return Rtf(src);
            case "md" or "markdown":
            {
                // pictures beside it come along; raw HTML inside it loses scripts and anything remote
                var dir = Path.GetDirectoryName(Path.GetFullPath(src))!;
                return Shell(name, Html.Parse(Misc.MarkdownToHtml(src)).ToXhtml(a => Local(dir, a)), Misc.Css + "body{max-width:none;margin:0;padding:0}h1,h2,h3{break-after:avoid}pre,tr,img{break-inside:avoid}");
            }
            case "csv" or "tsv": return Shell(name, Grid(ReadCsv(src)), Table, "size:A4 landscape;margin:12mm");
            case "epub": return Epub(src);
            case "fb2": return Fb2(File.ReadAllBytes(src), name);
            case "mobi" or "azw" or "azw3" or "prc": return Mobi(src);
            case "eml": using (var s = File.OpenRead(src)) return Shell(name, Mail(MimeMessage.Load(s)), MailCss);
            case "mbox": return Mbox(src);
            case "msg": return Msg(src);
            case "ipynb": return Notebook(src);
            case "ics" or "ical": return Shell(name, Grid(Pim.Events(src)), Table, "size:A4 landscape;margin:12mm");
            case "vcf" or "vcard": return Shell(name, Grid(Pim.Contacts(src)), Table, "size:A4 landscape;margin:12mm");
            case "cbz" or "cbr" or "cb7" or "cbt": return Comic(src);
            case "svg" or "svgz": return Svg(SvgText(src), name);
            case "dxf" or "dwg": return Svg(Cad.ToSvg(src), name);
            case "gpx" or "kml" or "kmz" or "geojson": return Svg(Geo.ToSvg(Geo.Read(src)), name);
            case "ttf" or "otf" or "woff" or "woff2" or "ttc": return Fonts.Specimen(src);
        }
        var text = TextFiles.Decode(File.ReadAllBytes(src));
        bool code = Code.Contains(ext);
        if (!code) return Shell(name, $"<pre>{Html.Esc(text)}</pre>", "pre{font-family:Consolas,'DejaVu Sans Mono',Menlo,monospace;font-size:9.5pt;margin:0}");
        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        return Shell(name, $"<h3>{Html.Esc(Path.GetFileName(src))}</h3><ol>{string.Concat(lines.Select(l => $"<li><code>{Highlight(l)}</code></li>"))}</ol>",
            "ol{font-family:Consolas,'DejaVu Sans Mono',Menlo,monospace;font-size:8.5pt;line-height:1.4;color:#9aa0a6;padding-left:4em}code{font-family:inherit;color:#24292f;white-space:pre-wrap;word-break:break-word}h3{margin:0 0 8px}.s{color:#0a7d33}.c{color:#8b949e;font-style:italic}.k{color:#8250df;font-weight:600}.n{color:#0550ae}", "size:A4;margin:14mm");
    }

    static readonly Regex TokenRx = new("""("(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')|(//.*$|\#(?![0-9a-fA-F]{3,8}\b).*$|--\s.*$)|\b(abstract|and|as|async|await|bool|break|case|catch|class|const|continue|def|default|del|do|echo|elif|else|end|enum|except|export|extends|false|finally|fn|for|foreach|from|func|function|go|if|impl|import|in|int|interface|is|let|match|mut|namespace|new|nil|none|not|null|or|package|pass|private|protected|public|raise|readonly|return|select|self|static|string|struct|super|switch|then|this|throw|true|try|type|union|use|using|var|void|where|while|with|yield|SELECT|FROM|WHERE|INSERT|UPDATE|DELETE|JOIN|None|True|False)\b|\b(\d+(?:\.\d+)?)\b""",
        RegexOptions.Compiled, TimeSpan.FromSeconds(2));

    static string Highlight(string line)
    {
        if (line.Length > 2000) return Html.Esc(line);
        var sb = new StringBuilder();
        int at = 0;
        foreach (Match m in TokenRx.Matches(line))
        {
            sb.Append(Html.Esc(line[at..m.Index])).Append($"<span class={(m.Groups[1].Success ? "s" : m.Groups[2].Success ? "c" : m.Groups[3].Success ? "k" : "n")}>{Html.Esc(m.Value)}</span>");
            at = m.Index + m.Length;
        }
        return sb.Append(Html.Esc(line[at..])).ToString();
    }

    // ---------- helpers the readers share ----------

    /// <summary>An entry of a zip-based document, refusing decompression bombs.</summary>
    public static byte[]? Entry(ZipArchive z, string name)
    {
        name = name.TrimStart('/').Replace('\\', '/');
        var e = z.GetEntry(name) ?? z.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));
        if (e == null) return null;
        if (e.Length > MaxPart) throw new IOException(L.En("The document unpacks to more than it should"));
        using var s = e.Open();
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        for (int n; (n = s.Read(buf)) > 0;)
        {
            if (ms.Length + n > MaxPart) throw new IOException(L.En("The document unpacks to more than it should"));
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    /// <summary>XML without DTDs or entities, and not nested deeper than a tree walk can take.</summary>
    public static XElement? Xml(byte[]? data) { long any = long.MaxValue; return Xml(data, ref any); }

    /// <param name="room">Memory the tree may take: a few bytes of XML become a hundred.</param>
    public static XElement? Xml(byte[]? data, ref long room)
    {
        if (data == null) return null;
        var set = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxPart };
        using (var r = XmlReader.Create(new MemoryStream(data), set))
            while (r.Read())
                if (r.Depth > 220) throw new IOException(L.En("The document is nested too deeply"));
                else if ((room -= 100 + 60 * r.AttributeCount) < 0) throw new IOException(L.En("The document unpacks to more than it should"));
        using var x = XmlReader.Create(new MemoryStream(data), set);
        return XDocument.Load(x, LoadOptions.PreserveWhitespace).Root;
    }

    public static string A(this XElement? e, string local) => e?.Attributes().FirstOrDefault(a => a.Name.LocalName == local)?.Value ?? "";
    public static IEnumerable<XElement> K(this XElement? e, string local) => e?.Elements().Where(x => x.Name.LocalName == local) ?? [];
    public static XElement? One(this XElement? e, params string[] path)
    {
        foreach (var p in path) { if (e == null) return null; e = e.Elements().FirstOrDefault(x => x.Name.LocalName == p); }
        return e;
    }

    public static string? Mime(string name) => Kinds.Ext(name) switch
    {
        "png" => "image/png", "jpg" or "jpeg" or "jfif" => "image/jpeg", "gif" => "image/gif", "webp" => "image/webp", "svg" => "image/svg+xml", "bmp" => "image/bmp", "avif" => "image/avif", _ => null,
    };

    /// <summary>For reading aloud: a picture that can't be shown isn't dropped in silence but stays as an &lt;img&gt; whose address begins with "lost:".</summary>
    [ThreadStatic] internal static bool KeepLost;
    internal static string Lost(string name, string style = "") => KeepLost ? $"<img src=\"lost:{Html.Esc(name)}\" style=\"{style}\">" : "";

    /// <summary>A picture as a data: address; formats browsers don't draw (EMF, WMF, TIFF …) go through ImageMagick when it can.</summary>
    public static string? Inline(string name, byte[]? data)
    {
        if (data == null || data.Length == 0) return null;
        Spend(data.Length * 4L / 3);
        if (Mime(name) is { } mime) return $"data:{mime};base64,{Convert.ToBase64String(data)}";
        try
        {
            using var img = new ImageMagick.MagickImage(data);
            return "data:image/png;base64," + Convert.ToBase64String(img.ToByteArray(ImageMagick.MagickFormat.Png));
        }
        catch { return null; }
    }

    public static string Resolve(string baseFile, string href)
    {
        href = Uri.UnescapeDataString(href.Split('#', '?')[0]);
        if (href.StartsWith('/')) return href[1..];
        var parts = new List<string>(baseFile.Split('/')[..^1]);
        foreach (var p in href.Split('/')) { if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); } else if (p is not ("." or "")) parts.Add(p); }
        return string.Join('/', parts);
    }

    public static string Grid(IEnumerable<IReadOnlyList<string>> rows)
    {
        var sb = new StringBuilder("<table>");
        bool head = true;
        foreach (var r in rows)
        {
            var t = head ? "th" : "td";
            sb.Append(head ? "<thead><tr>" : "<tr>").Append(string.Concat(r.Select(c => $"<{t}>{Html.Esc(c)}</{t}>"))).Append(head ? "</tr></thead><tbody>" : "</tr>");
            head = false;
        }
        return sb.Append(head ? "</table>" : "</tbody></table>").ToString();
    }

    /// <summary>Quoted fields, embedded newlines; tab for .tsv, otherwise whichever of , ; tab the first line has most of.</summary>
    public static List<List<string>> ReadCsv(string src)
    {
        var s = TextFiles.Decode(File.ReadAllBytes(src));
        var first = s.Split('\n')[0];
        char sep = Kinds.Ext(src) == "tsv" ? '\t' : new[] { ',', ';', '\t' }.MaxBy(c => first.Count(x => x == c));
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool q = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (q) { if (c == '"') { if (i + 1 < s.Length && s[i + 1] == '"') { cell.Append('"'); i++; } else q = false; } else cell.Append(c); }
            else if (c == '"' && cell.Length == 0) q = true;
            else if (c == sep) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n') { row.Add(cell.ToString().TrimEnd('\r')); cell.Clear(); rows.Add(row); row = []; }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString().TrimEnd('\r')); rows.Add(row); }
        return rows;
    }

    static string Rtf(string src)
    {
        using var s = File.OpenRead(src);
        using var r = new StreamReader(s, Encoding.Latin1); // RTF is ASCII; its own \ansicpg says how to read \'xx
        return Shell(Path.GetFileNameWithoutExtension(src), Html.Parse(Regex.Replace(RtfPipe.Rtf.ToHtml(r), @"background(-color)?:\s*#0{6};?", "")).ToXhtml(i => Regex.IsMatch(i, "^data:image/(png|jpeg|gif)") ? i : null), "td{padding:2px 4px}");
    }

    // ---------- books ----------

    const string BookCss = "body{font-family:Georgia,'Noto Serif',serif;font-size:11.5pt;line-height:1.55}h1,h2{break-before:page}section:first-child h1,section:first-child h2{break-before:auto}img{max-height:240mm}.cover{text-align:center;break-after:page}p{margin:0 0 .6em;text-align:justify}";

    static string Epub(string src)
    {
        using var z = ZipFile.OpenRead(src);
        if (z.GetEntry("META-INF/rights.xml") != null) throw new IOException(L.En("This book is copy-protected"));
        var opfPath = Xml(Entry(z, "META-INF/container.xml"))?.Descendants().FirstOrDefault(x => x.Name.LocalName == "rootfile").A("full-path") ?? "";
        var opf = Xml(Entry(z, opfPath)) ?? throw new IOException(L.En("This book is damaged"));
        var items = opf.One("manifest").K("item").GroupBy(i => i.A("id")).ToDictionary(g => g.Key, g => g.First().A("href"));
        var title = opf.One("metadata").K("title").FirstOrDefault()?.Value ?? Path.GetFileNameWithoutExtension(src);
        var sb = new StringBuilder();
        foreach (var r in opf.One("spine").K("itemref"))
        {
            if (!items.TryGetValue(r.A("idref"), out var href)) continue;
            var file = Resolve(opfPath, href);
            if (Entry(z, file) is not { } data) continue;
            sb.Append("<section>").Append(Html.Parse(Encoding.UTF8.GetString(data)).ToXhtml(i => i.StartsWith("data:image/", StringComparison.Ordinal) ? i : Inline(i, Entry(z, Resolve(file, i))))).Append("</section>");
        }
        return Shell(title, sb.ToString(), BookCss, "size:A5;margin:15mm 13mm");
    }

    static string Fb2(byte[] data, string name)
    {
        // often windows-1251, which its XML declaration names: the reader follows it
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var fb = Xml(data) ?? throw new IOException(L.En("This book is damaged"));
        var pics = fb.K("binary").GroupBy(b => b.A("id")).ToDictionary(g => g.Key, g => g.First());
        var info = fb.One("description", "title-info");
        var title = info.One("book-title")?.Value ?? name;
        string Img(XElement i)
        {
            var id = i.A("href").TrimStart('#');
            if (!pics.TryGetValue(id, out var b)) return Lost(id);
            var ext = b.A("content-type") switch { "image/png" => "x.png", "image/gif" => "x.gif", _ => "x.jpg" };
            try { return Inline(ext, Convert.FromBase64String(b.Value)) is { } u ? $"<img src=\"{u}\">" : Lost(id); } catch (FormatException) { return Lost(id); }
        }
        string Node(XNode n, int level) => n switch
        {
            XText t => Html.Esc(t.Value),
            XElement e => e.Name.LocalName switch
            {
                "section" => "<section>" + Many(e, level + 1) + "</section>",
                // the title of the whole text says the book's name again: no chapter
                "title" when e.Parent?.Name.LocalName == "body" && e.Parent.K("section").Any() => "<h1 class=\"body\">" + string.Join("<br>", e.K("p").Select(p => Many(p, level))) + "</h1>",
                "title" => $"<h{Math.Clamp(level, 1, 6)}>" + string.Join("<br>", e.K("p").Select(p => Many(p, level))) + $"</h{Math.Clamp(level, 1, 6)}>",
                "subtitle" => "<h4>" + Many(e, level) + "</h4>",
                "p" or "v" or "text-author" => "<p>" + Many(e, level) + "</p>",
                "empty-line" => "<br>",
                "emphasis" => "<em>" + Many(e, level) + "</em>",
                "strong" => "<strong>" + Many(e, level) + "</strong>",
                "strikethrough" => "<s>" + Many(e, level) + "</s>",
                "sup" => "<sup>" + Many(e, level) + "</sup>",
                "sub" => "<sub>" + Many(e, level) + "</sub>",
                "epigraph" or "cite" or "poem" or "annotation" => "<blockquote>" + Many(e, level) + "</blockquote>",
                "table" => "<table>" + Many(e, level) + "</table>",
                "tr" or "td" or "th" => $"<{e.Name.LocalName}>" + Many(e, level) + $"</{e.Name.LocalName}>",
                "image" => Img(e),
                "a" when e.A("type") == "note" => "<span class=\"noteref\">" + Many(e, level) + "</span>",
                "binary" => "",
                _ => Many(e, level),
            },
            _ => "",
        };
        string Many(XElement e, int level) => string.Concat(e.Nodes().Select(n => Node(n, level)));
        var author = info.One("author") is { } au ? string.Join(' ', new[] { au.One("first-name")?.Value, au.One("last-name")?.Value }.Where(x => !string.IsNullOrWhiteSpace(x))) : "";
        var cover = info.One("coverpage", "image") is { } ci ? Img(ci) : "";
        var body = $"<div class=\"cover\">{cover}<h1>{Html.Esc(title)}</h1><p style=\"text-align:center\">{Html.Esc(author)}</p></div>" + string.Concat(fb.K("body").Select(b => b.A("name") is "notes" or "footnotes" or "comments" ? $"<div class=\"footnotes\">{Many(b, 1)}</div>" : Many(b, 1)));
        return Shell(title, body, BookCss + "h3,h4{break-after:avoid}", "size:A5;margin:15mm 13mm");
    }

    /// <summary>MOBI / AZW3 without copy protection: PalmDoc-compressed or plain text records, which hold HTML.</summary>
    static string Mobi(string src)
    {
        var d = File.ReadAllBytes(src);
        int U16(int o) => o >= 0 && o + 2 <= d.Length ? d[o] << 8 | d[o + 1] : throw new IOException(L.En("This book is damaged"));
        long U32(int o) => (long)U16(o) << 16 | (uint)U16(o + 2);
        int n = d.Length > 78 ? U16(76) : 0;
        if (n < 2) throw new IOException(L.En("This book is damaged"));
        (int At, int Len) Rec(int i)
        {
            long a = U32(78 + i * 8), b = i + 1 < n ? U32(78 + (i + 1) * 8) : d.Length;
            if (a > b || b > d.Length) throw new IOException(L.En("This book is damaged"));
            return ((int)a, (int)(b - a));
        }
        int r0 = Rec(0).At;
        int packing = U16(r0), count = U16(r0 + 8);
        if (U16(r0 + 12) != 0) throw new IOException(L.En("This book is copy-protected"));
        if (packing is not (1 or 2)) throw new IOException(L.En("This MOBI uses a compression Convertino doesn't read"));
        bool mobi = Encoding.ASCII.GetString(d, r0 + 16, 4) == "MOBI";
        int header = mobi ? (int)U32(r0 + 20) : 0;
        int flags = mobi && header >= 228 ? U16(r0 + 242) : 0;
        int firstImage = mobi ? (int)Math.Min(U32(r0 + 108), int.MaxValue) : int.MaxValue;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc = mobi && U32(r0 + 28) == 65001 ? Encoding.UTF8 : Encoding.GetEncoding(1252);
        using var all = new MemoryStream();
        for (int i = 1; i <= count && i < n; i++)
        {
            var (at, len) = Rec(i);
            var rec = d.AsSpan(at, len);
            // extra bytes after the text, sized from the end
            for (int f = flags >> 1; f != 0; f >>= 1)
                if ((f & 1) != 0)
                {
                    int size = 0;
                    foreach (var b in rec[Math.Max(0, rec.Length - 4)..]) size = (b & 0x80) != 0 ? b & 0x7f : size << 7 | b & 0x7f;
                    rec = rec[..Math.Max(0, rec.Length - size)];
                }
            if ((flags & 1) != 0 && rec.Length > 0) rec = rec[..Math.Max(0, rec.Length - (rec[^1] & 3) - 1)];
            if (packing == 1) all.Write(rec); else PalmDoc(rec, all);
            if (all.Length > MaxPart) throw new IOException(L.En("The document unpacks to more than it should"));
        }
        var html = enc.GetString(all.ToArray());
        html = Regex.Replace(html, @"<mbp:pagebreak\s*/?>", "<div style=\"break-before:page\"></div>", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, """<img[^>]*?recindex="?0*(\d+)"?[^>]*>""", "<img src=\"rec:$1\">", RegexOptions.IgnoreCase);
        string? Img(string a)
        {
            if (a.StartsWith("data:image/", StringComparison.Ordinal)) return a;
            var m = Regex.Match(a, @"^rec:(\d+)$");
            int no;
            if (m.Success) no = int.Parse(m.Groups[1].Value);
            else if (Regex.Match(a, @"^kindle:embed:([0-9A-V]+)", RegexOptions.IgnoreCase) is { Success: true } k) no = k.Groups[1].Value.ToUpperInvariant().Aggregate(0, (x, c) => x * 32 + (c <= '9' ? c - '0' : c - 'A' + 10));
            else return null;
            int i = firstImage + no - 1;
            if (firstImage >= n || i <= 0 || i >= n) return null;
            var (at, len) = Rec(i);
            var pic = d.AsSpan(at, len).ToArray();
            return Inline(pic is [0xFF, 0xD8, ..] ? "x.jpg" : pic is [0x89, ..] ? "x.png" : pic is [(byte)'G', ..] ? "x.gif" : "x.bin", pic);
        }
        return Shell(Path.GetFileNameWithoutExtension(src), Html.Parse(html).ToXhtml(Img), BookCss, "size:A5;margin:15mm 13mm");
    }

    static void PalmDoc(ReadOnlySpan<byte> s, MemoryStream all)
    {
        var o = new List<byte>(4096);
        for (int i = 0; i < s.Length;)
        {
            int c = s[i++];
            if (c is >= 1 and <= 8) { for (int k = 0; k < c && i < s.Length; k++) o.Add(s[i++]); }
            else if (c < 0x80) o.Add((byte)c);
            else if (c >= 0xC0) { o.Add((byte)' '); o.Add((byte)(c ^ 0x80)); }
            else if (i < s.Length)
            {
                int v = c << 8 | s[i++], dist = v >> 3 & 0x7FF, len = (v & 7) + 3;
                if (dist == 0 || dist > o.Count) continue;
                for (int k = 0; k < len; k++) o.Add(o[^dist]);
            }
        }
        all.Write(o.ToArray());
    }

    static string Comic(string src)
    {
        var sb = new StringBuilder();
        using var a = SharpCompress.Archives.ArchiveFactory.OpenArchive(src, new SharpCompress.Readers.ReaderOptions());
        long total = 0;
        foreach (var e in a.Entries.Where(e => !e.IsDirectory && e.Key != null && Mime(e.Key) != null && !Path.GetFileName(e.Key).StartsWith('.')).OrderBy(e => e.Key, NaturalOrder.Instance))
        {
            using var ms = new MemoryStream();
            using (var s = e.OpenEntryStream())
            {
                var buf = new byte[81920];
                for (int k; (k = s.Read(buf)) > 0;) { ms.Write(buf, 0, k); if ((total += k) > 2L << 30 || ms.Length > MaxPart) throw new IOException(L.En("The document unpacks to more than it should")); }
            }
            if (Inline(e.Key!, ms.ToArray()) is { } u) sb.Append($"<div><img src=\"{u}\"></div>");
            else sb.Append(Lost(e.Key!));
        }
        if (sb.Length == 0) throw new IOException(L.En("No pages in this comic"));
        return Shell(Path.GetFileNameWithoutExtension(src), sb.ToString(), "div{height:297mm;display:flex;align-items:center;justify-content:center;break-after:page;overflow:hidden}div:last-child{break-after:auto}img{max-width:210mm;max-height:297mm}", "size:210mm 297mm;margin:0");
    }

    /// <summary>"page2" before "page10".</summary>
    public sealed class NaturalOrder : IComparer<string?>
    {
        public static readonly NaturalOrder Instance = new();
        public int Compare(string? a, string? b) => string.Compare(Pad(a), Pad(b), StringComparison.OrdinalIgnoreCase);
        static string Pad(string? s) => Regex.Replace(s ?? "", @"\d{1,12}", m => m.Value.PadLeft(12, '0'));
    }

    // ---------- mail ----------

    const string MailCss = ".h{border-bottom:2px solid #d0d7de;margin-bottom:14px;padding-bottom:8px}.h h2{margin:0 0 8px;font-size:15pt}.h table{border:0;font-size:9.5pt}.h td{border:0;padding:1px 10px 1px 0}.h td:first-child{color:#6e7781;white-space:nowrap}.m{break-before:page}.m:first-child{break-before:auto}";

    static string Head(string subject, params (string K, string? V)[] rows) =>
        $"<div class=\"h\"><h2>{Html.Esc(subject.Length > 0 ? subject : L.T("(no subject)"))}</h2><table>{string.Concat(rows.Where(r => !string.IsNullOrWhiteSpace(r.V)).Select(r => $"<tr><td>{Html.Esc(r.K)}</td><td>{Html.Esc(r.V)}</td></tr>"))}</table></div>";

    /// <summary>Its own style sheets, without anything that would load.</summary>
    static string Styles(Html h)
    {
        var sb = new StringBuilder();
        void Walk(Html n) { if (n.Tag == "style") foreach (var k in n.Kids) sb.Append(k.Text); foreach (var k in n.Kids) Walk(k); }
        Walk(h);
        var css = Regex.Replace(sb.ToString(), @"@import[^;]*;|@page[^{]*\{[^}]*\}", "", RegexOptions.IgnoreCase);
        return css.Length > 0 ? $"<style>{css.Replace("</", "<\\/")}</style>" : "";
    }

    /// <summary>Attachments, and files a mail program marked "inline" (Apple Mail does so with PDFs) unless the message itself shows them.</summary>
    static IEnumerable<MimeEntity> Attached(MimeMessage m)
    {
        var html = m.HtmlBody ?? "";
        return m.BodyParts.Where(p => p.IsAttachment || p is MessagePart || p is MimePart { FileName.Length: > 0 } f
            && (string.IsNullOrEmpty(f.ContentId) || !html.Contains("cid:" + f.ContentId.Trim('<', '>'), StringComparison.OrdinalIgnoreCase) && !html.Contains("cid:" + Uri.EscapeDataString(f.ContentId.Trim('<', '>')), StringComparison.OrdinalIgnoreCase)));
    }

    static string Mail(MimeMessage m)
    {
        var inline = m.BodyParts.OfType<MimePart>().Where(p => !string.IsNullOrEmpty(p.ContentId) && p.Content != null).GroupBy(p => p.ContentId!.Trim('<', '>')).ToDictionary(g => g.Key, g => g.First());
        string? Img(string a)
        {
            if (a.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return a;
            // remote pictures are how senders see you opened the mail: left out
            if (!a.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) || !inline.TryGetValue(Uri.UnescapeDataString(a[4..]), out var p)) return null;
            using var ms = new MemoryStream();
            p.Content!.DecodeTo(ms);
            Spend(ms.Length * 4 / 3);
            return $"data:{(p.ContentType.IsMimeType("image", "*") ? p.ContentType.MimeType : "image/png")};base64,{Convert.ToBase64String(ms.ToArray())}";
        }
        string body = m.HtmlBody is { Length: > 0 } h ? Html.Parse(h) is var t ? Styles(t) + t.ToXhtml(Img) : "" : $"<pre style=\"font-family:inherit\">{Html.Esc(m.TextBody)}</pre>";
        var files = string.Join(", ", Attached(m).Select(a => a is MimePart p ? p.FileName : a.ContentDisposition?.FileName ?? "message.eml").Where(f => !string.IsNullOrEmpty(f)));
        return Head(m.Subject ?? "", (L.T("From"), m.From.ToString()), (L.T("To"), m.To.ToString()), ("Cc", m.Cc.ToString()), (L.T("Date"), m.Date == default ? "" : m.Date.ToString("f", L.Culture)), (L.T("Attachments"), files)) + body;
    }

    static string Mbox(string src)
    {
        using var s = File.OpenRead(src);
        var parser = new MimeParser(s, MimeFormat.Mbox);
        var sb = new StringBuilder();
        for (int n = 0; !parser.IsEndOfStream; n++)
        {
            if (n >= 500 || sb.Length > 200 << 20) throw new IOException(L.En("This mailbox is too big for one document (500 messages at most)"));
            sb.Append("<div class=\"m\">").Append(Mail(parser.ParseMessage())).Append("</div>");
        }
        return Shell(Path.GetFileNameWithoutExtension(src), sb.ToString(), MailCss);
    }

    /// <summary>Outlook's .msg: an OLE file whose streams are MAPI properties.</summary>
    static string Msg(string src)
    {
        using var root = OpenMcdf.RootStorage.OpenRead(src);
        byte[]? Raw(OpenMcdf.Storage at, string tag)
        {
            if (!at.TryOpenStream("__substg1.0_" + tag, out var s)) return null;
            using (s) { var b = new byte[Math.Min(s!.Length, MaxPart)]; s.ReadExactly(b); return b; }
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string? Str(OpenMcdf.Storage at, string id) => Raw(at, id + "001F") is { } u ? Encoding.Unicode.GetString(u) : Raw(at, id + "001E") is { } a ? TextFiles.Decode(a) : null;
        DateTime? date = null;
        if (root.TryOpenStream("__properties_version1.0", out var props))
            using (props)
            {
                var b = new byte[Math.Min(props!.Length, 1 << 20)];
                props.ReadExactly(b);
                for (int o = 32; o + 16 <= b.Length; o += 16)
                    if (BitConverter.ToUInt32(b, o) is 0x00390040 or 0x0E060040 && BitConverter.ToInt64(b, o + 8) is > 0 and < 2650467743999999999 and var ft) { date = DateTime.FromFileTimeUtc(ft).ToLocalTime(); break; }
            }
        var pics = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        foreach (var e in root.EnumerateEntries().Where(e => e.Name.StartsWith("__attach_version1.0_", StringComparison.Ordinal)))
        {
            var at = root.OpenStorage(e.Name);
            var name = Str(at, "3707") ?? Str(at, "3704") ?? "";
            var cid = Str(at, "3712");
            if (!string.IsNullOrEmpty(cid) && Mime(name) != null) pics[cid.Trim('<', '>')] = Inline(name, Raw(at, "37010102"));
            else if (name.Length > 0) files.Add(name);
        }
        string body;
        if (Raw(root, "10130102") is { } hb || Str(root, "1013") is { } hs && (hb = Encoding.UTF8.GetBytes(hs)) != null)
        {
            var h = Html.Parse(TextFiles.Decode(hb));
            body = Styles(h) + h.ToXhtml(a => a.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) ? a : a.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) ? pics.GetValueOrDefault(Uri.UnescapeDataString(a[4..])) : null);
        }
        else body = $"<pre style=\"font-family:inherit\">{Html.Esc(Str(root, "1000"))}</pre>";
        var from = string.Join(' ', new[] { Str(root, "0C1A"), (Str(root, "5D01") ?? Str(root, "0C1F")) is { } m && m.Contains('@') ? $"<{Str(root, "5D01") ?? Str(root, "0C1F")}>" : null }.Where(x => !string.IsNullOrEmpty(x)));
        return Shell(Path.GetFileNameWithoutExtension(src), Head(Str(root, "0037") ?? "", (L.T("From"), from), (L.T("To"), Str(root, "0E04")), ("Cc", Str(root, "0E03")), (L.T("Date"), date?.ToString("f", L.Culture)), (L.T("Attachments"), string.Join(", ", files))) + body, MailCss);
    }

    // ---------- notebooks and drawings ----------

    static string Join(JsonNode? n) => n is JsonArray a ? string.Concat(a.Select(x => x?.ToString())) : n?.ToString() ?? "";

    static string Notebook(string src)
    {
        var sb = new StringBuilder();
        foreach (var c in JsonNode.Parse(File.ReadAllText(src))?["cells"]?.AsArray() ?? [])
        {
            var text = Join(c?["source"]);
            if (c?["cell_type"]?.ToString() == "markdown") { sb.Append(Html.Parse(Markdig.Markdown.ToHtml(text)).ToXhtml(i => i.StartsWith("data:image/", StringComparison.Ordinal) ? i : null)); continue; }
            sb.Append("<pre class=\"in\">").Append(string.Join("\n", text.Split('\n').Select(Highlight))).Append("</pre>");
            foreach (var o in c?["outputs"]?.AsArray() ?? [])
            {
                var data = o?["data"];
                if (data?["image/png"] is { } png) sb.Append($"<p><img src=\"data:image/png;base64,{Regex.Replace(Join(png), "[^A-Za-z0-9+/=]", "")}\"></p>");
                else if (data?["text/html"] is { } html) sb.Append(Html.Parse(Join(html)).ToXhtml(i => i.StartsWith("data:image/", StringComparison.Ordinal) ? i : null));
                else if ((o?["text"] ?? data?["text/plain"] ?? o?["traceback"]) is { } t) sb.Append("<pre class=\"out\">").Append(Html.Esc(Html.Clean(Regex.Replace(Join(t), @"\x1b\[[0-9;]*m", "")))).Append("</pre>");
            }
        }
        return Shell(Path.GetFileNameWithoutExtension(src), sb.ToString(), Table + "pre{font-family:Consolas,'DejaVu Sans Mono',Menlo,monospace;font-size:9pt;padding:8px 11px;border-radius:6px}.in{background:#f6f8fa}.out{border-left:3px solid #d0d7de}.s{color:#0a7d33}.c{color:#8b949e}.k{color:#8250df;font-weight:600}.n{color:#0550ae}");
    }

    /// <summary>Notebook → a script: code as it is, notes as comments.</summary>
    public static string NotebookToPython(string src) => string.Join("\n\n", (JsonNode.Parse(File.ReadAllText(src))?["cells"]?.AsArray() ?? []).Select(c =>
    {
        var t = Join(c?["source"]).TrimEnd();
        return c?["cell_type"]?.ToString() == "code" ? "# %%\n" + t : "# %% [markdown]\n" + string.Join("\n", t.Split('\n').Select(l => "# " + l));
    })) + "\n";

    public static string SvgText(string src)
    {
        var data = File.ReadAllBytes(src);
        if (data is [0x1F, 0x8B, ..])
        {
            using var g = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            for (int n; (n = g.Read(buf)) > 0;) { ms.Write(buf, 0, n); if (ms.Length > MaxPart) throw new IOException(L.En("The document unpacks to more than it should")); }
            data = ms.ToArray();
        }
        return Encoding.UTF8.GetString(data);
    }

    /// <summary>A drawing on a page of its own size. As an &lt;img&gt; it can't run or load anything.</summary>
    static string Svg(string svg, string name)
    {
        System.Xml.Linq.XElement? root = null;
        try { root = Xml(Encoding.UTF8.GetBytes(svg.TrimStart('\uFEFF'))); }
        catch (XmlException)
        {
            // Illustrator writes entities (&ns_svg;) that aren't followed here; the browser knows them, only the size is needed
            root = new("svg");
            foreach (Match a in Regex.Matches(Regex.Match(svg, @"<svg\b[^>]*>", RegexOptions.IgnoreCase).Value, @"\s(width|height|viewBox)\s*=\s*[""']([^""'<]*)[""']")) root.SetAttributeValue(a.Groups[1].Value, a.Groups[2].Value);
        }
        static double Num(string s) => double.TryParse(Regex.Match(s, @"^\s*[\d.]+").Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v * (s.Contains("mm") ? 96 / 25.4 : s.Contains("cm") ? 96 / 2.54 : s.Contains("in") ? 96 : s.Contains("pt") ? 96 / 72.0 : 1) : 0;
        double w = root.A("width").Contains('%') ? 0 : Num(root.A("width")), h = root.A("height").Contains('%') ? 0 : Num(root.A("height"));
        var vb = root.A("viewBox").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if ((w <= 0 || h <= 0) && vb.Length == 4) { w = Num(vb[2]); h = Num(vb[3]); }
        if (w <= 0 || h <= 0) { w = 800; h = 600; }
        // PDF pages go from 3 to 14 400 points
        double k = Math.Min(1, 14000 / Math.Max(w, h));
        k = Math.Max(k, Math.Min(40, 40 / Math.Min(w, h)));
        w *= k; h *= k;
        var size = FormattableString.Invariant($"{w:0.##}px {h:0.##}px");
        var (sw, sh) = (FormattableString.Invariant($"{w:0.##}px"), FormattableString.Invariant($"{h:0.##}px"));
        return Shell(name, $"<img src=\"data:image/svg+xml;base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes(svg))}\" style=\"display:block;width:{sw};height:{sh}\">", "html,body{overflow:hidden}", $"size:{size};margin:0");
    }

    // ---------- out of HTML ----------

    /// <summary>Document → txt, md, html, epub or docx.</summary>
    public static async Task Convert_(Job job, string to)
    {
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            job.Report(i, job.Inputs.Count, 0.1);
            var src = job.Inputs[i];
            var dst = Paths.Beside(src, to);
            await Task.Run(() =>
            {
                var html = ToHtml(src, to == "html");
                if (to == "html") { File.WriteAllText(dst, html, new UTF8Encoding(false)); return; }
                var tree = Html.Parse(html);
                var dir = Path.GetDirectoryName(src)!;
                if (to is "epub" or "docx" && IsPage(src) | Kinds.Ext(src) is "md" or "markdown") tree = Html.Parse("<body>" + tree.ToXhtml(a => Local(dir, a)) + "</body>");
                if (to == "epub") tree.ToEpub(dst, tree.Title is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(src));
                else if (to == "docx") tree.ToDocx(dst);
                else File.WriteAllText(dst, to == "md" ? tree.ToMarkdown() : tree.ToText(), new UTF8Encoding(false));
            }, job.Token);
            job.Outputs.Add(dst);
        }
        job.Summary = Images.SizeSummary(job);
    }

    /// <summary>Comics repacked, or a set of pictures bound into one: CBZ, pages in natural order.</summary>
    public static async Task ToCbz(Job job)
    {
        bool pictures = job.Inputs.All(f => Kinds.Of(f) == Kind.Image);
        async Task Pack(string dst, IEnumerable<(string Name, Func<Stream> Open)> pages)
        {
            await Task.Run(() =>
            {
                using var z = ZipFile.Open(dst, ZipArchiveMode.Create);
                int n = 0;
                foreach (var (name, open) in pages)
                {
                    job.Token.ThrowIfCancellationRequested();
                    using var s = open();
                    using var o = z.CreateEntry($"{++n:0000}{Path.GetExtension(name).ToLowerInvariant()}", CompressionLevel.NoCompression).Open();
                    s.CopyTo(o);
                }
                if (n == 0) throw new IOException(L.En("No pages in this comic"));
            }, job.Token);
            job.Outputs.Add(dst);
        }
        if (pictures)
        {
            var first = job.Inputs[0];
            await Pack(Paths.Unique(Path.GetDirectoryName(first)!, $"{Path.GetFileNameWithoutExtension(first)} +{job.Inputs.Count - 1}", "cbz"),
                job.Inputs.OrderBy(f => Path.GetFileName(f), NaturalOrder.Instance).Select(f => (f, (Func<Stream>)(() => File.OpenRead(f)))));
        }
        else
            foreach (var src in job.Inputs)
            {
                using var a = SharpCompress.Archives.ArchiveFactory.OpenArchive(src, new SharpCompress.Readers.ReaderOptions());
                await Pack(Paths.Beside(src, "cbz"), a.Entries.Where(e => !e.IsDirectory && e.Key != null && Mime(e.Key) != null && !Path.GetFileName(e.Key).StartsWith('.')).OrderBy(e => e.Key, NaturalOrder.Instance)
                    .Select(e => (e.Key!, (Func<Stream>)(() => e.Size <= MaxPart ? e.OpenEntryStream() : throw new IOException(L.En("The document unpacks to more than it should"))))));
            }
        job.Summary = Images.SizeSummary(job);
    }

    /// <summary>What's attached to a mail, into a folder beside it. Names are made safe and nothing is overwritten.</summary>
    public static async Task Attachments(Job job)
    {
        int n = 0;
        foreach (var src in job.Inputs)
        {
            string? dir = null;
            string Place(string name)
            {
                dir ??= Paths.UniqueDir(Path.GetDirectoryName(src)!, Path.GetFileNameWithoutExtension(src) + " (attachments)");
                Directory.CreateDirectory(dir);
                name = Fetch.SafeName(name, "attachment");
                n++;
                return Paths.Unique(dir, Path.GetFileNameWithoutExtension(name), Path.GetExtension(name) is { Length: > 1 } e ? e : ".bin");
            }
            await Task.Run(() =>
            {
                if (Kinds.Ext(src) == "msg")
                {
                    using var root = OpenMcdf.RootStorage.OpenRead(src);
                    foreach (var e in root.EnumerateEntries().Where(e => e.Name.StartsWith("__attach_version1.0_", StringComparison.Ordinal)).ToList())
                    {
                        var at = root.OpenStorage(e.Name);
                        string? Name(string id) { if (!at.TryOpenStream("__substg1.0_" + id, out var s)) return null; using (s) { var b = new byte[Math.Min(s!.Length, 4096)]; s.ReadExactly(b); return id.EndsWith('F') ? Encoding.Unicode.GetString(b) : TextFiles.Decode(b); } }
                        // a message inside the message: the same thing without the wrapping, so it becomes a .msg of its own
                        if (at.TryOpenStorage("__substg1.0_3701000D", out var inner))
                        {
                            using var o = OpenMcdf.RootStorage.Create(Place((Name("3707001F") ?? Name("3001001F") ?? Name("3001001E") ?? "message") + ".msg"));
                            inner!.CopyTo(o);
                            if (root.TryOpenStorage("__nameid_version1.0", out var names) && !o.ContainsEntry("__nameid_version1.0")) names!.CopyTo(o.CreateStorage("__nameid_version1.0"));
                            if (o.TryOpenStream("__properties_version1.0", out var ps))
                            {
                                byte[] b;
                                using (ps) { b = new byte[Math.Min(ps!.Length, 16 << 20)]; ps.ReadExactly(b); }
                                // the outermost message has eight more reserved bytes in front of its properties
                                o.Delete("__properties_version1.0");
                                using var w = o.CreateStream("__properties_version1.0");
                                w.Write(b, 0, Math.Min(24, b.Length)); w.Write(new byte[8]);
                                if (b.Length > 24) w.Write(b, 24, b.Length - 24);
                            }
                            continue;
                        }
                        if (!at.TryOpenStream("__substg1.0_37010102", out var data)) continue;
                        using (data) using (var o = File.Create(Place(Name("3707001F") ?? Name("3707001E") ?? Name("3704001F") ?? "attachment.bin"))) data!.CopyTo(o);
                    }
                    return;
                }
                using var f = File.OpenRead(src);
                foreach (var a in Attached(MimeMessage.Load(f, job.Token)))
                    if (a is MimePart { Content: not null } p) { using var o = File.Create(Place(p.FileName ?? "attachment.bin")); p.Content.DecodeTo(o, job.Token); }
                    else if (a is MessagePart { Message: { } m }) { using var o = File.Create(Place((m.Subject ?? "message") + ".eml")); m.WriteTo(o, job.Token); }
            }, job.Token);
            if (dir != null) job.Outputs.Add(dir);
        }
        if (n == 0) { job.Title = L.T("No attachments"); return; }
        job.Summary = L.N(n, "{0} file", "{0} files");
    }

    /// <summary>A PDF's text as a Word document (its layout and pictures stay behind).</summary>
    public static async Task PdfToWord(Job job)
    {
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Report(i, job.Inputs.Count, .1);
            var src = job.Inputs[i];
            var dst = Paths.Beside(src, "docx");
            await Task.Run(() =>
            {
                var text = Pdfs.ExtractText(src);
                if (string.IsNullOrWhiteSpace(text)) throw new IOException(L.En("No text in this PDF: it's probably a scan (Text reads it with OCR)"));
                var body = string.Concat(Regex.Split(text.Replace("\r\n", "\n"), @"\n\s*\n").Select(p => p.Trim()).Where(p => p.Length > 0).Select(p => $"<p>{Html.Esc(p).Replace("\n", "<br>")}</p>"));
                Html.Parse($"<body>{body}</body>").ToDocx(dst);
            }, job.Token);
            job.Outputs.Add(dst);
        }
        job.Summary = L.T("Text only: layout and pictures need Word or LibreOffice");
    }

    /// <summary>A picture beside the page (not somewhere else on the disk, not on a server).</summary>
    internal static string? Local(string dir, string a)
    {
        if (a.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return a;
        if (a.Contains(':') || a.StartsWith("//", StringComparison.Ordinal) || a.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try
        {
            var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            var p = Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(a.Split('?', '#')[0]).TrimStart('/')));
            return p.StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) && File.Exists(p) && new FileInfo(p).Length < 50 << 20 ? Inline(p, File.ReadAllBytes(p)) : null;
        }
        catch { return null; }
    }
}
