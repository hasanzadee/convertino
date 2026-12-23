using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Convertino.Services;

/// <summary>
/// Translation on this computer with the models of Firefox (Mozilla, MPL-2.0) and <see cref="Marian"/>. One optional download per
/// language, both directions; every pair goes through English. The models know nothing of formatting, but the attention
/// inside them says which source word each translated word came from, and the tags follow the words.
/// </summary>
public sealed class LocalTranslator : ITranslator
{
    public string Id => "local";
    public string Company => "";
    public bool Online => false;
    public bool Detects => false;
    public TagStyle Tags => TagStyle.Plain;
    public (int, int, int) Limits => (64, 12_000, 1);

    // ---------- the models ----------

    sealed record Pair(string From, string To, Models.Part Model, Models.Part[] Vocab);

    static readonly IReadOnlyList<Pair> Pairs = [.. TranslateModels.List.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l =>
    {
        var f = l.Split(' ');
        Models.Part P(int i) => new($"translate-{f[i]}.gz", $"{TranslateModels.Host}{f[2]}/{f[3]}/exported/{f[i]}.gz", f[i + 2], long.Parse(f[i + 1]));
        return new Pair(f[0], f[1], P(4), [.. Enumerable.Range(0, (f.Length - 7) / 3).Select(i => P(7 + 3 * i))]);
    })];

    public static readonly IReadOnlyList<string> Codes = [.. Pairs.Select(p => p.From).Where(c => c != "en").Distinct().Order(StringComparer.Ordinal)];

    /// <summary>One entry per language for <see cref="Models"/>: "translate-ru" holds Russian → English and English → Russian.</summary>
    internal static IEnumerable<Models.Model> Packs => Codes.Select(c =>
    {
        var files = Pairs.Where(p => p.From == c || p.To == c).SelectMany(p => p.Vocab.Prepend(p.Model)).ToList();
        return new Models.Model(PackId(c), files[0].File, files[0].Url, files[0].Sha256, files[0].Bytes, $"Firefox Translations, {Services.Languages.English(c)} (MPL-2.0)", L.En("Translate"), Onnx: false) { More = [.. files.Skip(1)] };
    });

    static string PackId(string code) => "translate-" + code.ToLowerInvariant();

    /// <summary>Which model speaks this: pt-BR → pt, zh → zh-Hans; null for none.</summary>
    static string? Code(string code)
    {
        if (Services.Languages.Base(code) == "en") return "en";
        return Codes.FirstOrDefault(c => c.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? Codes.FirstOrDefault(c => c == Services.Languages.Base(code)) ?? (code == "zh" ? "zh-Hans" : null);
    }

    public static bool Installed(string code) => Code(code) is { } c && (c == "en" || Models.Get(PackId(c)).Installed);

    /// <summary>The downloads a pair of languages needs. Unknown source: only what the target needs, the rest is asked for once it's known.</summary>
    public static IReadOnlyList<Models.Model> Needs(string? from, string to) =>
        [.. new[] { from, to }.OfType<string>().Select(Code).OfType<string>().Where(c => c != "en").Distinct().Select(c => Models.Get(PackId(c)))];

    static string Need(string code) => Code(code) ?? throw new NotSupportedException(L.En("{0} isn't among the languages that work on this computer", Services.Languages.Name(code)));

    /// <summary>Fetch what's missing, after asking (or not, when the window showed the size).</summary>
    public static async Task Require(Job job, string from, string to, bool agreed)
    {
        Need(from);
        Need(to);
        var need = Needs(from, to).Where(m => !m.Installed).ToList();
        if (need.Count == 0) return;
        if (agreed || need.Count == 1) { foreach (var m in need) await Models.Require(job, m.Id, agreed); return; }
        if (job.Ask == null) throw new InvalidOperationException(L.En("Needs a one-time download: convertino model install {0}", string.Join(" ", need.Select(m => m.Id))));
        await Models.Require(job, L.En("Translate"), [.. need.Select(m => m.Id)]);
    }

    public Task<IReadOnlyList<Tongue>> Languages(CancellationToken ct) => Task.FromResult(Known);
    public static IReadOnlyList<Tongue> Known => [.. Codes.Append("en").Select(c => new Tongue(c, Services.Languages.Name(c)))];

    static readonly ConcurrentDictionary<string, Lazy<Marian>> Open = new();
    static readonly SemaphoreSlim Gate = new(1, 1);
    static readonly Timer Idle = new(_ => { if (!Gate.Wait(0)) return; Open.Clear(); Gate.Release(); GC.Collect(); });

    static Marian Load(string from, string to) => Open.GetOrAdd(from + ">" + to, k => new(() =>
    {
        var sw = Stopwatch.StartNew();
        var p = Pairs.First(x => x.From == from && x.To == to);
        static string At(Models.Part f) => Path.Combine(Models.Folder, f.File);
        var m = new Marian(At(p.Model), At(p.Vocab[0]), p.Vocab.Length > 1 ? At(p.Vocab[1]) : null);
        Log.Info($"translate {k}: model loaded in {sw.ElapsedMilliseconds} ms");
        return m;
    })).Value;

    // ---------- translating ----------

    /// <summary>A text without its tags, and where they were.</summary>
    sealed class Text
    {
        public string Plain = "";
        public readonly List<(int Id, int From, int To)> Spans = [];
        public readonly List<(int Id, int At)> Atoms = [];
        public readonly List<(int At, string S)> Sentences = [];
    }

    static readonly Regex Tag = new(@"<(/?)(\d{1,3})(/?)>", RegexOptions.CultureInvariant);

    public async Task<(IReadOnlyList<string> Texts, string? From)> Translate(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct)
    {
        string a = Need(from ?? "en"), b = Need(to);
        await Gate.WaitAsync(ct);
        try { return (await Task.Run(() => All(texts, a, b, ct), ct), from); }
        finally { Gate.Release(); Idle.Change(TimeSpan.FromMinutes(3), Timeout.InfiniteTimeSpan); }
    }

    static IReadOnlyList<string> All(IReadOnlyList<string> texts, string from, string to, CancellationToken ct)
    {
        var all = texts.Select(Parse).ToList();
        foreach (var t in all) Cut(t);
        var r = Run(from == "en" ? Load("en", to) : Load(from, "en"), [.. all.SelectMany(t => t.Sentences).Select(s => s.S)], from == "en" ? to : "en", ct);
        if (from != "en" && to != "en")
        {
            var next = Run(Load("en", to), [.. r.Select(x => x.Text)], to, ct);
            for (int i = 0; i < r.Length; i++) r[i] = Chain(r[i], next[i]);
        }
        int k = 0;
        return [.. all.Select(t => Compose(t, r[k..(k += t.Sentences.Count)], Services.Languages.Unspaced(to)))];
    }

    // Firefox goes up to 128 pieces, but from about 100 on the models drop the end of the sentence
    const int Most = 80;

    /// <summary>Sentences translated whole where that goes well; long ones, and those that came back with something missing, in parts.</summary>
    static Marian.Result[] Run(Marian m, List<string> texts, string to, CancellationToken ct)
    {
        var parts = texts.Select(s => Parts(s, 0)).ToList();
        List<(int At, string S)> Parts(string s, int at)
        {
            if (m.Length(s) <= Most) return [(at, s)];
            int half = Half(s);
            return [.. Parts(s[..half], at), .. Parts(s[half..], at + half)];
        }
        var done = parts.Select(p => new Marian.Result[p.Count]).ToList();
        for (int round = 0; ; round++)
        {
            var need = Enumerable.Range(0, parts.Count).SelectMany(i => Enumerable.Range(0, parts[i].Count).Where(k => done[i][k] == null).Select(k => (i, k))).ToList();
            if (need.Count == 0) break;
            var r = Once(m, [.. need.Select(x => parts[x.i][x.k].S.Trim())], ct);
            for (int n = need.Count - 1; n >= 0; n--) // from the end: a sentence cut in two moves what is after it
            {
                var (i, k) = need[n];
                var (at, s) = parts[i][k];
                done[i][k] = r[n];
                if (!r[n].Lost || round > 3 || Half(s) is var half && (s[..half].Trim().Length == 0 || s[half..].Trim().Length == 0)) continue;
                parts[i].RemoveAt(k);
                parts[i].InsertRange(k, [(at, s[..half]), (at + half, s[half..])]);
                done[i] = [.. done[i][..k], null!, null!, .. done[i][(k + 1)..]];
            }
        }
        return [.. parts.Select((p, i) => p.Count == 1 ? done[i][0] : Joined(p, done[i], to))];
    }

    /// <summary>Where to cut what is too long: at a semicolon or comma near the middle, else at a space.</summary>
    static int Half(string x)
    {
        int half = x.Length / 2;
        foreach (var stops in new[] { ";:；", ",、，", " " })
            for (int d = 0; d < half - 1; d++)
                foreach (int i in new[] { half - d, half + d })
                    if (stops.Contains(x[i]) && i > x.Length / 5 && i < x.Length * 4 / 5 && !(char.IsDigit(x[i - 1]) && i + 1 < x.Length && char.IsDigit(x[i + 1]))) return i + 1;
        return half < x.Length && char.IsLowSurrogate(x[half]) ? half + 1 : half;
    }

    /// <summary>The parts of one sentence as one: no full stop or capital letter where there was none.</summary>
    static Marian.Result Joined(List<(int At, string S)> parts, Marian.Result[] r, string to)
    {
        var sb = new StringBuilder();
        var links = new List<Marian.Link>();
        for (int i = 0; i < r.Length; i++)
        {
            var (at, s) = parts[i];
            var text = r[i].Text.TrimEnd();
            if (i + 1 < r.Length && s.TrimEnd() is { Length: > 0 } was && text.Length > 1 && text[^1] is '.' or ',' or ';' or ':' && text[^1] != was[^1]) text = text[..^1] + (was[^1] is ',' or ';' or ':' ? was[^1] : "");
            int lead = s.Length - s.TrimStart().Length, first = r[i].Links.Count > 0 ? lead + r[i].Links[0].From : 0;
            if (i > 0 && text.Length > 1 && char.IsUpper(text[0]) && char.IsLower(text[1]) && first < s.Length && char.IsLower(s[first]) && to != "de")
                text = char.ToLower(text[0], Culture(to)) + text[1..];
            if (sb.Length > 0 && !Services.Languages.Unspaced(to)) sb.Append(' ');
            int from = sb.Length;
            sb.Append(text);
            links.AddRange(r[i].Links.Where(l => l.At < text.Length).Select(l => new Marian.Link(from + l.At, from + Math.Min(l.End, text.Length), at + lead + l.From, at + lead + l.To)));
        }
        return new(sb.ToString(), links);
    }

    static System.Globalization.CultureInfo Culture(string code) { try { return System.Globalization.CultureInfo.GetCultureInfo(code); } catch (System.Globalization.CultureNotFoundException) { return System.Globalization.CultureInfo.InvariantCulture; } }

    static Marian.Result[] Once(Marian m, List<string> texts, CancellationToken ct)
    {
        var r = new Marian.Result[texts.Count];
        // alike in length together, long ones first so none is left running alone at the end
        for (int i = 0; i < r.Length; i++) if (!texts[i].Any(char.IsLetter)) r[i] = new(texts[i], [new(0, texts[i].Length, 0, texts[i].Length)]);
        var groups = Enumerable.Range(0, texts.Count).Where(i => r[i] == null).OrderByDescending(i => texts[i].Length).Chunk(8);
        try
        {
            Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount * 3 / 4, 1, 16), CancellationToken = ct }, g =>
            {
                var x = m.Translate([.. g.Select(i => texts[i])], ct);
                for (int i = 0; i < g.Length; i++) r[g[i]] = x[i];
            });
        }
        catch (AggregateException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        return r;
    }

    /// <summary>x → English → y: the links of the second looked up in the first.</summary>
    static Marian.Result Chain(Marian.Result a, Marian.Result b) => new(b.Text, [.. b.Links.Select(l =>
    {
        double mid = (l.From + l.To) / 2.0;
        var via = a.Links.Count == 0 ? default : a.Links.MinBy(x => x.At <= mid && mid <= x.End ? 0 : Math.Min(Math.Abs(x.At - mid), Math.Abs(x.End - mid)));
        return new Marian.Link(l.At, l.End, via.From, via.To);
    })]);

    static Text Parse(string s)
    {
        var t = new Text();
        var sb = new StringBuilder();
        var open = new Dictionary<int, int>();
        int at = 0;
        foreach (Match m in Tag.Matches(s))
        {
            sb.Append(s, at, m.Index - at);
            at = m.Index + m.Length;
            int id = int.Parse(m.Groups[2].Value);
            if (m.Groups[3].Length > 0) t.Atoms.Add((id, sb.Length));
            else if (m.Groups[1].Length == 0) open[id] = sb.Length;
            else if (open.Remove(id, out int from)) t.Spans.Add((id, from, sb.Length));
        }
        t.Plain = sb.Append(s, at, s.Length - at).ToString();
        return t;
    }

    static readonly Regex Sign = new(@"(?:[\uD83C-\uD83E][\uDC00-\uDFFF]|[\p{So}\uFE0F\u200D-[°©®™№]])+", RegexOptions.CultureInvariant);

    static void Cut(Text t)
    {
        int at = 0;
        foreach (var s in Services.Sentences.Of(t.Plain))
        {
            // "JSON ⇄ YAML": the models don't know such signs and make up words for them
            int from = 0;
            foreach (Match x in Sign.Matches(s)) { Add(at + from, s[from..x.Index]); Add(at + x.Index, x.Value); from = x.Index + x.Length; }
            Add(at + from, s[from..]);
            at += s.Length;
        }

        void Add(int from, string s)
        {
            int lead = s.Length - s.TrimStart().Length;
            var x = s.Trim();
            if (x.Length == 0) return;
            t.Sentences.Add((from + lead, x));
        }
    }

    // ---------- tags follow words ----------

    /// <summary>A word or a punctuation mark of the result, and the middle of what it came from.</summary>
    struct Unit { public int At, End; public double Source; public int Id; public bool Word; }

    static string Compose(Text t, Marian.Result[] parts, bool unspaced)
    {
        var sb = new StringBuilder();
        var units = new List<Unit>();
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0 && !unspaced) sb.Append(' ');
            int at = sb.Length;
            var text = parts[i].Text.Trim();
            sb.Append(text);
            if (t.Spans.Count + t.Atoms.Count == 0) continue;
            int cut = parts[i].Text.Length - parts[i].Text.TrimStart().Length;
            for (int k = 0; k < text.Length;)
            {
                if (char.IsWhiteSpace(text[k])) { k++; continue; }
                int e = k + 1;
                bool word = char.IsLetterOrDigit(text[k]);
                if (word && !unspaced) while (e < text.Length && (char.IsLetterOrDigit(text[e]) || char.GetUnicodeCategory(text[e]) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark || text[e] is '\'' or '’' && e + 1 < text.Length && char.IsLetter(text[e + 1]))) e++;
                // the piece that covers most of the word
                double best = double.MinValue, src = 0;
                foreach (var l in parts[i].Links)
                {
                    double both = Math.Min(l.End - cut, e) - Math.Max(l.At - cut, k);
                    if (both > best) { best = both; src = (l.From + l.To) / 2.0; }
                }
                units.Add(new() { At = at + k, End = at + e, Source = t.Sentences[i].At + src, Word = word });
                k = e;
            }
        }
        if (units.Count == 0) return sb.ToString();
        var u = units.ToArray();
        foreach (ref var x in u.AsSpan()) foreach (var (id, from, to) in t.Spans) if (x.Source >= from && x.Source <= to) x.Id = id;
        // a comma or a small word between two of the same belongs with them; punctuation at the edge does not
        for (int i = 1; i + 1 < u.Length; i++) if (u[i].Id != u[i - 1].Id && u[i - 1].Id == u[i + 1].Id && u[i - 1].Id != 0) u[i].Id = u[i - 1].Id;
        for (int i = 0; i < u.Length; i++)
            if (!u[i].Word && u[i].Id != 0 && (i == 0 || i == u.Length - 1 || u[i - 1].Id != u[i].Id || u[i + 1].Id != u[i].Id))
            {
                var (_, from, to) = t.Spans.First(s => s.Id == u[i].Id);
                if (!t.Plain.AsSpan(from, to - from).Contains(sb[u[i].At])) u[i].Id = 0;
            }
        // no word points at it: the nearest free one
        foreach (var (id, from, to) in t.Spans)
            if (!u.Any(x => x.Id == id))
            {
                int near = -1;
                for (int i = 0; i < u.Length; i++)
                    if (u[i].Id == 0 && u[i].Word && (near < 0 || Math.Abs(u[i].Source - (from + to) / 2.0) < Math.Abs(u[near].Source - (from + to) / 2.0))) near = i;
                if (near >= 0) u[near].Id = id;
            }
        // what was one place stays one: "See" and "for more" may both seem to come from the link between them
        foreach (var (id, _, _) in t.Spans)
        {
            var runs = new List<(int From, int To, int Size)>();
            for (int i = 0; i < u.Length; i++)
                if (u[i].Id == id) { int k = i; while (k + 1 < u.Length && u[k + 1].Id == id) k++; runs.Add((i, k, u[k].End - u[i].At)); i = k; }
            if (runs.Count < 2) continue;
            int most = runs.Max(x => x.Size);
            foreach (var x in runs.Where(x => x.Size * 5 < most * 2)) for (int i = x.From; i <= x.To; i++) u[i].Id = 0;
        }
        var tags = new List<(int At, int Order, string Tag)>();
        for (int i = 0; i < u.Length;)
        {
            int k = i;
            while (k + 1 < u.Length && u[k + 1].Id == u[i].Id) k++;
            if (u[i].Id != 0) { tags.Add((u[i].At, 2, $"<{u[i].Id}>")); tags.Add((u[k].End, 0, $"</{u[i].Id}>")); }
            i = k + 1;
        }
        foreach (var (id, at) in t.Atoms)
        {
            // glued to the word before it, like a footnote mark, or standing before the next one
            bool after = at > 0 && !char.IsWhiteSpace(t.Plain[at - 1]) || at >= t.Plain.Length;
            int c = after ? at - 1 : at;
            while (after && c > 0 && char.IsWhiteSpace(t.Plain[c])) c--;
            var x = u.MinBy(v => Math.Abs(v.Source - c));
            tags.Add((after ? x.End : x.At, 1, $"<{id}/>"));
        }
        // from the end, so earlier places stay true; at one place: closing, atoms, opening
        foreach (var x in tags.OrderByDescending(x => x.At).ThenByDescending(x => x.Order)) sb.Insert(x.At, x.Tag);
        return sb.ToString();
    }
}
