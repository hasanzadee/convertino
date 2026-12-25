using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace Convertino.Services;

/// <summary>
/// The tables of a PDF as an Excel book, a sheet per table. Tables with ruling lines are read from the lines (merged cells
/// included), those without from the empty columns between the words. Numbers become numbers.
/// </summary>
public static partial class PdfTables
{
    /// <summary>A cell that covers more than one: its place (rows and columns from 0) and size.</summary>
    internal sealed record Merge(int Row, int Col, int Rows, int Cols);
    internal sealed record Table(int Page, double Top, string[][] Cells, List<Merge> Merges);

    readonly record struct W(string Text, double X1, double Y1, double X2, double Y2, double Size) // y down
    {
        public double Cx => (X1 + X2) / 2;
        public double Cy => (Y1 + Y2) / 2;
    }

    const int MaxPages = 3000, MaxTables = 1000, MaxSegments = 20000;

    public static async Task Run(Job job)
    {
        int tables = 0, rows = 0;
        for (int i = 0; i < job.Inputs.Count; i++)
        {
            var src = job.Inputs[i];
            job.Report(i, job.Inputs.Count);
            var (found, letters) = await Task.Run(() => Find(src, job.Token, p => job.Report(i, job.Inputs.Count, p)), job.Token);
            if (found.Count == 0)
            {
                if (job.Inputs.Count > 1 && (i < job.Inputs.Count - 1 || job.Outputs.Count > 0)) continue;
                throw new IOException(letters ? L.En("No tables found in this PDF") : L.En("This PDF is a scan without text: make it searchable first"));
            }
            var dst = Paths.Beside(src, "xlsx");
            await Task.Run(() => Write(found, dst), job.Token);
            job.Outputs.Add(dst);
            tables += found.Count;
            rows += found.Sum(t => t.Cells.Length);
        }
        job.Summary = L.N(tables, "{0} table", "{0} tables") + " · " + L.N(rows, "{0:N0} row", "{0:N0} rows");
        job.Saved = 0;
    }

    internal static (List<Table> Tables, bool Letters) Find(string path, CancellationToken ct, Action<double>? progress = null)
    {
        var all = new List<Table>();
        bool letters = false;
        if (PdfFacts.Of(path).Encrypted) PdfInk.Open(path).Dispose(); // says it's locked
        using var doc = UglyToad.PdfPig.PdfDocument.Open(path);
        int n = Math.Min(doc.NumberOfPages, MaxPages);
        for (int p = 1; p <= n && all.Count < MaxTables; p++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke((p - 1.0) / n);
            try
            {
                var page = doc.GetPage(p);
                double h = page.Height;
                var words = page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text)).Take(60000)
                    .Select(w => new W(w.Text, w.BoundingBox.Left, h - w.BoundingBox.Top, w.BoundingBox.Right, h - w.BoundingBox.Bottom, Math.Max(3, w.Letters.Average(l => l.PointSize)))).ToList();
                letters |= words.Count > 0;
                if (words.Count < 4) continue;
                var here = Ruled(page, h, words, out var left);
                here.AddRange(Unruled(left));
                all.AddRange(here.OrderBy(t => t.Top).Select(t => t with { Page = p }));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error($"tables of page {p}", ex); }
        }
        return (all, letters);
    }

    // ---------- with lines ----------

    /// <summary>A ruling line: at <c>At</c> across, from <c>A</c> to <c>B</c> along.</summary>
    readonly record struct Seg(double At, double A, double B);

    static (List<Seg> H, List<Seg> V) Lines(Page page, double h)
    {
        List<Seg> hs = [], vs = [];
        void Add(double x1, double y1, double x2, double y2)
        {
            if (hs.Count + vs.Count > MaxSegments) return;
            (y1, y2) = (h - y1, h - y2);
            if (Math.Abs(y1 - y2) < 1 && Math.Abs(x1 - x2) > 4) hs.Add(new((y1 + y2) / 2, Math.Min(x1, x2), Math.Max(x1, x2)));
            else if (Math.Abs(x1 - x2) < 1 && Math.Abs(y1 - y2) > 4) vs.Add(new((x1 + x2) / 2, Math.Min(y1, y2), Math.Max(y1, y2)));
        }
        foreach (var path in page.Paths)
        {
            if (path.IsClipping || !path.IsStroked && !path.IsFilled) continue;
            foreach (var sub in path)
            {
                if (path.IsFilled && sub.GetBoundingRectangle() is { } r && (r.Width < 3 || r.Height < 3))
                {
                    // a line drawn as a thin filled box
                    if (r.Width >= r.Height) Add(r.Left, (r.Top + r.Bottom) / 2, r.Right, (r.Top + r.Bottom) / 2); else Add((r.Left + r.Right) / 2, r.Top, (r.Left + r.Right) / 2, r.Bottom);
                    continue;
                }
                if (!path.IsStroked) continue;
                PdfPoint? start = null, at = null;
                foreach (var c in sub.Commands)
                    switch (c)
                    {
                        case PdfSubpath.Move m: start = at = m.Location; break;
                        case PdfSubpath.Line l: Add(l.From.X, l.From.Y, l.To.X, l.To.Y); at = l.To; break;
                        case PdfSubpath.Close when start is { } a && at is { } b: Add(b.X, b.Y, a.X, a.Y); break;
                    }
            }
        }
        return (Join(hs), Join(vs));
    }

    /// <summary>Pieces on the same line become one.</summary>
    static List<Seg> Join(List<Seg> segs)
    {
        var list = new List<Seg>();
        foreach (var row in Cluster(segs.OrderBy(s => s.At), s => s.At, 1.5))
        {
            double at = row.Average(s => s.At);
            Seg? now = null;
            foreach (var s in row.OrderBy(s => s.A))
                if (now is { } c && s.A <= c.B + 2.5) now = c with { B = Math.Max(c.B, s.B) };
                else { if (now is { } done) list.Add(done); now = new Seg(at, s.A, s.B); }
            if (now is { } last) list.Add(last);
        }
        return list;
    }

    static List<List<T>> Cluster<T>(IEnumerable<T> sorted, Func<T, double> at, double gap)
    {
        var all = new List<List<T>>();
        double last = double.NegativeInfinity;
        foreach (var x in sorted)
        {
            if (at(x) - last > gap) all.Add([]);
            all[^1].Add(x);
            last = at(x);
        }
        return all;
    }

    static List<Table> Ruled(Page page, double height, List<W> words, out List<W> left)
    {
        left = words;
        var (hs, vs) = Lines(page, height);
        var tables = new List<Table>();
        if (hs.Count < 2 || vs.Count == 0 || (long)hs.Count * vs.Count > 20_000_000) return tables;
        // lines that touch belong to the same table
        const double near = 3;
        var root = Enumerable.Range(0, hs.Count + vs.Count).ToArray();
        int Root(int i) { while (root[i] != i) i = root[i] = root[root[i]]; return i; }
        for (int i = 0; i < hs.Count; i++)
            for (int j = 0; j < vs.Count; j++)
                if (vs[j].At >= hs[i].A - near && vs[j].At <= hs[i].B + near && hs[i].At >= vs[j].A - near && hs[i].At <= vs[j].B + near) root[Root(i)] = Root(hs.Count + j);
        var used = new HashSet<W>();
        foreach (var g in Enumerable.Range(0, root.Length).GroupBy(Root))
        {
            var h = g.Where(i => i < hs.Count).Select(i => hs[i]).ToList();
            var v = g.Where(i => i >= hs.Count).Select(i => vs[i - hs.Count]).ToList();
            if (h.Count < 2 || v.Count == 0) continue;
            // the ends of the lines count too: many tables have no line down their sides
            double[] Marks(IEnumerable<double> at, double a, double b)
            {
                var m = Cluster(at.Order(), x => x, 2.5).Select(c => c.Average()).ToList();
                if (m[0] - a > 6) m.Insert(0, a);
                if (b - m[^1] > 6) m.Add(b);
                return [.. m];
            }
            var xs = Marks(v.Select(s => s.At), h.Min(s => s.A), h.Max(s => s.B));
            var ys = Marks(h.Select(s => s.At), v.Min(s => s.A), v.Max(s => s.B));
            int cols = xs.Length - 1, rows = ys.Length - 1;
            if (cols < 2 || rows < 1 || cols > 300 || rows > 3000) continue;
            var inside = words.Where(w => !used.Contains(w) && w.Cx > xs[0] && w.Cx < xs[^1] && w.Cy > ys[0] && w.Cy < ys[^1]).ToList();
            if (inside.Count < 3) continue;

            // neighbours with no line between them are one cell
            var cell = Enumerable.Range(0, rows * cols).ToArray();
            int Cell(int i) { while (cell[i] != i) i = cell[i] = cell[cell[i]]; return i; }
            bool Wall(List<Seg> segs, double at, double a, double b) => segs.Any(s => Math.Abs(s.At - at) < 3 && s.A <= a + (b - a) * .3 && s.B >= b - (b - a) * .3);
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    if (c + 1 < cols && !Wall(v, xs[c + 1], ys[r], ys[r + 1])) cell[Cell(r * cols + c + 1)] = Cell(r * cols + c);
                    if (r + 1 < rows && !Wall(h, ys[r + 1], xs[c], xs[c + 1])) cell[Cell((r + 1) * cols + c)] = Cell(r * cols + c);
                }
            var area = Enumerable.Range(0, rows * cols).GroupBy(Cell).Select(a => (R1: a.Min(i => i / cols), C1: a.Min(i => i % cols), R2: a.Max(i => i / cols), C2: a.Max(i => i % cols), N: a.Count())).ToList();
            if (area.Count < 3) continue; // a frame around something, not a table
            var text = new Dictionary<(int, int), List<W>>();
            int At(double[] m, double x) { int i = Array.BinarySearch(m, x); return Math.Clamp(i < 0 ? ~i - 1 : i, 0, m.Length - 2); }
            var home = new Dictionary<int, (int R1, int C1, int R2, int C2)>();
            foreach (var a in area) for (int r = a.R1; r <= a.R2; r++) for (int c = a.C1; c <= a.C2; c++) home.TryAdd(r * cols + c, (a.R1, a.C1, a.R2, a.C2));
            foreach (var w in inside)
            {
                var o = home[At(ys, w.Cy) * cols + At(xs, w.Cx)];
                if (!text.TryGetValue((o.R1, o.C1), out var l)) text[(o.R1, o.C1)] = l = [];
                l.Add(w);
            }
            if (text.Count < 3 || text.Keys.Select(k => k.Item2).Distinct().Count() < 2) continue;

            var grid = new List<string[]>();
            var merges = new List<Merge>();
            var rowAt = new int[rows + 1];
            var split = new HashSet<int>();
            for (int r = 0; r < rows; r++)
            {
                rowAt[r] = grid.Count;
                var here = Enumerable.Range(0, cols).Select(c => text.GetValueOrDefault((r, c))).ToList();
                // only the head has lines under it and the rest is one tall row: split where the text lines are level in several columns
                var bands = here.All(c => c == null) ? [] : Rows([.. here.Where(c => c != null).SelectMany(c => c!)]);
                bool tall = bands.Count >= 3 && here.Count(c => c != null && Rows(c).Count >= bands.Count * .7) >= 2 && !area.Any(a => a.R1 <= r && a.R2 >= r && a.R2 > a.R1);
                if (tall) split.Add(r);
                if (tall)
                    foreach (var b in bands) grid.Add([.. here.Select(c => Say(c?.Where(b.Contains)))]);
                else grid.Add([.. here.Select(Say)]);
            }
            rowAt[rows] = grid.Count;
            foreach (var a in area)
                // a row that became several lines: each line is merged on its own, or all but the first would be hidden
                if (split.Contains(a.R1)) { if (a.C2 > a.C1) for (int y = rowAt[a.R1]; y < rowAt[a.R1 + 1]; y++) merges.Add(new(y, a.C1, 1, a.C2 - a.C1 + 1)); }
                else if (a.N > 1 && a.N == (a.R2 - a.R1 + 1) * (a.C2 - a.C1 + 1)) merges.Add(new(rowAt[a.R1], a.C1, rowAt[a.R2 + 1] - rowAt[a.R1], a.C2 - a.C1 + 1));
            merges.RemoveAll(m => m.Rows * m.Cols < 2);
            used.UnionWith(inside);
            tables.Add(Tidy(new(0, ys[0], [.. grid], merges)));
        }
        if (used.Count > 0) left = [.. words.Where(w => !used.Contains(w))];
        return tables;
    }

    /// <summary>Words by text line, top to bottom, each line left to right.</summary>
    static List<List<W>> Rows(List<W> words)
    {
        var rows = new List<List<W>>();
        double bottom = 0, top = 0;
        foreach (var w in words.OrderBy(w => w.Cy))
        {
            if (rows.Count > 0 && w.Cy < bottom && w.Cy > top - w.Size) { rows[^1].Add(w); continue; }
            rows.Add([w]);
            // a comma or dash is much lower than the line: at least half an em counts
            double half = Math.Max((w.Y2 - w.Y1) / 2, w.Size * .4);
            (top, bottom) = (w.Cy - half, w.Cy + half);
        }
        foreach (var r in rows) r.Sort((a, b) => a.X1.CompareTo(b.X1));
        return rows;
    }

    static string Say(IEnumerable<W>? words) => words == null ? "" : string.Join(' ', Rows([.. words]).SelectMany(r => r).Select(w => w.Text)).Normalize(NormalizationForm.FormC);

    /// <summary>Without rows and columns that are empty at the edges or doubled lines left behind.</summary>
    static Table Tidy(Table t)
    {
        int cols = t.Cells.Max(r => r.Length);
        bool Held(Func<Merge, bool> by) => t.Merges.Any(by);
        var rows = Enumerable.Range(0, t.Cells.Length).Where(r => t.Cells[r].Any(c => c.Length > 0) || Held(m => m.Rows > 1 && r >= m.Row && r < m.Row + m.Rows)).ToList();
        var keep = Enumerable.Range(0, cols).Where(c => t.Cells.Any(r => c < r.Length && r[c].Length > 0) || Held(m => m.Cols > 1 && c >= m.Col && c < m.Col + m.Cols)).ToList();
        if (rows.Count == t.Cells.Length && keep.Count == cols) return t;
        var merges = t.Merges.Select(m => new Merge(rows.FindIndex(r => r >= m.Row), keep.FindIndex(c => c >= m.Col), rows.Count(r => r >= m.Row && r < m.Row + m.Rows), keep.Count(c => c >= m.Col && c < m.Col + m.Cols)))
            .Where(m => m.Row >= 0 && m.Col >= 0 && m.Rows * m.Cols > 1).ToList();
        return t with { Cells = [.. rows.Select(r => keep.Select(c => c < t.Cells[r].Length ? t.Cells[r][c] : "").ToArray())], Merges = merges };
    }

    // ---------- without lines ----------

    static List<Table> Unruled(List<W> words)
    {
        var tables = new List<Table>();
        if (words.Count < 6) return tables;
        var lines = Rows(words).Select(r => (Words: r, Parts: Parts(r), Y1: r.Min(w => w.Y1), Y2: r.Max(w => w.Y2), Size: r.Average(w => w.Size))).ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Parts.Count < 2) continue;
            // as far down as the lines come in pieces; one unbroken line in between is a long cell or a subheading
            int end = i;
            for (int j = i + 1; j < lines.Count; j++)
            {
                if (lines[j].Y1 - lines[j - 1].Y2 > Math.Max(lines[j].Size, lines[j - 1].Size) * 2.2) break;
                if (lines[j].Parts.Count >= 2) end = j; else if (j - end > 1) break;
            }
            if (end - i >= 2 && Block([.. lines.Skip(i).Take(end - i + 1).Select(l => l.Parts)]) is { } cells)
            {
                tables.Add(new(0, lines[i].Y1, cells, []));
                i = end;
            }
            else if (end > i) i = end;
        }
        return tables;
    }

    /// <summary>A line cut where the gap is wider than a space can be.</summary>
    static List<List<W>> Parts(List<W> line)
    {
        var parts = new List<List<W>>();
        foreach (var w in line)
            if (parts.Count == 0 || w.X1 - parts[^1][^1].X2 > Math.Max(w.Size, parts[^1][^1].Size)) parts.Add([w]); else parts[^1].Add(w);
        return parts;
    }

    static string[][]? Block(List<List<List<W>>> rows)
    {
        double x0 = rows.Min(r => r[0][0].X1), x1 = rows.Max(r => r[^1][^1].X2);
        int n = (int)Math.Clamp(x1 - x0 + 2, 2, 20000);
        var over = new int[n];
        foreach (var r in rows)
            foreach (var p in r)
                for (int x = Math.Clamp((int)(p[0].X1 - x0), 0, n - 1); x <= Math.Clamp((int)Math.Ceiling(p[^1].X2 - x0), 0, n - 1); x++) over[x]++;
        // a column starts after a gap that (nearly) no line crosses
        int allowed = rows.Count / 10;
        var gaps = new List<double>();
        for (int x = 0; x < n;)
        {
            if (over[x] > allowed) { x++; continue; }
            int from = x;
            while (x < n && over[x] <= allowed) x++;
            if (from > 0 && x < n && x - from >= 4) gaps.Add(x0 + (from + x) / 2.0);
        }
        if (gaps.Count == 0) return null;
        int cols = gaps.Count + 1;
        var cells = rows.Select(r =>
        {
            var c = Enumerable.Range(0, cols).Select(_ => new List<W>()).ToArray();
            foreach (var p in r)
                if (p.Count > 0 && gaps.Any(g => g > p[0].X1 && g < p[^1].X2) && allowed > 0) c[gaps.Count(g => g < p[0].X1)].AddRange(p); // a title across columns stays whole
                else foreach (var w in p) c[gaps.Count(g => g < w.Cx)].Add(w);
            return c.Select(l => string.Join(' ', l.Select(w => w.Text)).Normalize(NormalizationForm.FormC)).ToArray();
        }).ToArray();
        // text set in columns looks the same from afar: long pieces without numbers
        var filled = cells.SelectMany(r => r).Where(c => c.Length > 0).ToList();
        if (cells.Count(r => r.Count(c => c.Length > 0) >= 2) < 3) return null;
        double perCell = filled.Average(c => c.Count(ch => ch == ' ') + 1), numbers = filled.Count(c => NumberLike().IsMatch(c)) / (double)filled.Count;
        return perCell > 4 && numbers < .2 || cols > 60 ? null : cells;
    }

    // ---------- numbers ----------

    [GeneratedRegex(@"^\s*(?<open>\()?\s*(?<sign>[-+\u2212\u2013])?\s*(?<pre>[$€£¥₽₼₺₴₸]|USD|EUR|AZN|RUB|TRY|GBP)?\s*(?<sign2>[-\u2212])?(?<num>\d[\d.,'\u2019 \u00A0\u202F]*)\s*(?<post>[%$€£¥₽₼₺₴₸]|USD|EUR|AZN|RUB|TRY|GBP|руб\.?)?\s*(?<close>\))?\s*$")]
    private static partial Regex NumberLike();

    internal readonly record struct Value(double Number, string Format);

    /// <summary>+ for a decimal comma, − for a decimal point, 0 when the text doesn't tell.</summary>
    static int Vote(string s)
    {
        var m = NumberLike().Match(s);
        if (!m.Success) return 0;
        var t = m.Groups["num"].Value.Trim();
        int c = t.LastIndexOf(','), p = t.LastIndexOf('.');
        if (c >= 0 && p >= 0) return c > p ? 1 : -1;
        if (c < 0 && p < 0) return 0;
        char mark = c >= 0 ? ',' : '.';
        int at = Math.Max(c, p), after = t.Length - at - 1;
        if (t.Count(x => x == mark) > 1) return mark == ',' ? -1 : 1;                        // 1,234,567 groups with it
        if (after != 3 || at > 3 || t.StartsWith('0')) return mark == ',' ? 1 : -1;           // 12,5
        return 0;                                                                            // 1,234
    }

    internal static Value? Parse(string s, bool comma)
    {
        var m = NumberLike().Match(s);
        if (!m.Success || m.Groups["open"].Success != m.Groups["close"].Success) return null;
        var t = m.Groups["num"].Value.Trim().Replace('\u00A0', ' ').Replace('\u202F', ' ').Replace('\u2019', '\'');
        char point = comma ? ',' : '.';
        int at = t.IndexOf(point);
        if (at >= 0 && t.IndexOf(point, at + 1) >= 0) return null;
        string whole = at < 0 ? t : t[..at], part = at < 0 ? "" : t[(at + 1)..];
        if (part.Any(c => !char.IsAsciiDigit(c)) || at >= 0 && part.Length == 0) return null;
        bool grouped = whole.Any(c => !char.IsAsciiDigit(c));
        if (grouped)
        {
            var marks = whole.Where(c => !char.IsAsciiDigit(c)).Distinct().ToList();
            var g = whole.Split(marks[0]);
            if (marks.Count > 1 || g[0].Length is 0 or > 3 || g.Skip(1).Any(x => x.Length != 3)) return null; // a date, a phone, a version
            whole = string.Concat(g);
        }
        // codes and long ids stay text: as numbers they'd lose their zeros or last digits
        if (whole.Length > 1 && whole[0] == '0' || whole.Length + part.Length > 15 || part.Length > 10) return null;
        if (!double.TryParse(whole + "." + part + "0", NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return null;
        bool minus = m.Groups["open"].Success || m.Groups["sign"].Value is "-" or "\u2212" or "\u2013" || m.Groups["sign2"].Success;
        string pre = m.Groups["pre"].Value, post = m.Groups["post"].Value, f = (grouped ? "#,##0" : "0") + (part.Length > 0 ? "." + new string('0', part.Length) : "");
        if (pre.Length > 0 && post.Length > 0) return null;
        if (post == "%") { v /= 100; f += "%"; }
        else if (pre.Length > 0) f = $"\"{pre}\"{f}";
        else if (post.Length > 0) f = $"{f}\\ \"{post}\"";
        return new(minus ? -v : v, f == "0" ? "" : f);
    }

    // ---------- the book ----------

    internal static string X(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (var r in s.EnumerateRunes())
            switch (r.Value)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case < 32 and not (9 or 10 or 13) or 0xFFFE or 0xFFFF: break;
                default: sb.Append(r); break;
            }
        return sb.ToString();
    }

    internal static string Ref(int row, int col)
    {
        var s = "";
        for (int c = col + 1; c > 0; c = (c - 1) / 26) s = (char)('A' + (c - 1) % 26) + s;
        return s + (row + 1);
    }

    static void Write(List<Table> tables, string dst)
    {
        int overall = tables.Sum(t => t.Cells.Sum(r => r.Sum(Vote)));
        var formats = new List<string>();
        using var zip = ZipFile.Open(dst, ZipArchiveMode.Create);
        void Part(string name, string xml)
        {
            using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
            w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" + xml);
        }
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", pack = "http://schemas.openxmlformats.org/package/2006";
        var names = new List<string>();
        for (int i = 0; i < tables.Count; i++)
        {
            var t = tables[i];
            int nth = tables.Take(i).Count(x => x.Page == t.Page);
            names.Add(L.T("Page {0}", t.Page) + (nth > 0 ? $" ({nth + 1})" : ""));
            int vote = t.Cells.Sum(r => r.Sum(Vote));
            bool comma = (vote != 0 ? vote : overall) > 0;
            int cols = t.Cells.Max(r => r.Length);
            // a first row of words over the rest is a heading
            bool head = t.Cells.Length > 1 && t.Cells[0].Any(c => c.Length > 0) && t.Cells[0].All(c => c.Length == 0 || Parse(c, comma) == null) && t.Cells.Skip(1).Any(r => r.Any(c => Parse(c, comma) != null));
            var wide = new int[cols];
            var data = new StringBuilder();
            for (int r = 0; r < t.Cells.Length; r++)
            {
                data.Append($"<row r=\"{r + 1}\">");
                for (int c = 0; c < t.Cells[r].Length; c++)
                {
                    var s = t.Cells[r][c];
                    if (s.Length == 0) continue;
                    if (s.Length > 32000) s = s[..32000];
                    if (!t.Merges.Any(m => m.Row == r && m.Col == c && m.Cols > 1)) wide[c] = Math.Max(wide[c], s.Length);
                    if (Parse(s, comma) is { } v)
                    {
                        int style = 0;
                        if (v.Format.Length > 0) { style = formats.IndexOf(v.Format); if (style < 0) { style = formats.Count; formats.Add(v.Format); } style += 2; }
                        data.Append($"<c r=\"{Ref(r, c)}\"{(style > 0 ? $" s=\"{style}\"" : "")}><v>{v.Number.ToString("R", CultureInfo.InvariantCulture)}</v></c>");
                    }
                    else data.Append($"<c r=\"{Ref(r, c)}\"{(head && r == 0 ? " s=\"1\"" : "")} t=\"inlineStr\"><is><t xml:space=\"preserve\">{X(s)}</t></is></c>");
                }
                data.Append("</row>");
            }
            Part($"xl/worksheets/sheet{i + 1}.xml", $"<worksheet xmlns=\"{main}\">"
                + (head ? "<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>" : "")
                + "<cols>" + string.Concat(wide.Select((w, c) => $"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{Math.Clamp(w * 1.1 + 2, 8, 60).ToString("0.#", CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>")) + "</cols>"
                + $"<sheetData>{data}</sheetData>"
                + (t.Merges.Count > 0 ? $"<mergeCells count=\"{t.Merges.Count}\">" + string.Concat(t.Merges.Select(m => $"<mergeCell ref=\"{Ref(m.Row, m.Col)}:{Ref(m.Row + m.Rows - 1, m.Col + m.Cols - 1)}\"/>")) + "</mergeCells>" : "")
                + "</worksheet>");
        }
        Part("xl/styles.xml", $"<styleSheet xmlns=\"{main}\">"
            + (formats.Count > 0 ? $"<numFmts count=\"{formats.Count}\">" + string.Concat(formats.Select((f, i) => $"<numFmt numFmtId=\"{170 + i}\" formatCode=\"{X(f)}\"/>")) + "</numFmts>" : "")
            + "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>"
            + "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>"
            + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
            + $"<cellXfs count=\"{formats.Count + 2}\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>"
            + string.Concat(formats.Select((_, i) => $"<xf numFmtId=\"{170 + i}\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>")) + "</cellXfs>"
            + "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");
        Part("xl/workbook.xml", $"<workbook xmlns=\"{main}\" xmlns:r=\"{rel}\"><sheets>" + string.Concat(names.Select((n, i) => $"<sheet name=\"{X(Regex.Replace(n, @"[\\/?*\[\]:]", " "))}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>")) + "</sheets></workbook>");
        Part("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"{pack}/relationships\">" + string.Concat(names.Select((_, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{rel}/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>"))
            + $"<Relationship Id=\"rId{names.Count + 1}\" Type=\"{rel}/styles\" Target=\"styles.xml\"/></Relationships>");
        Part("_rels/.rels", $"<Relationships xmlns=\"{pack}/relationships\"><Relationship Id=\"rId1\" Type=\"{rel}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Part("[Content_Types].xml", $"<Types xmlns=\"{pack}/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
            + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>"
            + string.Concat(names.Select((_, i) => $"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>")) + "</Types>");
    }
}
