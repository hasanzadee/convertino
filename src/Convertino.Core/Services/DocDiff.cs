using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// Two documents of any readable kind → a page that shows which words were taken out and which were put in. The text is
/// compared, not the looks: a contract as DOCX against its signed PDF works.
/// </summary>
public static partial class DocDiff
{
    /// <summary>Per document. Comparing more would take minutes and make a page no browser opens.</summary>
    const int MaxChars = 5_000_000;

    public static bool Fits(IReadOnlyList<string> files) => files.Count == 2 && files.All(f =>
        Kinds.Of(f) == Kind.Pdf || Kinds.Of(f) is not (Kind.Image or Kind.Comic or Kind.Drawing or Kind.Map or Kind.Model or Kind.Font or Kind.Folder) && (Docs.Reads(f) || Docs.IsPage(f) || TextFiles.IsTextFile(f)));

    public static async Task Run(Job job)
    {
        string a = job.Inputs[0], b = job.Inputs[1];
        job.Report(.05);
        var left = await Task.Run(() => Read(a), job.Token);
        job.Report(.25);
        var right = await Task.Run(() => Read(b), job.Token);
        job.Report(.45);
        var (html, plus, minus) = await Task.Run(() => Report(left, right, Path.GetFileName(a), Path.GetFileName(b), job.Token), job.Token);
        static string Short(string f) { var n = Path.GetFileNameWithoutExtension(f); while (n.Length > 60 || Encoding.UTF8.GetByteCount(n) > 100) n = n[..^1]; return n.TrimEnd(); }
        var dst = Paths.Unique(Path.GetDirectoryName(Path.GetFullPath(a))!, $"{Short(a)} - {Short(b)} (compared)", "html");
        try { await File.WriteAllTextAsync(dst, html, new UTF8Encoding(false), job.Token); }
        catch { try { File.Delete(dst); } catch (Exception ex) { Log.Error("compare", ex); } throw; }
        job.Outputs.Add(dst);
        if (plus + minus == 0) { job.Title = L.T("No differences"); job.Summary = L.T("The text of both documents is the same"); }
        else job.Summary = L.N(plus, "{0:N0} word added", "{0:N0} words added") + " · " + L.N(minus, "{0:N0} word removed", "{0:N0} words removed");
        job.Saved = 0;
    }

    // ---------- text ----------

    static string Read(string path)
    {
        string s;
        if (Kinds.Of(path) == Kind.Pdf)
        {
            if (PdfFacts.Of(path).Encrypted) PdfInk.Open(path).Dispose(); // says it's locked
            s = Pdfs.ExtractText(path).Replace("\r", "");
            // lines of a PDF end where the paper does: a cut word is put together, a single line end is a space
            s = CutWord().Replace(s, "$1$2");
            s = SingleBreak().Replace(s, " ");
        }
        else if (Docs.IsPage(path) || Docs.Reads(path) && Kinds.Ext(path) is not ("txt" or "log") && !Docs.Code.Contains(Kinds.Ext(path)))
            s = Html.Parse(Docs.ToHtml(path)).ToText();
        else
        {
            if (new FileInfo(path).Length > MaxChars * 4L) throw TooBig(path);
            s = TextFiles.Decode(File.ReadAllBytes(path)).ReplaceLineEndings("\n");
        }
        if (s.Length > MaxChars) throw TooBig(path);
        if (!s.Any(char.IsLetterOrDigit)) throw new IOException(L.En("There is no text in {0}", Path.GetFileName(path)));
        return s.Normalize(NormalizationForm.FormC);
    }

    static IOException TooBig(string path) => new(L.En("{0} has too much text to compare", Path.GetFileName(path)));

    [GeneratedRegex(@"(\p{L})[-\u00AD\u2010]\n(\p{Ll})")] private static partial Regex CutWord();
    [GeneratedRegex(@"(?<!\n)\n(?!\n)")] private static partial Regex SingleBreak();

    /// <param name="Gap">What was before it: 0 nothing, 1 a space, 2 a line end, 3 an empty line.</param>
    readonly record struct Token(int Id, int Start, int Length, byte Gap, bool Word);

    static List<Token> Split(string s, Dictionary<string, int> ids)
    {
        var list = new List<Token>(s.Length / 5);
        byte gap = 0;
        var known = ids.GetAlternateLookup<ReadOnlySpan<char>>();
        for (int i = 0; i < s.Length;)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c) || c is '\u200B' or '\uFEFF' or '\u00AD')
            {
                gap = c == '\n' ? (byte)(gap >= 2 ? 3 : 2) : Math.Max(gap, (byte)1);
                i++;
                continue;
            }
            int from = i++;
            bool word = char.IsLetterOrDigit(c) || char.IsSurrogate(c);
            // don't, 1,234.56 and e-mail are one word each
            while (word && i < s.Length && (char.IsLetterOrDigit(s[i]) || char.IsSurrogate(s[i]) || char.GetUnicodeCategory(s[i]) == System.Globalization.UnicodeCategory.NonSpacingMark
                || s[i] is '\'' or '’' or '-' or '.' or ',' or '_' or '@' && i + 1 < s.Length && char.IsLetterOrDigit(s[i + 1]) && (s[i] is not ('.' or ',') || char.IsDigit(s[i - 1]) && char.IsDigit(s[i + 1])))) i++;
            // list dots differ between formats and mean nothing
            if (!word && (c is '•' or '◦' or '▪' or '●' or '\uF0B7' || c is '-' or '*' && gap >= 2 && i < s.Length && s[i] == ' ')) { gap = Math.Max(gap, (byte)2); continue; }
            var t = s.AsSpan(from, i - from);
            // quotes and dashes change shape on the way through formats
            if (t.Length == 1) t = t[0] switch { '“' or '”' or '„' or '«' or '»' => "\"", '‘' or '’' => "'", '–' or '—' or '−' or '‑' => "-", _ => t };
            if (!known.TryGetValue(t, out int id)) ids[t.ToString()] = id = ids.Count;
            list.Add(new(id, from, i - from, list.Count == 0 ? (byte)0 : gap, word));
            gap = 0;
        }
        return list;
    }

    // ---------- comparing ----------

    /// <summary>For every token of a, the token of b it is the same as, or −1. Bounded: anchors first, then exact comparison of what lies between.</summary>
    static int[] Match(int[] a, int[] b, CancellationToken ct)
    {
        var to = new int[a.Length];
        Array.Fill(to, -1);
        var todo = new Stack<(int A0, int A1, int B0, int B1)>();
        todo.Push((0, a.Length, 0, b.Length));
        while (todo.TryPop(out var r))
        {
            ct.ThrowIfCancellationRequested();
            var (a0, a1, b0, b1) = r;
            while (a0 < a1 && b0 < b1 && a[a0] == b[b0]) to[a0++] = b0++;
            while (a0 < a1 && b0 < b1 && a[a1 - 1] == b[b1 - 1]) to[--a1] = --b1;
            if (a0 == a1 || b0 == b1) continue;
            if ((long)(a1 - a0) * (b1 - b0) <= 4_000_000) { Exact(a, b, a0, a1, b0, b1, to); continue; }
            var anchors = Anchors(a, b, a0, a1, b0, b1);
            if (anchors.Count == 0) { Near(a, b, a0, a1, b0, b1, to); continue; }
            int pa = a0, pb = b0;
            foreach (var (x, y, n) in anchors)
            {
                if (x < pa || y < pb) continue;
                for (int i = 0; i < n; i++) to[x + i] = y + i;
                if (x > pa && y > pb) todo.Push((pa, x, pb, y));
                (pa, pb) = (x + n, y + n);
            }
            if (pa < a1 && pb < b1) todo.Push((pa, a1, pb, b1));
        }
        return to;
    }

    /// <summary>Phrases that occur once in each text, in the same order in both.</summary>
    static List<(int A, int B, int N)> Anchors(int[] a, int[] b, int a0, int a1, int b0, int b1)
    {
        foreach (int n in new[] { 5, 3, 1 })
        {
            Dictionary<ulong, int> Once(int[] s, int from, int to)
            {
                var d = new Dictionary<ulong, int>(to - from);
                for (int i = from; i + n <= to; i++)
                {
                    ulong h = 14695981039346656037;
                    for (int k = 0; k < n; k++) h = (h ^ (uint)s[i + k]) * 1099511628211 + 0x9E3779B97F4A7C15;
                    if (!d.TryAdd(h, i)) d[h] = -1;
                }
                return d;
            }
            var inB = Once(b, b0, b1);
            var pairs = new List<(int A, int B)>();
            foreach (var (h, i) in Once(a, a0, a1))
                if (i >= 0 && inB.TryGetValue(h, out int j) && j >= 0 && a.AsSpan(i, n).SequenceEqual(b.AsSpan(j, n))) pairs.Add((i, j));
            if (pairs.Count == 0) continue;
            pairs.Sort();
            // the longest run that also goes forward in b
            var tails = new List<int>();
            var before = new int[pairs.Count];
            for (int i = 0; i < pairs.Count; i++)
            {
                int lo = 0, hi = tails.Count;
                while (lo < hi) { int mid = (lo + hi) / 2; if (pairs[tails[mid]].B < pairs[i].B) lo = mid + 1; else hi = mid; }
                before[i] = lo > 0 ? tails[lo - 1] : -1;
                if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
            }
            var chain = new List<(int, int, int)>();
            for (int i = tails[^1]; i >= 0; i = before[i]) chain.Add((pairs[i].A, pairs[i].B, 1));
            chain.Reverse();
            return chain;
        }
        return [];
    }

    /// <summary>Longest common subsequence of a small piece.</summary>
    static void Exact(int[] a, int[] b, int a0, int a1, int b0, int b1, int[] to)
    {
        int n = a1 - a0, m = b1 - b0;
        var step = new byte[(long)n * m];
        int[] below = new int[m + 1], row = new int[m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
                if (a[a0 + i] == b[b0 + j]) { row[j] = below[j + 1] + 1; step[(long)i * m + j] = 0; }
                else if (below[j] >= row[j + 1]) { row[j] = below[j]; step[(long)i * m + j] = 1; }
                else { row[j] = row[j + 1]; step[(long)i * m + j] = 2; }
            (below, row) = (row, below);
        }
        for (int i = 0, j = 0; i < n && j < m;)
            switch (step[(long)i * m + j]) { case 0: to[a0 + i++] = b0 + j++; break; case 1: i++; break; default: j++; break; }
    }

    /// <summary>Big pieces with nothing unique in them (logs, forms): found when they differ in up to 1500 places, else shown as replaced.</summary>
    static void Near(int[] a, int[] b, int a0, int a1, int b0, int b1, int[] to)
    {
        const int most = 1500;
        int n = a1 - a0, m = b1 - b0;
        var v = new int[2 * most + 3];
        var trace = new List<int[]>();
        const int mid = most + 1;
        for (int d = 0; d <= most; d++)
        {
            trace.Add(v.AsSpan(mid - d - 1, 2 * d + 3).ToArray());
            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || k != d && v[mid + k - 1] < v[mid + k + 1] ? v[mid + k + 1] : v[mid + k - 1] + 1, y = x - k;
                while (x < n && y < m && x >= 0 && y >= 0 && a[a0 + x] == b[b0 + y]) { x++; y++; }
                v[mid + k] = x;
                if (x < n || y < m) continue;
                // back along the steps taken
                for (int e = d; e >= 0; e--)
                {
                    int off = e + 1, kk = x - y;
                    int At(int q) => trace[e][q + off];
                    int pk = e == 0 ? 0 : kk == -e || kk != e && At(kk - 1) < At(kk + 1) ? kk + 1 : kk - 1;
                    int px = e == 0 ? 0 : At(pk), py = px - pk;
                    while (x > px && y > py && x > 0 && y > 0 && a[a0 + x - 1] == b[b0 + y - 1]) { x--; y--; to[a0 + x] = b0 + y; }
                    if (e > 0) (x, y) = (px, py);
                }
                return;
            }
        }
    }

    // ---------- the page ----------

    enum Part { Same, Gone, New }

    internal static (string Html, int Plus, int Minus) Report(string left, string right, string nameA, string nameB, CancellationToken ct = default)
    {
        var ids = new Dictionary<string, int>();
        List<Token> ta = Split(left, ids), tb = Split(right, ids);
        var to = Match([.. ta.Select(t => t.Id)], [.. tb.Select(t => t.Id)], ct);
        // a lone comma both sides share inside a rewritten sentence only makes it harder to read
        for (int i = 0; i < to.Length;)
        {
            if (to[i] < 0) { i++; continue; }
            int from = i;
            while (i < to.Length && to[i] >= 0 && (i == from || to[i] == to[i - 1] + 1)) i++;
            bool changeBefore = from > 0 && to[from - 1] < 0, changeAfter = i < to.Length && to[i] < 0;
            if (changeBefore && changeAfter && i - from <= 2 && ta.Skip(from).Take(i - from).All(t => !t.Word)) for (int k = from; k < i; k++) to[k] = -1;
        }

        var parts = new List<(Part Kind, int From, int To)>(); // Gone counts in a, the others in b
        int j = 0;
        void Add(Part k, int from, int until)
        {
            if (from >= until) return;
            if (parts.Count > 0 && parts[^1].Kind == k && parts[^1].To == from) parts[^1] = (k, parts[^1].From, until); else parts.Add((k, from, until));
        }
        for (int i = 0; i < ta.Count;)
        {
            int gone = i;
            while (i < ta.Count && to[i] < 0) i++;
            Add(Part.Gone, gone, i);
            int until = i < ta.Count ? to[i] : tb.Count;
            Add(Part.New, j, until);
            j = until;
            if (i >= ta.Count) break;
            Add(Part.Same, j, j + 1);
            i++;
            j++;
        }
        Add(Part.New, j, tb.Count);

        int plus = parts.Where(p => p.Kind == Part.New).Sum(p => Words(tb, p.From, p.To)), minus = parts.Where(p => p.Kind == Part.Gone).Sum(p => Words(ta, p.From, p.To));
        var body = new StringBuilder();
        void Text(string s, List<Token> t, int from, int until, bool first)
        {
            for (int i = from; i < until; i++)
            {
                if (i > from || !first) body.Append(t[i].Gap switch { 0 => "", 1 => " ", 2 => "\n", _ => "\n\n" });
                body.Append(Html.Esc(Html.Clean(s.Substring(t[i].Start, t[i].Length))));
            }
        }
        const int around = 40;
        int changes = 0;
        for (int n = 0; n < parts.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            var (kind, from, until) = parts[n];
            if (kind != Part.Same)
            {
                if (n == 0 || parts[n - 1].Kind == Part.Same) body.Append($"<a id=\"c{++changes}\"></a>");
                var (s, t) = kind == Part.Gone ? (left, ta) : (right, tb);
                // the gap stays outside, or the underline would start in the empty space
                if (n > 0) body.Append(t[from].Gap switch { 0 => kind == Part.New && parts[n - 1].Kind == Part.Gone ? " " : "", 1 => " ", 2 => "\n", _ => "\n\n" });
                body.Append(kind == Part.Gone ? "<del>" : "<ins>");
                Text(s, t, from, until, true);
                body.Append(kind == Part.Gone ? "</del>" : "</ins>");
                continue;
            }
            int head = n == 0 ? 0 : around, tail = n == parts.Count - 1 ? 0 : around;
            if (until - from <= head + tail + 60) { Text(right, tb, from, until, n == 0); continue; }
            Text(right, tb, from, from + head, n == 0);
            int hidden = until - tail - from - head;
            body.Append($"<details><summary>{Html.Esc(L.N(hidden, "{0:N0} word without changes", "{0:N0} words without changes"))}</summary>");
            if (hidden <= 20000) Text(right, tb, from + head, until - tail, true);
            else { Text(right, tb, from + head, from + head + 10000, true); body.Append("\n\n…\n\n"); Text(right, tb, until - tail - 10000, until - tail, true); }
            body.Append("</details>");
            Text(right, tb, until - tail, until, true);
        }
        var sum = plus + minus == 0 ? $"<b>{Html.Esc(L.T("No differences"))}</b>"
            : $"<ins>+{plus:N0}</ins> <del>−{minus:N0}</del> · {Html.Esc(L.N(changes, "{0:N0} place", "{0:N0} places"))} · <a href=\"#c1\">{Html.Esc(L.T("First change"))}</a>";
        var head_ = $"<header><h1>{Html.Esc(L.T("Comparison"))}</h1><p><del>{Html.Esc(L.T("only in {0}", nameA))}</del> <ins>{Html.Esc(L.T("only in {0}", nameB))}</ins></p><p>{sum}</p>"
            + $"<p class=n>{Html.Esc(L.T("Only the text is compared: pictures, fonts and layout aren't."))}</p></header>";
        return (Docs.Shell($"{nameA} - {nameB}", head_ + "<main>" + body + "</main>", Css), plus, minus);
    }

    static int Words(List<Token> t, int from, int to) { int n = 0; for (int i = from; i < to; i++) if (t[i].Word) n++; return n; }

    const string Css = ":root{color-scheme:light dark}body{max-width:820px;margin:0 auto;padding:28px 24px;overflow-wrap:anywhere}h1{font-size:18pt;margin:0 0 8px}header{border-bottom:1px solid #8885;margin-bottom:18px;padding-bottom:6px}header p{margin:6px 0}"
        + "main{white-space:pre-wrap}ins{background:#c8f0d0;color:#0b3d17;text-decoration:underline;text-decoration-color:#2e9e4f;border-radius:3px;padding:0 2px}del{background:#fbd3d3;color:#6b1111;border-radius:3px;padding:0 2px}"
        + ".n{color:#777;font-size:9.5pt}details{margin:10px 0;border:1px dashed #8886;border-radius:8px;padding:4px 12px;white-space:pre-wrap}summary{cursor:pointer;color:#777}"
        + "@media(prefers-color-scheme:dark){@media screen{body{background:#1b1c20;color:#e2e3e8}ins{background:#184d28;color:#c9f5d4}del{background:#5a2020;color:#ffd6d6}a{color:#8ab4ff}}}";
}
