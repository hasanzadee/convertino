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
    public bool Careful => true;
    readonly ConcurrentDictionary<string, bool> _doubts = new();
    public bool Doubts(string text) => _doubts.ContainsKey(text);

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

    IReadOnlyList<string> All(IReadOnlyList<string> texts, string from, string to, CancellationToken ct)
    {
        var all = texts.Select(Parse).ToList();
        foreach (var t in all) Cut(t);
        var r = Whole([.. all.SelectMany(t => t.Sentences).Select(s => s.S)], from, to, ct);
        int k = 0;
        var said = new string[texts.Count];
        for (int i = 0; i < said.Length; i++)
        {
            var mine = r[k..(k += all[i].Sentences.Count)];
            if (mine.Any(x => x.Lost)) _doubts[texts[i]] = true;
            said[i] = Exact.Western(Compose(all[i], mine, Services.Languages.Unspaced(to)), to);
        }
        return said;
    }

    /// <summary>All the way, over English where need be.</summary>
    static Marian.Result[] Way(List<string> texts, string from, string to, CancellationToken ct)
    {
        var r = Run(from == "en" ? Load("en", to) : Load(from, "en"), texts, from == "en" ? to : "en", ct);
        if (from == "en" || to == "en") return r;
        var next = Run(Load("en", to), [.. r.Select(x => x.Text)], to, ct);
        for (int i = 0; i < r.Length; i++) r[i] = Chain(r[i], next[i]);
        return r;
    }

    // short made-up names, which these models repeat letter for letter where they get lost in a long number or an address
    static readonly Func<int, string>[] Names = [i => $"XZ{i + 7}", i => $"KX{i + 71}"];

    /// <summary>Sentences with addresses, codes and long numbers under another name on the way; and once more, with every number so, if one came out different.</summary>
    static Marian.Result[] Whole(List<string> texts, string from, string to, CancellationToken ct)
    {
        var r = new Marian.Result[texts.Count];
        var need = Enumerable.Range(0, r.Length).ToList();
        for (int round = 0; need.Count > 0 && round < 3; round++)
        {
            var name = Names[Math.Min(round, 1)];
            var hidden = need.Select(i => Hide(texts[i], Exact.Find(texts[i], round > 0), name)).ToList();
            // nothing left to say around them
            for (int n = need.Count - 1; n >= 0; n--)
                if (hidden[n].Spots.Count > 0 && !Gaps(texts[need[n]], hidden[n].Spots).Any(g => texts[need[n]].Substring(g.At, g.Length).Any(char.IsLetter))) { r[need[n]] = Same(texts[need[n]]); need.RemoveAt(n); hidden.RemoveAt(n); }
            var said = Way([.. hidden.Select(h => h.S)], from, to, ct);
            var again = new List<int>();
            for (int n = 0; n < need.Count; n++)
                if (Show(said[n], hidden[n].Spots, texts[need[n]]) is { } x && Exact.Same(texts[need[n]], x.Text)) r[need[n]] = x; else again.Add(need[n]);
            need = again;
        }
        // a name got lost all the same: what is between them on its own
        foreach (int i in need)
        {
            var s = texts[i];
            var spots = Hide(s, Exact.Find(s, true), Names[0]).Spots;
            var gaps = Gaps(s, spots).ToList();
            var said = Way([.. gaps.Select(g => s.Substring(g.At, g.Length).Trim())], from, to, ct);
            var parts = new List<(int, string)>();
            var made = new List<Marian.Result>();
            for (int g = 0; g < gaps.Count; g++)
            {
                parts.Add((gaps[g].At, s.Substring(gaps[g].At, gaps[g].Length)));
                made.Add(said[g]);
                if (g < spots.Count) { parts.Add((spots[g].At, spots[g].Token)); made.Add(Same(spots[g].Token)); }
            }
            r[i] = Joined(parts, [.. made], to, s);
        }
        return r;
    }

    static Marian.Result Same(string s) => new(s, [new(0, s.Length, 0, s.Length)]);

    /// <param name="At">Where the token is in the text, and <paramref name="Hid"/> where its other name is in the text that has it.</param>
    sealed record Spot(int At, int Hid, string Token, string Name);

    static (string S, List<Spot> Spots) Hide(string s, List<(int At, int Length)> found, Func<int, string> name)
    {
        var spots = new List<Spot>();
        if (found.Count == 0) return (s, spots);
        var sb = new StringBuilder();
        int at = 0, no = 0;
        foreach (var (from, n) in found)
        {
            sb.Append(s, at, from - at);
            var x = name(no++);
            while (s.Contains(x)) x = name(no++);
            spots.Add(new(from, sb.Length, s.Substring(from, n), x));
            sb.Append(x);
            at = from + n;
        }
        return (sb.Append(s, at, s.Length - at).ToString(), spots);
    }

    static IEnumerable<(int At, int Length)> Gaps(string s, List<Spot> spots)
    {
        int at = 0;
        foreach (var x in spots) { yield return (at, x.At - at); at = x.At + x.Token.Length; }
        yield return (at, s.Length - at);
    }

    /// <summary>The names replaced by what they stand for, or null when one isn't there exactly once.</summary>
    static Marian.Result? Show(Marian.Result r, List<Spot> spots, string source)
    {
        if (spots.Count == 0) return r;
        var found = new List<(int At, Spot Spot)>();
        foreach (var x in spots)
        {
            int at = -1;
            for (int i = r.Text.IndexOf(x.Name, StringComparison.Ordinal); i >= 0; i = r.Text.IndexOf(x.Name, i + 1, StringComparison.Ordinal))
            {
                int e = i + x.Name.Length;
                if (i > 0 && Part(r.Text[i - 1]) || e < r.Text.Length && Part(r.Text[e]) || at >= 0) return null;
                at = i;
            }
            if (at < 0) return null;
            found.Add((at, x));
        }
        found.Sort((a, b) => a.At.CompareTo(b.At));
        static bool Part(char c) => char.IsLetterOrDigit(c) && !Services.Languages.Wide(c);
        // a place in the result, and one in the source, after the longer words are back
        int Out(int p) { int d = 0; foreach (var (at, x) in found) if (p >= at + x.Name.Length) d += x.Token.Length - x.Name.Length; return p + d; }
        int In(int p)
        {
            int d = 0;
            foreach (var x in spots) if (p >= x.Hid + x.Name.Length) d = x.At + x.Token.Length - x.Hid - x.Name.Length; else if (p > x.Hid) return x.At;
            return Math.Clamp(p + d, 0, source.Length);
        }
        var sb = new StringBuilder();
        int from = 0;
        foreach (var (at, x) in found) { sb.Append(r.Text, from, at - from).Append(x.Token); from = at + x.Name.Length; }
        sb.Append(r.Text, from, r.Text.Length - from);
        var links = r.Links.Where(l => !found.Any(f => l.At >= f.At && l.At < f.At + f.Spot.Name.Length)).Select(l => new Marian.Link(Out(l.At), Out(l.End), In(l.From), In(l.To)))
            .Concat(found.Select(f => new Marian.Link(Out(f.At), Out(f.At) + f.Spot.Token.Length, f.Spot.At, f.Spot.At + f.Spot.Token.Length))).OrderBy(l => l.At);
        return new(sb.ToString(), [.. links]) { Lost = r.Lost };
    }

    // Firefox goes up to 128 pieces, but from about 100 on the models drop the end of the sentence
    const int Most = 80;
    // and much earlier in languages without spaces, where a list of names runs together
    const int Wide = 40;

    /// <summary>Sentences translated whole where that goes well; long ones, and those that came back with something missing, in parts.</summary>
    static Marian.Result[] Run(Marian m, List<string> texts, string to, CancellationToken ct)
    {
        var parts = texts.Select(s => Parts(s, 0)).ToList();
        List<(int At, string S)> Parts(string s, int at)
        {
            int half = Half(s), size = m.Length(s);
            // names in a row run into each other sooner than words do
            if (size <= (s.Count(c => c is '、' or '，') * 8 > s.Length ? Wide / 2 : Wide) || size <= Most && (!Services.Languages.Wide(s) || !Stops.Contains(s[half - 1]))) return [(at, s)];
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
        return [.. parts.Select((p, i) => p.Count == 1 ? done[i][0] : Joined(p, done[i], to, texts[i]))];
    }

    const string Stops = ";:；：,、，";

    /// <summary>Where to cut what is too long: at a semicolon or comma near the middle, else at a space, else (Japanese) before a new word.</summary>
    static int Half(string x)
    {
        int half = x.Length / 2;
        if (half == 0) return x.Length;
        foreach (var stops in new[] { ";:；：", ",、，", " " })
            for (int d = 0; d < half - 1; d++)
                foreach (int i in new[] { half - d, half + d })
                    if (stops.Contains(x[i]) && i > x.Length / 5 && i < x.Length * 4 / 5 && !(char.IsDigit(x[i - 1]) && i + 1 < x.Length && char.IsDigit(x[i + 1]))) return i + 1;
        static bool Kana(char c) => c is >= '\u3040' and <= '\u309F';
        for (int d = 0; d < half - 1 && d < 12; d++)
            foreach (int i in new[] { half - d, half + d })
                if (Kana(x[i - 1]) && !Kana(x[i])) return i;
        while (half < x.Length && (char.IsLowSurrogate(x[half]) || char.IsAsciiLetterOrDigit(x[half]) && char.IsAsciiLetterOrDigit(x[half - 1]))) half++;
        return half;
    }

    /// <summary>The parts of one sentence as one: no full stop or capital letter where there was none.</summary>
    static Marian.Result Joined(List<(int At, string S)> parts, Marian.Result[] r, string to, string source)
    {
        var sb = new StringBuilder();
        var links = new List<Marian.Link>();
        for (int i = 0; i < r.Length; i++)
        {
            var (at, s) = parts[i];
            var text = r[i].Text.TrimEnd();
            if (i + 1 < r.Length && s.TrimEnd() is { Length: > 0 } was && was[^1] is not ('、' or '，' or '；' or '：') && text.Length > 1 && text[^1] is '.' or ',' or ';' or ':' && text[^1] != was[^1]) text = text[..^1] + (was[^1] is ',' or ';' or ':' ? was[^1] : "");
            // the comma it was cut at
            if (i + 1 < r.Length && text.Length > 0 && char.IsLetterOrDigit(text[^1]) && s.TrimEnd() is { Length: > 0 } cut && cut[^1] is ',' or '、' or '，' && !Services.Languages.Rtl(to)) text += Services.Languages.Unspaced(to) ? "、" : ",";
            int lead = s.Length - s.TrimStart().Length, first = r[i].Links.Count > 0 ? lead + r[i].Links[0].From : 0;
            if (i > 0 && text.Length > 1 && char.IsUpper(text[0]) && char.IsLower(text[1]) && first < s.Length && char.IsLower(s[first]) && to != "de")
                text = char.ToLower(text[0], Culture(to)) + text[1..];
            // where the source has none before a bracket or a full stop there is none
            if (sb.Length > 0 && text.Length > 0 && !Services.Languages.Unspaced(to) && (at > 0 && (char.IsWhiteSpace(source[at - 1]) || Services.Languages.Wide(source[at - 1])) || lead > 0 || char.IsLetterOrDigit(text[0]) && !char.IsPunctuation(source[at - 1]))) sb.Append(' ');
            int from = sb.Length;
            sb.Append(text);
            links.AddRange(r[i].Links.Where(l => l.At < text.Length).Select(l => new Marian.Link(from + l.At, from + Math.Min(l.End, text.Length), at + lead + l.From, at + lead + l.To)));
        }
        return new(sb.ToString(), links) { Lost = r.Any(x => x.Lost) };
    }

    static System.Globalization.CultureInfo Culture(string code) { try { return System.Globalization.CultureInfo.GetCultureInfo(code); } catch (System.Globalization.CultureNotFoundException) { return System.Globalization.CultureInfo.InvariantCulture; } }

    static Marian.Result[] Once(Marian m, List<string> texts, CancellationToken ct)
    {
        var r = new Marian.Result[texts.Count];
        // alike in length together, long ones first so none is left running alone at the end
        for (int i = 0; i < r.Length; i++) if (!texts[i].Any(char.IsLetter)) r[i] = Same(texts[i]);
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
    })]) { Lost = a.Lost || b.Lost };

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
