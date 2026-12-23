using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Convertino.Services;

/// <summary>Tracks and places: GPX, KML, KMZ and GeoJSON into one another, a CSV of the points, and a drawn map.</summary>
public static class Geo
{
    public enum Shape { Point, Line, Area }
    public readonly record struct P(double Lon, double Lat, double? Ele = null, string? Time = null);
    public sealed record Feature(string Name, string Note, Shape Kind, List<P> Points, List<List<P>>? Holes = null);

    static string F(double v) => v.ToString("0.#######", CultureInfo.InvariantCulture);
    static double? N(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

    public static async Task Convert(Job job, string to)
    {
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            job.Report(i, job.Inputs.Count, .2);
            var src = job.Inputs[i];
            var dst = Paths.Beside(src, to);
            await Task.Run(() =>
            {
                var f = Read(src);
                File.WriteAllText(dst, to switch { "gpx" => Gpx(f, src), "kml" => Kml(f, src), "geojson" => GeoJson(f), "csv" => Csv(f), "svg" => ToSvg(f), _ => throw new NotSupportedException(to) }, new UTF8Encoding(to == "csv"));
            }, job.Token);
            job.Outputs.Add(dst);
        }
        job.Summary = Images.SizeSummary(job);
    }

    public static List<Feature> Read(string src)
    {
        var res = new List<Feature>();
        switch (Kinds.Ext(src))
        {
            case "gpx":
            {
                var root = Docs.Xml(File.ReadAllBytes(src));
                static P? Pt(XElement e) => N(e.A("lon")) is { } lon && N(e.A("lat")) is { } lat ? new P(lon, lat, N(e.One("ele")?.Value), e.One("time")?.Value) : null;
                foreach (var w in root.K("wpt")) if (Pt(w) is { } p) res.Add(new(w.One("name")?.Value ?? "", w.One("desc")?.Value ?? "", Shape.Point, [p]));
                foreach (var r in root.K("rte")) res.Add(new(r.One("name")?.Value ?? "", r.One("desc")?.Value ?? "", Shape.Line, [.. r.K("rtept").Select(Pt).OfType<P>()]));
                foreach (var t in root.K("trk")) foreach (var s in t.K("trkseg")) res.Add(new(t.One("name")?.Value ?? "", t.One("desc")?.Value ?? "", Shape.Line, [.. s.K("trkpt").Select(Pt).OfType<P>()]));
                break;
            }
            case "kml" or "kmz":
            {
                byte[]? data;
                if (Kinds.Ext(src) == "kmz") { using var z = ZipFile.OpenRead(src); data = Docs.Entry(z, z.Entries.FirstOrDefault(e => e.Name.EndsWith(".kml", StringComparison.OrdinalIgnoreCase))?.FullName ?? "doc.kml"); }
                else data = File.ReadAllBytes(src);
                static List<P> Co(XElement? e) => [.. (e?.Value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Split(',')).Where(c => c.Length > 1 && N(c[0]) != null && N(c[1]) != null).Select(c => new P(N(c[0])!.Value, N(c[1])!.Value, c.Length > 2 ? N(c[2]) : null))];
                foreach (var pm in Docs.Xml(data)?.Descendants().Where(e => e.Name.LocalName == "Placemark") ?? [])
                {
                    string name = pm.One("name")?.Value.Trim() ?? "", note = pm.One("description")?.Value.Trim() ?? "";
                    foreach (var g in pm.Descendants())
                        switch (g.Name.LocalName)
                        {
                            case "Point": res.Add(new(name, note, Shape.Point, Co(g.One("coordinates")))); break;
                            case "LineString": res.Add(new(name, note, Shape.Line, Co(g.One("coordinates")))); break;
                            case "Polygon": res.Add(new(name, note, Shape.Area, Co(g.One("outerBoundaryIs", "LinearRing", "coordinates")), [.. g.K("innerBoundaryIs").SelectMany(b => b.K("LinearRing")).Select(r => Co(r.One("coordinates"))).Where(r => r.Count > 2)])); break;
                            case "Track":
                            {
                                var when = g.K("when").Select(w => w.Value).ToList();
                                res.Add(new(name, note, Shape.Line, [.. g.K("coord").Select((c, i) => (C: c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries), i)).Where(c => c.C.Length > 1 && N(c.C[0]) != null && N(c.C[1]) != null).Select(c => new P(N(c.C[0])!.Value, N(c.C[1])!.Value, c.C.Length > 2 ? N(c.C[2]) : null, when.ElementAtOrDefault(c.i)))]));
                                break;
                            }
                        }
                }
                break;
            }
            default:
            {
                static P Pt(JsonNode? a) => new(a![0]!.GetValue<double>(), a[1]!.GetValue<double>(), a.AsArray().Count > 2 ? a[2]?.GetValue<double>() : null);
                static List<P> Pts(JsonNode? a) => [.. a!.AsArray().Select(Pt)];
                static List<List<P>> Inner(JsonNode? a) => [.. a!.AsArray().Skip(1).Select(Pts).Where(r => r.Count > 2)];
                void Geom(JsonNode? g, string name, string note)
                {
                    var c = g?["coordinates"];
                    switch (g?["type"]?.ToString())
                    {
                        case "Point": res.Add(new(name, note, Shape.Point, [Pt(c)])); break;
                        case "MultiPoint": foreach (var p in c!.AsArray()) res.Add(new(name, note, Shape.Point, [Pt(p)])); break;
                        case "LineString": res.Add(new(name, note, Shape.Line, Pts(c))); break;
                        case "MultiLineString": foreach (var l in c!.AsArray()) res.Add(new(name, note, Shape.Line, Pts(l))); break;
                        case "Polygon": res.Add(new(name, note, Shape.Area, Pts(c![0]), Inner(c))); break;
                        case "MultiPolygon": foreach (var p in c!.AsArray()) res.Add(new(name, note, Shape.Area, Pts(p![0]), Inner(p))); break;
                        case "GeometryCollection": foreach (var k in g["geometries"]!.AsArray()) Geom(k, name, note); break;
                    }
                }
                void Any(JsonNode? n)
                {
                    if (n?["features"] is JsonArray fs) { foreach (var f in fs) Any(f); return; }
                    if (n?["type"]?.ToString() == "Feature") { var p = n["properties"]; Geom(n["geometry"], (p?["name"] ?? p?["NAME"] ?? p?["title"])?.ToString() ?? "", (p?["description"] ?? p?["desc"])?.ToString() ?? ""); }
                    else Geom(n, "", "");
                }
                try { Any(JsonNode.Parse(File.ReadAllText(src))); }
                catch (Exception e) when (e is InvalidOperationException or ArgumentOutOfRangeException or NullReferenceException or FormatException) { throw new IOException(L.En("This isn't valid GeoJSON")); }
                break;
            }
        }
        res.RemoveAll(f => f.Points.Count == 0);
        if (res.Count == 0) throw new IOException(L.En("No tracks or places in this file"));
        return res;
    }

    static string Title(string src) => Path.GetFileNameWithoutExtension(src);

    static string Gpx(List<Feature> fs, string src)
    {
        XNamespace x = "http://www.topografix.com/GPX/1/1";
        XElement Pt(string tag, P p) => new(x + tag, new XAttribute("lat", F(p.Lat)), new XAttribute("lon", F(p.Lon)), p.Ele is { } e ? new XElement(x + "ele", F(e)) : null, p.Time is { Length: > 0 } t ? new XElement(x + "time", t) : null);
        var g = new XElement(x + "gpx", new XAttribute("version", "1.1"), new XAttribute("creator", "Convertino"), new XElement(x + "metadata", new XElement(x + "name", Title(src))));
        foreach (var f in fs.Where(f => f.Kind == Shape.Point)) { var w = Pt("wpt", f.Points[0]); if (f.Name.Length > 0) w.Add(new XElement(x + "name", f.Name)); if (f.Note.Length > 0) w.Add(new XElement(x + "desc", f.Note)); g.Add(w); }
        foreach (var f in fs.Where(f => f.Kind != Shape.Point)) g.Add(new XElement(x + "trk", new XElement(x + "name", f.Name), new XElement(x + "trkseg", f.Points.Select(p => Pt("trkpt", p)))));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + g;
    }

    static string Kml(List<Feature> fs, string src)
    {
        XNamespace k = "http://www.opengis.net/kml/2.2";
        string Co(List<P> p) => string.Join(' ', p.Select(q => $"{F(q.Lon)},{F(q.Lat)}{(q.Ele is { } e ? "," + F(e) : "")}"));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + new XElement(k + "kml", new XElement(k + "Document", new XElement(k + "name", Title(src)), fs.Select(f => new XElement(k + "Placemark", new XElement(k + "name", f.Name), f.Note.Length > 0 ? new XElement(k + "description", f.Note) : null,
            f.Kind switch
            {
                Shape.Point => new XElement(k + "Point", new XElement(k + "coordinates", Co(f.Points))),
                Shape.Line => new XElement(k + "LineString", new XElement(k + "tessellate", 1), new XElement(k + "coordinates", Co(f.Points))),
                _ => new XElement(k + "Polygon", new XElement(k + "outerBoundaryIs", new XElement(k + "LinearRing", new XElement(k + "coordinates", Co(f.Points)))), f.Holes?.Select(r => new XElement(k + "innerBoundaryIs", new XElement(k + "LinearRing", new XElement(k + "coordinates", Co(r)))))),
            }))));
    }

    static string GeoJson(List<Feature> fs)
    {
        JsonNode Pt(P p) => p.Ele is { } e ? new JsonArray(p.Lon, p.Lat, e) : new JsonArray(p.Lon, p.Lat);
        JsonArray Pts(List<P> p) => new([.. p.Select(q => (JsonNode?)Pt(q))]);
        static List<P> Closed(List<P> r) => r[0] == r[^1] ? r : [.. r, r[0]];
        var root = new JsonObject
        {
            ["type"] = "FeatureCollection",
            ["features"] = new JsonArray([.. fs.Select(f => (JsonNode?)new JsonObject
            {
                ["type"] = "Feature",
                ["properties"] = new JsonObject { ["name"] = f.Name, ["description"] = f.Note },
                ["geometry"] = f.Kind switch
                {
                    Shape.Point => new JsonObject { ["type"] = "Point", ["coordinates"] = Pt(f.Points[0]) },
                    Shape.Line => new JsonObject { ["type"] = "LineString", ["coordinates"] = Pts(f.Points) },
                    _ => new JsonObject { ["type"] = "Polygon", ["coordinates"] = new JsonArray([Pts(Closed(f.Points)), .. (f.Holes ?? []).Select(r => (JsonNode?)Pts(Closed(r)))]) },
                },
            })]),
        };
        return Data.Json(root, true);
    }

    static string Csv(List<Feature> fs)
    {
        var sb = new StringBuilder("name,type,latitude,longitude,elevation,time\r\n");
        foreach (var f in fs) foreach (var p in f.Points) sb.Append($"{Pim.Cell(f.Name)},{f.Kind.ToString().ToLowerInvariant()},{F(p.Lat)},{F(p.Lon)},{(p.Ele is { } e ? F(e) : "")},{Pim.Cell(p.Time ?? "")}\r\n");
        return sb.ToString();
    }

    /// <summary>The shapes themselves (no background map: that would mean asking a server), with a scale bar.</summary>
    public static string ToSvg(List<Feature> fs)
    {
        static double My(double lat) { lat = Math.Clamp(lat, -85, 85) * Math.PI / 180; return Math.Log(Math.Tan(Math.PI / 4 + lat / 2)) * 180 / Math.PI; }
        var all = fs.SelectMany(f => f.Points).ToList();
        double x0 = all.Min(p => p.Lon), x1 = all.Max(p => p.Lon), y0 = all.Min(p => My(p.Lat)), y1 = all.Max(p => My(p.Lat));
        double w = Math.Max(x1 - x0, 1e-5), h = Math.Max(y1 - y0, 1e-5), k = Math.Min(1300 / w, 900 / h);
        const double pad = 60;
        string S(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        (double X, double Y) At(P p) => ((p.Lon - x0) * k + pad, (y1 - My(p.Lat)) * k + pad);
        string D(List<P> p) => "M" + string.Join('L', p.Select(At).Select(q => $"{S(q.X)} {S(q.Y)}"));
        double W = Math.Max(300, w * k + 2 * pad), H = Math.Max(200, h * k + 2 * pad + 30);
        string[] colors = ["#d1242f", "#0969da", "#1a7f37", "#8250df", "#bf8700", "#cf222e", "#0a7ea4"];
        var sb = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{S(W)}\" height=\"{S(H)}\" viewBox=\"0 0 {S(W)} {S(H)}\" font-family=\"'Segoe UI',Arial,sans-serif\"><rect width=\"100%\" height=\"100%\" fill=\"#fbfaf7\"/>");
        int c = 0;
        foreach (var f in fs.OrderBy(f => f.Kind == Shape.Area ? 0 : f.Kind == Shape.Line ? 1 : 2))
        {
            var col = colors[c++ % colors.Length];
            if (f.Kind == Shape.Point)
            {
                var (x, y) = At(f.Points[0]);
                sb.Append($"<circle cx=\"{S(x)}\" cy=\"{S(y)}\" r=\"5\" fill=\"#d1242f\" stroke=\"#fff\" stroke-width=\"1.5\"/>");
                if (f.Name.Length > 0 && fs.Count < 400) sb.Append($"<text x=\"{S(x + 8)}\" y=\"{S(y + 4)}\" font-size=\"12\" fill=\"#24292f\" stroke=\"#fbfaf7\" stroke-width=\"3\" paint-order=\"stroke\">{Html.Esc(Html.Clean(f.Name))}</text>");
            }
            else if (f.Kind == Shape.Area) sb.Append($"<path d=\"{D(f.Points)}Z{string.Concat((f.Holes ?? []).Select(r => D(r) + "Z"))}\" fill-rule=\"evenodd\" fill=\"{col}\" fill-opacity=\".18\" stroke=\"{col}\" stroke-width=\"1.4\"/>");
            else
            {
                sb.Append($"<path d=\"{D(f.Points)}\" fill=\"none\" stroke=\"{col}\" stroke-width=\"2.6\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>");
                foreach (var (p, fill) in new[] { (f.Points[0], "#1a7f37"), (f.Points[^1], "#24292f") }) { var (x, y) = At(p); sb.Append($"<circle cx=\"{S(x)}\" cy=\"{S(y)}\" r=\"4.5\" fill=\"{fill}\" stroke=\"#fff\" stroke-width=\"1.5\"/>"); }
            }
        }
        // scale: a degree of longitude is 111.32 km times cos(latitude)
        double kmPx = 111.32 * Math.Cos(all.Average(p => p.Lat) * Math.PI / 180) / k, want = kmPx * 140, mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(want, 1e-6)))), bar = new[] { 5, 2, 1 }.Select(n => n * mag).First(v => v <= want * 1.0001);
        double len = bar / kmPx;
        sb.Append($"<path d=\"M{S(pad)} {S(H - 26)}v6h{S(len)}v-6\" fill=\"none\" stroke=\"#57606a\" stroke-width=\"1.5\"/><text x=\"{S(pad + len + 8)}\" y=\"{S(H - 18)}\" font-size=\"12\" fill=\"#57606a\">{(bar >= 1 ? $"{F(bar)} km" : $"{F(bar * 1000)} m")}</text>");
        double km = fs.Where(f => f.Kind == Shape.Line).Sum(f => f.Points.Zip(f.Points.Skip(1)).Sum(z => Km(z.First, z.Second)));
        if (km > 0) sb.Append($"<text x=\"{S(W - pad)}\" y=\"{S(H - 18)}\" font-size=\"12\" fill=\"#57606a\" text-anchor=\"end\">{km.ToString("0.0", CultureInfo.InvariantCulture)} km</text>");
        return sb.Append("</svg>").ToString();
    }

    static double Km(P a, P b)
    {
        double r = Math.PI / 180, dl = (b.Lat - a.Lat) * r, dn = (b.Lon - a.Lon) * r, s = Math.Pow(Math.Sin(dl / 2), 2) + Math.Cos(a.Lat * r) * Math.Cos(b.Lat * r) * Math.Pow(Math.Sin(dn / 2), 2);
        return 12742 * Math.Asin(Math.Min(1, Math.Sqrt(s)));
    }
}

/// <summary>Contacts and calendars: vCard ⇄ CSV, iCalendar → CSV.</summary>
public static class Pim
{
    /// <summary>A CSV cell: quoted when needed, and never a formula for a spreadsheet to run.</summary>
    public static string Cell(string s)
    {
        if (s.Length > 0 && s[0] is '=' or '@' or '\t' || s.Length > 1 && s[0] is '+' or '-' && !Regex.IsMatch(s, @"^[+-]?[\d\s().-]+$")) s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r', ';']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    /// <summary>Unfolded lines as (name, parameters, value).</summary>
    static IEnumerable<(string Name, string Params, string Value)> Lines(string src)
    {
        var text = TextFiles.Decode(File.ReadAllBytes(src)).Replace("\r\n", "\n");
        text = Regex.Replace(text, @"\n[ \t]", "");
        // vCard 2.1's quoted-printable soft breaks
        text = Regex.Replace(text, @"(?im)^[^\n:]*QUOTED-PRINTABLE[^\n:]*:(?:[^\n]*=\n)+", m => m.Value.Replace("=\n", ""));
        foreach (var l in text.Split('\n'))
        {
            int c = 0;
            for (bool q = false; c < l.Length && (q || l[c] != ':'); c++) if (l[c] == '"') q = !q;
            if (c == 0 || c >= l.Length) continue;
            var head = l[..c].Split(';', 2);
            var name = head[0].ToUpperInvariant();
            if (name.Contains('.')) name = name[(name.LastIndexOf('.') + 1)..];
            var v = l[(c + 1)..];
            var ps = head.Length > 1 ? head[1].ToUpperInvariant() : "";
            if (ps.Contains("QUOTED-PRINTABLE")) v = Encoding.UTF8.GetString([.. Regex.Matches(v, "=([0-9A-Fa-f]{2})|[^=]+").SelectMany(m => m.Groups[1].Success ? [System.Convert.ToByte(m.Groups[1].Value, 16)] : Encoding.UTF8.GetBytes(m.Value))]);
            yield return (name, ps, v);
        }
    }

    static string Un(string v) => Regex.Replace(v, @"\\([nN,;\\])", m => m.Groups[1].Value is "n" or "N" ? "\n" : m.Groups[1].Value).Trim();

    static readonly string[] Cols = ["Name", "Phone", "Phone 2", "Email", "Email 2", "Company", "Title", "Address", "Birthday", "Website", "Note"];

    public static List<IReadOnlyList<string>> Contacts(string src)
    {
        var rows = new List<IReadOnlyList<string>> { Cols };
        string[]? r = null;
        void Set(int a, int b, string v) { if (r![a].Length == 0) r[a] = v; else if (b >= 0 && r[b].Length == 0) r[b] = v; }
        foreach (var (n, _, v) in Lines(src))
        {
            if (n == "BEGIN" && v.Trim().Equals("VCARD", StringComparison.OrdinalIgnoreCase)) { r = [.. Cols.Select(_ => "")]; continue; }
            if (r == null) continue;
            switch (n)
            {
                case "END": rows.Add(r); r = null; break;
                case "FN": r[0] = Un(v); break;
                case "N": if (r[0].Length == 0) { var p = v.Split(';').Select(Un).ToArray(); r[0] = string.Join(' ', new[] { p.ElementAtOrDefault(1), p[0] }.Where(x => !string.IsNullOrEmpty(x))); } break;
                case "TEL": Set(1, 2, Un(v).Replace("tel:", "")); break;
                case "EMAIL": Set(3, 4, Un(v)); break;
                case "ORG": r[5] = string.Join(", ", v.Split(';').Select(Un).Where(x => x.Length > 0)); break;
                case "TITLE": r[6] = Un(v); break;
                case "ADR": Set(7, -1, string.Join(", ", v.Split(';').Select(Un).Where(x => x.Length > 0))); break;
                case "BDAY": r[8] = Un(v); break;
                case "URL": Set(9, -1, Un(v)); break;
                case "NOTE": r[10] = Un(v); break;
            }
        }
        if (rows.Count == 1) throw new IOException(L.En("No contacts in this file"));
        return rows;
    }

    public static List<IReadOnlyList<string>> Events(string src)
    {
        var rows = new List<IReadOnlyList<string>> { new[] { "Title", "Start", "End", "Place", "Description", "Repeats" } };
        string[]? r = null;
        static string When(string v) => Regex.Match(v, @"^(\d{4})(\d\d)(\d\d)(?:T(\d\d)(\d\d))?.*?(Z?)$") is { Success: true } m ? $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}{(m.Groups[4].Success ? $" {m.Groups[4].Value}:{m.Groups[5].Value}{(m.Groups[6].Value == "Z" ? " UTC" : "")}" : "")}" : v;
        int alarm = 0;
        foreach (var (n, _, v) in Lines(src))
        {
            var u = v.Trim().ToUpperInvariant();
            if (n == "BEGIN") { if (u is "VEVENT" or "VTODO") r = ["", "", "", "", "", ""]; else if (u == "VALARM") alarm++; continue; }
            if (n == "END") { if (u is "VEVENT" or "VTODO" && r != null) { rows.Add(r); r = null; } else if (u == "VALARM") alarm--; continue; }
            if (r == null || alarm > 0) continue;
            switch (n) { case "SUMMARY": r[0] = Un(v); break; case "DTSTART": r[1] = When(v); break; case "DTEND" or "DUE": r[2] = When(v); break; case "LOCATION": r[3] = Un(v); break; case "DESCRIPTION": r[4] = Un(v); break; case "RRULE": r[5] = v; break; }
        }
        if (rows.Count == 1) throw new IOException(L.En("No events in this calendar"));
        return [rows[0], .. rows.Skip(1).OrderBy(x => x[1], StringComparer.Ordinal)];
    }

    public static async Task ToCsv(Job job)
    {
        foreach (var src in job.Inputs)
        {
            var rows = await Task.Run(() => Kinds.Ext(src) is "ics" or "ical" ? Events(src) : Contacts(src), job.Token);
            var dst = Paths.Beside(src, "csv");
            await File.WriteAllTextAsync(dst, string.Concat(rows.Select(r => string.Join(',', r.Select(Cell)) + "\r\n")), new UTF8Encoding(true), job.Token);
            job.Outputs.Add(dst);
            job.Summary = L.N(rows.Count - 1, "{0} row", "{0} rows");
        }
    }

    static readonly (Regex Rx, string Prop)[] Heads =
    [
        (new("^(full ?name|name|fn|ad|имя|фио|display name)$", RegexOptions.IgnoreCase), "FN"), (new("^(first ?name|given ?name|имя)$", RegexOptions.IgnoreCase), "N1"), (new("^(last ?name|surname|family ?name|soyad|фамилия)$", RegexOptions.IgnoreCase), "N2"),
        (new("phone|mobile|tel|telefon|телефон|^номер", RegexOptions.IgnoreCase), "TEL"), (new("mail|почта", RegexOptions.IgnoreCase), "EMAIL"), (new("company|organi[sz]ation|şirkət|компания|организация", RegexOptions.IgnoreCase), "ORG"),
        (new("^(job )?title$|position|vəzifə|должность", RegexOptions.IgnoreCase), "TITLE"), (new("address|ünvan|адрес", RegexOptions.IgnoreCase), "ADR"), (new("birth|doğum|рожд", RegexOptions.IgnoreCase), "BDAY"),
        (new("web|url|sayt|сайт", RegexOptions.IgnoreCase), "URL"), (new("note|qeyd|заметк|примеч", RegexOptions.IgnoreCase), "NOTE"),
    ];

    /// <summary>What each column is; "Ad" / "Имя" beside a surname column is the first name, alone the whole one.</summary>
    static List<string?> Props(IEnumerable<string> head)
    {
        var h = head.Select(x => x.Trim(' ', '"', '\uFEFF')).ToList();
        var props = h.Select(x => (string?)Heads.FirstOrDefault(y => y.Rx.IsMatch(x)).Prop).ToList();
        if (props.Contains("N2")) for (int i = 0; i < h.Count; i++) if (props[i] == "FN" && Regex.IsMatch(h[i], "^(ad|имя|name)$", RegexOptions.IgnoreCase)) props[i] = "N1";
        return props;
    }

    /// <summary>Does this table look like contacts (a name and a phone or an address to write to)?</summary>
    public static bool LooksLikeContacts(string csv)
    {
        try
        {
            using var r = new StreamReader(csv);
            var props = Props(r.ReadLine()?.Split(',', ';', '\t') ?? []);
            return (props.Contains("FN") || props.Contains("N1")) && (props.Contains("TEL") || props.Contains("EMAIL"));
        }
        catch { return false; }
    }

    public static async Task CsvToVcf(Job job)
    {
        foreach (var src in job.Inputs)
        {
            var rows = await Task.Run(() => Docs.ReadCsv(src), job.Token);
            var props = Props(rows[0]);
            static string E(string s) => s.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n").Replace(",", "\\,").Replace(";", "\\;");
            var sb = new StringBuilder();
            int n = 0;
            foreach (var r in rows.Skip(1))
            {
                string Get(string p) => props.IndexOf(p) is >= 0 and var i && i < r.Count ? r[i].Trim() : "";
                string first = Get("N1"), last = Get("N2"), full = Get("FN") is { Length: > 0 } f ? f : $"{first} {last}".Trim();
                if (full.Length == 0) continue;
                n++;
                sb.Append($"BEGIN:VCARD\r\nVERSION:3.0\r\nFN:{E(full)}\r\nN:{E(last)};{E(first.Length > 0 ? first : full)};;;\r\n");
                for (int i = 0; i < Math.Min(r.Count, props.Count); i++)
                    if (r[i].Trim() is { Length: > 0 } v && props[i] is "TEL" or "EMAIL" or "ORG" or "TITLE" or "BDAY" or "URL" or "NOTE") sb.Append($"{props[i]}:{E(v)}\r\n");
                    else if (r[i].Trim() is { Length: > 0 } a && props[i] == "ADR") sb.Append($"ADR:;;{E(a)};;;;\r\n");
                sb.Append("END:VCARD\r\n");
            }
            if (n == 0) throw new IOException(L.En("No contacts in this file"));
            var dst = Paths.Beside(src, "vcf");
            await File.WriteAllTextAsync(dst, sb.ToString(), new UTF8Encoding(false), job.Token);
            job.Outputs.Add(dst);
            job.Summary = L.N(n, "{0} row", "{0} rows");
        }
    }
}
