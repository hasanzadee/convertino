using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Convertino.Services;

/// <summary>
/// DrawingML charts → inline SVG: columns and bars (clustered, stacked, 100 %), lines, areas, pies, doughnuts, scatter and
/// their combinations with a second axis. 3-D ones are drawn flat. Anything else (radar, bubble, stock, surface, logarithmic
/// axes) returns null and stays a table of its numbers.
/// </summary>
static class Charts
{
    /// <summary>What the document around a chart knows.</summary>
    /// <param name="Fill">A shape's fill in the theme's colours: rgba(…), a gradient, "none" or null.</param>
    /// <param name="Accent">accent1…6 as RRGGBB.</param>
    /// <param name="Cells">The cells behind a reference such as Sheet1!$B$2:$B$9, for charts saved without a copy of their numbers; true: as text.</param>
    public sealed record Around(Func<XElement?, string?> Fill, Func<int, string> Accent, Func<string, bool, (List<string> V, string Format)?>? Cells = null);

    const int MaxSeries = 60, MaxPoints = 20000;

    sealed class Series
    {
        public required XElement X;
        public string Name = "", Format = "General", Color = "";
        public double?[] V = [], At = []; // values; x of a scatter
        public string[] Cats = [];
        public double?[] CatNumbers = [];
        public double[] Base = []; // where each stacked piece starts
    }

    sealed class Group
    {
        public required XElement X;
        public required string Kind;
        public List<Series> S = [];
        public bool Stacked, Percent, Second;
    }

    sealed class Scale
    {
        public double Min, Max = 1, Step = 1, Unit = 1;
        public bool Flip, Shown = true, Grid;
        public string Format = "General", Title = "", Side = "";
        public XElement? X;
        /// <summary>0…1 along the axis.</summary>
        public double T(double v) { double t = (Math.Clamp(v, Min, Max) - Min) / (Max - Min); return Flip ? 1 - t : t; }
        public IEnumerable<double> Ticks() { for (int i = 0; i <= 200 && Min + i * Step <= Max + Step * 1e-6; i++) { double v = Min + i * Step; yield return Math.Abs(v) < Step * 1e-9 ? 0 : v; } }
    }

    static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    static double? Num(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && Math.Abs(v) < 1e300 ? v : null;
    static bool On(XElement? e, bool missing = false) => e == null ? missing : e.A("val") is not ("0" or "false");
    static string Text(XElement? e) => string.Join(' ', e?.Descendants().Where(p => p.Name.LocalName == "p").Select(p => string.Concat(p.Descendants().Where(t => t.Name.LocalName == "t").Select(t => t.Value))).Where(t => t.Trim().Length > 0) ?? []);

    /// <summary>Rough: there is no layout engine here, only enough to keep labels apart.</summary>
    static double Wide(string s, double size) => s.Sum(c => c switch
    {
        'i' or 'l' or 'j' or 'I' or '.' or ',' or ':' or ' ' or '\'' or '|' or 'ı' => .28, 'm' or 'w' or 'M' or 'W' or 'ш' or 'щ' or 'ж' or 'ю' or 'Ш' or 'Щ' or 'Ж' or 'Ю' => .84,
        >= '\u2E80' => 1, _ => char.IsUpper(c) ? .64 : .53,
    }) * size;

    static string Cut(string s, double size, double room)
    {
        double w = 0, dots = Wide("…", size);
        int fit = 0; // how much of it fits with "…" after it
        for (int i = 0; i < s.Length; i++)
        {
            w += Wide(s.Substring(i, 1), size);
            if (w + dots <= room) fit = i + 1;
            if (w > room) return s[..(fit > 1 && char.IsHighSurrogate(s[fit - 1]) ? fit - 1 : Math.Max(1, fit))].TrimEnd() + "…";
        }
        return s;
    }

    public static string? Svg(XElement? space, double w, double h, Around a)
    {
        try { return Draw(space, Math.Clamp(w, 60, 1600), Math.Clamp(h, 50, 1600), a); }
        catch (Exception ex) when (ex is not IOException and not OutOfMemoryException) { Log.Error("chart", ex); return null; }
    }

    static string? Draw(XElement? space, double w, double h, Around a)
    {
        var chart = space.One("chart");
        var area = chart.One("plotArea");
        if (area == null) return null;
        bool d1904 = On(space.One("date1904"));
        var axes = area.Elements().Where(e => e.Name.LocalName is "catAx" or "valAx" or "dateAx" or "serAx").GroupBy(e => e.One("axId").A("val")).ToDictionary(g => g.Key, g => g.First());

        // ---------- what's in it ----------
        var groups = new List<Group>();
        int count = 0, points = 0;
        foreach (var e in area.Elements().Where(e => e.Name.LocalName.EndsWith("Chart", StringComparison.Ordinal)))
        {
            var kind = e.Name.LocalName switch
            {
                "barChart" or "bar3DChart" => e.One("barDir").A("val") == "bar" ? "bar" : "col", "lineChart" or "line3DChart" => "line", "areaChart" or "area3DChart" => "area",
                "pieChart" or "pie3DChart" => "pie", "doughnutChart" => "doughnut", "scatterChart" => "scatter", _ => null,
            };
            if (kind == null) return null;
            var g = new Group { X = e, Kind = kind };
            var grouping = e.One("grouping").A("val");
            g.Percent = grouping == "percentStacked";
            g.Stacked = g.Percent || grouping == "stacked";
            foreach (var s in e.K("ser").OrderBy(s => Num(s.One("order").A("val")) ?? 0))
            {
                if (++count > MaxSeries) return null;
                var (v, fmt) = Numbers(s.One(kind == "scatter" ? "yVal" : "val"), a);
                var one = new Series { X = s, V = v, Format = fmt, Name = (s.One("tx", "v")?.Value ?? Strings(s.One("tx"), a, d1904).FirstOrDefault() ?? "").Trim() };
                if (kind == "scatter")
                {
                    (one.At, _) = Numbers(s.One("xVal"), a);
                    if (one.At.All(x => x == null)) one.At = [.. Enumerable.Range(1, v.Length).Select(i => (double?)i)];
                }
                else
                {
                    one.Cats = Strings(s.One("cat"), a, d1904);
                    if (s.One("cat", "numRef") != null || s.One("cat", "numLit") != null) one.CatNumbers = Numbers(s.One("cat"), a).V;
                }
                if ((points += v.Length) > MaxPoints) return null;
                int idx = (int)Math.Clamp(Num(s.One("idx").A("val")) ?? count - 1, 0, 10000);
                one.Color = Paint(a.Fill(kind is "line" or "scatter" ? s.One("spPr", "ln") : s.One("spPr"))) is { } own && own != "none" ? own
                    : kind == "scatter" && Paint(a.Fill(s.One("marker", "spPr"))) is { } mark && mark != "none" ? mark : Auto(idx, a);
                g.S.Add(one);
            }
            if (g.S.Count > 0) groups.Add(g);
        }
        if (groups.Count == 0 || groups.All(g => g.S.All(s => s.V.All(v => v == null)))) return null;
        bool round = groups[0].Kind is "pie" or "doughnut", scatter = groups[0].Kind == "scatter", flat = groups[0].Kind == "bar";
        // a pie next to columns, bars across lines: rare, and wrong is worse than a table
        if (groups.Any(g => g.Kind is "pie" or "doughnut" != round || g.Kind == "scatter" != scatter || g.Kind == "bar" != flat)) return null;
        if (round && groups.Count > 1 || axes.Values.Any(x => x.One("scaling", "logBase") != null)) return null;

        // dates said the way the axis wants them
        foreach (var g in groups)
            if (g.X.K("axId").Select(i => axes.GetValueOrDefault(i.A("val"))).FirstOrDefault(x => x?.Name.LocalName is "catAx" or "dateAx").One("numFmt") is { } nf && nf.A("sourceLinked") is not ("1" or "true") && nf.A("formatCode") is { Length: > 0 } code && code != "General")
                foreach (var s in g.S.Where(s => s.CatNumbers.Any(n => n != null)))
                    s.Cats = [.. s.CatNumbers.Select((n, i) => n is { } x ? Ooxml.Number(x, code, d1904).Trim() : s.Cats.ElementAtOrDefault(i) ?? "")];

        // ---------- the sheet of paper ----------
        var sb = new StringBuilder();
        var paper = Paint(a.Fill(space.One("spPr")));
        bool dark = paper != null && Regex.Match(paper, @"^rgba\((\d+),(\d+),(\d+),") is { Success: true } pm && int.Parse(pm.Groups[1].Value) * .3 + int.Parse(pm.Groups[2].Value) * .59 + int.Parse(pm.Groups[3].Value) * .11 < 110;
        var all = Style(space.One("txPr"), 10, dark ? "#e8e8e8" : "#595959", a);
        // sizes are the file's own; a chart squeezed small gets smaller letters
        double small = Math.Clamp(Math.Min(w / 260, h / 170), .5, 1);
        all.Size *= small;
        string grid = dark ? "rgba(255,255,255,0.25)" : "#d9d9d9";
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" class=\"chart\" width=\"{F(w)}pt\" height=\"{F(h)}pt\" viewBox=\"0 0 {F(w)} {F(h)}\" style=\"display:block;max-width:100%;break-inside:avoid\" font-size=\"{F(all.Size)}\" fill=\"{all.Color}\">");
        var edge = Paint(a.Fill(space.One("spPr", "ln")));
        if (paper is not (null or "none") || edge is not (null or "none"))
            sb.Append($"<rect x=\".4\" y=\".4\" width=\"{F(w - .8)}\" height=\"{F(h - .8)}\" fill=\"{paper ?? "none"}\" stroke=\"{edge ?? "none"}\" stroke-width=\".75\"/>");
        void Put(double x, double y, string s, (double Size, string Color, bool Bold) st, string anchor = "middle", double turn = 0)
        {
            if (s.Length == 0) return;
            sb.Append($"<text x=\"{F(x)}\" y=\"{F(y)}\" font-size=\"{F(st.Size)}\" fill=\"{st.Color}\" text-anchor=\"{anchor}\"{(st.Bold ? " font-weight=\"bold\"" : "")}{(turn != 0 ? $" transform=\"rotate({F(turn)} {F(x)} {F(y)})\"" : "")}>{Html.Esc(Html.Clean(s))}</text>");
        }

        double left = 8 * small, right = w - 8 * small, top = 8 * small, bottom = h - 8 * small;

        // ---------- title ----------
        var te = chart.One("title");
        var title = Text(te.One("tx"));
        if (te != null && title.Length == 0) title = Strings(te.One("tx"), a, d1904).FirstOrDefault() ?? "";
        // with one series an empty title shows that series' name
        if (title.Length == 0 && !On(chart.One("autoTitleDeleted")) && groups.Sum(g => g.S.Count) == 1 && te != null) title = groups[0].S[0].Name;
        if (title.Length > 0)
        {
            var st = Style(te.One("tx", "rich") ?? te.One("txPr"), 14, all.Color, a);
            st.Size = Math.Min(st.Size * small, h * .14);
            foreach (var line in Wrap(title, st.Size, right - left, 3))
            {
                top += st.Size * 1.05;
                Put(w / 2, top - st.Size * .1, line, st);
            }
            top += st.Size * .45;
        }

        // ---------- legend ----------
        var le = chart.One("legend");
        if (le != null)
        {
            var gone = le.K("legendEntry").Where(x => On(x.One("delete"))).Select(x => (int)(Num(x.One("idx").A("val")) ?? -1)).ToHashSet();
            var items = (round ? Enumerable.Range(0, groups[0].S[0].V.Length).Select(i => (Name: groups[0].S[0].Cats.ElementAtOrDefault(i) ?? $"{i + 1}", Color: PointColor(groups[0], groups[0].S[0], i, a), Line: false))
                : groups.SelectMany(g => g.S.Select(s => (Name: s.Name.Length > 0 ? s.Name : L.T("Series {0}", g.S.IndexOf(s) + 1), s.Color, Line: g.Kind is "line" or "scatter"))))
                .Where((_, i) => !gone.Contains(i)).Take(80).Select(i => i with { Name = i.Name.ReplaceLineEndings(" ") }).ToList();
            var st = Style(le.One("txPr"), all.Size / small, all.Color, a);
            st.Size *= small;
            double key = st.Size * .8, row = st.Size * 1.5;
            var pos = le.One("legendPos").A("val");
            void Item(double x, double y, (string Name, string Color, bool Line) it, double room)
            {
                sb.Append(it.Line ? $"<path d=\"M{F(x)} {F(y - st.Size * .32)}h{F(key)}\" stroke=\"{it.Color}\" stroke-width=\"2\"/>" : $"<rect x=\"{F(x)}\" y=\"{F(y - st.Size * .72)}\" width=\"{F(key)}\" height=\"{F(key)}\" fill=\"{it.Color}\"/>");
                Put(x + key * 1.5, y, Cut(it.Name, st.Size, room), st, "start");
            }
            if (items.Count > 0 && pos is "b" or "t")
            {
                var rows = new List<List<(string Name, string Color, bool Line)>> { new() };
                double used = 0, most = right - left;
                double Room((string Name, string Color, bool Line) i) => Math.Min(Wide(i.Name, st.Size), most * .6) + key * 3.2;
                foreach (var it in items)
                {
                    if (used > 0 && used + Room(it) > most) { rows.Add([]); used = 0; }
                    rows[^1].Add(it);
                    used += Room(it);
                }
                int fit = Math.Max(1, (int)((bottom - top) * .4 / row));
                if (rows.Count > fit) rows.RemoveRange(fit, rows.Count - fit);
                double y = pos == "t" ? top + st.Size : bottom - (rows.Count - 1) * row - st.Size * .2;
                foreach (var r in rows)
                {
                    double x = w / 2 - r.Sum(Room) / 2;
                    foreach (var it in r) { Item(x, y, it, most * .6); x += Room(it); }
                    y += row;
                }
                if (pos == "t") top += rows.Count * row + st.Size * .3; else bottom -= rows.Count * row + st.Size * .4;
            }
            else if (items.Count > 0)
            {
                if (groups.Any(g => g.Stacked && g.Kind is "col" or "area") && groups.Count == 1) items.Reverse(); // top to bottom as they are stacked
                double wide = Math.Min(items.Max(i => Wide(i.Name, st.Size)), w * .3) + 1;
                int fit = Math.Max(1, (int)((bottom - top) / row));
                if (items.Count > fit) items = [.. items.Take(fit - 1), ("…", "none", false)];
                double x = pos == "l" ? left : right - wide - key * 1.5, y = pos == "tr" ? top + st.Size : (top + bottom) / 2 - items.Count * row / 2 + st.Size;
                foreach (var it in items) { Item(x, y, it, wide); y += row; }
                if (pos == "l") left += wide + key * 3; else right = x - key * 1.2;
            }
        }

        if (round) { Pie(sb, groups[0], left, top, right, bottom, all, a, d1904, Put, paper is null or "none" ? "#fff" : paper); return sb.Append("</svg>").ToString(); }

        // ---------- scales ----------
        XElement? Axis(Group g, bool value)
        {
            var mine = g.X.K("axId").Select(i => axes.GetValueOrDefault(i.A("val"))).OfType<XElement>().ToList();
            if (scatter) return value ? mine.FirstOrDefault(x => x.One("axPos").A("val") is "l" or "r") ?? mine.ElementAtOrDefault(1) : mine.FirstOrDefault(x => x.One("axPos").A("val") is "b" or "t") ?? mine.FirstOrDefault();
            return mine.FirstOrDefault(x => x.Name.LocalName == "valAx" == value && x.Name.LocalName != "serAx");
        }
        var first = Axis(groups[0], true);
        foreach (var g in groups) g.Second = Axis(g, true) is { } v && v != first;
        foreach (var g in groups) Stack(g);
        var main = MakeScale(groups.Where(g => !g.Second), first, false);
        var second = groups.Any(g => g.Second) ? MakeScale(groups.Where(g => g.Second), Axis(groups.First(g => g.Second), true), false) : null;
        if (main == null || groups.Any(g => g.Second) && second == null) return null;
        var catAx = Axis(groups[0], false);
        Scale? across = scatter ? MakeScale(groups, catAx, true) : null;
        if (scatter && across == null) return null;

        Scale? MakeScale(IEnumerable<Group> gs, XElement? x, bool horizontal)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            bool percent = false;
            string? fmt = null;
            foreach (var g in gs)
            {
                percent |= g.Percent;
                foreach (var s in g.S)
                {
                    if (s.V.Any(v => v != null)) fmt ??= s.Format;
                    for (int i = 0; i < s.V.Length; i++)
                        if ((horizontal ? s.At.ElementAtOrDefault(i) : s.V[i]) is { } v)
                        {
                            double from = horizontal || s.Base.Length == 0 ? v : s.Base[i], to = horizontal || s.Base.Length == 0 ? v : s.Base[i] + v;
                            lo = Math.Min(lo, Math.Min(from, to));
                            hi = Math.Max(hi, Math.Max(from, to));
                        }
                }
            }
            if (lo > hi) (lo, hi) = (0, 1);
            var r = new Scale { X = x, Flip = x.One("scaling", "orientation").A("val") == "maxMin", Shown = x != null && !On(x.One("delete")), Grid = x.One("majorGridlines") != null };
            double? min = Num(x.One("scaling", "min").A("val")), max = Num(x.One("scaling", "max").A("val")), step = Num(x.One("majorUnit").A("val"));
            if (percent) (lo, hi) = (Math.Min(lo, 0), hi > 0 ? 1 : 0);
            // the axis starts at zero unless everything is far from it, as Office does
            double span = hi - lo;
            if (lo >= 0 && (span == 0 || span > hi / 6)) lo = 0; else if (hi <= 0 && (span == 0 || span > -lo / 6)) hi = 0;
            if (hi <= lo) hi = lo + 1;
            double room = percent ? 0 : (hi - lo) * .05;
            double length = horizontal || flat ? (right - left) / (all.Size * 5.5) : (bottom - top) / (all.Size * 2.6);
            double a0 = min ?? (lo == 0 ? 0 : lo - room), a1 = max ?? (hi == 0 ? 0 : hi + room);
            if (a1 <= a0) { if (max == null) a1 = a0 + Math.Max(1, Math.Abs(a0)); else if (min == null) a0 = a1 - Math.Max(1, Math.Abs(a1)); else return null; }
            double st = step is > 0 && (a1 - a0) / step <= 60 ? step.Value : Nice((a1 - a0) / Math.Clamp(length, 2, 10));
            r.Step = st;
            r.Min = min ?? Math.Floor(a0 / st + 1e-9) * st;
            r.Max = max ?? Math.Ceiling(a1 / st - 1e-9) * st;
            if (!(r.Max > r.Min) || !double.IsFinite(r.Max - r.Min)) return null;
            var nf = x.One("numFmt");
            r.Format = nf == null || nf.A("sourceLinked") is "1" or "true" ? percent ? "0%" : fmt is { } f && !(horizontal && f != "General") ? f : nf?.A("formatCode") ?? "General" : nf.A("formatCode");
            r.Unit = x.One("dispUnits", "custUnit") is { } cu ? Num(cu.A("val")) ?? 1 : x.One("dispUnits", "builtInUnit").A("val") switch
            {
                "hundreds" => 1e2, "thousands" => 1e3, "tenThousands" => 1e4, "hundredThousands" => 1e5, "millions" => 1e6, "tenMillions" => 1e7, "hundredMillions" => 1e8, "billions" => 1e9, "trillions" => 1e12, _ => 1,
            };
            if (r.Unit <= 0) r.Unit = 1;
            r.Title = Text(x.One("title", "tx"));
            if (r.Unit != 1) r.Title = (r.Title + " ×" + r.Unit.ToString("#,0.###", L.Culture)).Trim();
            return r;
        }

        // ---------- categories ----------
        var cats = groups.SelectMany(g => g.S).Select(s => s.Cats).OrderByDescending(c => c.Length).First();
        int slots = Math.Max(1, scatter ? 1 : groups.Max(g => g.S.Max(s => s.V.Length)));
        var place = Enumerable.Range(0, slots).Select(i => (double)i).ToArray();
        // days on a date axis stand as far apart as they are
        if (catAx?.Name.LocalName == "dateAx" && groups.SelectMany(g => g.S).FirstOrDefault(s => s.CatNumbers.Count(n => n != null) > 1)?.CatNumbers is { } days && days.Take(slots).All(d => d != null))
        {
            var sorted = days.OfType<double>().Distinct().Order().ToList();
            double unit = sorted.Zip(sorted.Skip(1), (x, y) => y - x).DefaultIfEmpty(1).Min();
            double many = (sorted[^1] - sorted[0]) / unit + 1;
            if (unit > 0 && many < 5000) { for (int i = 0; i < slots; i++) place[i] = ((days.ElementAtOrDefault(i) ?? sorted[0]) - sorted[0]) / unit; slots = (int)Math.Ceiling(many - 1e-6); }
        }
        bool between = scatter || (first ?? catAx).One("crossBetween").A("val") != "midCat" || groups.Any(g => g.Kind is "col" or "bar");
        bool catFlip = !scatter && catAx.One("scaling", "orientation").A("val") == "maxMin", catShown = !scatter && !On(catAx.One("delete"), catAx == null);
        // (a bar chart counts from the bottom up)
        double C(double p) { double t = between ? (p + .5) / slots : slots == 1 ? .5 : p / (slots - 1.0); return catFlip ? 1 - t : t; }

        // ---------- room for the axes ----------
        var vs = Style(first.One("txPr"), all.Size / small, all.Color, a);
        var cs = Style(catAx.One("txPr"), all.Size / small, all.Color, a);
        vs.Size *= small;
        cs.Size *= small;
        string Label(Scale s, double v) => Ooxml.Number(v / s.Unit, s.Format, d1904).Trim();
        double Widest(Scale s) => Math.Min(s.Ticks().Max(v => Wide(Label(s, v), vs.Size)), w * .25);
        bool Labels(XElement? x) => x.One("tickLblPos").A("val") != "none";
        // the value axis stands at the first category, or at the last when it says so or the order is turned round
        bool Far(Scale s) => (s.X.One("crosses").A("val") == "max") != (scatter ? across!.Flip : catFlip);
        void Title(XElement? x, string text, bool standing, bool far)
        {
            if (text.Length == 0) return;
            var st = Style(x.One("title", "tx", "rich") ?? x.One("title", "txPr"), all.Size / small, all.Color, a);
            st.Size *= small;
            text = Cut(text, st.Size, standing ? bottom - top : right - left);
            if (standing)
            {
                double tx = far ? right - st.Size * .3 : left + st.Size * .9;
                Put(tx, (top + bottom) / 2, text, st, "middle", -90);
                if (far) right -= st.Size * 1.5; else left += st.Size * 1.5;
            }
            else
            {
                Put((left + right) / 2, far ? top + st.Size * .9 : bottom - st.Size * .3, text, st);
                if (far) top += st.Size * 1.5; else bottom -= st.Size * 1.5;
            }
        }
        var values = new[] { main, second }.OfType<Scale>().Where(s => s.Shown).ToList();
        foreach (var s in values) Title(s.X, s.Title, !flat, Far(s) || s == second && Far(main) == Far(s));
        Title(scatter ? across!.X : catAx, scatter ? across!.Title : Text(catAx.One("title", "tx")), flat, false);
        foreach (var s in values.Where(s => Labels(s.X)))
        {
            bool far = Far(s) || s == second && Far(main) == Far(s);
            if (flat) { if (far) top += vs.Size * 1.5; else bottom -= vs.Size * 1.5; }
            else { double room = Widest(s) + vs.Size * .7; if (far) right -= room; else left += room; }
        }
        // names of the categories: in lines, turned, or every n-th
        bool names = catShown && Labels(catAx) && cats.Length > 0 || catShown && Labels(catAx) && !scatter;
        string Name(int i) => cats.Length == 0 ? $"{i + 1}" : cats.ElementAtOrDefault(i) ?? "";
        var lines = new Dictionary<int, List<string>>();
        double turn = 0;
        int every = 1;
        if (names)
        {
            int n = place.Length;
            if (flat)
            {
                double room = Math.Min(Enumerable.Range(0, n).Max(i => Name(i).Split('\n').Max(l => Wide(l, cs.Size))), (right - left) * .35);
                double slot = (bottom - top) / slots;
                every = Math.Max(1, (int)Math.Ceiling(cs.Size * 1.1 / slot));
                for (int i = 0; i < n; i += every) lines[i] = Wrap(Name(i), cs.Size, room, Math.Max(1, (int)(slot / (cs.Size * 1.15))));
                left += lines.Values.Max(l => l.Max(t => Wide(t, cs.Size))) + cs.Size * .8;
            }
            else
            {
                double slot = (right - left) / slots;
                double longest = Enumerable.Range(0, n).Max(i => Name(i).Split([' ', '\n']).Max(l => Wide(l, cs.Size)));
                every = (int)Math.Max(1, Num(catAx.One("tickLblSkip").A("val")) ?? 1);
                if (longest <= slot * every * .96) { for (int i = 0; i < n; i += every) lines[i] = Wrap(Name(i), cs.Size, slot * every * .96, 4); bottom -= lines.Values.Max(l => l.Count) * cs.Size * 1.15 + cs.Size * .6; }
                else if (n > 40 && Enumerable.Range(0, n).Max(i => Wide(Name(i), cs.Size)) is var full && full < (right - left) / 5)
                {
                    // many short ones (dates, years): as many as stand side by side
                    every = Math.Max(every, (int)Math.Ceiling(full * 1.25 / slot));
                    for (int i = 0; i < n; i += every) lines[i] = [Name(i).Replace('\n', ' ')];
                    bottom -= cs.Size * 1.75;
                }
                else
                {
                    turn = -45;
                    every = Math.Max(every, (int)Math.Ceiling(cs.Size * 1.25 / slot));
                    double most = (bottom - top) * .38 / .72;
                    for (int i = 0; i < n; i += every) lines[i] = [Cut(Name(i).Replace('\n', ' '), cs.Size, most)];
                    bottom -= lines.Values.Max(l => Wide(l[0], cs.Size)) * .72 + cs.Size * 1.1;
                }
            }
        }
        if (scatter && across!.Shown && Labels(across.X)) { bottom -= cs.Size * 1.75; right -= Wide(Label(across, across.Max), cs.Size) / 3; }
        if (right - left < 20 || bottom - top < 15) return null;

        // ---------- the plot ----------
        double W = right - left, H = bottom - top;
        (double X, double Y) P(double c, double v, Scale s) => flat ? (left + s.T(v) * W, top + (1 - c) * H) : (left + c * W, bottom - s.T(v) * H);
        if (Paint(a.Fill(area.One("spPr"))) is { } wall && wall != "none") sb.Append($"<rect x=\"{F(left)}\" y=\"{F(top)}\" width=\"{F(W)}\" height=\"{F(H)}\" fill=\"{wall}\"/>");
        foreach (var s in values)
        {
            var color = Paint(a.Fill(s.X.One("majorGridlines", "spPr", "ln"))) ?? grid;
            bool far = Far(s) || s == second && Far(main) == Far(s);
            foreach (var v in s.Ticks())
            {
                var (x, y) = P(0, v, s);
                if (s.Grid) sb.Append(flat ? $"<path d=\"M{F(x)} {F(top)}V{F(bottom)}\" stroke=\"{color}\" stroke-width=\".6\"/>" : $"<path d=\"M{F(left)} {F(y)}H{F(right)}\" stroke=\"{color}\" stroke-width=\".6\"/>");
                if (!Labels(s.X)) continue;
                if (flat) Put(x, far ? top - vs.Size * .5 : bottom + vs.Size * 1.2, Label(s, v), vs);
                else Put(far ? right + vs.Size * .4 : left - vs.Size * .4, y + vs.Size * .35, Label(s, v), vs, far ? "start" : "end");
            }
        }
        if (scatter && across!.Shown)
            foreach (var v in across.Ticks())
            {
                double x = left + across.T(v) * W;
                if (across.Grid) sb.Append($"<path d=\"M{F(x)} {F(top)}V{F(bottom)}\" stroke=\"{grid}\" stroke-width=\".6\"/>");
                if (Labels(across.X)) Put(x, bottom + cs.Size * 1.3, Label(across, v), cs);
            }

        var over = new StringBuilder(); // numbers go on top of everything
        double zero = Math.Clamp(0, main.Min, main.Max);
        foreach (var g in groups.OrderBy(g => g.Kind switch { "area" => 0, "col" or "bar" => 1, _ => 2 }))
        {
            var s = g.Second ? second! : main;
            double z = Math.Clamp(0, s.Min, s.Max);
            if (g.Kind is "col" or "bar") Bars(g, s, z);
            else if (g.Kind == "area") foreach (var one in g.S.Index().OrderBy(o => g.Stacked ? 0 : -o.Index)) Areas(g, one.Item, s, z);
            else foreach (var one in g.S) Line(g, one, s);
        }
        // the axis itself, over the bars that stand on it
        var ink = Paint(a.Fill((scatter ? across!.X : catAx).One("spPr", "ln"))) ?? (dark ? "#aaa" : "#bfbfbf");
        if (scatter ? across!.Shown : catShown)
        {
            var (x, y) = P(0, zero, main);
            sb.Append(flat ? $"<path d=\"M{F(x)} {F(top)}V{F(bottom)}\" stroke=\"{ink}\" stroke-width=\".9\"/>" : $"<path d=\"M{F(left)} {F(y)}H{F(right)}\" stroke=\"{ink}\" stroke-width=\".9\"/>");
        }
        foreach (var (i, text) in lines)
        {
            double c = C(place[i]);
            if (flat) for (int k = 0; k < text.Count; k++) Put(left - cs.Size * .5, top + (1 - c) * H + cs.Size * (.35 + 1.15 * (k - (text.Count - 1) / 2.0)), text[k], cs, "end");
            else if (turn != 0) Put(left + c * W + cs.Size * .35, bottom + cs.Size * .95, text[0], cs, "end", turn);
            else for (int k = 0; k < text.Count; k++) Put(left + c * W, bottom + cs.Size * (1.25 + 1.15 * k), text[k], cs);
        }
        return sb.Append(over).Append("</svg>").ToString();

        // ---------- pieces ----------

        void Say(double x, double y, string s, (double Size, string Color, bool Bold) st, string anchor = "middle")
        {
            if (s.Length > 0) over.Append($"<text x=\"{F(x)}\" y=\"{F(y)}\" font-size=\"{F(st.Size)}\" fill=\"{st.Color}\" text-anchor=\"{anchor}\"{(st.Bold ? " font-weight=\"bold\"" : "")}>{Html.Esc(Html.Clean(s))}</text>");
        }

        (double, string, bool) LabelStyle(Group g, Series s, string color)
        {
            var st = Style(s.X.One("dLbls", "txPr") ?? g.X.One("dLbls", "txPr"), all.Size / small, color, a);
            return (st.Size * small, st.Color, st.Bold);
        }

        void Bars(Group g, Scale s, double z)
        {
            double gap = Math.Clamp(Num(g.X.One("gapWidth").A("val")) ?? 150, 0, 500) / 100, lap = g.Stacked ? 1 : Math.Clamp(Num(g.X.One("overlap").A("val")) ?? 0, -100, 100) / 100;
            // columns of both axes share the place, one group beside or over the other as in the file
            int n = g.Stacked ? 1 : g.S.Count;
            double units = n - (n - 1) * lap, bar = 1 / (units + gap) / slots;
            bool byPoint = g.S.Count == 1 && On(g.X.One("varyColors")) && a.Fill(g.S[0].X.One("spPr")) == null;
            for (int k = 0; k < g.S.Count; k++)
            {
                var one = g.S[k];
                for (int i = 0; i < one.V.Length; i++)
                {
                    if (one.V[i] is not { } v) continue;
                    double at = (g.Stacked ? 0 : k * (1 - lap)) - units / 2, c = C(place[i]), dir = catFlip ? -1 : 1;
                    double c0 = c + dir * at * bar, c1 = c0 + dir * bar;
                    double from = g.Stacked ? one.Base[i] : z, to = g.Stacked ? one.Base[i] + v : v;
                    var (x0, y0) = P(c0, from, s);
                    var (x1, y1) = P(c1, to, s);
                    var color = byPoint ? PointColor(g, one, i, a) : Own(one, i, a) ?? one.Color;
                    if (color == "none") continue;
                    sb.Append($"<rect x=\"{F(Math.Min(x0, x1))}\" y=\"{F(Math.Min(y0, y1))}\" width=\"{F(Math.Max(Math.Abs(x1 - x0), flat ? 0 : .3))}\" height=\"{F(Math.Max(Math.Abs(y1 - y0), flat ? .3 : 0))}\" fill=\"{color}\"/>");
                    if (Caption(g, one, i, v, null, d1904) is not { } text) continue;
                    var where = (one.X.One("dLbls", "dLblPos") ?? g.X.One("dLbls", "dLblPos")).A("val");
                    bool inside = g.Stacked || where is "ctr" or "inEnd" or "inBase";
                    var st = LabelStyle(g, one, inside ? Contrast(color) : all.Color);
                    double wide = Wide(text, st.Item1);
                    if (inside && (flat ? Math.Abs(x1 - x0) < wide * .9 : Math.Abs(y1 - y0) < st.Item1 * .9)) continue; // wouldn't fit in its piece
                    if (flat)
                    {
                        double y = (y0 + y1) / 2 + st.Item1 * .35;
                        if (where == "inEnd") Say(x1 + (x1 >= x0 ? -2 : 2), y, text, st, x1 >= x0 ? "end" : "start");
                        else if (inside) Say((x0 + x1) / 2, y, text, st);
                        else Say(x1 + (to >= z != s.Flip ? 3 : -3), y, text, st, to >= z != s.Flip ? "start" : "end");
                    }
                    else
                    {
                        double x = (x0 + x1) / 2;
                        if (where == "inEnd") Say(x, y1 + (y1 <= y0 ? st.Item1 : -st.Item1 * .3), text, st);
                        else if (inside) Say(x, (y0 + y1) / 2 + st.Item1 * .35, text, st);
                        else Say(x, y1 + (to >= z != s.Flip ? -st.Item1 * .3 : st.Item1), text, st);
                    }
                }
            }
        }

        // pieces of a line between the points that are missing
        List<List<(int I, double V)>> Runs(Series one)
        {
            var blanks = chart.One("dispBlanksAs").A("val");
            var runs = new List<List<(int, double)>> { new() };
            for (int i = 0; i < one.V.Length; i++)
                if (one.V[i] is { } v) runs[^1].Add((i, v));
                else if (blanks == "zero") runs[^1].Add((i, 0));
                else if (blanks != "span" && runs[^1].Count > 0) runs.Add([]);
            return runs;
        }

        void Areas(Group g, Series one, Scale s, double z)
        {
            foreach (var run in g.Stacked ? [[.. one.V.Select((v, i) => (i, v ?? 0))]] : Runs(one))
            {
                if (run.Count == 0) continue;
                var up = run.Select(p => P(C(place[p.I]), g.Stacked ? one.Base[p.I] + p.V : p.V, s));
                var back = run.AsEnumerable().Reverse().Select(p => P(C(place[p.I]), g.Stacked ? one.Base[p.I] : z, s));
                sb.Append($"<path d=\"M{string.Join('L', up.Concat(back).Select(p => $"{F(p.X)} {F(p.Y)}"))}Z\" fill=\"{one.Color}\"/>");
            }
            for (int i = 0; i < one.V.Length; i++)
                if (one.V[i] is { } v && Caption(g, one, i, v, null, d1904) is { } text)
                {
                    double from = g.Stacked ? one.Base[i] : z;
                    var (x, y) = P(C(place[i]), from + (v - (g.Stacked ? 0 : z)) / 2, s);
                    Say(x, y, text, LabelStyle(g, one, Contrast(one.Color)));
                }
        }

        void Line(Group g, Series one, Scale s)
        {
            var ln = one.X.One("spPr", "ln");
            bool drawn = ln.One("noFill") == null && !(scatter && g.X.One("scatterStyle").A("val") == "marker");
            double thick = Math.Clamp((Num(ln.A("w")) ?? 28575) / 12700 * small, .5, 12);
            string dash = ln.One("prstDash").A("val") switch
            {
                "dash" or "sysDash" or "lgDash" => $" stroke-dasharray=\"{F(thick * 4)} {F(thick * 2.5)}\"", "dot" or "sysDot" => $" stroke-dasharray=\"{F(thick)} {F(thick * 1.5)}\"",
                "dashDot" or "lgDashDot" or "sysDashDot" or "lgDashDotDot" or "sysDashDotDot" => $" stroke-dasharray=\"{F(thick * 4)} {F(thick * 2)} {F(thick)} {F(thick * 2)}\"", _ => "",
            };
            (double X, double Y)? Spot(int i, double v) => scatter ? one.At.ElementAtOrDefault(i) is { } x ? (left + across!.T(x) * W, bottom - s.T(v) * H) : null : P(C(place[i]), g.Stacked ? one.Base[i] + v : v, s);
            bool smooth = On(one.X.One("smooth"));
            if (drawn)
                foreach (var run in Runs(one))
                {
                    var p = run.Select(r => Spot(r.I, r.V)).OfType<(double X, double Y)>().ToList();
                    if (p.Count < 2) continue;
                    var d = new StringBuilder($"M{F(p[0].X)} {F(p[0].Y)}");
                    for (int i = 1; i < p.Count; i++)
                        if (!smooth) d.Append($"L{F(p[i].X)} {F(p[i].Y)}");
                        else
                        {
                            var (b, c, e, f) = (p[Math.Max(0, i - 2)], p[i - 1], p[i], p[Math.Min(p.Count - 1, i + 1)]);
                            d.Append($"C{F(c.X + (e.X - b.X) / 6)} {F(Math.Clamp(c.Y + (e.Y - b.Y) / 6, top, bottom))} {F(e.X - (f.X - c.X) / 6)} {F(Math.Clamp(e.Y - (f.Y - c.Y) / 6, top, bottom))} {F(e.X)} {F(e.Y)}");
                        }
                    sb.Append($"<path d=\"{d}\" fill=\"none\" stroke=\"{one.Color}\" stroke-width=\"{F(thick)}\" stroke-linejoin=\"round\" stroke-linecap=\"{(dash.Length > 0 ? "butt" : "round")}\"{dash}/>");
                }
            var me = one.X.One("marker");
            var symbol = me.One("symbol").A("val");
            bool marks = symbol != "none" && (me != null || (scatter ? g.X.One("scatterStyle").A("val") is not ("line" or "smooth" or "none") || !drawn : On(g.X.One("marker"))));
            double m = Math.Clamp((Num(me.One("size").A("val")) ?? 5) * small, 2, 30) / 2;
            var mark = Paint(a.Fill(me.One("spPr"))) ?? one.Color;
            var rim = Paint(a.Fill(me.One("spPr", "ln"))) ?? "none";
            for (int i = 0; i < one.V.Length; i++)
            {
                if (one.V[i] is not { } v || Spot(i, v) is not { } p) continue;
                if (marks)
                {
                    var (x, y) = p;
                    var look = $"fill=\"{mark}\" stroke=\"{rim}\"";
                    sb.Append(symbol switch
                    {
                        "square" => $"<rect x=\"{F(x - m)}\" y=\"{F(y - m)}\" width=\"{F(m * 2)}\" height=\"{F(m * 2)}\" {look}/>",
                        "diamond" => $"<path d=\"M{F(x)} {F(y - m * 1.2)}l{F(m * 1.2)} {F(m * 1.2)}l{F(-m * 1.2)} {F(m * 1.2)}l{F(-m * 1.2)} {F(-m * 1.2)}Z\" {look}/>",
                        "triangle" => $"<path d=\"M{F(x)} {F(y - m)}l{F(m)} {F(m * 2)}h{F(-m * 2)}Z\" {look}/>",
                        "x" or "star" or "plus" => $"<path d=\"M{F(x - m)} {F(y - m)}l{F(m * 2)} {F(m * 2)}M{F(x + m)} {F(y - m)}l{F(-m * 2)} {F(m * 2)}\" stroke=\"{(rim == "none" ? one.Color : rim)}\" stroke-width=\"1.2\"/>",
                        _ => $"<circle cx=\"{F(x)}\" cy=\"{F(y)}\" r=\"{F(m)}\" {look}/>",
                    });
                }
                if (Caption(g, one, i, v, null, d1904) is not { } text) continue;
                var where = (one.X.One("dLbls", "dLblPos") ?? g.X.One("dLbls", "dLblPos")).A("val");
                var st = LabelStyle(g, one, all.Color);
                double off = (marks ? m : 1) + 2;
                switch (where)
                {
                    case "b": Say(p.X, p.Y + off + st.Item1 * .8, text, st); break;
                    case "l": Say(p.X - off, p.Y + st.Item1 * .35, text, st, "end"); break;
                    case "ctr": Say(p.X, p.Y + st.Item1 * .35, text, st); break;
                    case "t": Say(p.X, p.Y - off, text, st); break;
                    default: Say(p.X + off, p.Y + st.Item1 * .35, text, st, "start"); break;
                }
            }
        }
    }

    // ---------- pies ----------

    delegate void Putter(double x, double y, string s, (double Size, string Color, bool Bold) st, string anchor = "middle", double turn = 0);

    static void Pie(StringBuilder sb, Group g, double left, double top, double right, double bottom, (double Size, string Color, bool Bold) all, Around a, bool d1904, Putter put, string gap)
    {
        bool ring = g.Kind == "doughnut";
        var rings = ring ? g.S : g.S.Take(1).ToList();
        bool said = rings.Any(s => Enumerable.Range(0, s.V.Length).Any(i => Caption(g, s, i, 1, .5, d1904) != null));
        double cx = (left + right) / 2, cy = (top + bottom) / 2, r = Math.Max(5, Math.Min(right - left, bottom - top) / 2 - (said && !ring ? all.Size * 1.6 : 2));
        // names beside the slices take their room from the pie
        double most = (right - left) * .27;
        // a name too long to stand there is left to the legend, the number stays
        bool legend = g.X.Parent?.Parent.One("legend") != null;
        string? Said(Series s, int i, double v, double share)
        {
            if (Caption(g, s, i, v, share, d1904) is not { } t || Wide(t, all.Size) <= most || Caption(g, s, i, v, share, d1904, true) is not { } number) return Caption(g, s, i, v, share, d1904);
            return legend || s.Cats.ElementAtOrDefault(i) is not { Length: > 0 } name ? number : Cut(name.Replace('\n', ' '), all.Size, Math.Max(all.Size * 3, most - Wide("; " + number, all.Size))) + "; " + number;
        }
        bool Inside(Series s, double part, string text, double r0, double r1)
        {
            if (ring) return true;
            var pos = (s.X.One("dLbls") ?? g.X.One("dLbls")).One("dLblPos").A("val");
            double rm = r1 * .62, chord = 2 * rm * Math.Sin(Math.Min(part * Math.PI, Math.PI / 2));
            return pos is not "outEnd" && chord > all.Size * 1.3 && Wide(text, all.Size) < Math.Min(chord * 1.2, r1 * .66);
        }
        if (said && !ring && rings[0].V.Sum(v => Math.Abs(v ?? 0)) is > 0 and var whole)
        {
            double beside = 0;
            for (int i = 0; i < rings[0].V.Length; i++)
                if (rings[0].V[i] is { } v && v != 0 && Said(rings[0], i, v, Math.Abs(v) / whole) is { } t && !Inside(rings[0], Math.Abs(v) / whole, t, 0, r)) beside = Math.Max(beside, Math.Min(Wide(t, all.Size), most));
            if (beside > 0) r = Math.Max(5, Math.Min(r, (right - left) / 2 - beside - all.Size * .6));
        }
        var outside = new List<(bool Right, double X, double Y, string Text, (double Size, string Color, bool Bold) St)>();
        double hole = ring ? Math.Clamp(Num(g.X.One("holeSize").A("val")) ?? 50, 10, 90) / 100 * r : 0;
        double start = (Num(g.X.One("firstSliceAng").A("val")) ?? 0) * Math.PI / 180;
        for (int k = 0; k < rings.Count; k++)
        {
            var s = rings[k];
            double r0 = hole + (r - hole) * k / rings.Count, r1 = hole + (r - hole) * (k + 1) / rings.Count;
            double sum = s.V.Sum(v => Math.Abs(v ?? 0)), at = start;
            if (sum <= 0) continue;
            for (int i = 0; i < s.V.Length; i++)
            {
                double part = Math.Abs(s.V[i] ?? 0) / sum;
                if (part <= 0) continue;
                double to = at + part * 2 * Math.PI, mid = (at + to) / 2;
                (double X, double Y) On_(double rr, double an) => (cx + rr * Math.Sin(an), cy - rr * Math.Cos(an));
                double push = Math.Clamp(Num((s.X.K("dPt").FirstOrDefault(p => p.One("idx").A("val") == i.ToString()).One("explosion") ?? s.X.One("explosion")).A("val")) ?? 0, 0, 100) / 100 * r * .3;
                var (ox, oy) = (push * Math.Sin(mid), -push * Math.Cos(mid));
                var color = PointColor(g, s, i, a);
                string D(double an, double rr) { var p = On_(rr, an); return $"{F(p.X + ox)} {F(p.Y + oy)}"; }
                int big = part > .5 ? 1 : 0;
                string path = part > .9999
                    ? $"M{D(0, r1)}A{F(r1)} {F(r1)} 0 1 1 {D(Math.PI, r1)}A{F(r1)} {F(r1)} 0 1 1 {D(0, r1)}Z" + (r0 > 0 ? $"M{D(0, r0)}A{F(r0)} {F(r0)} 0 1 0 {D(Math.PI, r0)}A{F(r0)} {F(r0)} 0 1 0 {D(0, r0)}Z" : "")
                    : r0 > 0 ? $"M{D(at, r1)}A{F(r1)} {F(r1)} 0 {big} 1 {D(to, r1)}L{D(to, r0)}A{F(r0)} {F(r0)} 0 {big} 0 {D(at, r0)}Z"
                    : $"M{F(cx + ox)} {F(cy + oy)}L{D(at, r1)}A{F(r1)} {F(r1)} 0 {big} 1 {D(to, r1)}Z";
                sb.Append($"<path d=\"{path}\" fill=\"{color}\" fill-rule=\"evenodd\" stroke=\"{gap}\" stroke-width=\"{(part > .9999 ? 0 : 1)}\"/>");
                at = to;
                if (Said(s, i, s.V[i]!.Value, part) is not { } text) continue;
                var ls = s.X.One("dLbls") ?? g.X.One("dLbls");
                double size = all.Size;
                double rm = ring ? (r0 + r1) / 2 : r1 * .62;
                // inside when the slice has the room for it
                double chord = 2 * rm * Math.Sin(Math.Min(part * Math.PI, Math.PI / 2));
                bool inside = Inside(s, part, text, r0, r1);
                if (ring && chord < size) continue;
                var st = Style(ls.One("txPr"), size, inside ? Contrast(color) : all.Color, a);
                st.Size = Math.Min(st.Size, size * 1.6);
                var spot = On_(inside ? rm : r1 + size * .5, mid);
                if (inside) put(spot.X + ox, spot.Y + oy + size * .35, text, st);
                else outside.Add((Math.Sin(mid) >= 0, spot.X + ox, spot.Y + oy + size * .35, Cut(text, st.Size, most), st));
            }
        }
        // each side from top to bottom, none over another
        foreach (var side in outside.GroupBy(o => o.Right))
        {
            var list = side.OrderBy(o => o.Y).ToList();
            var y = list.Select(o => o.Y).ToArray();
            for (int i = 1; i < y.Length; i++) y[i] = Math.Max(y[i], y[i - 1] + list[i].St.Size * 1.1);
            for (int i = y.Length - 1; i >= 0; i--) y[i] = Math.Min(y[i], i == y.Length - 1 ? bottom : y[i + 1] - list[i].St.Size * 1.1);
            for (int i = 0; i < y.Length; i++) if (y[i] > top - 2) put(list[i].X, y[i], list[i].Text, list[i].St, side.Key ? "start" : "end");
        }
    }

    // ---------- reading ----------

    static (double?[] V, string Format) Numbers(XElement? e, Around a)
    {
        var data = e.One("numRef", "numCache") ?? e.One("numLit") ?? e.One("strRef", "strCache");
        if (data == null) return a.Cells != null && (e.One("numRef", "f") ?? e.One("strRef", "f"))?.Value is { } f && a.Cells(f, false) is { } cells ? ([.. cells.V.Take(MaxPoints + 1).Select(Num)], cells.Format) : ([], "General");
        var v = new double?[Length(data)];
        foreach (var p in data.K("pt")) if (int.TryParse(p.A("idx"), out int i) && i >= 0 && i < v.Length) v[i] = Num(p.One("v")?.Value);
        return (v, data.One("formatCode")?.Value is { Length: > 0 } fmt ? fmt : "General");
    }

    static int Length(XElement data) => (int)Math.Clamp(Math.Max(Num(data.One("ptCount").A("val")) ?? 0, data.K("pt").Select(p => (Num(p.A("idx")) ?? 0) + 1).DefaultIfEmpty().Max()), 0, MaxPoints + 1);

    static string[] Strings(XElement? e, Around a, bool d1904)
    {
        if (e == null) return [];
        if (e.One("multiLvlStrRef", "multiLvlStrCache") is { } many)
        {
            // the inner names, the outer ones on a line of their own where they begin
            var levels = many.K("lvl").Take(4).ToList();
            var r = new string[Length(many)];
            Array.Fill(r, "");
            foreach (var l in levels)
                foreach (var p in l.K("pt"))
                    if (int.TryParse(p.A("idx"), out int i) && i >= 0 && i < r.Length && p.One("v")?.Value is { Length: > 0 } t) r[i] += (l == levels[0] ? "" : "\n") + t;
            return r;
        }
        if ((e.One("strRef", "strCache") ?? e.One("strLit")) is { } s)
        {
            var r = new string[Length(s)];
            Array.Fill(r, "");
            foreach (var p in s.K("pt")) if (int.TryParse(p.A("idx"), out int i) && i >= 0 && i < r.Length) r[i] = p.One("v")?.Value.Trim() ?? "";
            return r;
        }
        if ((e.One("numRef", "numCache") ?? e.One("numLit")) is { })
        {
            var (v, fmt) = Numbers(e, a);
            return [.. v.Select(x => x is { } n ? Ooxml.Number(n, fmt, d1904).Trim() : "")];
        }
        return a.Cells != null && (e.One("strRef", "f") ?? e.One("numRef", "f") ?? e.One("multiLvlStrRef", "f"))?.Value is { } f && a.Cells(f, true) is { } cells ? [.. cells.V.Take(MaxPoints + 1)] : [];
    }

    static void Stack(Group g)
    {
        if (!g.Stacked) return;
        int n = g.S.Max(s => s.V.Length);
        double[] up = new double[n], down = new double[n];
        var total = Enumerable.Range(0, n).Select(i => g.S.Sum(s => Math.Abs(s.V.ElementAtOrDefault(i) ?? 0))).ToArray();
        foreach (var s in g.S)
        {
            // what a label says stays the number of the file, so the shares get their own copy
            if (g.Percent) s.At = s.V;
            if (g.Percent) s.V = [.. s.V.Select((v, i) => v is { } x ? total[i] > 0 ? x / total[i] : 0 : (double?)null)];
            s.Base = new double[s.V.Length];
            for (int i = 0; i < s.V.Length; i++)
            {
                double v = s.V[i] ?? 0;
                // areas and lines pile up as they are, bars below zero go down on their own
                var side = v < 0 && g.Kind is "col" or "bar" && v < 0 ? down : up;
                s.Base[i] = side[i];
                side[i] += v;
            }
        }
    }

    /// <summary>What is written at a point, or null.</summary>
    static string? Caption(Group g, Series s, int i, double v, double? share, bool d1904, bool brief = false)
    {
        var ls = s.X.One("dLbls") ?? g.X.One("dLbls");
        if (ls == null) return null;
        var own = ls.K("dLbl").FirstOrDefault(d => d.One("idx").A("val") == i.ToString());
        if (own != null && On(own.One("delete")) || own == null && On(ls.One("delete"))) return null;
        if (Text(own.One("tx", "rich")) is { Length: > 0 } text) return text;
        var from = own ?? ls;
        if (g.Percent && i < s.At.Length && s.At[i] is { } real) v = real;
        var parts = new List<string>();
        if (!brief && On(from.One("showSerName")) && s.Name.Length > 0) parts.Add(s.Name);
        if (!brief && On(from.One("showCatName")) && s.Cats.ElementAtOrDefault(i) is { Length: > 0 } cat) parts.Add(cat.Replace('\n', ' '));
        var nf = from.One("numFmt") ?? ls.One("numFmt");
        var fmt = nf != null && nf.A("sourceLinked") is not ("1" or "true") ? nf.A("formatCode") : null;
        bool percent = share != null && On(from.One("showPercent"));
        if (On(from.One("showVal"))) parts.Add(Ooxml.Number(v, percent ? s.Format : fmt ?? s.Format, d1904).Trim());
        if (percent) parts.Add(Ooxml.Number(share!.Value, fmt is { } p && p.Contains('%') ? p : "0%"));
        return parts.Count == 0 ? null : string.Join(from.One("separator")?.Value.ReplaceLineEndings(" ") is { Length: > 0 } sep ? sep : "; ", parts);
    }

    // ---------- looks ----------

    /// <summary>A CSS colour an SVG attribute can hold; a gradient gives its first colour.</summary>
    static string? Paint(string? css) => css == null ? null : css.StartsWith("linear", StringComparison.Ordinal) ? Regex.Match(css, @"rgba\([^)]*\)") is { Success: true } m ? m.Value : null : css;

    static string Auto(int i, Around a)
    {
        var hex = a.Accent(i % 6);
        if (!Regex.IsMatch(hex, "^[0-9A-Fa-f]{6}$")) hex = "808080";
        double k = (i / 6 % 4) switch { 0 => 1, 1 => .6, 2 => 1.35, _ => .8 }; // the seventh series is a darker first one, and so on
        int B(int at) { double c = System.Convert.ToInt32(hex.Substring(at, 2), 16); return (int)Math.Clamp(k > 1 ? c + (255 - c) * (k - 1) : c * k, 0, 255); }
        return $"rgba({B(0)},{B(2)},{B(4)},1)";
    }

    static string? Own(Series s, int i, Around a) => s.X.K("dPt").FirstOrDefault(p => p.One("idx").A("val") == i.ToString()) is { } d ? Paint(a.Fill(d.One("spPr"))) : null;

    static string PointColor(Group g, Series s, int i, Around a) => Own(s, i, a) ?? (On(g.X.One("varyColors"), true) ? Auto(i, a) : s.Color);

    static string Contrast(string color) => Regex.Match(color, @"^rgba\((\d+),(\d+),(\d+),") is { Success: true } m
        && int.Parse(m.Groups[1].Value) * .3 + int.Parse(m.Groups[2].Value) * .59 + int.Parse(m.Groups[3].Value) * .11 < 150 ? "#fff" : "#333";

    static (double Size, string Color, bool Bold) Style(XElement? rich, double size, string color, Around a)
    {
        var p = rich?.Descendants().FirstOrDefault(e => e.Name.LocalName == "rPr" && e.A("sz").Length > 0) ?? rich?.Descendants().FirstOrDefault(e => e.Name.LocalName == "defRPr") ?? rich?.Descendants().FirstOrDefault(e => e.Name.LocalName == "rPr");
        var c = rich?.Descendants().Where(e => e.Name.LocalName is "rPr" or "defRPr").Select(e => Paint(a.Fill(e))).FirstOrDefault(x => x is not (null or "none"));
        return (Num(p.A("sz")) is { } s ? Math.Clamp(s / 100, 4, 60) : size, c ?? color, p.A("b") is "1" or "true");
    }

    static double Nice(double v)
    {
        double k = Math.Pow(10, Math.Floor(Math.Log10(v))), m = v / k;
        return (m <= 1.0001 ? 1 : m <= 2.0001 ? 2 : m <= 5.0001 ? 5 : 10) * k;
    }

    static List<string> Wrap(string s, double size, double room, int most)
    {
        var lines = new List<string>();
        if (s.Length > 4000) s = s[..4000];
        foreach (var part in s.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = "";
            foreach (var word in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (line.Length == 0) line = word; else if (Wide(line + " " + word, size) <= room) line += " " + word; else { lines.Add(line); line = word; }
            lines.Add(line);
        }
        if (lines.Count > most) { lines[most - 1] += "…"; lines.RemoveRange(most, lines.Count - most); }
        return [.. lines.Select(l => Cut(l, size, room))];
    }
}
